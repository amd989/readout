using System.Text;
using Readout.Core.Brymen;
using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Protocol;
using Readout.Linux.BlueZ;

namespace Readout.Tests;

/// <summary>
/// No BM78xBT captures yet: these packets are built from Brymen's "BM78xBT Wireless Data
/// Communication Protocol" r2 (docs/BRYMEN.md), with the checksum low byte first.
/// </summary>
public class BrymenTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private const byte Flag0Auto = 0x10, Flag0Hold = 0x20, Flag0Text = 0x04, Flag0Rel = 0x40;
    private const byte Flag1Sign = 0x40, Flag1Overload = 0x20, Flag1Max = 0x08;

    /// <summary>A Device Reading packet, as the meter would send it.</summary>
    private static byte[] ReadingPacket(
        byte function, byte sub, int value, byte decimals, sbyte power, byte unit,
        byte digits = 5, byte flag0 = 0, byte flag1 = 0, byte displayId = 0x01)
    {
        var p = new byte[32];
        p[0] = 0xFF; p[1] = 0x02; p[2] = 0x20; p[3] = 0x05;
        p[4] = 0x01; // logging data set id
        p[7] = displayId;
        p[14] = flag0;
        p[15] = flag1;
        p[17] = 0x01; // meter
        p[18] = function;
        p[20] = sub;
        p[21] = (byte)value;
        p[22] = (byte)(value >> 8);
        p[23] = (byte)(value >> 16);
        p[24] = decimals;
        p[25] = (byte)power;
        p[26] = unit;
        p[27] = digits;
        p[30] = 0xFF; p[31] = 0x03;
        BrymenCrc.Write(p);
        return p;
    }

    /// <summary>A Device Information packet; battery 0x02 is low.</summary>
    private static byte[] InfoPacket(byte battery = 0x00)
    {
        var p = new byte[24];
        p[0] = 0xFF; p[1] = 0x01; p[2] = 0x18; p[3] = 0x04;
        p[4] = 0x01; p[5] = 0x02;
        byte[] mac = [0x6C, 0x5C, 0xB1, 0xCE, 0x9F, 0xAA];
        mac.CopyTo(p, 6);
        p[12] = battery;
        p[16] = 0x04; p[19] = 0x01;
        p[22] = 0xFF; p[23] = 0x03;
        BrymenCrc.Write(p);
        return p;
    }

    /// <summary>A whole update: one information packet, the reading, three empty reading packets.</summary>
    private static byte[] Update(byte[] reading, byte battery = 0x00) =>
        [.. InfoPacket(battery), .. reading, .. new byte[96]];

    private static MeterReading Decode(byte[] packet) =>
        BrymenDecoder.Decode(BrymenPacket.TryParse(packet) ?? throw new InvalidOperationException("Bad packet"), Now);

    private static byte[] Response(ushort command, byte[]? arguments = null)
    {
        var p = new byte[32];
        p[0] = 0xFF; p[1] = 0x01; p[2] = 0x20; p[3] = 0x02; p[4] = 0x01;
        byte[] mac = [1, 2, 3, 4, 5, 6];
        mac.CopyTo(p, 5);
        p[11] = (byte)command; p[12] = (byte)(command >> 8); p[13] = 0x01;
        arguments?.CopyTo(p, 14);
        p[30] = 0xFF; p[31] = 0x03;
        BrymenCrc.Write(p);
        return p;
    }

    private static byte[] Refusal(ushort command, byte error) =>
        Response(BrymenCommand.Failed, [(byte)command, (byte)(command >> 8), error, 0]);

    // ── Checksum and packets ────────────────────────────────────────────────

    [Fact]
    public void Crc_IsModbus() =>
        // CRC-16/MODBUS's check value; Brymen's routine is the same algorithm.
        Assert.Equal(0x4B37, BrymenCrc.Compute("123456789"u8));

    [Fact]
    public void Packet_TakesEitherChecksumByteOrder()
    {
        var packet = ReadingPacket(0x03, 0x01, 12345, 2, 0, 0x02);
        Assert.NotNull(BrymenPacket.TryParse(packet));

        (packet[28], packet[29]) = (packet[29], packet[28]);
        Assert.NotNull(BrymenPacket.TryParse(packet));

        packet[21] ^= 1;
        Assert.Null(BrymenPacket.TryParse(packet));
    }

    [Fact]
    public void VerifyPassword_FollowsTheCommandLayout()
    {
        // As brymenble builds it for a real meter: address last byte first, password digits by value.
        var p = BrymenCommands.VerifyPassword("1234", BrymenCommands.AddressFromId("6C:5C:B1:CE:9F:AA"));

        Assert.Equal(32, p.Length);
        Assert.Equal(new byte[] { 0xFF, 0x01, 0x20, 0x01, 0x01 }, p[..5]);
        Assert.Equal(new byte[] { 0xAA, 0x9F, 0xCE, 0xB1, 0x5C, 0x6C }, p[5..11]);
        Assert.Equal(new byte[] { 0x51, 0x01, 0x01 }, p[11..14]);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, p[14..18]);
        Assert.All(p[18..28], b => Assert.Equal(0, b));
        Assert.Equal(BrymenCrc.Compute(p.AsSpan(2, 26)), p[28] | p[29] << 8);
        Assert.Equal(new byte[] { 0xFF, 0x03 }, p[30..]);
    }

    [Fact]
    public void PasswordBytes_AreDigitValues()
    {
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, BrymenCommands.PasswordBytes("0000"));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, BrymenCommands.PasswordBytes("1234"));
        Assert.Throws<ArgumentException>(() => BrymenCommands.PasswordBytes("12a4"));
        Assert.Throws<ArgumentException>(() => BrymenCommands.PasswordBytes("123"));
    }

    [Fact]
    public void Response_OkAndRefused()
    {
        var ok = BrymenCommands.TryParseResponse(Response(BrymenCommand.VerifyPassword, "0000"u8.ToArray()));
        Assert.NotNull(ok);
        Assert.True(ok.Ok);
        Assert.Equal(BrymenCommand.VerifyPassword, ok.Command);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, ok.Address);

        var refused = BrymenCommands.TryParseResponse(Refusal(BrymenCommand.VerifyPassword, 3));
        Assert.NotNull(refused);
        Assert.False(refused.Ok);
        Assert.True(refused.WrongPassword);
        Assert.Equal(BrymenCommand.VerifyPassword, refused.Command);

        // The command we wrote, read back, isn't a response.
        Assert.Null(BrymenCommands.TryParseResponse(BrymenCommands.VerifyPassword("0000")));
    }

    [Theory]
    [InlineData("6C:5C:B1:CE:9F:AA", "AA9FCEB15C6C")]
    [InlineData("00000000-0000-0000-0000-6c5cb1ce9faa", "AA9FCEB15C6C")]
    [InlineData("8F3A2B10-55D2-4C1E-9A77-0123456789AB", null)]
    [InlineData("", null)]
    public void AddressFromId(string id, string? expected) =>
        Assert.Equal(expected, BrymenCommands.AddressFromId(id) is { } a ? Convert.ToHexString(a) : null);

    [Fact]
    public void ManufacturerData_IdentifiesTheSeries()
    {
        Assert.True(BrymenBluetooth.IsBm78xManufacturerRecord([0x31, 0x01, (byte)'B', (byte)'M', 0x0B, 0x00]));
        Assert.False(BrymenBluetooth.IsBm78xManufacturerRecord([0x31, 0x01, (byte)'B', (byte)'M', 0x0C, 0x00]));
        Assert.False(BrymenBluetooth.IsBm78xManufacturerRecord([0x59, 0x00, (byte)'B', (byte)'M', 0x0B, 0x00]));
        Assert.True(BrymenBluetooth.IsBm78xName("BM787BT"));
        Assert.True(BrymenBluetooth.IsBm78xName("BM78xBT"));
        Assert.False(BrymenBluetooth.IsBm78xName("121GW"));
    }

    // ── Readings ────────────────────────────────────────────────────────────

    [Fact]
    public void Decode_DcVolts()
    {
        var r = Decode(ReadingPacket(0x03, 0x01, 12345, 2, 0, 0x02, flag0: Flag0Auto));

        Assert.Equal((MeterModel.BrymenBm78x, MeterMode.DcVolts, "12.345", "V", "12.345 V"), (r.Model, r.Mode, r.MainText, r.MainUnit, r.MainLine));
        Assert.Equal(12.345, r.Value!.Value, 9);
        Assert.Equal(12.345, r.BaseValue!.Value, 9);
        Assert.Equal("V", r.BaseUnit);
        Assert.True(r.Icons.Dc);
        Assert.True(r.Icons.Auto);
        Assert.False(r.Icons.Ac);
    }

    [Fact]
    public void Decode_NegativeMillivolts_ScalesToVolts()
    {
        var r = Decode(ReadingPacket(0x04, 0x01, -123, 1, -3, 0x02, digits: 4, flag1: Flag1Sign));

        Assert.Equal((MeterMode.DcMillivolts, "0.123", "mV", "-0.123 mV"), (r.Mode, r.MainText, r.MainUnit, r.MainLine));
        Assert.Equal(-0.123, r.Value!.Value, 9);
        Assert.Equal(-0.000123, r.BaseValue!.Value, 12);
    }

    [Fact]
    public void Decode_LeadingZerosDropToTheOneBeforeThePoint()
    {
        Assert.Equal("0.5", Decode(ReadingPacket(0x0D, 0, 5, 3, 3, 0x04, digits: 4)).MainText);
        Assert.Equal("42", Decode(ReadingPacket(0x0D, 0, 42, 0, 0, 0x04, digits: 5)).MainText);
        Assert.Equal("1.0000", Decode(ReadingPacket(0x03, 0x01, 10000, 1, 0, 0x02)).MainText);
    }

    [Fact]
    public void Decode_Overload()
    {
        var r = Decode(ReadingPacket(0x0D, 0, 0, 2, 3, 0x04, flag1: Flag1Overload));

        Assert.Equal((MeterMode.Resistance, "OL", "kΩ", true), (r.Mode, r.MainText, r.MainUnit, r.MainOverload));
        Assert.Null(r.Value);
        Assert.Null(r.BaseValue);
    }

    [Fact]
    public void Decode_TextReading()
    {
        var r = Decode(ReadingPacket(0x02, 0x03, 1, 0, 0, 0x02, flag0: Flag0Text));

        Assert.Equal("Auto", r.MainText);
        Assert.Null(r.Value);
        Assert.False(r.MainOverload);
    }

    [Fact]
    public void Decode_AcPlusDcAndLowZ()
    {
        var acdc = Decode(ReadingPacket(0x03, 0x02, 2300, 3, 0, 0x02, digits: 4));
        Assert.Equal((MeterMode.AcVolts, "AC+DC voltage", "230.0"), (acdc.Mode, acdc.ModeName, acdc.MainText));
        Assert.True(acdc.Icons.AcPlusDc);

        var loz = Decode(ReadingPacket(0x02, 0x00, 2300, 3, 0, 0x02, digits: 4));
        Assert.Equal(MeterMode.LowZ, loz.Mode);
        Assert.True(loz.Icons.LowZ);
        Assert.True(loz.Icons.Ac);
    }

    [Fact]
    public void Decode_TemperatureConductanceAndFlags()
    {
        var f = Decode(ReadingPacket(0x0C, 0x01, 721, 3, 0, 0x15, digits: 4, flag0: Flag0Hold | Flag0Rel, flag1: Flag1Max));
        Assert.Equal((MeterMode.TemperatureF, "72.1", "°F", "Temperature °F T2"), (f.Mode, f.MainText, f.MainUnit, f.ModeName));
        Assert.True(f.Icons.Hold);
        Assert.True(f.Icons.Relative);
        Assert.True(f.Icons.Max);

        var ns = Decode(ReadingPacket(0x11, 0x00, 1234, 2, -9, 0x05, digits: 4));
        Assert.Equal(("12.34", "nS", "S", "Conductance"), (ns.MainText, ns.MainUnit, ns.BaseUnit, ns.ModeName));
        Assert.Equal(12.34e-9, ns.BaseValue!.Value, 15);
    }

    // ── Driver ──────────────────────────────────────────────────────────────

    [Fact]
    public void Driver_ReadsAnUpdateSplitAcrossNotifications()
    {
        var driver = MeterDrivers.For(MeterModel.BrymenBm78x);
        var update = Update(ReadingPacket(0x03, 0x00, 23012, 3, 0, 0x02), battery: 0x02);
        Assert.Equal(152, update.Length);

        var readings = new List<DriverReading>();
        for (var offset = 0; offset < update.Length; offset += 20)
            readings.AddRange(driver.Receive(update.AsSpan(offset, Math.Min(20, update.Length - offset)), Now));

        var r = Assert.Single(readings).Reading;
        Assert.Equal((MeterModel.BrymenBm78x, MeterMode.AcVolts, "230.12 V"), (r.Model, r.Mode, r.MainLine));
        Assert.True(r.Icons.LowBattery);
    }

    [Fact]
    public void Driver_OneReadingPerUpdate_SkipsOtherDisplaysAndBadPackets()
    {
        var driver = new BrymenDriver();
        var good = Update(ReadingPacket(0x0E, 0, 4700, 2, -9, 0x06, digits: 4));
        var otherDisplay = Update(ReadingPacket(0x0E, 0, 4700, 2, -9, 0x06, digits: 4, displayId: 0x02));
        var corrupt = Update(ReadingPacket(0x0E, 0, 4700, 2, -9, 0x06, digits: 4));
        corrupt[24 + 21] ^= 0x01;

        var readings = driver.Receive([.. good, .. otherDisplay, .. corrupt, .. good], Now);

        Assert.Equal(2, readings.Count);
        Assert.All(readings, d => Assert.Equal("47.00 nF", d.Reading.MainLine));
        Assert.False(readings[0].Reading.Icons.LowBattery);
    }

    [Fact]
    public void Capabilities_NoKeysFiveDigits()
    {
        var c = MeterCapabilities.For(MeterModel.BrymenBm78x);
        Assert.False(c.RemoteKeys);
        Assert.False(c.SubDisplay);
        Assert.True(c.BarGraph);
        Assert.Equal(5, c.Digits);
    }

    // ── Bar graph ───────────────────────────────────────────────────────────

    [Theory]
    // Five digits, 60000 counts across 0 to 6: one segment at zero, then one per 1000 counts.
    [InlineData(0, 2, 1)]
    [InlineData(999, 2, 1)]
    [InlineData(3889, 4, 4)]      // 0.3889 V, as in Brymen's photo: about 0.39 of 6
    [InlineData(12345, 2, 13)]    // 12.345 V on the 60 V range
    [InlineData(59999, 2, 60)]
    public void Bar_FollowsTheCount(int value, byte decimals, int segments)
    {
        var r = Decode(ReadingPacket(0x03, 0x01, value, decimals, 0, 0x02));
        Assert.True(r.Bar.On);
        Assert.Equal(segments, r.Bar.Segments);
        Assert.Equal(BrymenDecoder.BarLength, r.Bar.Length);
        Assert.Equal(6, r.Bar.FullScale);
        Assert.False(r.Bar.Negative);
    }

    [Fact]
    public void Bar_Negative_LightsTheSign()
    {
        var r = Decode(ReadingPacket(0x03, 0x01, 2500, 2, 0, 0x02, flag1: Flag1Sign));
        Assert.True(r.Bar.Negative);
        Assert.Equal(3, r.Bar.Segments);
    }

    [Fact]
    public void Bar_Overload_FillsIt()
    {
        var r = Decode(ReadingPacket(0x0D, 0x00, 0, 1, 6, 0x04, flag1: Flag1Overload));
        Assert.Equal(BrymenDecoder.BarLength, r.Bar.Segments);
        Assert.False(r.Bar.Negative);
    }

    [Fact]
    public void Bar_TextReading_IsOff()
    {
        var r = Decode(ReadingPacket(0x03, 0x01, 0x05, 0, 0, 0x02, flag0: Flag0Text));
        Assert.False(r.Bar.On);
    }

    // ── Handshake ───────────────────────────────────────────────────────────

    /// <summary>The command characteristic, played by a list of what each read returns.</summary>
    private sealed class FakeCommandCharacteristic(params byte[]?[] reads)
    {
        private readonly Queue<byte[]?> _reads = new(reads);
        public List<byte[]> Writes { get; } = [];
        public List<string> Log { get; } = [];

        public Task RunAsync(byte[]? address = null) => BrymenHandshake.VerifyPasswordAsync(
            (packet, _) => { Writes.Add(packet); return Task.CompletedTask; },
            _ => Task.FromResult(_reads.Count > 0 ? _reads.Dequeue() : null),
            address,
            BrymenBluetooth.DefaultPassword,
            Log.Add,
            CancellationToken.None);
    }

    [Fact]
    public async Task Handshake_Accepted_WritesOnceWithThePlatformAddress()
    {
        var fake = new FakeCommandCharacteristic(Response(BrymenCommand.VerifyPassword, [0, 0, 0, 0]));

        await fake.RunAsync(address: [9, 8, 7, 6, 5, 4]);

        var write = Assert.Single(fake.Writes);
        Assert.Equal(new byte[] { 9, 8, 7, 6, 5, 4 }, write[5..11]);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, write[14..18]);
        Assert.Contains(fake.Log, l => l.Contains("accepted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Handshake_NoPlatformAddress_TakesItFromTheCharacteristic()
    {
        var fake = new FakeCommandCharacteristic(
            Response(BrymenCommand.GetModelSeriesId, [0x0B]),
            Response(BrymenCommand.VerifyPassword, [0, 0, 0, 0]));

        await fake.RunAsync();

        var write = Assert.Single(fake.Writes);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, write[5..11]);
    }

    [Fact]
    public async Task Handshake_Refused_Throws()
    {
        var fake = new FakeCommandCharacteristic(Refusal(BrymenCommand.VerifyPassword, 4));

        var ex = await Assert.ThrowsAsync<BrymenPasswordException>(() => fake.RunAsync(address: [1, 1, 1, 1, 1, 1]));
        Assert.Contains("Org", ex.Message, StringComparison.Ordinal);
        Assert.Single(fake.Writes);
    }

    [Fact]
    public async Task Handshake_NoReadableResponse_GoesOn()
    {
        var fake = new FakeCommandCharacteristic(null, Encoding.ASCII.GetBytes("nothing useful"));

        await fake.RunAsync();

        var write = Assert.Single(fake.Writes);
        Assert.All(write[5..11], b => Assert.Equal(0, b));
    }

    // ── BlueZ ───────────────────────────────────────────────────────────────

    [Fact]
    public void BlueZ_KnowsARenamedMeterByItsManufacturerData()
    {
        var data = new Dictionary<ushort, byte[]> { [0x0131] = [(byte)'B', (byte)'M', 0x0B, 0x00] };

        Assert.Equal("Bench meter", BlueZNames.MeterName("Bench meter", "Bench meter", data));
        Assert.Equal("BM78xBT", BlueZNames.MeterName(null, null, data));
        Assert.Null(BlueZNames.MeterName("Bench meter", "Bench meter"));
        Assert.Equal(MeterModel.BrymenBm78x, BlueZNames.ModelFromName("Bench meter", data));
        Assert.Equal(MeterModel.BrymenBm78x, BlueZNames.ModelFromName("BM787BT"));
        Assert.Equal(MeterModel.Eevblog121Gw, BlueZNames.ModelFromName("121GW"));
        Assert.True(BlueZNames.IsKnownDataCharacteristic("0003cdd5-0000-1000-8000-00805f9b0131"));
    }

    [Fact]
    public void BlueZ_PicksTheDataAndCommandCharacteristics()
    {
        const string service = "0003cdd0-0000-1000-8000-00805f9b0131";
        GattCharacteristicInfo[] chars =
        [
            new("/org/bluez/hci0/dev_X/service000c/char000d", service, "0003cdd4-0000-1000-8000-00805f9b0131", ["read", "write"]),
            new("/org/bluez/hci0/dev_X/service000c/char000f", service, "0003cdd5-0000-1000-8000-00805f9b0131", ["notify"]),
        ];

        Assert.EndsWith("char000f", BlueZNames.PickDataCharacteristic(chars)!.Path, StringComparison.Ordinal);
        Assert.EndsWith("char000d", BlueZNames.PickBrymenCommandCharacteristic(chars)!.Path, StringComparison.Ordinal);
    }
}
