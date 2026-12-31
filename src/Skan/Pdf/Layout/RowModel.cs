namespace Skan.Pdf.Layout;

/// <summary>
/// Says of two lines of a table that stand one under the other whether a new row of the table begins between them, or whether the text of its cells goes on.
/// What is seen of the two lines is put into numbers here; what these numbers mean was learned from tables whose cells are known.
/// </summary>
internal static partial class RowModel
{
    /// <summary>A line of the table: where it stands, and the text in each column that it has something in.</summary>
    internal sealed record Line(double Base, double Size, bool IsBold, bool HasWide, SortedDictionary<int, (string Text, double Left, double Right, double FirstWord)> Cells);

    /// <summary>For the tools that teach the model: is told the lines, and for each but the first what was seen.</summary>
    [ThreadStatic] internal static Action<List<Line>, List<double[]>, int[]>? Seen;

    public const int Signs = 55;

    /// <summary>Whether a new row begins.</summary>
    public static bool IsNew(double[] signs) => Network.Answer(Weights, Units, Signs, Added, signs) > 0;

    /// <param name="lines">The lines from the top.</param>
    /// <param name="columns">How many columns the table has.</param>
    /// <param name="left">Where each column begins.</param>
    /// <param name="right">Where each column ends.</param>
    /// <param name="cuts">Between which lines there is a drawn line: true at i when it is over line i.</param>
    public static List<double[]> Look(List<Line> lines, int columns, double[] left, double[] right, bool[] cuts)
    {
        var output = new List<double[]>(lines.Count);
        if (lines.Count == 0) return output;
        // A text may be as wide as the lane up to the next column, whatever the longest one takes.
        var room = new double[columns];
        for (var c = 0; c < columns; c++) room[c] = (c + 1 < columns ? Math.Max(right[c], left[c + 1] - 0.8 * lines[0].Size) : right[c]) - left[c];
        // The white between the lines is measured in each column by itself: where cells stand in the middle of the height of their row, the lines of two columns lie half a step apart.
        double[] letters = new double[columns], texts = new double[columns]; // how long the texts of each column are
        var last = new int[columns]; // the last line with something in the column
        var narrow = new double[lines.Count]; // over line i: the narrowest step across it, in all the columns that go on
        var wide = new double[lines.Count];
        Array.Fill(last, -1);
        Array.Fill(narrow, 9);
        var steps = new List<double>();
        for (int i = 0, from = 0; i < lines.Count; i++)
        {
            if (cuts[i]) from = i;
            foreach (var (c, cell) in lines[i].Cells)
            {
                (letters[c], texts[c]) = (letters[c] + cell.Text.Length, texts[c] + 1);
                if (last[c] >= from)
                {
                    var step = Step(last[c], i);
                    steps.Add(step);
                    // A column that is empty for many lines says nothing about each of them.
                    for (var k = last[c] + 1; k <= i && i - last[c] < 12; k++) (narrow[k], wide[k]) = (Math.Min(narrow[k], step), Math.Max(wide[k], step));
                }
                last[c] = i;
            }
        }
        for (var i = 1; i < lines.Count; i++) if (narrow[i] == 9) narrow[i] = wide[i] = Step(i - 1, i);
        steps.Sort();
        // Values that come again and again in a column, such as "yes" and "no", are whole cells.
        var often = new Dictionary<(int Column, string Text), int>();
        foreach (var line in lines) foreach (var (c, cell) in line.Cells) if (cell.Text.Length <= 40) often[(c, cell.Text)] = often.GetValueOrDefault((c, cell.Text)) + 1;
        // The step from line to line within a cell is the smallest that comes often; the largest say how far apart the rows are.
        double At(double part) => steps.Count == 0 ? 1.2 : Math.Min(4, steps[(int)(part * (steps.Count - 1))]);
        double low = At(0.1), middle = At(0.5), high = At(0.9);
        var groups = 1 + cuts.Count(c => c);
        var firsts = lines.Count(l => l.Cells.ContainsKey(0));
        Array.Fill(last, -1);
        var start = 0; // the first line under the last drawn one
        for (var i = 1; i < lines.Count; i++)
        {
            foreach (var c in lines[i - 1].Cells.Keys) last[c] = i - 1;
            if (cuts[i - 1]) start = i - 1;
            var (a, b) = (lines[i - 1], lines[i]);
            int both = 0, numbers = 0, lower = 0, fits = 0, hyphens = 0, ended = 0, capital = 0, again = 0, alike = 0, same = 0, opens = 0, holes = 0, late = 0, only = 0, known = 0, loose = 0;
            double full = 0, least = 9;
            foreach (var (c, cell) in b.Cells)
            {
                var isNumber = TableFinder.IsNumber(cell.Text);
                if (!isNumber && (char.IsLower(cell.Text[0]) || cell.Text[0] is '(' or ')' or ',' or ';')) lower++;
                if (char.IsUpper(cell.Text[0])) capital++;
                if (cell.Text[0] is '“' or '‘' or '"' or '„' or '«' || cell.Text[0] is '-' or '–' or '•' && cell.Text.Length > 1) opens++;
                if (often.GetValueOrDefault((c, cell.Text)) >= 2) again++;
                if (!a.Cells.ContainsKey(c)) { if (last[c] >= start) holes++; else late++; } // something stood in this column higher up, or nothing since the last drawn line
                else both++;
                if (last[c] < start) continue;
                known++;
                var before = lines[last[c]].Cells[c];
                if (before.Text == cell.Text) same++;
                if (IsAlike(before.Text, cell.Text)) alike++;
                if (isNumber && TableFinder.IsNumber(before.Text)) numbers++;
                // The first word would have had room at the end of the line above: then that line was not broken because it was full.
                if (cell.FirstWord + 0.3 * b.Size < right[c] - left[c] - (before.Right - before.Left)) fits++;
                var spare = (room[c] - (before.Right - before.Left) - cell.FirstWord) / Math.Max(1, b.Size) - 0.3;
                if (spare > 0) loose++;
                least = Math.Min(least, spare);
                full += Math.Min(1, (before.Right - before.Left) / Math.Max(1, right[c] - left[c]));
                if (before.Text[^1] is '-' or '\u00AD' or ',' or '/' or '\u2013' or '(') hyphens++;
                if (before.Text[^1] is '.' or ';' or ':' or ')') ended++;
            }
            foreach (var c in a.Cells.Keys) if (!b.Cells.ContainsKey(c)) only++;
            double filled = Math.Max(1, b.Cells.Count), shared = Math.Max(1, known), scale = high - low > 0.1 ? high - low : 0;
            var indent = b.Cells.TryGetValue(0, out var first) ? Math.Clamp((first.Left - left[0]) / Math.Max(1, b.Size), 0, 2) : 0;
            var indentBefore = a.Cells.TryGetValue(0, out first) ? Math.Clamp((first.Left - left[0]) / Math.Max(1, a.Size), 0, 2) : 0;
            output.Add(
            [
                Math.Min(3, narrow[i]),
                Math.Min(2, narrow[i] - low),
                scale > 0 ? Math.Clamp((narrow[i] - low) / scale, -1, 2) : 0.5,
                Math.Min(2, wide[i] - narrow[i]),
                Math.Clamp(narrow[i] - (i + 1 < lines.Count && !cuts[i + 1] ? narrow[i + 1] : high), -1, 1),
                Math.Clamp(narrow[i] - (i > 1 && !cuts[i - 1] ? narrow[i - 1] : high), -1, 1),
                Math.Min(3, Step(i - 1, i)),
                b.Cells.ContainsKey(0) ? 1 : 0,
                a.Cells.ContainsKey(0) ? 1 : 0,
                b.Cells.ContainsKey(0) ? 1 - (double)firsts / lines.Count : 0,
                b.Cells.ContainsKey(0) ? 0 : (double)firsts / lines.Count,
                filled / columns,
                both / filled,
                numbers / shared,
                lower / filled,
                capital / filled,
                fits / shared,
                full / shared,
                hyphens / shared,
                ended / shared,
                holes / filled,
                late / filled,
                only / (double)Math.Max(1, a.Cells.Count),
                Math.Min(1, b.Cells.Average(c => letters[c.Key] / texts[c.Key]) / 30),
                a.IsBold != b.IsBold ? 1 : 0,
                a.HasWide ? 1 : 0,
                b.HasWide ? 1 : 0,
                indent - indentBefore,
                i <= 2 ? 1 : 0,
                again / filled,
                alike / shared,
                same / shared,
                opens / filled,
                // Where a text goes on, the line before it was full in one column at least.
                loose / shared,
                known > 0 && loose == known ? 1 : 0,
                known > 0 ? Math.Clamp(least / 5, -1, 1.5) : 0,
            ]);
        }
        // What the whole table is like: lines that break off with room left, or go on in lower case, say something about all the others.
        double Mean(int sign) => output.Count == 0 ? 0 : output.Average(s => s[sign]);
        double[] whole =
        [
            Mean(11), Mean(12), Mean(13), Mean(14), Mean(16), Mean(18), low, Math.Min(1.5, high - low), Math.Min(1.5, high - middle), Math.Min(1, columns / 10.0),
            (double)firsts / lines.Count, groups > 1 ? Math.Min(1, 3.0 * groups / lines.Count) : 0, Mean(29), Mean(30), Mean(34), Mean(35),
        ];
        for (var i = 0; i < output.Count; i++) output[i] = [.. output[i], .. whole, i > 0 ? output[i - 1][11] : 0, i + 1 < output.Count ? output[i + 1][14] : 0, i + 1 < output.Count ? output[i + 1][7] : 0];
        return output;

        // Whether two texts are written alike, as "c.35G>A" and "c.470T>C" are, or "16/17" and "31/31". Words alone say nothing.
        static bool IsAlike(string a, string b)
        {
            int i = 0, j = 0, kinds = 0;
            var isMore = false;
            while (i < a.Length && j < b.Length && kinds < 4)
            {
                var kind = Kind(a[i]);
                if (kind != Kind(b[j])) return false;
                isMore |= kind is not ('a' or 'A' or ' ');
                kinds++;
                while (i < a.Length && Kind(a[i]) == kind) i++;
                while (j < b.Length && Kind(b[j]) == kind) j++;
            }
            return isMore && (kinds == 4 || i == a.Length && j == b.Length);
        }

        static char Kind(char c) => char.IsDigit(c) ? '9' : char.IsUpper(c) ? 'A' : char.IsLetter(c) ? 'a' : c;

        double Step(int i, int k) => (lines[k].Base - lines[i].Base) / Math.Max(1, Math.Min(lines[i].Size, lines[k].Size));
    }
}
