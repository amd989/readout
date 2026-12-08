using System.Globalization;

namespace Readout.Core.Simulation;

/// <summary>
/// What a segment-LCD meter shows, for the FS9721 and DTM0660 simulators: four digits with a
/// sign and decimal point, and the symbols around them.
/// </summary>
internal sealed record LcdState
{
    /// <summary>The digits as the LCD shows them, decimal point included ("12.35", "0L.0").</summary>
    public required string Text { get; init; }
    public bool Negative { get; init; }
    public bool Ac { get; init; }
    public bool Dc { get; init; }
    public bool Auto { get; init; }
    public bool Hold { get; init; }
    public bool Relative { get; init; }
    public bool LowBattery { get; init; }
    public bool Diode { get; init; }
    public bool Beep { get; init; }
    /// <summary>"µ", "n", "k", "m", "M" or none.</summary>
    public string Prefix { get; init; } = "";
    public bool Volts { get; init; }
    public bool Amps { get; init; }
    public bool Ohms { get; init; }
    public bool Farads { get; init; }
    public bool Hertz { get; init; }
    public bool Percent { get; init; }
    /// <summary>Byte 13's maker-chosen symbols, as an FS9721 frame carries them (bit 0 first).</summary>
    public int UserSymbols { get; init; }
}

/// <summary>
/// Builds the 14-byte FS9721 frame for an LCD state: the inverse of
/// <see cref="Fs9721.Fs9721Decoder"/>, with the same segment patterns and bit positions. A DTM0660
/// frame is this with each byte's segment bits turned around, plus a 15th byte.
/// </summary>
internal static class SegmentFrameBuilder
{
    public static byte[] Fs9721(LcdState lcd)
    {
        var nibbles = new int[14];
        Set(nibbles, 0, 3, lcd.Ac);
        Set(nibbles, 0, 2, lcd.Dc);
        Set(nibbles, 0, 1, lcd.Auto);
        Set(nibbles, 0, 0, true); // RS232: the chip is sending

        // Four digits, right-aligned; a decimal point belongs to the digit after it.
        var digits = new char[4];
        var pointBefore = new bool[4];
        var slot = 3;
        for (var i = lcd.Text.Length - 1; i >= 0 && slot >= 0; i--)
        {
            if (lcd.Text[i] == '.')
                pointBefore[Math.Min(slot + 1, 3)] = true;
            else
                digits[slot--] = lcd.Text[i];
        }
        for (var digit = 0; digit < 4; digit++)
        {
            var segments = Segments(digits[digit]);
            var first = 1 + digit * 2;
            nibbles[first] = segments >> 4 & 0x7;
            nibbles[first + 1] = segments & 0xF;
            Set(nibbles, first, 3, digit == 0 ? lcd.Negative : pointBefore[digit]);
        }

        Set(nibbles, 9, 3, lcd.Prefix == "µ");
        Set(nibbles, 9, 2, lcd.Prefix == "n");
        Set(nibbles, 9, 1, lcd.Prefix == "k");
        Set(nibbles, 9, 0, lcd.Diode);
        Set(nibbles, 10, 3, lcd.Prefix == "m");
        Set(nibbles, 10, 2, lcd.Percent);
        Set(nibbles, 10, 1, lcd.Prefix == "M");
        Set(nibbles, 10, 0, lcd.Beep);
        Set(nibbles, 11, 3, lcd.Farads);
        Set(nibbles, 11, 2, lcd.Ohms);
        Set(nibbles, 11, 1, lcd.Relative);
        Set(nibbles, 11, 0, lcd.Hold);
        Set(nibbles, 12, 3, lcd.Amps);
        Set(nibbles, 12, 2, lcd.Volts);
        Set(nibbles, 12, 1, lcd.Hertz);
        Set(nibbles, 12, 0, lcd.LowBattery);
        nibbles[13] = lcd.UserSymbols & 0xF;

        var frame = new byte[14];
        for (var i = 0; i < frame.Length; i++)
            frame[i] = (byte)((i + 1) << 4 | nibbles[i]);
        return frame;
    }

    /// <summary>A value as four digits with the decimal point where <paramref name="decimals"/> puts it ("12.35").</summary>
    public static string Digits(double value, int decimals) =>
        Math.Abs(value).ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static void Set(int[] nibbles, int index, int bit, bool on)
    {
        if (on) nibbles[index] |= 1 << bit;
    }

    // The patterns Fs9721Decoder reads back (bits 6–0).
    private static int Segments(char c) => c switch
    {
        '0' => 0x7D,
        '1' => 0x05,
        '2' => 0x5B,
        '3' => 0x1F,
        '4' => 0x27,
        '5' => 0x3E,
        '6' => 0x7E,
        '7' => 0x15,
        '8' => 0x7F,
        '9' => 0x3F,
        'L' => 0x68,
        _ => 0x00,
    };
}
