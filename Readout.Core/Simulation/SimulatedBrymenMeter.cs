using Readout.Core.Brymen;
using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Protocol;

namespace Readout.Core.Simulation;

/// <summary>
/// A pretend Brymen BM787BT, as Brymen's protocol describes one (docs/BRYMEN.md): each update is
/// a Device Information packet and four Device Reading packets, the last three all zeros, 152
/// bytes in one notification. Its protocol has no key commands, so it turns its own dial through
/// a few functions, eight seconds each. It plays the meter after the password was accepted: the
/// handshake belongs to the platform connections, which talk to a real command characteristic.
/// </summary>
public sealed class SimulatedBrymenMeter(int seed = 787) : IMeterSimulator
{
    private readonly Random _random = new(seed);

    public DiscoveredMeter Advertisement { get; } = new("demo-bm787bt", "BM787BT (demo)", -55, MeterModel.BrymenBm78x);

    /// <summary>The function the dial is on at <paramref name="elapsed"/>.</summary>
    public static MeterMode ModeAt(TimeSpan elapsed) => Functions[SimulatedFs9721Meter.Index(elapsed, Functions.Length)].Mode;

    public IReadOnlyList<byte[]> NotificationsAt(TimeSpan elapsed)
    {
        var function = Functions[SimulatedFs9721Meter.Index(elapsed, Functions.Length)];
        var raw = function.Raw(elapsed.TotalSeconds, (_random.NextDouble() - 0.5) * 2);

        var update = new byte[24 + 4 * BrymenDecoder.ReadingLength];
        Info().CopyTo(update, 0);
        Reading(function, raw).CopyTo(update, 24);
        // Displays 2 to 4: a BM78x has none, so their packets are all zeros.
        return [update];
    }

    public void Press(MeterKey key, bool longPress = false)
    {
        // The BM78x protocol has no key commands.
    }

    private static readonly byte[] Address = [0xAA, 0x9F, 0xCE, 0xB1, 0x5C, 0x6C];

    /// <summary>The Device Information packet: battery fine, one meter display.</summary>
    private static byte[] Info()
    {
        var p = new byte[24];
        p[0] = 0xFF; p[1] = 0x01; p[2] = 0x18; p[3] = (byte)BrymenPacketType.DeviceInformation;
        p[4] = 0x01; p[5] = 0x02;
        Address.CopyTo(p, 6);
        p[12] = 0x00; // battery fine
        p[16] = 0x04; // reading packets that follow
        p[19] = 0x01;
        p[22] = 0xFF; p[23] = 0x03;
        BrymenCrc.Write(p);
        return p;
    }

    private static byte[] Reading(Function f, int raw)
    {
        var p = new byte[BrymenDecoder.ReadingLength];
        p[0] = 0xFF; p[1] = 0x02; p[2] = (byte)BrymenDecoder.ReadingLength; p[3] = (byte)BrymenPacketType.DeviceReading;
        p[4] = 0x01;
        p[7] = 0x01; // display 1
        p[14] = f.Flag0;
        p[15] = f.Flag1;
        p[17] = 0x01; // a meter
        p[18] = f.Code;
        p[20] = f.Sub;
        p[21] = (byte)raw;
        p[22] = (byte)(raw >> 8);
        p[23] = (byte)(raw >> 16);
        p[24] = f.Decimals;
        p[25] = (byte)f.Power;
        p[26] = f.Unit;
        p[27] = 5; // digits
        p[30] = 0xFF; p[31] = 0x03;
        BrymenCrc.Write(p);
        return p;
    }

    /// <summary>
    /// A function on the dial: Brymen's function and sub-function codes, where the decimal point
    /// sits in five digits (2 is XX.XXX), the SI prefix as a power of ten, the unit code, and the
    /// reading as the raw count.
    /// </summary>
    private sealed record Function(
        MeterMode Mode, byte Code, byte Sub, byte Decimals, sbyte Power, byte Unit,
        Func<double, double, int> Raw, byte Flag0 = Auto, byte Flag1 = 0);

    private const byte Auto = 0x10, Hold = 0x20;
    private const byte Volts = 0x02, Ohms = 0x04, Farads = 0x06, Hertz = 0x08, Celsius = 0x14;

    private static int Count(double value) => (int)Math.Round(value);

    private static readonly Function[] Functions =
    [
        // A 12 V supply: "12.345" V.
        new(MeterMode.DcVolts, 0x03, 0x01, 2, 0, Volts,
            (t, noise) => Count(12000 + 350 * Math.Sin(t / 4.0) + 2 * noise)),
        // Mains: "230.12" V.
        new(MeterMode.AcVolts, 0x03, 0x00, 3, 0, Volts,
            (t, noise) => Count(23000 + 150 * Math.Sin(t / 6.0) + 3 * noise)),
        // Mains again, true RMS of AC and DC together: "230.15" V, which Readout has no mode for.
        new(MeterMode.AcVolts, 0x03, 0x02, 3, 0, Volts,
            (t, noise) => Count(23015 + 150 * Math.Sin(t / 6.0) + 3 * noise)),
        // LoZ, the low-impedance input against ghost voltages: "229.8" V.
        new(MeterMode.LowZ, 0x02, 0x00, 4, 0, Volts,
            (t, noise) => Count(2298 + 10 * Math.Sin(t / 6.0) + noise)),
        // A 4.7 kΩ resistor: "4.7012" kΩ.
        new(MeterMode.Resistance, 0x0D, 0x00, 1, 3, Ohms,
            (t, noise) => Count(47000 + 30 * Math.Sin(t / 9.0) + 2 * noise)),
        // A 47 µF capacitor, held: "47.12" µF.
        new(MeterMode.Capacitance, 0x0E, 0x00, 3, -6, Farads,
            (t, noise) => 4712, Flag0: Auto | Hold),
        // Mains frequency: "50.002" Hz.
        new(MeterMode.Frequency, 0x03, 0x03, 2, 0, Hertz,
            (t, noise) => Count(50000 + 20 * Math.Sin(t / 3.0) + 2 * noise)),
        // Room temperature with a K-type probe: "23.4" °C.
        new(MeterMode.TemperatureC, 0x0C, 0x00, 4, 0, Celsius,
            (t, noise) => Count(234 + 4 * Math.Sin(t / 20.0)), Flag0: 0),
    ];
}
