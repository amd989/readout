using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Protocol;

namespace Readout.Core.Simulation;

/// <summary>
/// A pretend FS9721 meter (a Miyako 890G, say) through the Readout bridge: 3¾ digits, no keys
/// the app can press, so it turns its own dial through a few functions, eight seconds each.
/// </summary>
public sealed class SimulatedFs9721Meter(int seed = 9721) : IMeterSimulator
{
    /// <summary>How long it stays on each function before turning the dial to the next.</summary>
    public static readonly TimeSpan DialInterval = TimeSpan.FromSeconds(8);

    private readonly Random _random = new(seed);

    public DiscoveredMeter Advertisement { get; } = new("demo-fs9721", "Readout FS9721 (demo)", -58, MeterModel.Fs9721);

    /// <summary>The function the dial is on at <paramref name="elapsed"/>.</summary>
    public static MeterMode ModeAt(TimeSpan elapsed) => Functions[Index(elapsed, Functions.Length)].Mode;

    /// <summary>The 14-byte frame, split as the bridge may forward it.</summary>
    public IReadOnlyList<byte[]> NotificationsAt(TimeSpan elapsed)
    {
        var frame = SegmentFrameBuilder.Fs9721(LcdAt(elapsed));
        return [frame[..9], frame[9..]];
    }

    public void Press(MeterKey key, bool longPress = false)
    {
        // An FS9721 only sends: the bridge can't press its buttons.
    }

    internal LcdState LcdAt(TimeSpan elapsed)
    {
        var function = Functions[Index(elapsed, Functions.Length)];
        var t = elapsed.TotalSeconds;
        return function.Lcd(t, (_random.NextDouble() - 0.5) * 2);
    }

    internal static int Index(TimeSpan elapsed, int count) =>
        (int)(elapsed.Ticks / DialInterval.Ticks % count);

    private sealed record Function(MeterMode Mode, Func<double, double, LcdState> Lcd);

    // Byte 13's symbols on the 890G (Fs9721Decoder.DefaultUserSymbols): bit 2 is °C.
    private const int Celsius = 1 << 2;

    private static readonly Function[] Functions =
    [
        // A 12 V supply: "12.35".
        new(MeterMode.DcVolts, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(12.0 + 0.35 * Math.Sin(t / 4.0) + 0.01 * noise, 2),
            Dc = true, Auto = true, Volts = true,
        }),
        // Mains: "229.8".
        new(MeterMode.AcVolts, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(230.0 + 1.5 * Math.Sin(t / 6.0) + 0.1 * noise, 1),
            Ac = true, Auto = true, Volts = true,
        }),
        // A 4.7 kΩ resistor: "4.701".
        new(MeterMode.Resistance, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(4.7 + 0.003 * Math.Sin(t / 9.0) + 0.001 * noise, 3),
            Auto = true, Ohms = true, Prefix = "k",
        }),
        // Probes touching: "0.4" Ω and the beeper.
        new(MeterMode.Continuity, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(0.4 + 0.1 * noise, 1),
            Ohms = true, Beep = true,
        }),
        // A 22 nF capacitor: "22.08".
        new(MeterMode.Capacitance, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(22.08 + 0.02 * noise, 2),
            Auto = true, Farads = true, Prefix = "n",
        }),
        // Mains frequency: "50.00".
        new(MeterMode.Frequency, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(50.0 + 0.03 * Math.Sin(t / 3.0) + 0.01 * noise, 2),
            Auto = true, Hertz = true,
        }),
        // Room temperature: "24", whole degrees.
        new(MeterMode.TemperatureC, (t, noise) => new LcdState
        {
            Text = SegmentFrameBuilder.Digits(23.6 + 0.6 * Math.Sin(t / 20.0), 0),
            Dc = true, UserSymbols = Celsius,
        }),
    ];
}
