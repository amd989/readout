namespace Readout.Core.Brymen;

/// <summary>
/// One frame from a Brymen BM25x meter (the EEVblog BM2257, the BM257s and their relatives) on
/// its IR port: 15 bytes at 9600 baud, 8N1, once HOLD is held while the meter is switched on.
/// Byte 0 is 0x02; the others carry their number (1 to 14) in the high nibble and four LCD
/// segments in the low one.
/// </summary>
/// <remarks>
/// Brymen's "6000-count Digital Multimeter Communication Protocol" (BM250-BM250s-6000-count-
/// digital-multimeters-r1.pdf), bit 3 to bit 0 of each byte:
/// <list type="bullet">
/// <item>1: AUTO, DC, AC, Δ (relative)</item>
/// <item>2: beep, battery, LoZ, the bar's minus sign</item>
/// <item>3–10: four digits, two bytes each: a, f, e and the minus sign (digit 1) or the decimal
/// point after the digit before (digits 2–4); then b, g, c, d</item>
/// <item>11: H (hold), dBm, M, k</item>
/// <item>12: C (crest), Ω, Hz, n</item>
/// <item>13: MAX, F, µ, m</item>
/// <item>14: MIN, V, A, the bar's scale</item>
/// </list>
/// The bar graph's segments aren't sent.
/// </remarks>
public sealed class Bm25xFrame
{
    public const int Length = 15;

    /// <summary>Byte 0 of every frame.</summary>
    public const byte Start = 0x02;

    private readonly byte[] _bytes;

    private Bm25xFrame(byte[] bytes) => _bytes = bytes;

    /// <summary>The frame as received.</summary>
    public ReadOnlySpan<byte> Bytes => _bytes;

    /// <summary>Checks the start byte and the byte numbers; false when any byte is out of place.</summary>
    public static bool TryParse(ReadOnlySpan<byte> bytes, out Bm25xFrame frame)
    {
        frame = null!;
        if (bytes.Length != Length || bytes[0] != Start)
            return false;
        for (var i = 1; i < Length; i++)
        {
            if (bytes[i] >> 4 != i)
                return false;
        }
        frame = new Bm25xFrame(bytes.ToArray());
        return true;
    }

    /// <summary>Parses a frame written as hex ("02 1a 20 … e5"), as the bridge logs it.</summary>
    public static bool TryParseHex(string hex, out Bm25xFrame frame)
    {
        frame = null!;
        try
        {
            return TryParse(Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal)), out frame);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Whether bit <paramref name="bit"/> (0–3) of byte <paramref name="index"/> is lit.</summary>
    public bool Bit(int index, int bit) => (_bytes[index] >> bit & 1) != 0;

    public override string ToString() => Convert.ToHexString(_bytes).ToLowerInvariant();
}
