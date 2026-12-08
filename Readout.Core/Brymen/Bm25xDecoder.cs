using System.Globalization;
using System.Text;
using Readout.Core.Display;
using Readout.Core.Protocol;

namespace Readout.Core.Brymen;

/// <summary>
/// Decodes BM25x frames (<see cref="Bm25xFrame"/>) into what the LCD shows: the four digits read
/// back from their segments, the mode from the unit symbols. A temperature shows its unit as a
/// C or F in the last digit, and the bar graph follows the count, as on the BM78xBT.
/// </summary>
public static class Bm25xDecoder
{
    /// <summary>Digits on the glass: 6000 counts.</summary>
    public const int Digits = 4;

    public static MeterReading Decode(Bm25xFrame frame, DateTimeOffset receivedAt)
    {
        var chars = new char[Digits];
        for (var d = 0; d < Digits; d++)
            chars[d] = DigitChar(Segments(frame, d));

        // A temperature puts its unit in the last digit ("23C").
        var temperature = chars[3] is 'C' or 'F' ? (chars[3] == 'C' ? "°C" : "°F") : null;
        var shown = temperature is null ? Digits : Digits - 1;
        var text = Text(frame, chars, shown);
        var overload = text.Contains('L', StringComparison.Ordinal);
        var negative = frame.Bit(3, 0) && !overload;

        var ac = frame.Bit(1, 1);
        var dc = frame.Bit(1, 2);
        var (prefix, multiplier) = Prefix(frame);
        var (mode, name, unit) = Mode(frame, temperature, prefix, ac, dc);
        if (temperature is not null || mode == MeterMode.Dbm)
            multiplier = 1;

        double? value = null;
        if (!overload && double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var magnitude))
            value = negative ? -magnitude : magnitude;

        var count = CountOf(text);
        var bar = frame.Bit(14, 0) && (count is not null || overload)
            ? BrymenDecoder.Bar(count ?? 0, Digits, frame.Bit(2, 0), overload)
            : BarGraph.Off;

        return new MeterReading
        {
            Model = MeterModel.BrymenBm25x,
            Raw = frame.Bytes.ToArray(),
            ReceivedAt = receivedAt,
            Mode = mode,
            ModeName = name,
            MainText = overload ? "OL" : text,
            MainNegative = negative,
            MainOverload = overload,
            MainUnit = mode is MeterMode.Dbm || temperature is not null ? unit : prefix + unit,
            Value = value,
            BaseValue = value * multiplier,
            BaseUnit = unit,
            Sub = SubDisplay.None,
            Bar = bar,
            Icons = new Annunciators
            {
                Auto = frame.Bit(1, 3),
                Dc = dc,
                Ac = ac,
                Relative = frame.Bit(1, 0),
                Beep = frame.Bit(2, 3),
                LowBattery = frame.Bit(2, 2),
                LowZ = frame.Bit(2, 1),
                Hold = frame.Bit(11, 3),
                Decibels = frame.Bit(11, 2),
                OneMsPeak = frame.Bit(12, 3),
                Max = frame.Bit(13, 3),
                Min = frame.Bit(14, 3),
                Diode = mode == MeterMode.Diode,
            },
        };
    }

    /// <summary>
    /// The mode, its name and base unit, from the unit symbols. V with neither AC nor DC is the
    /// diode test, Ω with the beeper continuity; LoZ and dBm get their own names, as Readout's
    /// modes follow the 121GW's.
    /// </summary>
    private static (MeterMode Mode, string Name, string Unit) Mode(Bm25xFrame frame, string? temperature, string prefix, bool ac, bool dc)
    {
        if (temperature is not null)
        {
            var t = temperature == "°C" ? MeterMode.TemperatureC : MeterMode.TemperatureF;
            return (t, ReadingDecoder.ModeName(t), temperature);
        }
        if (frame.Bit(11, 2))
            return (MeterMode.Dbm, "dBm", "dBm");

        var volts = frame.Bit(14, 2);
        var amps = frame.Bit(14, 1);
        if (volts && frame.Bit(2, 1))
            return ac ? (MeterMode.LowZ, "LoZ AC voltage", "V") : (MeterMode.LowZ, "LoZ DC voltage", "V");

        var mode =
            volts && !ac && !dc ? MeterMode.Diode
            : volts ? (prefix, ac) switch
            {
                ("m", true) => MeterMode.AcMillivolts,
                ("m", false) => MeterMode.DcMillivolts,
                (_, true) => MeterMode.AcVolts,
                _ => MeterMode.DcVolts,
            }
            : amps ? (prefix, ac) switch
            {
                ("µ", true) => MeterMode.AcMicroamps,
                ("µ", false) => MeterMode.DcMicroamps,
                ("m", true) => MeterMode.AcMilliamps,
                ("m", false) => MeterMode.DcMilliamps,
                (_, true) => MeterMode.AcAmps,
                _ => MeterMode.DcAmps,
            }
            : frame.Bit(12, 2) ? (frame.Bit(2, 3) ? MeterMode.Continuity : MeterMode.Resistance)
            : frame.Bit(13, 2) ? MeterMode.Capacitance
            : frame.Bit(12, 1) ? MeterMode.Frequency
            : MeterMode.Unknown;

        var unit = volts ? "V" : amps ? "A" : mode switch
        {
            MeterMode.Resistance or MeterMode.Continuity => "Ω",
            MeterMode.Capacitance => "F",
            MeterMode.Frequency => "Hz",
            _ => "",
        };
        return (mode, ReadingDecoder.ModeName(mode), unit);
    }

    /// <summary>Digit <paramref name="digit"/>'s lit segments, bit 0 for a to bit 6 for g.</summary>
    internal static int Segments(Bm25xFrame frame, int digit)
    {
        var first = 3 + digit * 2;
        var second = first + 1;
        return (frame.Bit(first, 3) ? A : 0) | (frame.Bit(first, 2) ? F : 0) | (frame.Bit(first, 1) ? E : 0)
             | (frame.Bit(second, 3) ? B : 0) | (frame.Bit(second, 2) ? G : 0) | (frame.Bit(second, 1) ? C : 0)
             | (frame.Bit(second, 0) ? D : 0);
    }

    internal const int A = 1, B = 2, C = 4, D = 8, E = 16, F = 32, G = 64;

    /// <summary>What a digit shows, from its segments; '?' for a pattern not on the meter's list.</summary>
    internal static char DigitChar(int segments) => segments switch
    {
        0 => ' ',
        A | B | C | D | E | F => '0',
        B | C => '1',
        A | B | D | E | G => '2',
        A | B | C | D | G => '3',
        B | C | F | G => '4',
        A | C | D | F | G => '5',
        A | C | D | E | F | G => '6',
        A | B | C or A | B | C | F => '7',
        A | B | C | D | E | F | G => '8',
        A | B | C | D | F | G or A | B | C | F | G => '9',
        D | E | F => 'L',
        A | D | E | F => 'C',
        A | E | F | G => 'F',
        A | D | E | F | G => 'E',
        C | E | G => 'n',
        E | G => 'r',
        G => '-',
        _ => '?',
    };

    /// <summary>The first <paramref name="shown"/> digits with the decimal point, leading blanks trimmed ("513.6", "0.L").</summary>
    private static string Text(Bm25xFrame frame, char[] chars, int shown)
    {
        var text = new StringBuilder(5);
        for (var d = 0; d < shown; d++)
        {
            // The point after digit d sits in bit 0 of digit d+1's first byte.
            if (d > 0 && frame.Bit(3 + d * 2, 0))
                text.Append('.');
            text.Append(chars[d]);
        }
        return text.ToString().Trim();
    }

    /// <summary>The digits as a count, ignoring the point (0.3889 is 3889); null when they aren't all digits.</summary>
    private static int? CountOf(string text)
    {
        var digits = text.Replace(".", "", StringComparison.Ordinal);
        return digits.Length > 0 && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;
    }

    private static (string Symbol, double Multiplier) Prefix(Bm25xFrame frame) =>
        frame.Bit(12, 0) ? ("n", 1e-9)
        : frame.Bit(13, 1) ? ("µ", 1e-6)
        : frame.Bit(13, 0) ? ("m", 1e-3)
        : frame.Bit(11, 0) ? ("k", 1e3)
        : frame.Bit(11, 1) ? ("M", 1e6)
        : ("", 1);
}
