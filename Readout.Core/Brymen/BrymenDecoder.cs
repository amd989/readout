using System.Globalization;
using Readout.Core.Display;
using Readout.Core.Protocol;

namespace Readout.Core.Brymen;

/// <summary>
/// Decodes a BM78xBT's Device Reading packet into what its LCD shows. Unlike the segment chips,
/// the meter sends the reading as a number with its decimal point, prefix and unit, plus the
/// function it's in and the state of its annunciators.
/// </summary>
/// <remarks>
/// Bytes (Brymen's "Device Reading Packet"): 8–13 the meter's clock; 14–16 status flags; 17 device
/// type; 18 function; 20 sub-function; 21–23 the reading, 24-bit signed, low byte first; 24 the
/// decimal point; 25 the SI prefix as a power of ten (signed); 26 the unit; 27 how many digits.
/// </remarks>
public static class BrymenDecoder
{
    /// <summary>The Device Reading packet's length.</summary>
    public const int ReadingLength = 0x20;

    public static MeterReading Decode(BrymenPacket packet, DateTimeOffset receivedAt, bool lowBattery = false)
    {
        if (packet.Type != BrymenPacketType.DeviceReading || packet.Length != ReadingLength)
            throw new ArgumentException("Not a Device Reading packet.", nameof(packet));

        var flag0 = packet[14];
        var flag1 = packet[15];
        var function = packet[18];
        var sub = packet[20];
        var raw = packet[21] | packet[22] << 8 | packet[23] << 16;
        if ((raw & 0x800000) != 0)
            raw -= 0x1000000;
        var decimals = packet[24];
        var power = (sbyte)packet[25];
        var unitCode = packet[26];
        var digits = packet[27] is >= 3 and <= 6 ? packet[27] : 5;

        var overload = (flag1 & 0x20) != 0;
        var text = (flag0 & 0x04) != 0;
        var negative = (flag1 & 0x40) != 0 || raw < 0;
        var magnitude = Math.Abs(raw);

        var unit = Unit(unitCode);
        var (mode, coupling, name) = Mode(function, sub, unit);
        var prefix = unit is "%" or "°C" or "°F" ? "" : Prefix(power);
        var multiplier = prefix.Length == 0 ? 1 : Math.Pow(10, power);

        string mainText;
        double? value = null;
        if (overload)
        {
            mainText = "OL";
        }
        else if (text)
        {
            mainText = TextReading(raw);
            negative = false;
        }
        else
        {
            mainText = Digits(magnitude, digits, decimals);
            var scaled = magnitude / Math.Pow(10, decimals > 0 && decimals < digits ? digits - decimals : 0);
            value = negative ? -scaled : scaled;
        }

        return new MeterReading
        {
            Model = MeterModel.BrymenBm78x,
            Raw = packet.Bytes.ToArray(),
            ReceivedAt = receivedAt,
            Mode = mode,
            ModeName = name,
            MainText = mainText,
            MainNegative = negative,
            MainOverload = overload,
            MainUnit = prefix + unit,
            Value = value,
            BaseValue = value * multiplier,
            BaseUnit = unit,
            Sub = SubDisplay.None,
            Bar = text ? BarGraph.Off : Bar(magnitude, digits, negative, overload),
            Icons = new Annunciators
            {
                LowZ = function == 0x02 && sub is 0x00 or 0x01,
                Ac = coupling == Coupling.Ac,
                Dc = coupling == Coupling.Dc,
                AcPlusDc = coupling == Coupling.AcPlusDc,
                Auto = (flag0 & 0x10) != 0,
                Hold = (flag0 & 0x20) != 0,
                AutoHold = (flag0 & 0x08) != 0,
                Relative = (flag0 & 0x40) != 0,
                OneMsPeak = (flag0 & 0x80) != 0,
                Max = (flag1 & 0x08) != 0,
                Min = (flag1 & 0x04) != 0,
                Average = (flag1 & 0x02) != 0,
                Beep = mode == MeterMode.Continuity,
                Diode = mode == MeterMode.Diode,
                LowPassFilter = function == 0x17,
                LowBattery = lowBattery,
                Bluetooth = true,
            },
        };
    }

    /// <summary>Segments in a Brymen bar: one at zero, then one for each tenth of its 0–6 scale.</summary>
    public const int BarLength = 61;

    /// <summary>
    /// The bar under the digits. The protocol doesn't send it, but on Brymen's glass it follows the
    /// count: 0 to 6 across the whole range (60000 counts on five digits), one segment per tenth,
    /// the first lit at zero. Overload fills it.
    /// </summary>
    internal static BarGraph Bar(int magnitude, int digits, bool negative, bool overload)
    {
        var perSegment = Math.Pow(10, digits - 2);
        var lit = overload ? BarLength : 1 + (int)Math.Min(BarLength - 1, Math.Floor(magnitude / perSegment));
        return new BarGraph(true, lit, negative && !overload, BarScale.Six, false) { Length = BarLength };
    }

    /// <summary>
    /// The function and sub-function as a mode, its AC/DC, and its name. Readout's modes follow
    /// the 121GW's, so a BM78x function without one (AC+DC, conductance, the 4–20 mA loop, EF)
    /// gets the nearest mode, or Unknown, with its own name.
    /// </summary>
    internal static (MeterMode Mode, Coupling Coupling, string Name) Mode(byte function, byte sub, string unit)
    {
        switch (function)
        {
            case 0x02: // AutoCheck
                return sub switch
                {
                    0x00 => (MeterMode.LowZ, Coupling.Ac, "LoZ AC voltage"),
                    0x01 => (MeterMode.LowZ, Coupling.Dc, "LoZ DC voltage"),
                    _ when unit == "Ω" => (MeterMode.Resistance, Coupling.None, "Auto resistance"),
                    _ => (MeterMode.Unknown, Coupling.None, "Auto voltage"),
                };
            case 0x03: return Coupled(sub, MeterMode.AcVolts, MeterMode.DcVolts, "voltage");
            case 0x04: return Coupled(sub, MeterMode.AcMillivolts, MeterMode.DcMillivolts, "millivolts");
            case 0x05: return Coupled(sub, MeterMode.AcMicroamps, MeterMode.DcMicroamps, "microamps");
            case 0x06 when sub == 0x08: return (MeterMode.Unknown, Coupling.Dc, "4–20 mA loop");
            case 0x06: return Coupled(sub, MeterMode.AcMilliamps, MeterMode.DcMilliamps, "milliamps");
            case 0x07: return Coupled(sub, MeterMode.AcAmps, MeterMode.DcAmps, "current");
            case 0x17 when sub == 0x00: return (MeterMode.Frequency, Coupling.Ac, "VFD frequency");
            case 0x17: return (MeterMode.AcVolts, Coupling.Ac, "VFD AC voltage");
            case 0x0C:
                var probe = sub switch { 0x01 => " T2", 0x02 => " T1−T2", _ => "" };
                return unit == "°F"
                    ? (MeterMode.TemperatureF, Coupling.None, "Temperature °F" + probe)
                    : (MeterMode.TemperatureC, Coupling.None, "Temperature °C" + probe);
            case 0x0D: return (MeterMode.Resistance, Coupling.None, ReadingDecoder.ModeName(MeterMode.Resistance));
            case 0x0E: return (MeterMode.Capacitance, Coupling.None, ReadingDecoder.ModeName(MeterMode.Capacitance));
            case 0x0F: return (MeterMode.Continuity, Coupling.None, ReadingDecoder.ModeName(MeterMode.Continuity));
            case 0x10: return (MeterMode.Diode, Coupling.None, ReadingDecoder.ModeName(MeterMode.Diode));
            case 0x11: return (MeterMode.Unknown, Coupling.None, "Conductance");
            case 0x12: return (MeterMode.Duty, Coupling.None, ReadingDecoder.ModeName(MeterMode.Duty));
            case 0x13: return (MeterMode.Frequency, Coupling.None, "Logic frequency");
            case 0x22: return (MeterMode.Unknown, Coupling.None, sub == 0x01 ? "EF (high)" : "EF (low)");
            case 0x23: return (MeterMode.Frequency, Coupling.Ac, "Line frequency");
            default:
                var guess = unit switch
                {
                    "Ω" => MeterMode.Resistance,
                    "F" => MeterMode.Capacitance,
                    "Hz" => MeterMode.Frequency,
                    "°C" => MeterMode.TemperatureC,
                    "°F" => MeterMode.TemperatureF,
                    _ => MeterMode.Unknown,
                };
                return (guess, Coupling.None, guess == MeterMode.Unknown ? $"Function 0x{function:X2}" : ReadingDecoder.ModeName(guess));
        }

        // Sub-functions 0–3 of the voltage and current functions: AC, DC, AC+DC, and the frequency
        // of what's measured. AC+DC is a true-RMS reading, so it goes with the AC mode.
        static (MeterMode, Coupling, string) Coupled(byte sub, MeterMode ac, MeterMode dc, string what) => sub switch
        {
            0x00 => (ac, Coupling.Ac, ReadingDecoder.ModeName(ac)),
            0x01 => (dc, Coupling.Dc, ReadingDecoder.ModeName(dc)),
            0x02 => (ac, Coupling.AcPlusDc, $"AC+DC {what}"),
            0x03 => (MeterMode.Frequency, Coupling.Ac, "Frequency"),
            _ => (MeterMode.Unknown, Coupling.None, $"Sub-function 0x{sub:X2} of {what}"),
        };
    }

    /// <summary>Brymen's unit codes (byte 26).</summary>
    internal static string Unit(byte code) => code switch
    {
        0x02 => "V",
        0x03 => "A",
        0x04 => "Ω",
        0x05 => "S",
        0x06 => "F",
        0x08 => "Hz",
        0x0A => "%",
        0x14 => "°C",
        0x15 => "°F",
        0x4F => "%",
        _ => "",
    };

    private static string Prefix(sbyte power) => power switch
    {
        -12 => "p",
        -9 => "n",
        -6 => "µ",
        -3 => "m",
        3 => "k",
        6 => "M",
        9 => "G",
        _ => "",
    };

    /// <summary>
    /// The digits as the LCD shows them: <paramref name="digits"/> places with the decimal point
    /// after the first <paramref name="decimals"/> of them (Brymen's table: 5 digits and point 2
    /// is XX.XXX), leading zeros dropped down to the one before the point.
    /// </summary>
    internal static string Digits(int magnitude, int digits, int decimals)
    {
        var s = magnitude.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        if (decimals > 0 && decimals < s.Length)
            s = s[..(s.Length - digits + decimals)] + "." + s[(s.Length - digits + decimals)..];
        var point = s.IndexOf('.', StringComparison.Ordinal);
        var keep = point < 0 ? s.Length - 1 : point - 1;
        var zeros = 0;
        while (zeros < keep && s[zeros] == '0')
            zeros++;
        return s[zeros..];
    }

    /// <summary>What the meter shows when the reading isn't a number (the "ASCII reading" flag).</summary>
    internal static string TextReading(int code) => code switch
    {
        0x01 => "Auto",
        0x02 => "InEr",
        0x03 => "-",
        0x04 => "--",
        0x05 => "---",
        0x06 => "----",
        0x07 => "-----",
        0x0A => "EF-H",
        0x0B => "EF-L",
        _ => "----",
    };
}
