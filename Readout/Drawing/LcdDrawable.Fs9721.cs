using Readout.Core.Brymen;
using Readout.Core.Display;

namespace Readout.Drawing;

/// <summary>
/// The LCD of an FS9721 meter, laid out like the Miyako 890G's glass: symbols along the top,
/// AC and DC left of four digits, and a grid of units on the right. DTM0660 meters get the same
/// glass with MAX and MIN where the 890G has hFE. Brymen BM78xBT meters get it too, with five
/// digits, Siemens for conductance, BT where the others show RS232, and their 0–6 bar below; the
/// BM25x (BM2257) the same with four digits, dBm, and IR for its port.
/// </summary>
public sealed partial class LcdDrawable
{
    private const float Fs9721Height = 170;
    private const float BrymenHeight = 214;

    /// <summary>The unit grid, row by row, with each symbol's x position.</summary>
    private static readonly (string Symbol, float X)[][] Fs9721Units =
    [
        [("hFE", 304), ("°F", 368)],
        [("n", 304), ("%", 330), ("°C", 368)],
        [("µ", 304), ("m", 322), ("A", 346), ("F", 368), ("V", 388)],
        [("k", 304), ("M", 322), ("Ω", 346), ("Hz", 368)],
    ];

    private static readonly (string Symbol, float X)[][] Dtm0660Units =
    [
        [("MAX", 290), ("MIN", 328), ("°F", 368)],
        .. Fs9721Units[1..],
    ];

    private static readonly (string Symbol, float X)[][] BrymenUnits =
    [
        [("MAX", 290), ("MIN", 328), ("°F", 368)],
        [("n", 304), ("%", 322), ("S", 346), ("°C", 368)],
        .. Fs9721Units[2..],
    ];

    private static readonly (string Symbol, float X)[][] Bm25xUnits =
    [
        [("MAX", 290), ("MIN", 328), ("dBm", 366)],
        [("n", 304), ("°C", 340), ("°F", 374)],
        .. Fs9721Units[2..],
    ];

    /// <param name="digits">Digit cells on the glass.</param>
    /// <param name="link">The symbol lit while the meter sends: RS232 on the chips' glass, BT on the BM78xBT's, IR on the BM25x's.</param>
    private static void DrawFs9721(ICanvas canvas, MeterReading? r, Annunciators i, (string Symbol, float X)[][] units, int digits = 4, string link = "RS232")
    {
        // Along the top. The link symbol is lit whenever the meter is sending, which it is if there's a reading.
        const float top = 16;
        Label(canvas, "AUTO", 18, top, 12, i.Auto, HorizontalAlignment.Left, 40);
        Label(canvas, link, 64, top, 12, r is not null, HorizontalAlignment.Left, 46);
        DiodeSymbol.Draw(canvas, new RectF(122, top + 4, 18, 10), i.Diode ? Ink : Ghost);
        Label(canvas, "·))", 150, top, 12, i.Beep, HorizontalAlignment.Left, 24);
        Label(canvas, "HOLD", 196, top, 12, i.Hold || i.AutoHold, HorizontalAlignment.Left, 42);
        Label(canvas, "Δ", 248, top, 14, i.Relative, HorizontalAlignment.Left, 16);
        Battery(canvas, 274, top + 2, i.LowBattery);

        // AC over the minus sign over DC, left of the digits.
        Label(canvas, "AC", 16, 52, 12, i.Ac, HorizontalAlignment.Left, 26);
        canvas.FillColor = r is not null && r.MainNegative && !r.MainOverload ? Ink : Ghost;
        canvas.FillRoundedRectangle(18, 92, 20, 7, 2);
        Label(canvas, "DC", 16, 124, 12, i.Dc, HorizontalAlignment.Left, 26);

        SevenSegment.DrawText(canvas, r?.MainText ?? "", new RectF(48, 46, 240, 100), digits, Ink, Ghost);

        var (prefix, unit) = SplitUnit(r?.MainUnit ?? "");
        for (var row = 0; row < units.Length; row++)
        {
            foreach (var (symbol, x) in units[row])
            {
                var lit = symbol switch
                {
                    "MAX" => i.Max,
                    "MIN" => i.Min,
                    _ => symbol == unit || symbol == prefix,
                };
                Label(canvas, symbol, x, 46 + row * 26, 15, lit, HorizontalAlignment.Left, 36);
            }
        }
    }

    /// <summary>
    /// Brymen's bar: a minus sign, 61 thin segments (the first one at zero, then one per tenth of
    /// the scale), and the scale 0 to 6 under them with a dot every fifth of a step.
    /// </summary>
    private static void DrawBrymenBar(ICanvas canvas, BarGraph? bar)
    {
        const float left = 50f, top = 160f, width = 336f, height = 16f;
        var length = bar is { Length: > 1 } ? bar.Length : BrymenDecoder.BarLength;
        var step = width / (length - 1);
        var lit = bar is { On: true } ? bar.Segments : 0;

        canvas.FillColor = bar is { On: true, Negative: true } ? Ink : Ghost;
        canvas.FillRoundedRectangle(22, top + height / 2 - 2.5f, 16, 5, 1.5f);

        for (var s = 0; s < length; s++)
        {
            canvas.FillColor = s < lit ? Ink : Ghost;
            canvas.FillRectangle(left + s * step - 1.4f, top, 2.8f, height);
        }

        // The scale under the bar, always printed on the glass.
        var steps = length - 1;
        for (var s = 0; s <= steps; s += 2)
        {
            var x = left + s * step;
            if (s % (steps / 6) == 0)
                Label(canvas, (s / (steps / 6)).ToString(System.Globalization.CultureInfo.InvariantCulture), x - 10, top + height + 3, 11, true, HorizontalAlignment.Center, 20);
            else
            {
                canvas.FillColor = Ink;
                canvas.FillCircle(x, top + height + 10, 1.1f);
            }
        }
    }

    /// <summary>"mV" into ("m", "V"); units without a prefix ("Hz", "°C", "hFE") whole.</summary>
    private static (string Prefix, string Unit) SplitUnit(string unit) =>
        unit.Length > 1 && "nµmkM".Contains(unit[0], StringComparison.Ordinal) && unit is not ("hFE" or "Hz")
            ? (unit[..1], unit[1..])
            : ("", unit);
}
