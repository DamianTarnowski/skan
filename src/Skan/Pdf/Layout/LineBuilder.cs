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
        var sorted = words.Where(w => w.Angle == 0).OrderBy(w => w.Base).ThenBy(w => w.Left).ToList();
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
            for (var k = row.Count - 1; k >= 0; k--)
            {
                // The line may be the one below (a raised word comes before it) or the one above.
                var word = row[k];
                var home = i + 1 < rows.Count && Touches(rows[i + 1], word) ? rows[i + 1] : i > 0 && Touches(rows[i - 1], word) ? rows[i - 1] : null;
                if (home is null) continue;
                home.Add(word);
                row.RemoveAt(k);
            }
        }
        rows.RemoveAll(r => r.Count == 0);
        foreach (var row in rows) row.Sort((a, b) => a.Left.CompareTo(b.Left));
        return rows;

        bool Touches(List<LayoutWord> row, LayoutWord small)
        {
            context.Work(1 + row.Count / 4);
            foreach (var word in row)
                if (small.Size < 0.85 * word.Size && small.Base > word.Base - 0.75 * word.Size && small.Base < word.Base + 0.4 * word.Size
                    && Math.Max(small.Left - word.Right, word.Left - small.Right) is > -1 and var gap && gap < 0.35 * word.Size) return true;
            return false;
        }
    }

    public static List<LayoutLine> Lines(List<LayoutWord> words, ReadContext context)
    {
        var lines = new List<LayoutLine>();
        foreach (var row in Rows(words, context))
        {
            LayoutLine? line = null;
            foreach (var word in row)
            {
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
