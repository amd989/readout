using Readout.Core.Brymen;
using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Protocol;
using Readout.Core.Simulation;

namespace Readout.Tests;

/// <summary>
/// Brymen BM25x frames (the EEVblog BM2257): Brymen's own example from its protocol document, and
/// frames built from its LCD map. No capture from a real BM2257 yet.
/// </summary>
public class Bm25xTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Brymen's example: the LCD reads "AC 513.6V".</summary>
    private const string Ac513V = "02 1A 20 3C 47 50 6A 78 8F 9F A7 B0 C0 D0 E5";

    private static MeterReading Decode(string hex)
    {
        Assert.True(Bm25xFrame.TryParseHex(hex, out var frame));
        return Bm25xDecoder.Decode(frame, Now);
    }

    private static MeterReading Decode(SimulatedBm2257Meter.Glass glass)
    {
        Assert.True(Bm25xFrame.TryParse(SimulatedBm2257Meter.Build(glass), out var frame));
        return Bm25xDecoder.Decode(frame, Now);
    }

    [Fact]
    public void BrymensExample_IsAc513Point6Volts()
    {
        var r = Decode(Ac513V);
        Assert.Equal(MeterModel.BrymenBm25x, r.Model);
        Assert.Equal(MeterMode.AcVolts, r.Mode);
        Assert.Equal("513.6", r.MainText);
        Assert.Equal("V", r.MainUnit);
        Assert.Equal(513.6, r.Value!.Value, 6);
        Assert.Equal(513.6, r.BaseValue!.Value, 6);
        Assert.True(r.Icons.Auto);
        Assert.True(r.Icons.Ac);
        Assert.False(r.Icons.Dc);
        Assert.False(r.MainNegative);
    }

    [Fact]
    public void BrymensExample_BarFollowsTheCount()
    {
        // 5136 counts of 6000: one segment at zero and one per 100 counts.
        var r = Decode(Ac513V);
        Assert.True(r.Bar.On);
        Assert.Equal(1 + 51, r.Bar.Segments);
        Assert.Equal(6, r.Bar.FullScale);
    }

    [Fact]
    public void Frame_NeedsTheStartByteAndNumbers()
    {
        Assert.False(Bm25xFrame.TryParseHex("03 1A 20 3C 47 50 6A 78 8F 9F A7 B0 C0 D0 E5", out _));
        Assert.False(Bm25xFrame.TryParseHex("02 1A 20 3C 47 50 6A 78 8F 9F A7 B0 C0 E5 D0", out _));
        Assert.False(Bm25xFrame.TryParseHex("02 1A 20", out _));
    }

    [Fact]
    public void Driver_FramesAcrossChunks_AndSkipsNoise()
    {
        var bytes = Convert.FromHexString(Ac513V.Replace(" ", "", StringComparison.Ordinal));
        var driver = MeterDrivers.For(MeterModel.BrymenBm25x);
        byte[] noise = [0x37, 0x02, 0x1A, 0x99];
        Assert.Empty(driver.Receive(noise, Now));
        Assert.Empty(driver.Receive(bytes.AsSpan(0, 6), Now));
        var readings = driver.Receive(bytes.AsSpan(6), Now);
        Assert.Equal("513.6", Assert.Single(readings).Reading.MainText);

        // Two frames in one chunk.
        Assert.Equal(2, driver.Receive([.. bytes, .. bytes], Now).Count);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1.234")]
    [InlineData("56.78")]
    [InlineData("590.9")]
    [InlineData("6000")]
    public void Digits_ReadBackFromTheirSegments(string text)
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = text, Dc = true, Volts = true });
        Assert.Equal(text, r.MainText);
        Assert.Equal(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture), r.Value!.Value, 6);
    }

    [Fact]
    public void Negative_LightsTheSignAndTheBarsMinus()
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = "1.270", Negative = true, Dc = true, Volts = true, Prefix = "m" });
        Assert.Equal(MeterMode.DcMillivolts, r.Mode);
        Assert.Equal("mV", r.MainUnit);
        Assert.True(r.MainNegative);
        Assert.Equal(-1.27, r.Value!.Value, 6);
        Assert.Equal(-0.00127, r.BaseValue!.Value, 9);
        Assert.True(r.Bar.Negative);
    }

    [Fact]
    public void Overload_IsOl_AndFillsTheBar()
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = "0.L", Ohms = true, Prefix = "M" });
        Assert.Equal(MeterMode.Resistance, r.Mode);
        Assert.True(r.MainOverload);
        Assert.Equal("OL", r.MainText);
        Assert.Null(r.Value);
        Assert.Equal(BrymenDecoder.BarLength, r.Bar.Segments);
    }

    [Fact]
    public void Temperature_TakesItsUnitFromTheLastDigit()
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = "23C", Scale = false });
        Assert.Equal(MeterMode.TemperatureC, r.Mode);
        Assert.Equal("23", r.MainText);
        Assert.Equal("°C", r.MainUnit);
        Assert.Equal(23, r.Value!.Value, 6);
        Assert.False(r.Bar.On);

        var f = Decode(new SimulatedBm2257Meter.Glass { Text = "74F", Scale = false });
        Assert.Equal(MeterMode.TemperatureF, f.Mode);
        Assert.Equal("°F", f.MainUnit);
    }

    [Fact]
    public void VoltsWithoutAcOrDc_IsTheDiodeTest()
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = "0.612", Volts = true, Beep = true });
        Assert.Equal(MeterMode.Diode, r.Mode);
        Assert.True(r.Icons.Diode);
    }

    [Fact]
    public void OhmsWithTheBeeper_IsContinuity()
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = "0.4", Ohms = true, Beep = true });
        Assert.Equal(MeterMode.Continuity, r.Mode);
        Assert.Equal("Ω", r.MainUnit);
    }

    [Theory]
    [InlineData("µ", true, MeterMode.AcMicroamps)]
    [InlineData("µ", false, MeterMode.DcMicroamps)]
    [InlineData("m", true, MeterMode.AcMilliamps)]
    [InlineData("m", false, MeterMode.DcMilliamps)]
    [InlineData("", true, MeterMode.AcAmps)]
    [InlineData("", false, MeterMode.DcAmps)]
    public void Current_PicksItsModeFromThePrefix(string prefix, bool ac, MeterMode mode)
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = "1.234", Amps = true, Prefix = prefix, Ac = ac, Dc = !ac });
        Assert.Equal(mode, r.Mode);
        Assert.Equal(prefix + "A", r.MainUnit);
    }

    [Fact]
    public void Capacitance_HasItsPrefix()
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = "22.08", Farads = true, Prefix = "n" });
        Assert.Equal(MeterMode.Capacitance, r.Mode);
        Assert.Equal("nF", r.MainUnit);
        Assert.Equal(22.08e-9, r.BaseValue!.Value, 15);
    }

    [Fact]
    public void Symbols_AreRead()
    {
        var r = Decode(new SimulatedBm2257Meter.Glass { Text = "3.27", Ac = true, Amps = true, Max = true, Hold = true, Auto = false });
        Assert.True(r.Icons.Max);
        Assert.True(r.Icons.Hold);
        Assert.False(r.Icons.Auto);
        Assert.False(r.Icons.Min);
    }

    [Fact]
    public void LoZ_IsItsOwnMode()
    {
        // Brymen's example with the LoZ bit (byte 2, bit 1) set.
        var r = Decode("02 1A 22 3C 47 50 6A 78 8F 9F A7 B0 C0 D0 E5");
        Assert.Equal(MeterMode.LowZ, r.Mode);
        Assert.Equal("LoZ AC voltage", r.ModeName);
        Assert.True(r.Icons.LowZ);
    }

    [Fact]
    public void Capabilities_NoKeysFourDigitsAndABar()
    {
        var c = MeterCapabilities.For(MeterModel.BrymenBm25x);
        Assert.False(c.RemoteKeys);
        Assert.False(c.ClockSync);
        Assert.True(c.BarGraph);
        Assert.Equal(4, c.Digits);
    }

    [Fact]
    public void Bridge_NamedBm25x_IsThisMeter() =>
        Assert.Equal(MeterModel.BrymenBm25x, BridgeBluetooth.ModelFromName("Readout BM25X 1F2E"));
}
