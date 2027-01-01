using Skan.Reading;

namespace Skan.Pdf.Layout;

// Lines of an invoice, of a statement of account, of a list of creditors. What makes them a table is neither lines nor white lanes down the page but rows that hold several numbers, one of them an amount.
internal sealed partial class TableFinder
{
    /// <summary>White between two words that is more than a space, in heights of letters: in most fonts, and in those whose letters are all as wide as each other, where the space is as wide as they are.</summary>
    private const double Close = 0.42, CloseEven = 0.9;

    private const int MostFields = 40, MostAsides = 16;

    private const int LongestFigure = 60; // longer ones are no numbers for people, and would be read again at every step

    private readonly List<Rule> _fences = []; // the upright lines of the page
    private double _close = Close;

    /// <summary>A line of text and what stands in it, parted where the white is wide or stands beside a number.</summary>
    private sealed record Line(List<LayoutWord> Words, double Top, double Bottom, double Size, List<Piece> Fields)
    {
        public double Left => Words[0].Left;
        public double Right => Words[^1].Right;
        public int Numbers => Fields.Count(f => IsFigure(f.Words));
        public int Amounts => Fields.Count(f => IsAmount(f.Words));
        public bool IsBold => Words.TrueForAll(w => w.IsBold);

        /// <summary>Whether it has a number of several things, as a row of an invoice does.</summary>
        public bool IsEntry => Fields.Count is >= 3 and <= MostFields && Amounts is > 0 and var amounts && (Fields.Count >= 4 && Numbers >= 2 || amounts >= 2);
    }

    /// <summary>A table made of such rows, with the words of each row column by column.</summary>
    public sealed class Ledger
    {
        public required PlacedTable Table { get; init; }

        /// <summary>For each row with amounts, the words of the line that these stand in, by column.</summary>
        public required List<List<List<LayoutWord>>> Entries { get; init; }

        /// <summary>All words line by line, and which line the first row begins with.</summary>
        public required List<List<LayoutWord>> Lines { get; init; }
        public required int First { get; init; }

        /// <summary>Whether there are lines without amounts among the rows, and the white does not say whether they are rows of their own or go on in the one above.</summary>
        public required bool IsDoubtful { get; init; }

        /// <summary>Whether more rows in the same columns stand right above or below.</summary>
        public required bool IsPart { get; init; }
    }

    /// <summary>The tables of rows with amounts among the words of a page.</summary>
    public List<Ledger> Ledgers(PageDrawing page, Frame frame, List<LayoutWord> words) => Ledgers(page, frame, words, 0);

    private List<Ledger> Ledgers(PageDrawing page, Frame frame, List<LayoutWord> words, int depth)
    {
        var output = new List<Ledger>();
        if (TableModel.IsBlind || words.Count < 8 || !words.Exists(w => IsAmount(w.Text))) return output;
        var close = _close = IsEven(words) ? CloseEven : Close;
        var asides = 0;
        var lines = LineBuilder.Rows(words, context).ConvertAll(Lined);
        context.Work(words.Count * 2L);
        if (!lines.Exists(l => l.IsEntry)) return output;
        var rules = new List<Rule>();
        _fences.Clear();
        foreach (var rule in page.Rules)
        {
            var r = frame.In(new(rule.X0, rule.Y0, rule.X1, rule.Y1));
            if (r.Height < 1 && r.Width > 60 && rules.Count < MostRules) rules.Add(new(r.Left, r.Top, r.Right, r.Bottom));
            else if (r.Width < 1 && r.Height > 5 && _fences.Count < MostRules) _fences.Add(new(r.Left, r.Top, r.Right, r.Bottom));
        }
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].IsEntry) continue;
            List<int> entries = [i];
            for (var k = i + 1; k < lines.Count; k++)
            {
                context.Work(1 + Math.Min(lines[k].Fields.Count, MostFields));
                if (lines[k].Top - lines[k - 1].Bottom > 8 * lines[i].Size || lines[k].Words[0].Size > 1.3 * lines[i].Size || k - entries[^1] > 25) break;
                if (lines[k].IsEntry) if (Follows(lines[k], entries.TakeLast(6).Select(e => lines[e]))) entries.Add(k); else break;
                else if (IsSentence(lines[k], lines[i])) break;
            }
            if (Made(lines, entries, output.Count > 0 ? output[^1].Table.Bounds.Bottom : double.MinValue, rules, out var beside) is not { } ledger)
            {
                if (beside is { } text && depth < 2 && asides++ < MostAsides)
                {
                    // Once more without the text that stands beside the rows, and only as far down as nothing else stands under it: that may be the first column of more rows.
                    bool IsUnderText(LayoutWord w) => w.Middle >= text.Left && w.Middle <= text.Right;
                    var end = double.MaxValue;
                    for (var k = i; k <= entries[^1] && end == double.MaxValue; k++) if (lines[k].Top > text.Bottom && lines[k].Words.Exists(IsUnderText)) end = lines[k].Top;
                    double top = lines[i].Top, bottom = Math.Min(lines[entries[^1]].Bottom, end);
                    var others = words.FindAll(w => (w.Top + w.Bottom) / 2 is var middle && middle < end && !(IsUnderText(w) && middle >= text.Top && middle <= text.Bottom));
                    foreach (var more in Ledgers(page, frame, others, depth + 1))
                    {
                        if (more.Table.Bounds.Top > bottom || more.Table.Bounds.Bottom < top || output.Exists(o => o.Table.Bounds.Top < more.Table.Bounds.Bottom && o.Table.Bounds.Bottom > more.Table.Bounds.Top)) continue;
                        output.Add(more);
                        bottom = Math.Max(bottom, more.Table.Bounds.Bottom);
                    }
                    _close = close;
                    while (i + 1 < lines.Count && (lines[i + 1].Top + lines[i + 1].Bottom) / 2 < bottom) i++;
                    continue;
                }
                i = entries[^1];
                continue;
            }
            output.Add(ledger);
            while (i + 1 < lines.Count && (lines[i + 1].Top + lines[i + 1].Bottom) / 2 < ledger.Table.Bounds.Bottom) i++;
        }
        return output;
    }

    private Line Lined(List<LayoutWord> words)
    {
        words.Sort((a, b) => a.Left.CompareTo(b.Left));
        var size = words.Max(w => w.Size);
        return new(words, words.Min(w => w.Top), words.Max(w => w.Bottom), size, Fields(words));
    }

    /// <summary>Two numbers, or a number and a text, are two things already when the white between them is clearly more than a space.</summary>
    private List<Piece> Fields(List<LayoutWord> row)
    {
        var output = new List<Piece>();
        var from = 0;
        for (var i = 1; i <= row.Count; i++)
        {
            if (i < row.Count && !IsApart(row[i - 1], row[i], IsFigure(row[i - 1].Text) || IsFigure(row[i].Text) ? _close : 0.95)) continue;
            output.Add(new(0, row[from].Left, row[i - 1].Right, row.GetRange(from, i - from)));
            from = i;
        }
        return output;
    }

    /// <summary>Whether all letters of the page are as wide as each other. Fonts that were cut down to the letters in use often do not say so.</summary>
    private static bool IsEven(List<LayoutWord> words)
    {
        int count = 0, even = 0;
        foreach (var word in words)
        {
            if (word.Text.Length < 4 || word.Size <= 0) continue;
            count++;
            if (Math.Abs((word.Right - word.Left) / word.Text.Length / word.Size - 0.6) < 0.015) even++;
        }
        return count > 0 && even >= 0.9 * count;
    }

    /// <summary>"12,50", "1 200.00", "-5,0000": a number with two to four places after the mark, maybe with what it is counted in.</summary>
    private static bool IsAmount(ReadOnlySpan<char> text)
    {
        if (text.Length > LongestFigure) return false;
        text = text.Trim("-+\u2212()$€£ ");
        if (text.EndsWith("zł")) text = text[..^2].TrimEnd();
        var mark = text.LastIndexOfAny(',', '.');
        if (mark < 1 || text.Length - mark - 1 is < 2 or > 4 || text[(mark + 1)..].ContainsAnyExceptInRange('0', '9')) return false;
        if (text.Length - mark - 1 == 3 && text[..mark].IndexOfAny(",. \u00A0\u202F") < 0 && text[..mark] is not "0") return false; // "1,234" may be a whole number
        foreach (var c in text[..mark]) if (!char.IsAsciiDigit(c) && c is not ('.' or ',' or ' ' or '\u00A0' or '\u202F' or '\'' or '\u2019')) return false;
        return char.IsAsciiDigit(text[0]) && text[..mark].LastIndexOf(text[mark]) < 0; // no "31.12.2026"
    }

    private static bool IsAmount(List<LayoutWord> words)
    {
        if (words.Count == 1) return IsAmount(words[0].Text);
        if (words.Count > 6) return false;
        // "1 200,00", "PLN 12,50", "12,50 EUR"
        int from = 0, to = words.Count;
        if (IsUnit(words[0].Text)) from++; else if (IsUnit(words[^1].Text)) to--;
        return from < to && words.TrueForAll(w => w.Text.Length <= LongestFigure) && IsAmount(string.Concat(words.Skip(from).Take(to - from).Select(w => w.Text)));
    }

    private static bool IsUnit(string text) => text.Length <= 4 && !text.AsSpan().ContainsAnyInRange('0', '9') && (char.IsLetter(text[0]) || text is "%" or "$" or "€" or "£" or "m²" or "m³");

    /// <summary>A number, a date, or a number with what it is counted in: "20 Stk", "19 %".</summary>
    private static bool IsFigure(List<LayoutWord> words) => words.Count <= 6 && IsFigure(words[0].Text) && words.Skip(1).All(w => IsFigure(w.Text) || ReferenceEquals(w, words[^1]) && IsUnit(w.Text)) || words.Count > 1 && IsAmount(words);

    private static bool IsFigure(string text) => text.Length <= LongestFigure && IsNumber(text.Replace('\u2013', '-'));

    /// <summary>Whether a row has its amounts under those of the rows before it. One of these may have nothing in a column.</summary>
    private static bool Follows(Line line, IEnumerable<Line> before)
    {
        var above = before.SelectMany(l => l.Fields.Where(f => IsAmount(f.Words))).ToList();
        var amounts = line.Fields.FindAll(f => IsAmount(f.Words));
        return amounts.Count(a => above.Exists(f => IsUnder(f, a, 0.4 * line.Size))) * 2 >= amounts.Count;
    }

    private static bool IsUnder(Piece above, Piece below, double near) =>
        Math.Abs(above.Right - below.Right) < near || Math.Abs(above.Left - below.Left) < near || Math.Abs(above.Left + above.Right - below.Left - below.Right) < 2 * near;

    /// <summary>One text over most of the table, which no cell holds.</summary>
    private static bool IsSentence(Line line, Line entry) => line.Fields.Count <= 2 && line.Fields.Exists(f => f.Words.Count > 5 && f.Right - f.Left > 0.62 * (entry.Right - entry.Left));

    private Ledger? Made(List<Line> lines, List<int> entries, double over, List<Rule> rules, out Bounds? beside)
    {
        beside = null;
        var size = lines[entries[0]].Size;
        var rows = entries.ConvertAll(e => lines[e]);
        double left = rows.Min(r => r.Left), right = rows.Max(r => r.Right);
        context.Work(rules.Count / 8);
        rules = rules.FindAll(r => Math.Min(r.X1, right) - Math.Max(r.X0, left) > 0.5 * (right - left));
        context.Work((entries[^1] - entries[0] + 40L) * (4 + rules.Count / 8) + rows.Count * 8L);
        for (var k = Math.Max(0, entries[0] - 7); k < Math.Min(lines.Count, entries[^1] + 32); k++) context.Work(lines[k].Words.Count * 2L); // each word is held against every column
        bool IsRuled(double from, double to) => rules.Exists(r => r.Y0 > from - 1 && r.Y0 < to + 1);

        // Where the columns are. Mostly white lanes go down between them; where each row was set for itself, the first thing of a row goes with the first of the others, the second with the second.
        var columns = Columns(rows);
        var isLoose = rows.Count(r => IsMixed(r, columns)) * 3 >= rows.Count;
        var places = new List<List<(double Left, double Right)>>();
        if (isLoose)
        {
            var most = rows.MaxBy(r => r.Fields.Count)!;
            columns = most.Fields.ConvertAll(f => (f.Left, f.Right));
            context.Work((long)rows.Count * columns.Count * columns.Count);
            foreach (var row in rows) places.Add(ReferenceEquals(row, most) ? columns : Paired(row, most));
        }
        else foreach (var _ in rows) places.Add(columns);
        if (columns.Count is < 3 or > MostFields) return null;

        // The headings: a few lines close together above the first row, without amounts.
        var head = entries[0];
        while (head > 0 && entries[0] - head < 6)
        {
            var (line, below) = (lines[head - 1], lines[head]);
            if (line.Top < over || line.Amounts > 0 || below.Top - line.Bottom > (head == entries[0] ? 2.6 : 0.75) * size) break;
            if ((line.Left < left - 4 * size || line.Right > right + 4 * size) && line.Fields.Count(f => columns.Exists(c => c.Left < f.Right && c.Right > f.Left)) < 3) break;
            if (head < entries[0] && (IsRuled(line.Bottom, below.Top) || line.IsBold != below.IsBold)) break;
            if (line.Fields.Exists(f => f.Words.Count > 3 && columns.Count(c => c.Left < f.Right - 1 && c.Right > f.Left + 1) > 2)) break;
            head--;
        }
        var titles = lines.GetRange(head, entries[0] - head);
        if (!titles.Exists(t => t.Fields.Count > 1) || titles.Sum(t => t.Words.Count) < (columns.Count + 1) / 2) titles.Clear();
        // One row alone is the last of a table that began on the page before.
        if (titles.Count == 0 && entries.Count < 2 && (entries[0] > 6 || rows[0].Fields.Count < 5 || rows[0].Amounts < 2)) return null;
        if (!isLoose) Empty(columns, titles);

        // How near to each other the lines of one cell stand.
        var near = double.MaxValue;
        for (var k = entries[0] + 1; k <= entries[^1]; k++) near = Math.Min(near, lines[k].Top - lines[k - 1].Bottom);
        bool IsNew(int k) => lines[k].Top - lines[k - 1].Bottom > near + 0.2 * size || IsRuled(lines[k - 1].Bottom, lines[k].Top);

        // Each line goes to a row: those between two rows with amounts to the one they stand nearer to, or to the upper one.
        var output = new List<(List<Line> Lines, int Entry)>();
        var (outer, hasMore) = (double.MaxValue, false);
        if (titles.Count > 0) output.Add((titles, -1));
        for (var i = 0; i < entries.Count; i++)
        {
            var end = i + 1 < entries.Count ? entries[i + 1] : Last(lines, entries, rows, places[i], IsRuled);
            var cut = end;
            if (i + 1 < entries.Count && end - entries[i] > 1) (cut, hasMore) = (Parting(lines, entries[i], end, IsRuled), true);
            if (i + 1 < entries.Count && !IsRuled(lines[cut - 1].Bottom, lines[cut].Top)) outer = Math.Min(outer, lines[cut].Top - lines[cut - 1].Bottom);
            if (output.Count > 0 && output[^1].Entry == i) output[^1].Lines.Add(rows[i]); else output.Add(([rows[i]], i));
            for (var k = entries[i] + 1; k < cut; k++)
                if (IsOwn(lines[k], places[i], rows[i], size, IsNew(k))) output.Add(([lines[k]], i)); else output[^1].Lines.Add(lines[k]);
            if (cut < end) output.Add((lines.GetRange(cut, end - cut), i + 1));
        }

        var cells = new List<GridCell>();
        var words = entries.Select((_, i) =>
        {
            var inside = places[i].ConvertAll(_ => new List<LayoutWord>());
            foreach (var field in rows[i].Fields) Put(field, places[i], inside);
            return inside;
        }).ToList();
        for (var r = 0; r < output.Count; r++)
        {
            var (own, entry) = output[r];
            var place = entry < 0 ? columns : places[entry];
            var inside = place.ConvertAll(_ => new List<LayoutWord>());
            foreach (var line in own) foreach (var field in line.Fields) Put(field, place, inside);
            double top = own.Min(l => l.Top), bottom = r + 1 < output.Count ? output[r + 1].Lines.Min(l => l.Top) : own.Max(l => l.Bottom);
            for (var c = 0; c < place.Count; c++)
                cells.Add(new(r, c, 1, 1, inside[c], isLoose ? inside[c].Count == 0 ? new(place[c].Left, top, place[c].Right, bottom) : Around(inside[c])
                    : new(c == 0 ? Math.Min(left, place[0].Left) : place[c].Left, top, c + 1 < place.Count ? place[c + 1].Left : Math.Max(right, place[c].Right), bottom)));
        }
        context.Work(cells.Count * 2L);
        var all = output.SelectMany(o => o.Lines).ToList();
        var first = entries[0] - titles.Count;
        var last = first + all.Count - 1;
        beside = GoesOn(lines, first, last, columns[0], double.MinValue, columns[1].Left) ?? GoesOn(lines, first, last, columns[^1], columns[^2].Right, double.MaxValue);
        if (beside is not null) return null;
        bool IsRow(int at, int step)
        {
            if (at + step < 0 || at + step >= lines.Count) return false;
            var (line, edge) = (lines[at + step], lines[at]);
            return Math.Max(line.Top - edge.Bottom, edge.Top - line.Bottom) < 1.2 * size && line.Fields.Count(f => columns.Count(c => c.Left < f.Right - 1 && c.Right > f.Left + 1) == 1) is var count && count > 2 && count * 2 >= columns.Count;
        }
        var bounds = new Bounds(all.Min(l => l.Left), all.Min(l => l.Top), all.Max(l => l.Right), all.Max(l => l.Bottom));
        return Finished(cells, output.Count, columns.Count, bounds, titles.Count > 0 ? 1 : 0) is not { } table ? null
            : new() { Table = table, Entries = words, Lines = all.ConvertAll(l => l.Words), First = titles.Count, IsPart = IsRow(first, -1) || IsRow(last, 1), IsDoubtful = hasMore && (outer < near + 0.15 * size || all.Exists(l => !l.IsEntry && l.Top > rows[0].Top && l.Fields.Count > 3)) };
    }

    /// <summary>The text that the first or the last column is a part of, when it is a column of the page: then it goes on over the table or under it, line by line.</summary>
    private Bounds? GoesOn(List<Line> lines, int first, int last, (double Left, double Right) column, double left, double right)
    {
        return (Near(first, -1) ?? Near(last, 1)) is { } at ? Run(at) : null;

        // As far up and down as no more than a line is missing.
        Bounds Run(int at)
        {
            var (top, bottom) = (lines[at].Top, lines[at].Bottom);
            for (var k = at - 1; k >= 0 && top - lines[k].Bottom < 2 * lines[at].Size; k--) if (IsIn(lines[k])) top = Math.Min(top, lines[k].Top);
            for (var k = at + 1; k < lines.Count && lines[k].Top - bottom < 2 * lines[at].Size; k++) if (IsIn(lines[k])) bottom = Math.Max(bottom, lines[k].Bottom);
            return new(column.Left, top, column.Right, bottom);
        }

        bool IsIn(Line line)
        {
            context.Work(1 + line.Words.Count); // a column may be as long as the page, and is gone through for every table beside it
            return line.Words.Exists(w => w.Middle >= column.Left && w.Middle <= column.Right);
        }

        // Lines of the two columns of a page seldom stand at one height, so the next one may be a few lines away.
        int? Near(int edge, int step)
        {
            List<LayoutWord>? here = null, there = null;
            var at = edge;
            for (var k = edge; k >= first && k <= last && here is null; k -= step) if (In(lines[k]) is { Count: > 0 } words) (here, at) = (words, k);
            for (var k = edge + step; k >= 0 && k < lines.Count && Math.Abs(k - edge) < 4 && there is null; k += step) if (In(lines[k]) is { Count: > 0 } words) there = words;
            if (here is not { Count: > 2 } || there is not { Count: > 2 }) return null;
            var gap = step < 0 ? here.Min(w => w.Top) - there.Max(w => w.Bottom) : there.Min(w => w.Top) - here.Max(w => w.Bottom);
            return gap < 0.5 * here[0].Size ? at : null;
        }

        // A note under a table begins in the first column and goes on into the others.
        List<LayoutWord> In(Line line) =>
            line.Fields.Exists(f => f.Left < column.Right && f.Right > column.Left && (f.Left < left || f.Right > right)) ? []
            : line.Words.FindAll(w => w.Middle > column.Left && w.Middle < column.Right);
    }

    private static Bounds Around(List<LayoutWord> words) => words.Select(w => w.Bounds).Aggregate((a, b) => a.Union(b));

    /// <summary>What stands between the white lanes that go down through all the rows.</summary>
    private List<(double Left, double Right)> Columns(List<Line> rows)
    {
        // In one or two rows a wide space inside a text would look like a lane.
        var spans = (rows.Count > 2 ? rows.SelectMany(r => r.Words).Select(w => (w.Left, w.Right)) : rows.SelectMany(r => r.Fields).Select(f => (f.Left, f.Right))).ToList();
        spans.Sort();
        var least = (rows[0].Words.TrueForAll(w => w.IsMono) ? CloseEven : _close) * rows[0].Size;
        var output = new List<(double Left, double Right)>();
        foreach (var (l, r) in spans)
            if (output.Count > 0 && l - output[^1].Right < least) output[^1] = (output[^1].Left, Math.Max(output[^1].Right, r)); else output.Add((l, r));
        return output;
    }

    /// <summary>Whether two things of a row stand in one column.</summary>
    private static bool IsMixed(Line row, List<(double Left, double Right)> columns)
    {
        for (int i = 1, at = 0; i < row.Fields.Count; i++)
        {
            while (at < columns.Count && columns[at].Right < row.Fields[i - 1].Right - 0.01) at++;
            if (at < columns.Count && columns[at].Right > row.Fields[i].Left + 0.01) return true;
        }
        return false;
    }

    /// <summary>The columns of a row that was set for itself: its things in their order, each with the thing of the other row that it stands nearest to.</summary>
    private static List<(double Left, double Right)> Paired(Line row, Line most)
    {
        int n = row.Fields.Count, m = most.Fields.Count;
        var cost = new double[n + 1, m + 1];
        for (var i = 1; i <= n; i++)
            for (var k = 0; k <= m; k++)
                cost[i, k] = k < i ? double.MaxValue : Math.Min(cost[i, k - 1], cost[i - 1, k - 1] + Distance(row.Fields[i - 1], most.Fields[k - 1]));
        var output = most.Fields.ConvertAll(f => (f.Left, f.Right));
        var own = new bool[m];
        for (int i = n, k = m; i > 0; k--)
        {
            if (k > i && cost[i, k] == cost[i, k - 1]) continue;
            output[k - 1] = (row.Fields[i - 1].Left, row.Fields[i - 1].Right);
            own[k - 1] = true;
            i--;
        }
        // A column that this row has nothing in ends where those beside it begin, or it would take what is theirs.
        for (var k = 0; k < m; k++)
        {
            if (own[k]) continue;
            int before = Array.LastIndexOf(own, true, k), after = Array.IndexOf(own, true, k);
            var left = before < 0 ? output[k].Left : Math.Max(output[k].Left, output[before].Right);
            output[k] = (left, Math.Max(left, after < 0 ? output[k].Right : Math.Min(output[k].Right, output[after].Left)));
        }
        return output;

        static double Distance(Piece a, Piece b) =>
            Math.Min(Math.Min(Math.Abs(a.Left - b.Left), Math.Abs(a.Right - b.Right)), Math.Abs(a.Left + a.Right - b.Left - b.Right) / 2) + (IsFigure(a.Words) == IsFigure(b.Words) ? 0 : 3 * a.Words[0].Size);
    }

    /// <summary>A heading over nothing is a column that no row has anything in.</summary>
    private void Empty(List<(double Left, double Right)> columns, List<Line> titles)
    {
        foreach (var field in titles.SelectMany(t => t.Fields))
        {
            var near = _close * field.Words[0].Size;
            if (columns.Count < MostFields && !columns.Exists(c => c.Left < field.Right + near && c.Right > field.Left - near)) columns.Insert(columns.Count(c => c.Left < field.Left), (field.Left, field.Right));
        }
    }

    /// <summary>The first of the lines between two rows that belongs to the lower one.</summary>
    private static int Parting(List<Line> lines, int from, int to, Func<double, double, bool> isRuled)
    {
        var (widest, least, at) = (double.MinValue, double.MaxValue, to);
        for (var k = from + 1; k <= to; k++)
        {
            if (isRuled(lines[k - 1].Bottom, lines[k].Top)) return k;
            var gap = lines[k].Top - lines[k - 1].Bottom;
            if (gap >= widest) (widest, at) = (gap, k);
            least = Math.Min(least, gap);
        }
        return widest - least > 0.15 * lines[from].Size ? at : to;
    }

    /// <summary>Whether a line without the numbers of a row is one all the same: a sum under its column, or something in the first column after more white than lines of one cell have between them.</summary>
    private static bool IsOwn(Line line, List<(double Left, double Right)> columns, Line entry, double size, bool isNew)
    {
        if (line.Fields.Count < 2) return false;
        // Numbers under numbers, unless they end a date that was broken: "2026-04-" and "05".
        if (line.Fields.Count(f => IsFigure(f.Words) && entry.Fields.Exists(e => IsFigure(e.Words) && e.Left < f.Right && e.Right > f.Left && e.Words[^1].Text[^1] is not ('-' or '/' or '.'))) > 1) return true;
        if (isNew && line.Fields[0].Left < columns[0].Right && entry.Fields[0].Left < columns[0].Right && line.Fields[1].Left > columns[0].Right) return true;
        return IsAmount(line.Fields[^1].Words) && entry.Fields.Exists(f => IsAmount(f.Words) && Math.Abs(f.Right - line.Fields[^1].Right) < 0.3 * size);
    }

    /// <summary>The line after the last one that belongs to the last row: what goes on in its cells, and sums close under it.</summary>
    private static int Last(List<Line> lines, List<int> entries, List<Line> rows, List<(double Left, double Right)> columns, Func<double, double, bool> isRuled)
    {
        var size = rows[0].Size;
        // How far lines of one cell stand from each other, and rows.
        double inner = 0, outer = double.MaxValue;
        for (var i = 1; i < entries.Count; i++)
        {
            outer = Math.Min(outer, lines[entries[i]].Top - lines[entries[i] - 1].Bottom);
            for (var k = entries[i - 1] + 1; k < entries[i]; k++) inner = Math.Max(inner, lines[k].Top - lines[k - 1].Bottom);
        }
        if (inner == 0 || inner > 1.5 * size) inner = 0.45 * size;
        if (outer > 2 * size) outer = 2 * size;
        var end = entries[^1] + 1;
        for (; end < lines.Count && end - entries[^1] < 30; end++)
        {
            var (line, above) = (lines[end], lines[end - 1]);
            var gap = line.Top - above.Bottom;
            if (line.Words[0].Size > 1.15 * size || gap > 2 * size) break;
            if (IsOwn(line, columns, rows[^1], size, false) && IsAmount(line.Fields[^1].Words) && gap < 1.3 * outer + 1) continue;
            if (gap > inner + 0.1 * size || isRuled(above.Bottom, line.Top)) break;
            // One text that begins under that of a later column may go on under those beside it, which have nothing more to say.
            var isLong = line.Fields.Count == 1 && line.Right < columns[^1].Right + size && columns.Skip(1).Any(c => line.Left > c.Left - 0.3 * size && line.Left < c.Left + 2 * size);
            if (!isLong && line.Fields.Exists(f => columns.Count(c => c.Left < f.Right - 1 && c.Right > f.Left + 1) is var count && (count > 1 || count == 0 && (f.Right < columns[0].Left || f.Left > columns[^1].Right)))) break;
            // A text under the first column alone is the next paragraph, unless the first column holds the texts.
            if (line.Fields.TrueForAll(f => f.Left < columns[0].Right) && (IsNumber(rows[^1].Fields[0].Words[0].Text) || gap > 0.9 * outer)) break;
        }
        return end;
    }

    /// <summary>Puts a piece of a line into its column, or parts it where its words stand in several.</summary>
    private void Put(Piece field, List<(double Left, double Right)> columns, List<List<LayoutWord>> cells)
    {
        var from = 0;
        for (var i = 1; i <= field.Words.Count; i++)
        {
            if (i < field.Words.Count && (!IsApart(field.Words[i - 1], field.Words[i], _close) || At(field.Words[i - 1].Left, field.Words[i - 1].Right) == At(field.Words[i].Left, field.Words[i].Right))) continue;
            var part = field.Words.GetRange(from, i - from);
            // A text that reaches over several columns belongs to the one it begins in.
            bool IsOver((double Left, double Right) c) => c.Right > c.Left && c.Left < part[^1].Right - 1 && c.Right > part[0].Left + 1;
            int first = columns.FindIndex(IsOver), last = columns.FindLastIndex(IsOver);
            cells[first >= 0 && last > first && part.Count > 3 ? first : At(part[0].Left, part[^1].Right)].AddRange(part);
            from = i;
        }

        int At(double left, double right)
        {
            var (best, most) = (0, double.MinValue);
            for (var c = 0; c < columns.Count; c++)
                if (Math.Min(right, columns[c].Right) - Math.Max(left, columns[c].Left) is var shared && shared > most) (best, most) = (c, shared);
            return best;
        }
    }

    /// <summary>Puts such tables in the place of those that tore them or ran their columns together.</summary>
    /// <param name="ledgers">What was found among the words before the other tables were.</param>
    /// <param name="tables">The tables that lines show.</param>
    /// <param name="words">The words that are in no table.</param>
    public void Settle(List<Ledger> ledgers, List<PlacedTable> tables, List<LayoutWord> words)
    {
        // Which tables of the lines each of them shares words with, and which of these must go.
        var gone = new HashSet<PlacedTable>(ReferenceEqualityComparer.Instance);
        var over = new List<(Ledger Ledger, List<PlacedTable> Tables, PlacedTable? Right)>();
        foreach (var ledger in ledgers)
        {
            var own = new HashSet<LayoutWord>(ledger.Table.Words, ReferenceEqualityComparer.Instance);
            context.Work(own.Count + tables.Sum(t => t.Words.Count));
            var shared = tables.FindAll(t => t.Words.Exists(own.Contains));
            if (shared.Count == 0 && (ledger.IsPart || ledger.IsDoubtful && Grid(ledger.Lines, [], false) is { } learned && Fits(learned, ledger))) continue;
            var right = shared.Find(IsFenced) ?? shared.Find(t => Fits(t, ledger));
            over.Add((ledger, shared, right));
            if (right is null) gone.UnionWith(shared);
        }
        // A table that is right for one of them and wrong for another goes as well, and both take its place.
        for (var hasChanged = true; hasChanged;)
        {
            hasChanged = false;
            for (var i = 0; i < over.Count; i++)
            {
                if (over[i].Right is not { } right || !gone.Contains(right)) continue;
                over[i] = over[i] with { Right = null };
                gone.UnionWith(over[i].Tables);
                hasChanged = true;
            }
        }
        foreach (var table in tables) if (gone.Contains(table)) words.AddRange(table.Words);
        tables.RemoveAll(gone.Contains);
        foreach (var (ledger, _, right) in over)
        {
            if (right is not null) continue;
            tables.Add(ledger.Table);
            Remove(words, ledger.Table.Words);
        }
    }

    /// <summary>Whether lines down stand between the columns of a table: they know better.</summary>
    private bool IsFenced(PlacedTable table)
    {
        var b = table.Bounds;
        var inside = _fences.Where(r => r.X0 > b.Left + 4 && r.X0 < b.Right - 4 && Math.Min(r.Y1, b.Bottom) - Math.Max(r.Y0, b.Top) > 3).Select(r => Math.Round(r.X0)).Distinct().Count();
        return inside > 0 && inside * 2 >= table.Columns - 1;
    }

    /// <summary>Whether a table holds every row by itself and every thing of it in a cell of its own. What stands beside the table does not count: it is another column of the page.</summary>
    private bool Fits(PlacedTable table, Ledger ledger)
    {
        context.Work((long)ledger.Entries.Count * table.Columns * 4 + table.Words.Count);
        var (b, there) = (table.Bounds, new HashSet<LayoutWord>(table.Words, ReferenceEqualityComparer.Instance));
        bool IsBeside(LayoutWord w) => w.Middle < b.Left || w.Middle > b.Right;
        if (ledger.Lines.Skip(ledger.First).Any(l => l.Exists(w => !there.Contains(w) && !IsBeside(w)))) return false;
        var rows = table.Cells.Where(c => c.Bounds is not null).GroupBy(c => c.Row).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        var at = -1;
        foreach (var entry in ledger.Entries)
        {
            // Rows go down the page in both, so each is looked for under the one before.
            TableCell? last = null;
            var (count, from) = (0, at + 1);
            foreach (var cell in entry)
            {
                if (cell.Count == 0 || IsBeside(cell[0])) continue;
                var word = cell[0];
                double x = word.Middle, y = (word.Top + word.Bottom) / 2;
                bool IsHome(TableCell c) => c.Bounds is { } o && x >= o.Left && x <= o.Right && y >= o.Top && y <= o.Bottom;
                if (count == 0 && (at = rows.FindIndex(from, r => r.Exists(IsHome))) < 0) return false;
                if (rows[at].Find(IsHome) is not { } home || ReferenceEquals(home, last)) return false;
                last = home;
                count++;
            }
            if (count < 3) return false;
        }
        return true;
    }
}
