using System.Runtime.InteropServices;
using System.Text;
using Skan.Reading;

namespace Skan.Pdf.Layout;

/// <summary>Finds text that is in the file but that nobody looking at the page would see, which is how instructions are slipped to language models, and how names stay in a document in which they were blacked out.</summary>
internal static class HiddenGlyphs
{
    private const int White = 0xFFFFFF, Near = 12;

    /// <summary>The part of a page under pictures from which on it is taken for a scan, whose text a program recognised and laid under or over it without drawing it.</summary>
    private const double Scan = 0.4;

    /// <summary>Marks the glyphs, and says whether the page is a scan with such text.</summary>
    public static bool Mark(PageDrawing page, ReadContext context)
    {
        var glyphs = CollectionsMarshal.AsSpan(page.Glyphs);
        var colours = new HashSet<int>();
        foreach (var fill in page.Fills) if (fill.Colour >= 0) colours.Add(Coarse(fill.Colour));
        var covers = new Covers(page, context);
        var isScan = page.PictureShare() >= Scan;
        var isRecognised = false;
        var last = (Colour: -2, X: 0.0, Y: 0.0, Hidden: false);
        for (var i = 0; i < glyphs.Length; i++)
        {
            ref var g = ref glyphs[i];
            double x = (g.X0 + g.X1) / 2, y = (g.Y0 + g.Y1) / 2 - (g.Angle == 0 ? g.Size * 0.3 : 0);
            if (g.IsInHiddenLayer) g.Hidden = HiddenReason.Marked;
            else if (Math.Max(g.X0, g.X1) < -1 || Math.Min(g.X0, g.X1) > page.Width + 1 || g.Y0 < -1 || g.Y0 > page.Height + g.Size) g.Hidden = HiddenReason.OutsidePage;
            else if (g.IsWindow)
            {
                if (!IsPaintedLater(page, i, x, y, context)) g.Hidden = HiddenReason.Invisible;
            }
            else if (g.IsInvisible)
            {
                if (isScan && IsOnPicture(page, x, y, context)) isRecognised = true;
                else g.Hidden = HiddenReason.Invisible;
            }
            else if (g.IsCut)
            {
                // A word that is cut in the middle is still a word that is seen.
                if (i == 0 || glyphs[i - 1] is not { Hidden: null } before || Math.Abs(before.X1 - g.X0) + Math.Abs(before.Y1 - g.Y0) > 0.2 * g.Size || string.IsNullOrWhiteSpace(before.Text) || string.IsNullOrWhiteSpace(g.Text)) g.Hidden = HiddenReason.Clipped;
            }
            else if (g.Size < 1 && g.Font is not { IsType3: true }) g.Hidden = HiddenReason.TooSmall;
            else if (covers.Over(i, x, y, g) is not Cover.None and var cover)
            {
                if (cover == Cover.Picture && isScan) isRecognised = true;
                else g.Hidden = HiddenReason.Covered;
            }
            else if (g.Colour >= 0 && (IsNear(g.Colour, White) || colours.Contains(Coarse(g.Colour)) || page.Fills.Count > 0 && IsLike(colours, g.Colour)))
            {
                // Neighbours lie on the same ground, so not every letter has to be looked at.
                if (last.Colour != g.Colour || Math.Abs(last.Y - y) > 1 || Math.Abs(last.X - x) > g.Size)
                    last = (g.Colour, x, y, IsNear(Under(page, i, x, y, context), g.Colour));
                else last.X = x;
                if (last.Hidden) g.Hidden = HiddenReason.SameColour;
            }
        }
        return isRecognised;
    }

    /// <summary>Some programs print what was filled in on the page and leave the field over it. People see it once. When something else is printed there, the letters of the two must not mix.</summary>
    public static void MarkCopies(PageDrawing page, ReadContext context)
    {
        if (page.Fields.Count == 0) return;
        var glyphs = CollectionsMarshal.AsSpan(page.Glyphs);
        List<int> own = [], printed = [];
        foreach (var (from, to, place) in page.Fields)
        {
            own.Clear();
            for (var i = from; i < to; i++) if (glyphs[i].Hidden is null && !string.IsNullOrWhiteSpace(glyphs[i].Text)) own.Add(i);
            if (own.Count == 0) continue;
            context.Work(1 + (page.Fields[0].From + to - from) / 8);
            printed.Clear();
            var most = own.Count * 4 + 16; // to make it bold, it may be printed several times
            for (var i = 0; i < page.Fields[0].From && printed.Count <= most; i++)
            {
                ref readonly var g = ref glyphs[i];
                if (g.Hidden is not null || string.IsNullOrWhiteSpace(g.Text)) continue;
                var (sin, cos) = Math.SinCos(g.Angle * Math.PI / 180);
                if (Holds(place, (g.X0 + g.X1) / 2 + sin * g.Size * 0.3, (g.Y0 + g.Y1) / 2 - cos * g.Size * 0.3, 1)) printed.Add(i);
            }
            if (printed.Count == 0) continue;
            if (own.Count == 1 && glyphs[own[0]].Text is "☒" or "☐")
            {
                // The empty box is often a letter of the page, and the field over it says what became of it.
                foreach (var i in printed) if (glyphs[i].Text is "☐" or "□" or "❏" or "❐" or "❑" or "❒" or "■" or "▪" or "▫" or "○" or "❍") glyphs[i].IsCopy = true;
                continue;
            }
            var isCopy = printed.Count <= most && IsWithin(Written(own), Written(printed));
            for (var i = from; i < to; i++) if (glyphs[i].Hidden is null) (glyphs[i].IsCopy, glyphs[i].IsApart) = (isCopy, !isCopy); // with the spaces
        }

        string Written(List<int> indexes)
        {
            context.Work(indexes.Count);
            return string.Join(' ', WordBuilder.Words(page, 0, indexes).Select(w => w.Text));
        }

        // The box of a field may reach over the end of its label: "No. 5213456784" is printed and the field holds the number alone.
        static bool IsWithin(string value, string all)
        {
            if (all.Replace(" ", "") == value.Replace(" ", "")) return true;
            if (value.Length > LongestInLabel) return all.EndsWith(" " + value, StringComparison.Ordinal) || all.StartsWith(value + " ", StringComparison.Ordinal);
            for (var at = all.IndexOf(value, StringComparison.Ordinal); at >= 0; at = all.IndexOf(value, at + 1, StringComparison.Ordinal))
                if (!IsCut(all, at) && !IsCut(all, at + value.Length)) return true;
            return false;
        }

        // Whether a place lies inside a word or a number, so that "52" is not found in "152" or in "52.10".
        static bool IsCut(string text, int at) => at > 0 && at < text.Length && text[at - 1] != ' ' && text[at] != ' ' && (char.IsLetterOrDigit(text[at - 1]) || char.IsLetterOrDigit(text[at])) && text[at - 1] is not (':' or '(');
    }

    private const int LongestInLabel = 200;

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

    private static bool IsPaintedLater(PageDrawing page, int glyph, double x, double y, ReadContext context)
    {
        context.Work(1 + page.Fills.Count / 8);
        for (var i = page.Fills.Count - 1; i >= 0 && page.Fills[i].Before > glyph; i--) if (Holds(page.Fills[i].Bounds, x, y, 2) && !page.Fills[i].IsOpenAt(x, y, context)) return true;
        return false;
    }

    /// <summary>The colour of the last area that was filled under a glyph before it was drawn; the paper is white.</summary>
    private static int Under(PageDrawing page, int glyph, double x, double y, ReadContext context)
    {
        context.Work(1 + page.Fills.Count / 8);
        for (var i = page.Fills.Count - 1; i >= 0; i--) if (page.Fills[i] is var fill && fill.Before <= glyph && Holds(fill.Bounds, x, y, 0.5) && !fill.IsOpenAt(x, y, context)) return fill.Colour;
        return White;
    }

    /// <summary>Whether a small figure can be seen: nothing was painted over it later, and it does not have the colour of what it lies on.</summary>
    public static bool IsSeen(PageDrawing page, in Figure figure, ReadContext context)
    {
        double x = (figure.Bounds.Left + figure.Bounds.Right) / 2, y = (figure.Bounds.Top + figure.Bounds.Bottom) / 2;
        context.Work(1 + page.Fills.Count / 8);
        for (var i = page.Fills.Count - 1; i >= figure.Next; i--) if (page.Fills[i] is { Cover: not Cover.None } over && Holds(over.Bounds, x, y, 0) && !over.IsOpenAt(x, y, context)) return false;
        for (var i = figure.First - 1; i >= 0; i--) if (page.Fills[i] is var under && Holds(under.Bounds, x, y, 0.5) && !under.IsOpenAt(x, y, context)) return !IsNear(under.Colour, figure.Colour);
        return !IsNear(White, figure.Colour);
    }

    private static bool Holds(Bounds place, double x, double y, double slack) => x >= place.Left - slack && x <= place.Right + slack && y >= place.Top - slack && y <= place.Bottom + slack;

    /// <summary>The areas painted over text that was there before, sorted by where they are, because each letter asks for them.</summary>
    private sealed class Covers
    {
        private const double Band = 24;
        private const int MostBands = 1000;

        private readonly ReadContext _context;
        private readonly List<Fill>?[] _bands;

        public Covers(PageDrawing page, ReadContext context)
        {
            _context = context;
            _bands = new List<Fill>?[(int)Math.Clamp(page.Height / Band + 1, 1, MostBands)];
            foreach (var fill in page.Fills)
            {
                if (fill.Cover == Cover.None || fill.Before == 0) continue;
                var (from, to) = (BandOf(fill.Bounds.Top), BandOf(fill.Bounds.Bottom));
                context.Work(1 + (to - from) / 8);
                for (var band = from; band <= to; band++) (_bands[band] ??= []).Add(fill);
            }
        }

        private int BandOf(double y) => (int)Math.Clamp(y / Band, 0, _bands.Length - 1);

        /// <summary>What lies over the middle of a letter, from its foot to its head.</summary>
        public Cover Over(int glyph, double x, double y, in Glyph g)
        {
            if (_bands[BandOf(y)] is not { } band) return Cover.None;
            double half = g.Angle == 0 ? 0.25 * g.Size : 0;
            int looked = 0, painted = 0, covered = 0; // a bit each for the foot, the middle and the head: a bar may be painted in strips
            for (var i = band.Count - 1; i >= 0 && band[i].Before > glyph && painted != 7; i--, looked++)
            {
                if (!Holds(band[i].Bounds, x, y, half)) continue;
                for (var part = -1; part <= 1; part++)
                {
                    if (!Holds(band[i].Bounds, x, y + part * half, 0) || band[i].IsOpenAt(x, y + part * half, _context)) continue;
                    covered |= 1 << (part + 1);
                    if (band[i].Cover == Cover.Paint) painted |= 1 << (part + 1);
                }
            }
            _context.Work(looked / 8);
            return painted == 7 ? Cover.Paint : covered == 7 ? Cover.Picture : Cover.None;
        }
    }
}
