using System.Runtime.InteropServices;
using System.Text;

namespace Skan.Pdf.Layout;

/// <summary>Puts glyphs together into words by where they stand, because a file may draw them in any order and need not draw the spaces.</summary>
internal static class WordBuilder
{
    /// <summary>The gap, in heights of the font, from which two letters belong to two words.</summary>
    private const double Gap = 0.13;

    private readonly record struct Placed(int Index, double Left, double Right, double Base);

    // The order in which they were drawn decides between glyphs at one place, so that an accent stays behind its letter.
    private static readonly Comparer<Placed> ByLine = Comparer<Placed>.Create((a, b) => a.Base != b.Base ? a.Base.CompareTo(b.Base) : a.Index.CompareTo(b.Index));
    private static readonly Comparer<Placed> AlongLine = Comparer<Placed>.Create((a, b) => a.Left != b.Left ? a.Left.CompareTo(b.Left) : a.Index.CompareTo(b.Index));

    /// <summary>Whether a glyph is one of those that are asked for.</summary>
    public delegate bool Wanted(in Glyph glyph);

    /// <param name="page">The page.</param>
    /// <param name="turn">How far the page is turned for reading, in degrees, when most of its text runs up or down.</param>
    /// <param name="wanted">Which glyphs to take.</param>
    public static List<LayoutWord> Words(PageDrawing page, short turn, Wanted wanted)
    {
        var glyphs = CollectionsMarshal.AsSpan(page.Glyphs);
        var words = new List<LayoutWord>();
        var byAngle = new Dictionary<short, List<int>>();
        var seen = new Dictionary<(int, int, string), int>(glyphs.Length);
        for (var i = 0; i < glyphs.Length; i++)
        {
            ref readonly var g = ref glyphs[i];
            if (!wanted(in g)) continue;
            if (!IsSpace(g.Text))
            {
                // Some programs make letters bold by printing them twice, a hair apart.
                var cell = Math.Max(0.5, g.Size * 0.1);
                var key = ((int)Math.Round(g.X0 / cell), (int)Math.Round(g.Y0 / cell), g.Text);
                if (seen.TryGetValue(key, out var twin) && Math.Abs(glyphs[twin].X0 - g.X0) < cell && Math.Abs(glyphs[twin].Y0 - g.Y0) < cell && glyphs[twin].Angle == g.Angle) continue;
                seen[key] = i;
            }
            var angle = (short)((g.Angle - turn + 360) % 360);
            if (!byAngle.TryGetValue(angle, out var list)) byAngle[angle] = list = [];
            list.Add(i);
        }
        foreach (var (angle, list) in byAngle.OrderBy(a => a.Key)) Rows(page.Glyphs, list, angle, turn, words);
        return words;
    }

    private static bool IsSpace(string text) => text.Length == 1 ? char.IsWhiteSpace(text[0]) : string.IsNullOrWhiteSpace(text);

    private static void Rows(List<Glyph> all, List<int> indexes, short angle, short turn, List<LayoutWord> words)
    {
        var glyphs = CollectionsMarshal.AsSpan(all);
        // Coordinates along the text and across it, so that text in any direction is read like level text.
        var radians = (angle + turn) * Math.PI / 180;
        double cos = Exact(Math.Cos(radians)), sin = Exact(Math.Sin(radians));
        var run = new Placed[indexes.Count];
        for (var i = 0; i < run.Length; i++)
        {
            ref readonly var g = ref glyphs[indexes[i]];
            double from = g.X0 * cos + g.Y0 * sin, to = g.X1 * cos + g.Y1 * sin;
            run[i] = new(indexes[i], Math.Min(from, to), Math.Max(from, to), g.Y0 * cos - g.X0 * sin);
            // A space that is set small and raised by mistake still parts the words of the line in which it was typed.
            if (i > 0 && IsSpace(g.Text) && run[i - 1] is var typed && typed.Base != run[i].Base && Math.Abs(run[i].Left - typed.Right) < 0.3 * g.Size && glyphs[typed.Index].Size is var size && Math.Abs(run[i].Base - typed.Base) < 0.6 * size)
                run[i] = run[i] with { Base = typed.Base };
        }
        Sort(run, ByLine);
        for (var i = 0; i < run.Length;)
        {
            var end = i;
            var height = glyphs[run[i].Index].Size;
            while (end < run.Length && run[end].Base - run[i].Base <= Math.Max(0.5, 0.22 * Math.Min(height, glyphs[run[end].Index].Size))) end++;
            Sort(run.AsSpan(i, end - i), AlongLine);
            Split(glyphs, run.AsSpan(i, end - i), angle, words);
            i = end;
        }
        if (angle != 0 && words.Count > 0) Upright(words, angle);
    }

    /// <summary>Most files draw their text in the order in which it is read, and then there is nothing to do.</summary>
    private static void Sort(Span<Placed> glyphs, Comparer<Placed> order)
    {
        for (var i = 1; i < glyphs.Length; i++)
        {
            if (order.Compare(glyphs[i - 1], glyphs[i]) <= 0) continue;
            glyphs.Sort(order);
            return;
        }
    }

    private static double Exact(double v) => Math.Abs(v) < 1e-9 ? 0 : Math.Abs(v - 1) < 1e-9 ? 1 : Math.Abs(v + 1) < 1e-9 ? -1 : v;

    private static void Split(ReadOnlySpan<Glyph> glyphs, ReadOnlySpan<Placed> row, short angle, List<LayoutWord> words)
    {
        var spaces = 0;
        var gaps = new List<double>();
        for (var i = 0; i < row.Length; i++)
        {
            if (IsSpace(glyphs[row[i].Index].Text)) spaces++;
            else if (i > 0 && !IsSpace(glyphs[row[i - 1].Index].Text) && !AreLeaders(glyphs[row[i - 1].Index], glyphs[row[i].Index]) && (row[i].Left - row[i - 1].Right) / glyphs[row[i].Index].Size is > -0.3 and < 1.5 and var gap) gaps.Add(gap);
        }
        // Letters set apart evenly ("w y r o k") are one word: then the usual gap is the measure. When it is wider still, they stand alone on purpose.
        gaps.Sort();
        var usual = gaps.Count >= 4 && gaps[gaps.Count / 2] is > 0 and < 0.45 and var middle ? middle : 0;
        var limit = usual > 0.05 ? usual + Gap : Gap;
        if (spaces * 12 > row.Length) limit = Math.Max(limit, usual + 0.2); // the file does draw its spaces
        var from = 0;
        for (var i = 0; i < row.Length; i++)
        {
            ref readonly var g = ref glyphs[row[i].Index];
            if (IsSpace(g.Text))
            {
                Add(glyphs, row[from..i], angle, words);
                from = i + 1;
            }
            else if (i > from)
            {
                var gap = (row[i].Left - row[i - 1].Right) / Math.Max(0.1, Math.Min(g.Size, glyphs[row[i - 1].Index].Size));
                if (gap <= (AreLeaders(glyphs[row[i - 1].Index], g) ? 1 : limit) && gap >= -1.5 && !Differs(glyphs[row[i - 1].Index], g)) continue;
                Add(glyphs, row[from..i], angle, words);
                from = i;
            }
        }
        Add(glyphs, row[from..], angle, words);
    }

    /// <summary>A small raised figure that touches a word is a word of its own, so that it can be told from the digits of the text.</summary>
    private static bool Differs(in Glyph a, in Glyph b) => Math.Min(a.Size, b.Size) < 0.8 * Math.Max(a.Size, b.Size) && Math.Abs(a.Y0 - b.Y0) + Math.Abs(a.X0 - b.X0) > 0 && (IsDigits(a.Text) || IsDigits(b.Text));

    /// <summary>Two of the dots that lead the eye to the number of a page; how far they stand apart says nothing about letters.</summary>
    private static bool AreLeaders(in Glyph a, in Glyph b) => a.Text is "." or "·" && a.Text == b.Text;

    private static bool IsDigits(string text) => text.Length > 0 && char.IsAsciiDigit(text[0]);

    private static void Add(ReadOnlySpan<Glyph> glyphs, ReadOnlySpan<Placed> part, short angle, List<LayoutWord> words)
    {
        if (part.IsEmpty) return;
        var text = new StringBuilder(part.Length);
        var isRightToLeft = false;
        double left = double.MaxValue, right = double.MinValue, size = 0, top = double.MaxValue, bottom = double.MinValue;
        int bold = 0, italic = 0, mono = 0;
        foreach (var p in part)
        {
            ref readonly var g = ref glyphs[p.Index];
            text.Append(g.Text);
            isRightToLeft |= g.Text[0] is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFC';
            (left, right, size) = (Math.Min(left, p.Left), Math.Max(right, p.Right), Math.Max(size, g.Size));
            top = Math.Min(top, p.Base - g.Size * (g.Font?.Ascent ?? 0.8));
            bottom = Math.Max(bottom, p.Base + g.Size * (g.Font?.Descent ?? 0.2));
            if (g.Font is not { } font) continue;
            if (font.IsBold) bold++;
            if (font.IsItalic) italic++;
            if (font.IsMono) mono++;
        }
        if (isRightToLeft)
        {
            text.Clear();
            for (var i = part.Length - 1; i >= 0; i--) text.Append(glyphs[part[i].Index].Text);
        }
        var word = text.ToString().Trim();
        if (word.Length == 0) return;
        // Before the first combining mark, U+0300, every letter is in its normal form, and asking the system costs as much as the rest of the word.
        if (word.AsSpan().ContainsAnyInRange('\u0300', '\uFFFF') && !word.IsNormalized()) word = word.Normalize();
        words.Add(new()
        {
            Text = word, Left = left, Right = right, Base = part[0].Base, Size = size, Top = top, Bottom = bottom, Angle = angle, Mark = glyphs[part[0].Index].Mark,
            IsBold = bold * 2 > part.Length, IsItalic = italic * 2 > part.Length, IsMono = mono == part.Length,
        });
    }

    /// <summary>Gives words that run in another direction than the page their place on the page. They keep the line they are on in <see cref="LayoutWord.Base"/>.</summary>
    private static void Upright(List<LayoutWord> words, short angle)
    {
        var radians = angle * Math.PI / 180;
        double cos = Exact(Math.Cos(radians)), sin = Exact(Math.Sin(radians));
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w.Angle != angle) continue;
            var place = new Matrix(cos, sin, -sin, cos, 0, 0).Around(w.Left, w.Top, w.Right, w.Bottom);
            words[i] = new()
            {
                Text = w.Text, Left = place.Left, Right = place.Right, Top = place.Top, Bottom = place.Bottom, Base = w.Base, Size = w.Size, Angle = angle, Mark = w.Mark, IsBold = w.IsBold, IsItalic = w.IsItalic, IsMono = w.IsMono,
            };
        }
    }
}
