using System.Runtime.InteropServices;
using Skan.Reading;

namespace Skan.Pdf.Layout;

/// <summary>Finds text that is in the file but that nobody looking at the page would see, which is how instructions are slipped to language models.</summary>
internal static class HiddenGlyphs
{
    private const int White = 0xFFFFFF, Near = 12;

    /// <summary>Marks the glyphs, and says whether the page has text laid invisibly over a picture, which is what a program that recognised a scan leaves.</summary>
    public static bool Mark(PageDrawing page, ReadContext context)
    {
        var glyphs = CollectionsMarshal.AsSpan(page.Glyphs);
        var colours = new HashSet<int>();
        foreach (var fill in page.Fills) if (fill.Colour >= 0) colours.Add(Coarse(fill.Colour));
        var isRecognised = false;
        var last = (Colour: -2, Order: -1, X: 0.0, Y: 0.0, Hidden: false);
        for (var i = 0; i < glyphs.Length; i++)
        {
            ref var g = ref glyphs[i];
            double x = (g.X0 + g.X1) / 2, y = (g.Y0 + g.Y1) / 2 - (g.Angle == 0 ? g.Size * 0.3 : 0);
            if (g.IsInHiddenLayer) g.Hidden = HiddenReason.Marked;
            else if (Math.Max(g.X0, g.X1) < -1 || Math.Min(g.X0, g.X1) > page.Width + 1 || g.Y0 < -1 || g.Y0 > page.Height + g.Size) g.Hidden = HiddenReason.OutsidePage;
            else if (g.IsInvisible)
            {
                if (IsOnPicture(page, x, y, context)) isRecognised = true;
                else g.Hidden = HiddenReason.Invisible;
            }
            else if (g.Size < 1 && g.Font is not { IsType3: true }) g.Hidden = HiddenReason.TooSmall;
            else if (g.Colour >= 0 && (IsNear(g.Colour, White) || colours.Contains(Coarse(g.Colour)) || page.Fills.Count > 0 && IsLike(colours, g.Colour)))
            {
                // Neighbours lie on the same ground, so not every letter has to be looked at.
                if (last.Colour != g.Colour || last.Order != page.Fills.Count || Math.Abs(last.Y - y) > 1 || Math.Abs(last.X - x) > g.Size)
                    last = (g.Colour, page.Fills.Count, x, y, IsNear(Under(page, i, x, y, context), g.Colour));
                else last.X = x;
                if (last.Hidden) g.Hidden = HiddenReason.SameColour;
            }
        }
        return isRecognised;
    }

    private static bool IsLike(HashSet<int> colours, int colour)
    {
        foreach (var c in colours) if (IsNear(c, colour)) return true;
        return false;
    }

    private static int Coarse(int colour) => colour & 0xF8F8F8;

    private static bool IsNear(int a, int b) =>
        a >= 0 && b >= 0 && Math.Abs((a >> 16) - (b >> 16)) <= Near && Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) <= Near && Math.Abs((a & 255) - (b & 255)) <= Near;

    private static bool IsOnPicture(PageDrawing page, double x, double y, ReadContext context)
    {
        context.Work(1 + page.Pictures.Count / 8);
        foreach (var picture in page.Pictures) if (Holds(picture.Bounds, x, y, 2)) return true;
        return false;
    }

    /// <summary>The colour of the last area that was filled under a glyph before it was drawn; the paper is white.</summary>
    private static int Under(PageDrawing page, int glyph, double x, double y, ReadContext context)
    {
        context.Work(1 + page.Fills.Count / 8);
        for (var i = page.Fills.Count - 1; i >= 0; i--) if (page.Fills[i] is var fill && fill.Before <= glyph && Holds(fill.Bounds, x, y, 0.5)) return fill.Colour;
        return White;
    }

    private static bool Holds(Bounds place, double x, double y, double slack) => x >= place.Left - slack && x <= place.Right + slack && y >= place.Top - slack && y <= place.Bottom + slack;
}
