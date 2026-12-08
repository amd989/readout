using Readout.Core.Brymen;
using Readout.Core.Connection;
using Readout.Core.Display;
using Readout.Core.Protocol;

namespace Readout.Core.Simulation;

/// <summary>
/// A pretend EEVblog BM2257 through the Readout bridge on its IR port: Brymen's 15-byte BM25x
/// frames (Bm25xFrame), 6000 counts. Its IR port only sends, so it turns its own dial through a
/// few functions, eight seconds each.
/// </summary>
public sealed class SimulatedBm2257Meter(int seed = 2257) : IMeterSimulator
{
    private readonly Random _random = new(seed);

    public DiscoveredMeter Advertisement { get; } = new("demo-bm2257", "Readout BM25X (demo)", -60, MeterModel.BrymenBm25x);

    /// <summary>The function the dial is on at <paramref name="elapsed"/>.</summary>
    public static MeterMode ModeAt(TimeSpan elapsed) => Functions[SimulatedFs9721Meter.Index(elapsed, Functions.Length)].Mode;

    /// <summary>The 15-byte frame, split as the bridge may forward it.</summary>
    public IReadOnlyList<byte[]> NotificationsAt(TimeSpan elapsed)
    {
        var function = Functions[SimulatedFs9721Meter.Index(elapsed, Functions.Length)];
        var frame = Build(function.Lcd(elapsed.TotalSeconds, (_random.NextDouble() - 0.5) * 2));
        return [frame[..8], frame[8..]];
    }

    public void Press(MeterKey key, bool longPress = false)
    {
        // The BM25x's IR port only sends.
    }

    /// <summary>
    /// What the BM2257's glass shows: up to four characters with a decimal point ("12.35",
    /// "23C" for a temperature, its unit in the last digit), and the symbols around them.
    /// </summary>
    internal sealed record Glass
    {
        public required string Text { get; init; }
        public bool Negative { get; init; }
        public bool Auto { get; init; } = true;
        public bool Dc { get; init; }
        public bool Ac { get; init; }
        public bool Beep { get; init; }
        public bool Max { get; init; }
        public bool Hold { get; init; }
        /// <summary>"n", "µ", "m", "k", "M" or none.</summary>
        public string Prefix { get; init; } = "";
        public bool Volts { get; init; }
        public bool Amps { get; init; }
        public bool Ohms { get; init; }
        public bool Farads { get; init; }
        public bool Hertz { get; init; }
        /// <summary>The bar's scale; off for temperature, as on most meters.</summary>
        public bool Scale { get; init; } = true;
    }

    /// <summary>The frame for <paramref name="glass"/>: the inverse of <see cref="Bm25xDecoder"/>.</summary>
    internal static byte[] Build(Glass glass)
    {
        var nibbles = new int[Bm25xFrame.Length];

        // Four characters, right-aligned; a point belongs to the digit after it.
        var chars = new char[4];
        var pointBefore = new bool[4];
        var slot = 3;
        for (var i = glass.Text.Length - 1; i >= 0 && slot >= 0; i--)
        {
            if (glass.Text[i] == '.')
                pointBefore[Math.Min(slot + 1, 3)] = true;
            else
                chars[slot--] = glass.Text[i];
        }

        Set(1, 3, glass.Auto); Set(1, 2, glass.Dc); Set(1, 1, glass.Ac);
        Set(2, 3, glass.Beep); Set(2, 0, glass.Negative);
        for (var d = 0; d < 4; d++)
        {
            var s = Segments(chars[d]);
            var first = 3 + d * 2;
            Set(first, 3, (s & Bm25xDecoder.A) != 0);
            Set(first, 2, (s & Bm25xDecoder.F) != 0);
            Set(first, 1, (s & Bm25xDecoder.E) != 0);
            Set(first, 0, d == 0 ? glass.Negative : pointBefore[d]);
            Set(first + 1, 3, (s & Bm25xDecoder.B) != 0);
            Set(first + 1, 2, (s & Bm25xDecoder.G) != 0);
            Set(first + 1, 1, (s & Bm25xDecoder.C) != 0);
            Set(first + 1, 0, (s & Bm25xDecoder.D) != 0);
        }
        Set(11, 3, glass.Hold); Set(11, 1, glass.Prefix == "M"); Set(11, 0, glass.Prefix == "k");
        Set(12, 2, glass.Ohms); Set(12, 1, glass.Hertz); Set(12, 0, glass.Prefix == "n");
        Set(13, 3, glass.Max); Set(13, 2, glass.Farads); Set(13, 1, glass.Prefix == "µ"); Set(13, 0, glass.Prefix == "m");
        Set(14, 2, glass.Volts); Set(14, 1, glass.Amps); Set(14, 0, glass.Scale);

        var frame = new byte[Bm25xFrame.Length];
        frame[0] = Bm25xFrame.Start;
        for (var i = 1; i < frame.Length; i++)
            frame[i] = (byte)(i << 4 | nibbles[i]);
        return frame;

        void Set(int index, int bit, bool on)
        {
            if (on) nibbles[index] |= 1 << bit;
        }
    }

    private static int Segments(char c)
    {
        const int a = Bm25xDecoder.A, b = Bm25xDecoder.B, cc = Bm25xDecoder.C, d = Bm25xDecoder.D,
            e = Bm25xDecoder.E, f = Bm25xDecoder.F, g = Bm25xDecoder.G;
        return c switch
        {
            '0' => a | b | cc | d | e | f,
            '1' => b | cc,
            '2' => a | b | d | e | g,
            '3' => a | b | cc | d | g,
            '4' => b | cc | f | g,
            '5' => a | cc | d | f | g,
            '6' => a | cc | d | e | f | g,
            '7' => a | b | cc,
            '8' => a | b | cc | d | e | f | g,
            '9' => a | b | cc | d | f | g,
            'L' => d | e | f,
            'C' => a | d | e | f,
            'F' => a | e | f | g,
            '-' => g,
            _ => 0,
        };
    }

    private sealed record Function(MeterMode Mode, Func<double, double, Glass> Lcd);

    private static string Digits(double value, int decimals) => SegmentFrameBuilder.Digits(value, decimals);

    private static readonly Function[] Functions =
    [
        // A 12 V supply on the 60 V range: "12.35".
        new(MeterMode.DcVolts, (t, noise) => new Glass
        {
            Text = Digits(12.0 + 0.35 * Math.Sin(t / 4.0) + 0.01 * noise, 2), Dc = true, Volts = true,
        }),
        // Mains on the 600 V range: "230.4".
        new(MeterMode.AcVolts, (t, noise) => new Glass
        {
            Text = Digits(230.0 + 1.5 * Math.Sin(t / 6.0) + 0.1 * noise, 1), Ac = true, Volts = true,
        }),
        // A small negative offset in millivolts: "-1.270" mV.
        new(MeterMode.DcMillivolts, (t, noise) => new Glass
        {
            Text = Digits(1.27 + 0.05 * Math.Sin(t / 3.0) + 0.002 * noise, 3), Negative = true, Dc = true, Volts = true, Prefix = "m",
        }),
        // A 4.7 kΩ resistor: "4.701" kΩ.
        new(MeterMode.Resistance, (t, noise) => new Glass
        {
            Text = Digits(4.7 + 0.003 * Math.Sin(t / 9.0) + 0.001 * noise, 3), Ohms = true, Prefix = "k",
        }),
        // Probes touching: "0.4" Ω and the beeper.
        new(MeterMode.Continuity, (t, noise) => new Glass
        {
            Text = Digits(0.4 + 0.1 * noise, 1), Ohms = true, Beep = true, Auto = false,
        }),
        // A motor's start current with MAX held: "3.27" A.
        new(MeterMode.AcAmps, (t, noise) => new Glass
        {
            Text = "3.27", Ac = true, Amps = true, Max = true, Auto = false,
        }),
        // A 22 µF capacitor: "22.08" µF.
        new(MeterMode.Capacitance, (t, noise) => new Glass
        {
            Text = Digits(22.08 + 0.02 * noise, 2), Farads = true, Prefix = "µ",
        }),
        // Mains frequency: "50.00" Hz.
        new(MeterMode.Frequency, (t, noise) => new Glass
        {
            Text = Digits(50.0 + 0.03 * Math.Sin(t / 3.0) + 0.01 * noise, 2), Hertz = true,
        }),
        // Room temperature, the unit in the last digit: "23C".
        new(MeterMode.TemperatureC, (t, noise) => new Glass
        {
            Text = Digits(23.0 + 0.6 * Math.Sin(t / 20.0), 0) + "C", Auto = false, Scale = false,
        }),
    ];
}
