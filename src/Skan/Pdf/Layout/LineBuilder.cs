using Skan.Reading;

namespace Skan.Pdf.Layout;

/// <summary>Puts words together into lines.</summary>
internal static class LineBuilder
{
    /// <summary>The gap, in heights of the font, from which two words of one row belong to two lines, such as those of two columns.</summary>
    private const double Apart = 1.1;

    /// <summary>Rows of level words, from the top, each from the left. Small raised and lowered words are in the row of the word they touch.</summary>
    public static List<List<LayoutWord>> Rows(List<LayoutWord> words, ReadContext context)
    {
        if (words.Count == 0) return [];
        var sorted = words.FindAll(w => w.Angle == 0);
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i - 1].Base.CompareTo(sorted[i].Base) is var order && (order != 0 ? order : sorted[i - 1].Left.CompareTo(sorted[i].Left)) <= 0) continue;
            sorted = [.. sorted.OrderBy(w => w.Base).ThenBy(w => w.Left)];
            break;
        }
        context.Work(sorted.Count * 4L);
        var rows = new List<List<LayoutWord>>();
        for (var i = 0; i < sorted.Count;)
        {
            var end = i;
            while (end < sorted.Count && sorted[end].Base - sorted[i].Base <= 0.3 * Math.Min(sorted[i].Size, sorted[end].Size) + 0.5) end++;
            rows.Add(sorted.GetRange(i, end - i));
            i = end;
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var count = row.Count;
            for (var k = row.Count - 1; k >= 0; k--)
            {
                // The line may be the one below (a raised word comes before it) or the one above.
                var word = row[k];
                var home = i + 1 < rows.Count && (Touches(rows[i + 1], word) || row.Count == 1 && Leads(rows[i + 1], word)) ? rows[i + 1] : i > 0 && Touches(rows[i - 1], word) ? rows[i - 1]
                    : i + 1 < rows.Count && count <= rows[i + 1].Count && Floats(rows[i + 1], word, count) ? rows[i + 1] : i > 0 && count < rows[i - 1].Count && Floats(rows[i - 1], word, count) ? rows[i - 1] : null;
                if (home is null) continue;
                home.Add(word);
                row.RemoveAt(k);
            }
        }
        rows.RemoveAll(r => r.Count == 0);
        foreach (var row in rows) row.Sort((a, b) => a.Left.CompareTo(b.Left));
        return rows;

        // The number of a note, small and raised, with some white before the text of the note.
        static bool Leads(List<LayoutWord> row, LayoutWord small)
        {
            if (small.Text.Length > 4 || small.Text.AsSpan().ContainsAnyExcept("0123456789)*")) return false;
            var first = row[0];
            foreach (var word in row) if (word.Left < first.Left) first = word;
            return small.Size < 0.85 * first.Size && small.Base > first.Base - 0.75 * first.Size && small.Base < first.Base && first.Left - small.Right is > 0 and var gap && gap < 2 * first.Size;
        }

        // A piece of a line that is set a little higher or lower in the same size, such as the last digits of a number. Nothing of the line stands over it or under it, and lines of their own are farther apart.
        bool Floats(List<LayoutWord> row, LayoutWord word, int count)
        {
            if (row.Count == 0 || Math.Abs(row[0].Base - word.Base) > 0.6 * word.Size || !char.IsLetterOrDigit(word.Text[0]) || word.Text[0] is >= '\u0590' and <= '\u08FF') return false;
            context.Work(1 + row.Count / 4);
            // One that stands alone may have a space before it. Where there are more, they may be a line of the next column.
            var (touches, most) = (false, count == 1 && word.Text.Length <= 12 ? 0.35 : 0.05);
            foreach (var other in row)
            {
                var size = Math.Min(word.Size, other.Size);
                var gap = Math.Max(word.Left - other.Right, other.Left - word.Right);
                if (gap < -0.1 * size) return false;
                touches |= gap < most * size && size >= 0.8 * Math.Max(word.Size, other.Size) && Math.Abs(word.Base - other.Base) < 0.5 * size;
            }
            return touches;
        }

        bool Touches(List<LayoutWord> row, LayoutWord small)
        {
            context.Work(1 + row.Count / 4);
            foreach (var word in row)
                if (small.Size < 0.85 * word.Size && small.Base > word.Base - 0.75 * word.Size && small.Base < word.Base + 0.4 * word.Size
                    && Math.Max(small.Left - word.Right, word.Left - small.Right) is > -1 and var gap && gap < 0.35 * word.Size) return true;
            return false;
        }
    }

    /// <summary>
    /// White lanes between columns that stand closer together than <see cref="Apart"/>. In one row such a gap may be that of justified text, but not at the same place in many rows.
    /// </summary>
    private static Lanes NarrowLanes(List<List<LayoutWord>> rows, ReadContext context)
    {
        const int Enough = 7;
        const double Bin = Lanes.Width;
        if (rows.Count < Enough) return new(0, []);
        double left = rows.Min(r => r[0].Left), right = rows.Max(r => r[^1].Right);
        var lanes = new List<(int Bin, int First, int Last)>();
        var bins = (int)Math.Min(2_000, (right - left) / Bin);
        context.Work((long)bins * rows.Count / 4 + 1);
        var at = new int[rows.Count]; // the word that each row has reached
        for (var bin = 1; bin < bins; bin++)
        {
            var x = left + bin * Bin;
            int first = -1, last = -1, count = 0;
            for (var r = 0; r <= rows.Count; r++)
            {
                var isWhite = false;
                if (r < rows.Count)
                {
                    var row = rows[r];
                    while (at[r] < row.Count && row[at[r]].Right <= x) at[r]++;
                    if (at[r] == 0 || at[r] == row.Count) continue; // the row does not reach to both sides
                    isWhite = row[at[r]].Left > x && row[at[r]].Left - row[at[r] - 1].Right > 0.55 * row[at[r]].Size;
                }
                if (isWhite)
                {
                    if (count++ == 0) first = r;
                    last = r;
                    continue;
                }
                if (count >= Enough) lanes.Add((bin, first, last));
                count = 0;
            }
        }
        lanes.Sort((a, b) => a.First.CompareTo(b.First));
        return new(left, lanes);
    }

    /// <summary>White lanes, asked for row after row from the top.</summary>
    private sealed class Lanes(double left, List<(int Bin, int First, int Last)> lanes)
    {
        public const double Width = 2;

        private readonly int[] _ends = lanes.Count == 0 ? [] : new int[lanes.Max(l => l.Bin) + 1]; // the row after the last of the lane that is open at each place
        private int _next;

        /// <summary>Whether one of them runs between two places of a row.</summary>
        public bool Part(int row, double from, double to)
        {
            for (; _next < lanes.Count && lanes[_next].First <= row; _next++) _ends[lanes[_next].Bin] = lanes[_next].Last + 1;
            for (var bin = Math.Max(1, (int)((from - left) / Width)); bin < _ends.Length && left + bin * Width < to; bin++) if (_ends[bin] > row && left + bin * Width > from) return true;
            return false;
        }
    }

    /// <summary>Puts the large first letter of a chapter, which is as high as several lines, back in front of its word.</summary>
    private static List<LayoutWord> WithInitials(List<LayoutWord> words, ReadContext context)
    {
        var initials = words.FindAll(w => w.Angle == 0 && w.Text.Length <= 2 && char.IsLetter(w.Text[^1]) && char.IsUpper(w.Text[^1]) && w.Size > 14);
        if (initials.Count is 0 or > 50) return words;
        context.Work((long)initials.Count * words.Count / 4 + 1);
        foreach (var initial in initials)
        {
            LayoutWord? next = null;
            var below = false;
            foreach (var w in words)
            {
                if (w.Angle != 0 || w.Size > 0.6 * initial.Size || w.Left < initial.Right - 2 || w.Left > initial.Right + 1.2 * w.Size || w.Base > initial.Base + 0.3 * w.Size || w.Base < initial.Base - initial.Size) continue;
                if (next is not null) below = true;
                if (next is null || w.Base < next.Base) next = w;
            }
            if (next is null || !below || !char.IsLower(next.Text[0])) continue;
            words = [.. words.Where(w => !ReferenceEquals(w, initial) && !ReferenceEquals(w, next)), next.With(initial.Text + next.Text, initial.Left)];
        }
        return words;
    }

    public static List<LayoutLine> Lines(List<LayoutWord> words, ReadContext context)
    {
        var lines = new List<LayoutLine>();
        words = WithInitials(words, context);
        var rows = Rows(words, context);
        var lanes = NarrowLanes(rows, context);
        for (var r = 0; r < rows.Count; r++)
        {
            LayoutLine? line = null;
            foreach (var word in rows[r])
            {
                if (line is not null && !(line.Words.Count == 1 && Lists.IsMark(line.Words)) && lanes.Part(r, line.Right, word.Left)) line = null;
                // The text of an item of a list may stand far from its mark.
                if (line is null || word.Left - line.Right > (line.Words.Count == 1 && Lists.IsMark(line.Words) ? 4 : Apart) * Math.Max(word.Size, line.Size)) lines.Add(line = new());
                line.Add(word);
            }
        }
        // Text at an angle, such as a stamp in the margin: a line is what has one base.
        foreach (var group in words.Where(w => w.Angle != 0).GroupBy(w => (w.Angle, Math.Round(w.Base / 2))))
        {
            var line = new LayoutLine();
            foreach (var word in group.Key.Angle switch { > 45 and < 135 => group.OrderBy(w => w.Top), > 225 and < 315 => group.OrderByDescending(w => w.Top), >= 135 and <= 225 => group.OrderByDescending(w => w.Left), _ => group.OrderBy(w => w.Left) }) line.Add(word);
            lines.Add(line);
        }
        foreach (var line in lines) line.Finish();
        return lines;
    }
}
