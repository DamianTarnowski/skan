using System.Runtime.InteropServices;
using Skan.Pdf.Layout;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>
/// Signs that are drawn among the letters instead of written: the raised 2 of "art. 109²", which some programs draw as a figure, is not in the text of the file, and without it the text would name another article.
/// Nobody can say what such a sign means without looking, so U+FFFD stands in its place and a warning says so.
/// </summary>
internal static class DrawnSigns
{
    /// <summary>More figures than this are a map or a chart and not letters.</summary>
    private const int Most = 2_000;

    private const double RowHeight = 8;

    private static readonly string Unknown = new('\uFFFD', 1);

    /// <summary>Puts a sign into the glyphs of the page wherever a small figure fills the gap between two letters of a line. Gives how many there are.</summary>
    public static int Place(PageDrawing page, ReadContext context)
    {
        if (page.Figures.Count is 0 or > Most || page.Glyphs.Count == 0) return 0;
        var glyphs = CollectionsMarshal.AsSpan(page.Glyphs);
        context.Work(glyphs.Length / 4 + page.Figures.Count);
        var rows = new Dictionary<int, List<int>>();
        for (var i = 0; i < glyphs.Length; i++)
        {
            ref readonly var g = ref glyphs[i];
            if (g.Angle != 0 || g.IsInvisible || g.Hidden is not null || string.IsNullOrWhiteSpace(g.Text)) continue;
            var row = (int)Math.Clamp(g.Y0 / RowHeight, -10_000, 10_000);
            if (!rows.TryGetValue(row, out var list)) rows[row] = list = [];
            list.Add(i);
        }
        var found = new List<Glyph>();
        foreach (var figure in Whole(page.Figures))
            if (Between(glyphs, rows, figure.Bounds, context) is { } sign && HiddenGlyphs.IsSeen(page, figure, context)) found.Add(sign);
        page.Glyphs.AddRange(found);
        return found.Count;
    }

    /// <summary>Two digits drawn one after the other are one sign, and so is one that is filled first and then drawn around.</summary>
    private static List<Figure> Whole(List<Figure> figures)
    {
        var output = new List<Figure>();
        foreach (var figure in figures)
        {
            if (output.Count > 0 && (output[^1].Bounds, figure.Bounds) is var (o, f) && Math.Abs(f.Bottom - o.Bottom) < 0.25 * o.Height && Math.Abs(f.Top - o.Top) < 0.25 * o.Height
                && (f.Left > o.Left && f.Left - o.Right < 0.4 * o.Height && f.Left - o.Right > -0.2 * o.Height || f.Left > o.Left - 0.1 * o.Height && f.Right < o.Right + 0.1 * o.Height)) output[^1] = output[^1] with { Bounds = o.Union(f) };
            else output.Add(figure);
        }
        return output;
    }

    private static Glyph? Between(ReadOnlySpan<Glyph> glyphs, Dictionary<int, List<int>> rows, Bounds figure, ReadContext context)
    {
        // The letters are at least as high as the sign and at most four times as high.
        int from = (int)Math.Clamp((figure.Bottom - 1.3 * figure.Height) / RowHeight - 1, -10_000, 10_000), to = (int)Math.Clamp((figure.Top + 4.6 * figure.Height) / RowHeight + 1, -10_000, 10_000);
        int before = -1, after = -1;
        for (var row = from; row <= to; row++)
        {
            if (!rows.TryGetValue(row, out var list)) continue;
            context.Work(list.Count / 4 + 1);
            foreach (var i in list)
            {
                ref readonly var g = ref glyphs[i];
                double size = g.Size, middle = (g.X0 + g.X1) / 2;
                if (figure.Height < 0.25 * size || figure.Height > 1.1 * size || figure.Width > 2 * size || figure.Top < g.Y0 - 1.15 * size || figure.Bottom > g.Y0 + 0.3 * size) continue;
                if (middle > figure.Left && middle < figure.Right) return null; // a letter is written there too
                // What is raised may hang over the letter before it.
                var over = figure.Bottom < g.Y0 - 0.3 * size ? 0.3 : 0.1;
                if (figure.Left - g.X1 is var left && left > -over * size && left < 0.25 * size && g.X0 < figure.Left) before = i;
                if (g.X0 - figure.Right is var right && right > -0.1 * size && right < 0.35 * size && g.X1 > figure.Right) after = i;
            }
        }
        if (before < 0 || after < 0) return null;
        ref readonly var a = ref glyphs[before];
        if (Math.Abs(a.Y0 - glyphs[after].Y0) > 0.1 * a.Size || !char.IsLetterOrDigit(a.Text[^1])) return null;
        // Whoever drew it left room for it, and what is raised stands at the end of a word. The lines of a chart run over any letters.
        var isRaised = figure.Bottom < a.Y0 - 0.3 * a.Size;
        if (glyphs[after].X0 - a.X1 < Math.Max(0.05 * a.Size, isRaised ? 0 : 0.5 * figure.Width) || isRaised && char.IsLetterOrDigit(glyphs[after].Text[0])) return null;
        // On the line of the letters, also when it is raised: there it stands between the two whatever it hangs over.
        return a with { Text = Unknown, X0 = a.X1, X1 = Math.Max(a.X1, glyphs[after].X0), Y1 = a.Y0 };
    }
}
