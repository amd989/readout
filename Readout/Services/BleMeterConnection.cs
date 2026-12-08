using Readout.Core.Brymen;
using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Protocol;
using Microsoft.Extensions.Logging;
using Plugin.BLE.Abstractions;
using Plugin.BLE.Abstractions.Contracts;
using Plugin.BLE.Abstractions.EventArgs;

namespace Readout.Services;

/// <summary>Bluetooth is off, or the app may not use it.</summary>
public sealed class BluetoothUnavailableException(BluetoothState state)
    : Exception($"Bluetooth is not available ({state}).")
{
    public BluetoothState State { get; } = state;
}

/// <summary>
/// Meters over Bluetooth LE, through Plugin.BLE (Android, iOS, Mac Catalyst, Windows): the 121GW,
/// Readout bridges (<see cref="BridgeBluetooth"/>) and Brymen BM78xBT meters
/// (<see cref="BrymenBluetooth"/>). Subscribes to the meter's data characteristic and passes on
/// what arrives; the session's driver frames it.
/// </summary>
public sealed class BleMeterConnection : IMeterConnection, IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    // An attribute value holds at most 512 bytes; a write with response longer than the MTU
    // allows goes as a long write, which the platforms split up themselves.
    private const int MaxWriteLength = 512;

    private readonly IBluetoothLE _ble;
    private readonly IAdapter _adapter;
    private readonly ILogger<BleMeterConnection> _logger;
    private readonly Dictionary<Guid, IDevice> _seen = [];

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _rssiCts;
    private IDevice? _device;
    private ICharacteristic? _data;
    private ICharacteristic? _rx;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private bool _disconnecting;

    public BleMeterConnection(IBluetoothLE ble, ILogger<BleMeterConnection> logger)
    {
        _ble = ble;
        _adapter = ble.Adapter;
        _logger = logger;

        _adapter.ScanMode = ScanMode.LowLatency;
        // Every advertisement, not just a device's first in each scan: the session drops a meter
        // it stops hearing, so the list follows a meter that's switched off.
        _adapter.DeviceAdvertised += OnDeviceAdvertised;
        _adapter.DeviceConnectionLost += (_, e) => OnLinkDropped(e.Device, e.ErrorMessage);
        _adapter.DeviceDisconnected += (_, e) => OnLinkDropped(e.Device, null);
    }

    public ConnectionState State { get; private set; }
    public DiscoveredMeter? Meter { get; private set; }
    public int? SignalStrength { get; private set; }
    public BluetoothState BluetoothState => _ble.State;

    public event EventHandler? StateChanged;
    public event EventHandler<DiscoveredMeter>? MeterDiscovered;
    public event EventHandler<ReadOnlyMemory<byte>>? DataReceived;
    public event EventHandler? ConnectionLost;

    public Task StartScanAsync(CancellationToken ct = default)
    {
        if (State is ConnectionState.Scanning or ConnectionState.Connected or ConnectionState.Connecting)
            return Task.CompletedTask;
        if (_ble.State != BluetoothState.On)
            throw new BluetoothUnavailableException(_ble.State);

        _logger.LogInformation("scan start");
        _seen.Clear();
        _scanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        SetState(ConnectionState.Scanning);
        _ = ScanLoopAsync(_scanCts.Token);
        return Task.CompletedTask;
    }

    // Plugin.BLE ends each scan after Adapter.ScanTimeout (10 s), so keep restarting it until stopped.
    private async Task ScanLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // allowDuplicatesKey: CoreBluetooth otherwise reports a device once per scan.
                await _adapter.StartScanningForDevicesAsync(
                    deviceFilter: d => ModelOf(d) is not null,
                    allowDuplicatesKey: true,
                    cancellationToken: ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "scan failed, retrying");
                try { await Task.Delay(TimeSpan.FromSeconds(2), ct); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    public async Task StopScanAsync()
    {
        if (_scanCts is null) return;

        await _scanCts.CancelAsync();
        _scanCts.Dispose();
        _scanCts = null;
        try { await _adapter.StopScanningForDevicesAsync(); }
        catch (Exception ex) { _logger.LogWarning(ex, "scan stop failed"); }

        if (State == ConnectionState.Scanning)
            SetState(ConnectionState.Disconnected);
        _logger.LogInformation("scan stopped");
    }

    public async Task ConnectAsync(DiscoveredMeter meter, CancellationToken ct = default)
    {
        if (State is ConnectionState.Connected or ConnectionState.Connecting) return;
        if (!_seen.TryGetValue(Guid.Parse(meter.Id), out var device))
            throw new InvalidOperationException("That meter hasn't been seen in this scan.");

        await StopScanAsync();
        Meter = meter;
        SetState(ConnectionState.Connecting);
        _logger.LogInformation("connect {Name} ({Id})", meter.Name, meter.Id);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await _adapter.ConnectToDeviceAsync(device, new ConnectParameters(autoConnect: false, forceBleTransport: true), timeout.Token);
            _device = device;
            if (meter.Model == MeterModel.BrymenBm78x)
                await RequestMtuAsync(device, BrymenBluetooth.Mtu, timeout.Token);
            else if (meter.Model != MeterModel.Eevblog121Gw)
                await RequestMtuAsync(device, BridgeBluetooth.PreferredMtu, timeout.Token);

            var data = await FindDataCharacteristicAsync(device, timeout.Token)
                ?? throw new InvalidOperationException("This device has no meter data characteristic.");

            // A Brymen meter sends nothing until it has the connection password.
            if (meter.Model == MeterModel.BrymenBm78x)
            {
                await VerifyBrymenPasswordAsync(data.Service, meter, timeout.Token);
            }
            // A two-way bridge (the DSO150's) takes bytes for its chip here.
            else if (meter.Model != MeterModel.Eevblog121Gw)
            {
                _rx = await data.Service.GetCharacteristicAsync(BridgeBluetooth.RxCharacteristicUuid, timeout.Token);
                if (_rx is not null)
                    _rx.WriteType = CharacteristicWriteType.WithResponse;
            }

            data.ValueUpdated += OnValueUpdated;
            await data.StartUpdatesAsync(timeout.Token);
            _data = data;

            SignalStrength = device.Rssi;
            SetState(ConnectionState.Connected);
            _logger.LogInformation("connected, data on {Characteristic}{Rx}", data.Id, _rx is null ? "" : ", commands on " + _rx.Id);
            StartRssiPolling(device);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "connect failed");
            await CloseLinkAsync();
            Meter = null;
            SetState(ConnectionState.Disconnected);
            throw;
        }
    }

    /// <summary>
    /// Asks for a bigger MTU so a bridge's notifications carry 244 bytes instead of 20 (DSO150
    /// waveforms are about 1.1 KB), and a Brymen meter's whole update (152 bytes) fits in one.
    /// Android needs the request; iOS and Windows negotiate the largest they can by themselves,
    /// and this only reports what they got.
    /// </summary>
    private async Task RequestMtuAsync(IDevice device, int preferred, CancellationToken ct)
    {
        try
        {
            var mtu = await device.RequestMtuAsync(preferred, ct);
            _logger.LogInformation("mtu {Mtu} (asked for {Preferred})", mtu, preferred);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The link still works at the default 23, only slower.
            _logger.LogWarning(ex, "mtu request failed");
        }
    }

    /// <summary>Sends the connection password on a Brymen meter's command characteristic (<see cref="BrymenHandshake"/>).</summary>
    private async Task VerifyBrymenPasswordAsync(IService service, DiscoveredMeter meter, CancellationToken ct)
    {
        var command = await service.GetCharacteristicAsync(BrymenBluetooth.CommandCharacteristicUuid, ct)
            ?? throw new InvalidOperationException("This Brymen meter has no command characteristic.");
        command.WriteType = CharacteristicWriteType.WithResponse;

        await BrymenHandshake.VerifyPasswordAsync(
            async (packet, token) =>
            {
                var result = await command.WriteAsync(packet, token);
                if (result != 0)
                    throw new InvalidOperationException($"The meter refused the command write (error {result}).");
            },
            async token =>
            {
                var (value, result) = await command.ReadAsync(token);
                return result == 0 ? value : null;
            },
            BrymenCommands.AddressFromId(meter.Id),
            BrymenBluetooth.DefaultPassword,
            message => _logger.LogInformation("{Message}", message),
            ct);
    }

    /// <summary>
    /// The data characteristic by UUID, else the first one that can notify outside the standard services.
    /// Windows can answer with no services right after connecting, before it has read them from the
    /// meter, so ask a few times.
    /// </summary>
    private async Task<ICharacteristic?> FindDataCharacteristicAsync(IDevice device, CancellationToken ct)
    {
        const int attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            var (data, fallback) = await SearchServicesAsync(device, ct);
            if (data is not null) return data;
            if (attempt == attempts)
            {
                if (fallback is not null)
                    _logger.LogWarning("data characteristic not found by UUID, using {Characteristic}", fallback.Id);
                return fallback;
            }
            _logger.LogInformation("data characteristic not found yet (try {Attempt}), asking again", attempt);
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }

    private static async Task<(ICharacteristic? Data, ICharacteristic? Fallback)> SearchServicesAsync(IDevice device, CancellationToken ct)
    {
        ICharacteristic? fallback = null;
        foreach (var service in await device.GetServicesAsync(ct))
        {
            var characteristics = await service.GetCharacteristicsAsync(ct);
            foreach (var characteristic in characteristics)
            {
                if (characteristic.Id == MeterBluetooth.DataCharacteristicUuid ||
                    characteristic.Id == BridgeBluetooth.DataCharacteristicUuid ||
                    characteristic.Id == BrymenBluetooth.DataCharacteristicUuid)
                    return (characteristic, null);
                if (fallback is null && characteristic.CanUpdate && !MeterBluetooth.StandardServices.Contains(service.Id))
                    fallback = characteristic;
            }
        }
        return (null, fallback);
    }

    public async Task DisconnectAsync()
    {
        if (State == ConnectionState.Scanning)
        {
            await StopScanAsync();
            return;
        }

        _disconnecting = true;
        try
        {
            await CloseLinkAsync();
        }
        finally
        {
            _disconnecting = false;
        }
        Meter = null;
        SetState(ConnectionState.Disconnected);
        _logger.LogInformation("disconnected");
    }

    public async Task SendKeyAsync(MeterKey key, bool longPress = false, CancellationToken ct = default)
    {
        if (_data is null) return;
        // Bridges only listen to their meter; there's nothing to press.
        if (Meter?.Model != MeterModel.Eevblog121Gw) return;
        var command = MeterCommands.KeyPress(key, longPress);
        _logger.LogInformation("key {Key} (long: {Long})", key, longPress);
        await _data.WriteAsync(command, ct);
    }

    public async Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (State != ConnectionState.Connected || data.IsEmpty) return;
        var rx = _rx ?? throw new NotSupportedException($"{Meter?.Name ?? "This meter"} takes no data.");

        // One write at a time: Android fails a write started while another is in flight.
        await _writeGate.WaitAsync(ct);
        try
        {
            for (var offset = 0; offset < data.Length; offset += MaxWriteLength)
            {
                var chunk = data.Slice(offset, Math.Min(MaxWriteLength, data.Length - offset)).ToArray();
                var result = await rx.WriteAsync(chunk, ct);
                if (result != 0)
                    throw new InvalidOperationException($"The bridge refused the write (error {result}).");
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    // The signal strength isn't pushed; ask for it every few seconds while connected.
    private void StartRssiPolling(IDevice device)
    {
        _rssiCts?.Cancel();
        _rssiCts = new CancellationTokenSource();
        var ct = _rssiCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                    if (await device.UpdateRssiAsync())
                        SignalStrength = device.Rssi;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { _logger.LogDebug(ex, "rssi update failed"); }
            }
        }, ct);
    }

    private async Task CloseLinkAsync()
    {
        _rssiCts?.Cancel();
        _rssiCts = null;
        SignalStrength = null;
        var data = _data;
        var device = _device;
        _data = null;
        _rx = null;
        _device = null;

        if (data is not null)
        {
            data.ValueUpdated -= OnValueUpdated;
            try { await data.StopUpdatesAsync(); }
            catch (Exception ex) { _logger.LogDebug(ex, "stop updates failed"); }
        }
        if (device is not null)
        {
            try { await _adapter.DisconnectDeviceAsync(device); }
            catch (Exception ex) { _logger.LogDebug(ex, "disconnect failed"); }
        }
    }

    private void OnDeviceAdvertised(object? sender, DeviceEventArgs e)
    {
        var device = e.Device;
        if (ModelOf(device) is not { } model) return;

        _seen[device.Id] = device;
        var name = string.IsNullOrEmpty(device.Name) ? "BM78xBT" : device.Name;
        MeterDiscovered?.Invoke(this, new DiscoveredMeter(device.Id.ToString(), name, device.Rssi, model));
    }

    /// <summary>
    /// The kind of meter a device is, from its advertisement; null when it isn't one. A Brymen
    /// meter is known by its manufacturer data (the user can rename it), or by its default name.
    /// </summary>
    private static MeterModel? ModelOf(IDevice device)
    {
        if (BridgeBluetooth.ModelFromName(device.Name) is { } bridge)
            return bridge;
        if (MeterBluetooth.IsMeterName(device.Name))
            return MeterModel.Eevblog121Gw;
        if (BrymenBluetooth.IsBm78xName(device.Name) ||
            device.AdvertisementRecords?.Any(r => r.Type == AdvertisementRecordType.ManufacturerSpecificData &&
                                                  r.Data is { } data && BrymenBluetooth.IsBm78xManufacturerRecord(data)) == true)
            return MeterModel.BrymenBm78x;
        return null;
    }

    private void OnValueUpdated(object? sender, CharacteristicUpdatedEventArgs e)
    {
        var value = e.Characteristic.Value;
        if (value is null || value.Length == 0) return;

        // Until the DSO150's driver decodes its lines, the log is where they show up.
        if (Meter?.Model == MeterModel.Dso150 && _logger.IsEnabled(LogLevel.Information))
            _logger.LogInformation("dso150 rx {Text}", Dso150LogText(value));

        // Copied: the platform may reuse the buffer, and the session reads it later on the main thread.
        DataReceived?.Invoke(this, value.ToArray());
    }

    /// <summary>Text as it is, other bytes as \xNN, cut short: waveform blocks are binary.</summary>
    private static string Dso150LogText(byte[] value)
    {
        const int max = 160;
        var text = new System.Text.StringBuilder();
        foreach (var b in value.AsSpan(0, Math.Min(value.Length, max)))
            text.Append(b switch
            {
                (byte)'\n' => @"\n",
                (byte)'\r' => @"\r",
                >= 0x20 and < 0x7F => ((char)b).ToString(),
                _ => @"\x" + b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture),
            });
        if (value.Length > max) text.Append(System.Globalization.CultureInfo.InvariantCulture, $"... ({value.Length} bytes)");
        return text.ToString();
    }

    private void OnLinkDropped(IDevice device, string? error)
    {
        if (_disconnecting || _device is null || device.Id != _device.Id) return;

        _logger.LogWarning("link lost: {Error}", error ?? "disconnected");
        if (_data is not null)
            _data.ValueUpdated -= OnValueUpdated;
        _rssiCts?.Cancel();
        _rssiCts = null;
        SignalStrength = null;
        _data = null;
        _rx = null;
        _device = null;
        Meter = null;
        SetState(ConnectionState.Disconnected);
        ConnectionLost?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _scanCts?.Dispose();
        _rssiCts?.Dispose();
        _writeGate.Dispose();
    }

    private void SetState(ConnectionState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
