using Readout.Core.Protocol;
using Readout.Core.Simulation;

namespace Readout.Core.Connection;

/// <summary>
/// A connection to pretend meters (<see cref="IMeterSimulator"/>): a scan finds them at once (and
/// hears them again every second, as a real meter's advertisements are heard), and once connected
/// the chosen one sends its bytes every <see cref="Interval"/>, split into notifications the way
/// its Bluetooth link delivers them, so the driver's framing path is the real one. By default it
/// plays the 121GW alone (<see cref="SimulatedMeter"/>), the app's demo meter;
/// <see cref="AllMeters"/> plays one of each kind Readout reads.
/// </summary>
public sealed class SimulatedMeterConnection : IMeterConnection, IDisposable
{
    public static readonly DiscoveredMeter DemoMeter = new("demo", "121GW (demo)", -50);

    private readonly IMeterSimulator[] _meters;
    private readonly SimulatedMeter? _gw;
    private IMeterSimulator? _active;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _streamCts;
    private ITimer? _advertising;
    private DateTimeOffset _poweredOn;

    public SimulatedMeterConnection(TimeProvider? time = null)
        : this([new SimulatedMeter()], time)
    {
    }

    public SimulatedMeterConnection(IReadOnlyList<IMeterSimulator> meters, TimeProvider? time = null)
    {
        _meters = [.. meters];
        if (_meters.Length == 0)
            throw new ArgumentException("A simulated connection needs at least one meter.", nameof(meters));
        _gw = _meters.OfType<SimulatedMeter>().FirstOrDefault();
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// One pretend meter of each kind with readings: the 121GW, an FS9721 and a DTM0660 meter
    /// through the bridge, a Brymen BM787BT, and a Brymen BM2257 through the bridge on its IR
    /// port. Simulators and READOUT_FAKE_BLE=1 scan these.
    /// </summary>
    public static IMeterSimulator[] AllMeters() =>
    [
        new SimulatedMeter(), new SimulatedFs9721Meter(), new SimulatedDtm0660Meter(), new SimulatedBrymenMeter(),
        new SimulatedBm2257Meter(),
    ];

    public TimeSpan Interval { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>The simulated 121GW itself, for tests that set up its state (its clock, say).</summary>
    public SimulatedMeter Simulator => _gw ?? throw new InvalidOperationException("This connection plays no 121GW.");

    /// <summary>The meters a scan finds.</summary>
    public IReadOnlyList<IMeterSimulator> Meters => _meters;

    /// <summary>A key press reached the simulated meter (for tests).</summary>
    public event EventHandler<MeterKey>? KeySent;

    /// <summary>Bytes sent with <see cref="SendAsync"/> reached the simulated meter (for tests).</summary>
    public event EventHandler<ReadOnlyMemory<byte>>? DataSent;

    public ConnectionState State { get; private set; }
    public DiscoveredMeter? Meter { get; private set; }

    /// <summary>A strong, steady signal while connected.</summary>
    public int? SignalStrength => State == ConnectionState.Connected ? Meter?.Rssi : null;

    public event EventHandler? StateChanged;
    public event EventHandler<DiscoveredMeter>? MeterDiscovered;
    public event EventHandler<ReadOnlyMemory<byte>>? DataReceived;
    public event EventHandler? ConnectionLost;

    public Task StartScanAsync(CancellationToken ct = default)
    {
        if (State != ConnectionState.Disconnected) return Task.CompletedTask;
        SetState(ConnectionState.Scanning);
        Advertise();
        _advertising = _time.CreateTimer(_ => Advertise(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        return Task.CompletedTask;
    }

    public Task StopScanAsync()
    {
        StopAdvertising();
        if (State == ConnectionState.Scanning) SetState(ConnectionState.Disconnected);
        return Task.CompletedTask;
    }

    private void Advertise()
    {
        if (State != ConnectionState.Scanning) return;
        foreach (var meter in _meters)
            MeterDiscovered?.Invoke(this, meter.Advertisement);
    }

    private void StopAdvertising()
    {
        _advertising?.Dispose();
        _advertising = null;
    }

    public Task ConnectAsync(DiscoveredMeter meter, CancellationToken ct = default)
    {
        if (State == ConnectionState.Connected) return Task.CompletedTask;

        StopAdvertising();
        _active = _meters.FirstOrDefault(m => m.Advertisement.Id == meter.Id) ?? _meters[0];
        Meter = _active.Advertisement;
        SetState(ConnectionState.Connecting);
        _poweredOn = _time.GetUtcNow();
        _streamCts = new CancellationTokenSource();
        SetState(ConnectionState.Connected);
        _ = StreamAsync(_streamCts.Token);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        StopStream();
        Meter = null;
        _active = null;
        SetState(ConnectionState.Disconnected);
        return Task.CompletedTask;
    }

    public Task SendKeyAsync(MeterKey key, bool longPress = false, CancellationToken ct = default)
    {
        if (State == ConnectionState.Connected && _active is not null)
        {
            _active.Press(key, longPress);
            KeySent?.Invoke(this, key);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// The simulated meters take the bytes and ignore them: none of them answers commands yet. A
    /// simulated DSO150 will.
    /// </summary>
    public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (State == ConnectionState.Connected && !data.IsEmpty)
            DataSent?.Invoke(this, data.ToArray());
        return Task.CompletedTask;
    }

    /// <summary>Makes the next packet arrive now (tests drive the meter with this instead of waiting).</summary>
    public void Tick()
    {
        if (_active is null) return;
        foreach (var notification in _active.NotificationsAt(_time.GetUtcNow() - _poweredOn))
            Deliver(notification);
    }

    /// <summary>Pretends the link dropped (for tests of reconnecting).</summary>
    public void SimulateConnectionLost()
    {
        StopStream();
        Meter = null;
        _active = null;
        SetState(ConnectionState.Disconnected);
        ConnectionLost?.Invoke(this, EventArgs.Empty);
    }

    private async Task StreamAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(Interval, _time, ct).ConfigureAwait(false);
                Tick();
            }
        }
        catch (OperationCanceledException)
        {
            // disconnected
        }
    }

    private void Deliver(ReadOnlySpan<byte> notification) =>
        DataReceived?.Invoke(this, notification.ToArray());

    private void StopStream()
    {
        _streamCts?.Cancel();
        _streamCts?.Dispose();
        _streamCts = null;
    }

    private void SetState(ConnectionState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        StopStream();
        StopAdvertising();
    }
}
