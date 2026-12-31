using System.Globalization;

namespace Skan.Pdf.Layout;

/// <summary>
/// Says whether rows of words that stand in columns without any lines are a table, or the columns of a newspaper, a list, the labels of a chart. What is seen of them is put into numbers here;
/// what the numbers mean was learned from pages whose tables are known.
/// </summary>
internal static partial class TableModel
{
    /// <summary>For the tools that teach the model: is told the words and what was seen of them.</summary>
    [ThreadStatic] internal static Action<IEnumerable<LayoutWord>, double[]>? Seen;

    /// <summary>For the same tools: reads pages as if no lines were drawn on them, so that every table is one without lines.</summary>
    [ThreadStatic] internal static bool IsBlind;

    public const int Signs = 46;

    /// <summary>Text taken for a table is worse than a table read as text, so the answer has to be clear.</summary>
    public static bool IsTable(double[] signs) => Network.Answer(Weights, Units, Signs, Added, signs) > Sure;

    /// <summary>A letter of Chinese, Japanese or Korean, and no sign of theirs, nor one that a font keeps for itself.</summary>
    private static bool IsChinese(char c) => c >= '\u2E80' && char.IsLetterOrDigit(c);

    private const double Sure = 1;

    /// <param name="lines">The lines from the top, with what each has in each column.</param>
    /// <param name="starts">Whether a new row begins with the line.</param>
    /// <param name="columns">How many columns there are.</param>
    /// <param name="left">Where each column begins.</param>
    /// <param name="right">Where each column ends.</param>
    /// <param name="wide">How many pieces of text run over several columns, and how long the longest is.</param>
    /// <param name="marks">How many lines begin with the mark of a list.</param>
    /// <param name="page">Where on the page it begins and ends, from 0 at the first line of the page to 1 at the last.</param>
    public static double[] Look(List<RowModel.Line> lines, bool[] starts, int columns, double[] left, double[] right, (int Count, int Longest) wide, int marks, (double From, double To) page)
    {
        int pieces = 0, numbers = 0, lower = 0, capital = 0, full = 0, hyphens = 0, stops = 0, several = 0, many = 0, first = 0, bold = 0, dots = 0, wordless = 0, rowsFirst = 0, ends = 0, tiny = 0, cells = 0, cellsLower = 0, cellsCapital = 0, cellsNumber = 0, rows = 0, filledRows = 0;
        var letters = new double[columns];
        var count = new int[columns];
        var numeric = new int[columns];
        var fill = new double[columns];
        double size = 1;
        long symbols = 0;
        foreach (var line in lines) size = Math.Max(size, line.Size);
        var open = new bool[columns]; // whether the cell of the row has text already
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (i == 0 || starts[i])
            {
                Array.Clear(open);
                rows++;
                if (line.Cells.ContainsKey(0)) rowsFirst++;
                filledRows += line.Cells.Count;
            }
            if (line.Cells.Count >= 2) several++;
            if (line.Cells.Count >= 3) many++;
            if (line.Cells.ContainsKey(0)) first++;
            if (line.IsBold) bold++;
            foreach (var (c, cell) in line.Cells)
            {
                var text = cell.Text;
                pieces++;
                letters[c] += text.Length;
                count[c]++;
                var share = (cell.Right - cell.Left) / Math.Max(1, right[c] - left[c]);
                fill[c] += share;
                if (share > 0.88) full++;
                bool isNumber = TableFinder.IsNumber(text), isLower = char.IsLower(text[0]);
                if (isNumber) (numbers, numeric[c]) = (numbers + 1, numeric[c] + 1);
                if (isLower) lower++;
                if (char.IsUpper(text[0])) capital++;
                if (text[^1] is '-' or '\u00AD') hyphens++;
                if (text[^1] == '.') stops++;
                if (text.Contains("....", StringComparison.Ordinal) || text.Contains("……", StringComparison.Ordinal)) dots++;
                var words = text.Count(char.IsLetter);
                if (words == 0) wordless++;
                if (words >= 3 && char.IsAsciiDigit(text[^1])) ends++; // the entry of an index and its pages
                if (text.Length <= 2 && !IsChinese(text[0])) tiny++;
                foreach (var t in text)
                    if (IsChinese(t)) letters[c]++; // says as much as several letters
                    else if (!char.IsLetterOrDigit(t) && t != ' ' && char.GetUnicodeCategory(t) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)) symbols++;
                if (open[c]) continue;
                open[c] = true;
                cells++;
                if (isLower) cellsLower++;
                if (char.IsUpper(text[0])) cellsCapital++;
                if (isNumber) cellsNumber++;
            }
        }
        double all = Math.Max(1, pieces), whole = lines.Count;
        double[] average = new double[columns], widths = new double[columns];
        double narrowest = 9, texts = 0, figures = 0;
        for (var c = 0; c < columns; c++)
        {
            average[c] = letters[c] / Math.Max(1, count[c]);
            fill[c] /= Math.Max(1, count[c]);
            widths[c] = right[c] - left[c];
            if (c > 0) narrowest = Math.Min(narrowest, (left[c] - right[c - 1]) / size);
            if (count[c] >= 3 && average[c] > 26 && fill[c] > 0.72) texts++;
            if (numeric[c] * 5 > count[c] * 3) figures++;
        }
        double middle = widths.Average(), spread = Math.Sqrt(widths.Average(w => (w - middle) * (w - middle))) / Math.Max(1, middle);
        // Page numbers behind the titles of a table of contents.
        var last = lines.Where(l => l.Cells.ContainsKey(columns - 1)).Select(l => l.Cells[columns - 1].Text).ToList();
        var values = last.Where(t => t.Length is > 0 and < 5 && !t.AsSpan().ContainsAnyExceptInRange('0', '9')).Select(t => int.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var rising = values.Count >= 4 && values.Count >= 0.8 * last.Count ? (double)values.Zip(values.Skip(1), (a, b) => a <= b).Count(ok => ok) / (values.Count - 1) : 0;
        var head = lines[0].Cells.Values.All(c => !TableFinder.IsNumber(c.Text));
        return
        [
            Math.Min(1, columns / 8.0), columns == 2 ? 1 : 0, Math.Min(1, whole / 30), Math.Min(1, rows / 20.0), rows / whole, pieces / (whole * columns), several / whole, columns > 2 ? many / whole : several / whole, first / whole,
            Math.Min(1.5, average.Average() / 40), Math.Min(2, average.Max() / 40), Math.Min(1, average.Min() / 40), full / all, fill.Average(), fill.Min(), texts / columns, texts >= 2 ? 1 : 0,
            numbers / all, figures / columns, wordless / all, lower / all, capital / all, hyphens / all, stops / all, bold / whole, lines[0].IsBold && bold < whole ? 1 : 0, head ? 1 : 0,
            cellsLower / Math.Max(1.0, cells), cellsCapital / Math.Max(1.0, cells), cellsNumber / Math.Max(1.0, cells), rowsFirst / (double)rows, filledRows / (double)(rows * columns), cells / all,
            marks / whole, dots / whole, rising, Math.Min(3, narrowest), Math.Min(1.5, spread), wide.Count / all, Math.Min(2, wide.Longest / 60.0),
            ends / all, tiny / all, symbols / Math.Max(1, letters.Sum()),
            page.From < 0.06 ? 1 : 0, page.To > 0.94 ? 1 : 0, page.To - page.From,
        ];
    }
}

/// <summary>A small network: units that add up what they are shown and pass it on when it is over zero. Nothing but sums and products, so every machine says the same.</summary>
internal static class Network
{
    /// <param name="weights">For each unit: what each sign weighs, what is added, and what the unit weighs in the answer.</param>
    /// <param name="units">How many units there are.</param>
    /// <param name="signs">How many signs each is shown.</param>
    /// <param name="added">What is added to the answer.</param>
    /// <param name="seen">The signs.</param>
    public static double Answer(ReadOnlySpan<float> weights, int units, int signs, double added, double[] seen)
    {
        for (var unit = 0; unit < units; unit++)
        {
            var own = weights.Slice(unit * (signs + 2), signs + 2);
            double sum = own[signs];
            for (var i = 0; i < signs; i++) sum += own[i] * seen[i];
            if (sum > 0) added += sum * own[signs + 1];
        }
        return added;
    }
}
