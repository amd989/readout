using Microsoft.Extensions.Time.Testing;
using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Protocol;
using Readout.Core.Simulation;

namespace Readout.Tests;

/// <summary>
/// The pretend meters a scan finds with READOUT_FAKE_BLE=1: each sends what its real driver reads,
/// so every kind of meter can be tried without one.
/// </summary>
public sealed class SimulatedMetersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>What the meter's own driver makes of its notifications at <paramref name="elapsed"/>.</summary>
    private static MeterReading ReadingAt(IMeterSimulator meter, TimeSpan elapsed)
    {
        var driver = MeterDrivers.For(meter.Advertisement.Model);
        var readings = meter.NotificationsAt(elapsed).SelectMany(n => driver.Receive(n, Now)).ToList();
        return Assert.Single(readings).Reading;
    }

    /// <summary>Halfway through each function the dial turns through, twice round.</summary>
    private static IEnumerable<TimeSpan> Dial(int functions) =>
        Enumerable.Range(0, functions * 2).Select(i => SimulatedFs9721Meter.DialInterval * i + TimeSpan.FromSeconds(4));

    [Fact]
    public void AllMeters_AreOneOfEachKind_WithTheirOwnIds()
    {
        var meters = SimulatedMeterConnection.AllMeters();
        Assert.Equal(
            [MeterModel.Eevblog121Gw, MeterModel.Fs9721, MeterModel.Dtm0660, MeterModel.BrymenBm78x, MeterModel.BrymenBm25x],
            meters.Select(m => m.Advertisement.Model));
        Assert.Equal(meters.Length, meters.Select(m => m.Advertisement.Id).Distinct().Count());
    }

    [Fact]
    public void Gw_IsReadByItsDriver()
    {
        var reading = ReadingAt(new SimulatedMeter(), TimeSpan.FromSeconds(1));
        Assert.Equal(MeterMode.DcVolts, reading.Mode);
        Assert.NotNull(reading.Value);
    }

    [Fact]
    public void Fs9721_EveryFunctionDecodesAsItsMode()
    {
        var meter = new SimulatedFs9721Meter();
        foreach (var elapsed in Dial(7))
        {
            var reading = ReadingAt(meter, elapsed);
            Assert.Equal(SimulatedFs9721Meter.ModeAt(elapsed), reading.Mode);
            Assert.False(reading.MainOverload);
            Assert.NotNull(reading.Value);
        }
    }

    [Fact]
    public void Fs9721_DcVolts_ReadsLikeTheLcd()
    {
        var reading = ReadingAt(new SimulatedFs9721Meter(), TimeSpan.FromSeconds(1));
        Assert.Equal(MeterModel.Fs9721, reading.Model);
        Assert.Equal("V", reading.MainUnit);
        Assert.Matches(@"^1[12]\.\d\d$", reading.MainText);
        Assert.True(reading.Icons.Dc);
        Assert.True(reading.Icons.Auto);
    }

    [Fact]
    public void Fs9721_Resistance_HasItsPrefix()
    {
        var reading = ReadingAt(new SimulatedFs9721Meter(), SimulatedFs9721Meter.DialInterval * 2 + TimeSpan.FromSeconds(1));
        Assert.Equal(MeterMode.Resistance, reading.Mode);
        Assert.Equal("kΩ", reading.MainUnit);
        Assert.InRange(reading.BaseValue!.Value, 4690, 4710);
    }

    [Fact]
    public void Dtm0660_EveryFunctionDecodesAsItsMode()
    {
        var meter = new SimulatedDtm0660Meter();
        foreach (var elapsed in Dial(6))
        {
            var reading = ReadingAt(meter, elapsed);
            Assert.Equal(SimulatedDtm0660Meter.ModeAt(elapsed), reading.Mode);
            Assert.Equal(MeterModel.Dtm0660, reading.Model);
            Assert.True(reading.Icons.AutoPowerOff);
            Assert.NotNull(reading.Value);
        }
    }

    [Fact]
    public void Dtm0660_Current_HoldsMax()
    {
        var reading = ReadingAt(new SimulatedDtm0660Meter(), SimulatedFs9721Meter.DialInterval * 3 + TimeSpan.FromSeconds(1));
        Assert.Equal(MeterMode.DcAmps, reading.Mode);
        Assert.Equal("1.873", reading.MainText);
        Assert.True(reading.Icons.Max);
        Assert.False(reading.Icons.Min);
    }

    [Fact]
    public void Brymen_EveryFunctionDecodesAsItsMode()
    {
        var meter = new SimulatedBrymenMeter();
        foreach (var elapsed in Dial(8))
        {
            var reading = ReadingAt(meter, elapsed);
            Assert.Equal(SimulatedBrymenMeter.ModeAt(elapsed), reading.Mode);
            Assert.Equal(MeterModel.BrymenBm78x, reading.Model);
            Assert.NotNull(reading.Value);
        }
    }

    [Fact]
    public void Bm2257_EveryFunctionDecodesAsItsMode()
    {
        var meter = new SimulatedBm2257Meter();
        foreach (var elapsed in Dial(9))
        {
            var reading = ReadingAt(meter, elapsed);
            Assert.Equal(SimulatedBm2257Meter.ModeAt(elapsed), reading.Mode);
            Assert.Equal(MeterModel.BrymenBm25x, reading.Model);
            Assert.NotNull(reading.Value);
        }
    }

    [Fact]
    public void Brymen_SendsAWholeUpdateInOneNotification()
    {
        var notifications = new SimulatedBrymenMeter().NotificationsAt(TimeSpan.FromSeconds(1));
        Assert.Equal(152, Assert.Single(notifications).Length);
    }

    [Fact]
    public void Brymen_DcVolts_ReadsLikeTheLcd()
    {
        var reading = ReadingAt(new SimulatedBrymenMeter(), TimeSpan.FromSeconds(1));
        Assert.Equal("V", reading.MainUnit);
        Assert.Matches(@"^1[12]\.\d{3}$", reading.MainText);
        Assert.True(reading.Icons.Dc);
    }

    [Fact]
    public void Brymen_AcPlusDc_IsNamedForIt()
    {
        var reading = ReadingAt(new SimulatedBrymenMeter(), SimulatedFs9721Meter.DialInterval * 2 + TimeSpan.FromSeconds(1));
        Assert.Equal("AC+DC voltage", reading.ModeName);
        Assert.True(reading.Icons.AcPlusDc);
    }

    [Fact]
    public async Task Connection_ScanFindsEveryMeter_AndConnectsToTheChosenOne()
    {
        var time = new FakeTimeProvider(Now);
        using var connection = new SimulatedMeterConnection(SimulatedMeterConnection.AllMeters(), time);
        var found = new List<DiscoveredMeter>();
        connection.MeterDiscovered += (_, meter) => found.Add(meter);
        var received = new List<byte[]>();
        connection.DataReceived += (_, data) => received.Add(data.ToArray());

        await connection.StartScanAsync(TestContext.Current.CancellationToken);
        Assert.Equal(5, found.Count);

        var brymen = found.Single(m => m.Model == MeterModel.BrymenBm78x);
        await connection.ConnectAsync(brymen, TestContext.Current.CancellationToken);
        Assert.Equal(brymen, connection.Meter);
        Assert.Equal(brymen.Rssi, connection.SignalStrength);

        connection.Tick();
        var driver = MeterDrivers.For(MeterModel.BrymenBm78x);
        var reading = Assert.Single(received.SelectMany(r => driver.Receive(r, Now))).Reading;
        Assert.Equal(MeterModel.BrymenBm78x, reading.Model);
    }

    [Fact]
    public void Connection_WithoutA121Gw_HasNoGwSimulator()
    {
        using var connection = new SimulatedMeterConnection([new SimulatedBrymenMeter()]);
        Assert.Throws<InvalidOperationException>(() => connection.Simulator);
    }
}
