using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Protocol;

namespace Readout.Core.Simulation;

/// <summary>
/// A pretend DTM0660 meter (an Aneng V8, say) through the Readout bridge: 6000 counts, auto
/// power-off on, and like the FS9721 no keys the app can press, so it turns its own dial through
/// a few functions, eight seconds each. One of them holds MAX, for the 15th byte.
/// </summary>
public sealed class SimulatedDtm0660Meter(int seed = 660) : IMeterSimulator
{
    private readonly Random _random = new(seed);

    public DiscoveredMeter Advertisement { get; } = new("demo-dtm0660", "Readout DTM0660 (demo)", -63, MeterModel.Dtm0660);

    /// <summary>The function the dial is on at <paramref name="elapsed"/>.</summary>
    public static MeterMode ModeAt(TimeSpan elapsed) => Functions[SimulatedFs9721Meter.Index(elapsed, Functions.Length)].Mode;

    /// <summary>The 15-byte frame, split as the bridge may forward it.</summary>
    public IReadOnlyList<byte[]> NotificationsAt(TimeSpan elapsed)
    {
        var function = Functions[SimulatedFs9721Meter.Index(elapsed, Functions.Length)];
        var lcd = function.Lcd(elapsed.TotalSeconds, (_random.NextDouble() - 0.5) * 2);

        // The DTM0660's bytes are an FS9721 frame with each byte's segment bits the other way
        // round (Dtm0660Frame.ToFs9721), then byte 15: auto power-off, MIN, MAX/MIN, MAX.
        var fs = SegmentFrameBuilder.Fs9721(lcd);
        var frame = new byte[15];
        for (var i = 0; i < fs.Length; i++)
            frame[i] = (byte)(fs[i] & 0xF0 | Reverse(fs[i] & 0x0F));
        frame[14] = (byte)(0xF0 | 0x1 | (function.Max ? 0x8 | 0x4 : 0));
        return [frame[..6], frame[6..]];
    }

    public void Press(MeterKey key, bool longPress = false)
    {
        // A DTM0660 only sends: the bridge can't press its buttons.
    }

    private static int Reverse(int nibble) =>
        (nibble & 1) << 3 | (nibble & 2) << 1 | (nibble & 4) >> 1 | (nibble & 8) >> 3;

    private sealed record Function(MeterMode Mode, Func<double, double, LcdState> Lcd, bool Max = false);

    // Byte 13's symbols once in FS9721 order (Dtm0660Decoder): bit 2 is °C.
    private const int Celsius = 1 << 2;

    private static readonly Function[] Functions =
    [
        // A sensor's output in millivolts: "421.7".
        new(MeterMode.DcMillivolts, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(421.0 + 12.0 * Math.Sin(t / 2.0) + 0.2 * noise, 1),
            Dc = true, Auto = true, Volts = true, Prefix = "m",
        }),
        // Mains: "230.4".
        new(MeterMode.AcVolts, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(230.4 + 1.2 * Math.Sin(t / 5.0) + 0.1 * noise, 1),
            Ac = true, Auto = true, Volts = true,
        }),
        // A 56 kΩ resistor: "56.12".
        new(MeterMode.Resistance, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(56.1 + 0.02 * Math.Sin(t / 7.0) + 0.01 * noise, 2),
            Auto = true, Ohms = true, Prefix = "k",
        }),
        // A motor's current with MAX held: "1.873" A.
        new(MeterMode.DcAmps, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(1.873, 3),
            Dc = true, Amps = true,
        }, Max: true),
        // A silicon diode: "0.612" V.
        new(MeterMode.Diode, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(0.612 + 0.001 * noise, 3),
            Dc = true, Volts = true, Diode = true,
        }),
        // Room temperature: "23".
        new(MeterMode.TemperatureC, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(22.8 + 0.5 * Math.Sin(t / 15.0), 0),
            UserSymbols = Celsius,
        }),
    ];
}
