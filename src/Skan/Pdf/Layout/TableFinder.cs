using System.Globalization;
using Skan.Reading;

namespace Skan.Pdf.Layout;

/// <summary>A table with its place on the page.</summary>
internal sealed record PlacedTable(Bounds Bounds, int Rows, int Columns, List<TableCell> Cells, int HeaderRows, List<LayoutWord> Words)
{
    /// <summary>The tags it was made from, and which of their rows it begins and ends with.</summary>
    public (TagTable Table, int First, int Last)? Source { get; init; }

    public Table ToTable(int page) => new(Rows, Columns, Cells) { Page = page, Bounds = Bounds, HeaderRows = HeaderRows };
}

/// <summary>Finds tables: first those with lines around their cells, then those with lines only between rows, then those with no lines, whose words stand in columns.</summary>
internal sealed partial class TableFinder(ReadContext context)
{
    private const double Near = 3;
    private const int MostRules = 6_000, MostCells = 40_000, MostLanes = 200;

    private readonly List<Bounds> _grounds = []; // of the cells that are painted row by row
    private bool _isPainted; // a grid was turned down because painted rows go on over or under it
    private List<Tag?> _marks = []; // what the tags say of each mark of the page
    private readonly List<Rule> _uprights = []; // the upright lines of the page, as they were drawn

    /// <summary>Where the first and the last text of the page stand.</summary>
    public (double Top, double Bottom) Text { get; set; }

    /// <summary>The tables that lines show. Their words are taken out of <paramref name="words"/>.</summary>
    public List<PlacedTable> Ruled(PageDrawing page, Frame frame, List<LayoutWord> words)
    {
        var tables = new List<PlacedTable>();
        if (TableModel.IsBlind) return tables;
        List<Rule> across = [], down = [];
        foreach (var rule in page.Rules)
        {
            var r = frame.In(new(rule.X0, rule.Y0, rule.X1, rule.Y1));
            if (r.Height < 1 && r.Width > 8) across.Add(new(r.Left, r.Top, r.Right, r.Bottom));
            else if (r.Width < 1 && r.Height > 5) down.Add(new(r.Left, r.Top, r.Right, r.Bottom));
        }
        across.AddRange(Dotted(page, frame, words));
        var written = WrittenLines(words);
        across.AddRange(written.Select(w => w.Line));
        if (written.Count > 0) Remove(words, written.SelectMany(w => w.Words));
        var bands = new List<Rule>();
        var sides = new List<Rule>();
        var painted = new List<Bounds>();
        foreach (var fill in page.Fills)
        {
            var f = frame.In(fill.Bounds);
            if (fill.Shape is null && fill.Colour is not (< 0 or >= 0xFCFCFC) && f.Width >= 10 && f.Height >= 6 && f.Width * f.Height <= 0.5 * page.Width * page.Height) painted.Add(f);
        }
        _grounds.Clear();
        _isPainted = false;
        foreach (var (f, isRow) in Rows(painted))
        {
            if (isRow) _grounds.Add(f);
            if (isRow || f.Width > 40 && f.Height < 80) bands.AddRange(new Rule(f.Left, f.Top, f.Right, f.Top), new Rule(f.Left, f.Bottom, f.Right, f.Bottom));
            sides.AddRange(new Rule(f.Left, f.Top, f.Left, f.Bottom), new Rule(f.Right, f.Top, f.Right, f.Bottom));
        }
        if (across.Count is >= 6 and <= MostRules) Apart(across, words, tables);
        if (across.Count + down.Count <= MostRules)
        {
            var seams = Seams(across, down, words);
            if (seams.Count == 0 || across.Count + down.Count + seams.Count > MostRules || !Lattice(across, [.. down, .. seams], words, tables, 0.2)) Lattice(across, down, words, tables, 0.2);
        }
        // Its lines take in only a part of a table whose cells are painted.
        if (_isPainted && bands.Count is > 3 and < 2_000) Lattice([.. across, .. bands], [.. down, .. sides], words, tables, 0.6);
        if (across.Count + bands.Count is > 1 and < MostRules) Open([.. across, .. bands], down, words, tables);
        // Cells that are only painted. The bars of a chart are painted too, but hold little.
        if (tables.Count == 0 && bands.Count is > 3 and < 2_000) Lattice([.. across, .. bands], [.. down, .. sides], words, tables, 0.6);
        Stack(tables);
        // Points that part no rows are text like any other.
        foreach (var (line, points) in written) if (!tables.Exists(t => line.X0 > t.Bounds.Left - Near && line.X1 < t.Bounds.Right + Near && line.Y0 > t.Bounds.Top - Near && line.Y0 < t.Bounds.Bottom + 12)) words.AddRange(points);
        return tables;
    }

    /// <summary>Tables written with bars: "Code | Price | Year". Rows that follow each other have the same number of them.</summary>
    public List<PlacedTable> Barred(List<LayoutWord> words)
    {
        var output = new List<PlacedTable>();
        var used = new HashSet<LayoutWord>(ReferenceEqualityComparer.Instance);
        if (TableModel.IsBlind || words.Count(IsBar) is < 4 or > MostRules) return output;
        var rows = LineBuilder.Rows(words, context);
        for (int from = 0, to; from < rows.Count; from = to)
        {
            to = from + 1;
            var bars = rows[from].Count(IsBar);
            if (bars < 2) continue;
            var found = new List<List<LayoutWord>> { rows[from] };
            var drawn = new List<LayoutWord>(); // "-----+-----" between the rows
            var line = new List<LayoutWord>(); // the same, when it is not known yet whether another row follows
            for (; to < rows.Count && rows[to][0].Base - rows[to - 1][0].Base < 3 * rows[to][0].Size; to++)
                if (rows[to].TrueForAll(w => w.Text.Length > 2 && w.Text.AsSpan().IndexOfAnyExcept("-=_+|:") < 0)) line.AddRange(rows[to]);
                else if (rows[to].Count(IsBar) == bars && Math.Abs(rows[to][0].Left - rows[from][0].Left) < 8 * rows[to][0].Size) // a row that stands elsewhere is not under these headings
                {
                    found.Add(rows[to]);
                    drawn.AddRange(line);
                    line.Clear();
                }
                else break;
            if (found.Count < 2) continue;
            // Bars around the whole row part nothing.
            var before = found.TrueForAll(r => IsBar(r[0])) ? 1 : 0;
            var columns = bars + 1 - before - (found.TrueForAll(r => IsBar(r[^1])) ? 1 : 0);
            if (columns < 3 || columns > MostLanes || Cut(found, before, columns) is not { } cells) continue;
            var box = found[0][0].Bounds;
            foreach (var row in found) foreach (var word in row) box = box.Union(word.Bounds);
            if (Finished(cells, found.Count, columns, box, 0) is not { } table) continue;
            // The one that closes the table has the marks of its columns; a line to sign on has none.
            if (line.Exists(w => w.Text.AsSpan().ContainsAny('+', '|')) && line.TrueForAll(w => w.Left > box.Left - w.Size && w.Left < box.Right)) drawn.AddRange(line);
            output.Add(table);
            foreach (var row in found) used.UnionWith(row);
            used.UnionWith(drawn);
        }
        if (used.Count > 0) words.RemoveAll(used.Contains);
        return output;

        static bool IsBar(LayoutWord word) => word.Angle == 0 && word.Text is "|" or "│" or "┃" or "¦";

        static List<GridCell>? Cut(List<List<LayoutWord>> rows, int before, int columns)
        {
            var cells = new List<GridCell>();
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                double top = row.Min(w => w.Top), bottom = row.Max(w => w.Bottom);
                var at = before;
                for (var c = 0; c < columns; c++, at++)
                {
                    var start = at;
                    while (at < row.Count && !IsBar(row[at])) at++;
                    var inside = row.GetRange(start, at - start);
                    // A wide gap is that between two columns of a page, and a sign alone is mathematics.
                    for (var k = 1; k < inside.Count; k++) if (inside[k].Left - inside[k - 1].Right > 4 * inside[k].Size) return null;
                    if (i == 0 && !inside.Exists(w => w.Text.Any(char.IsLetterOrDigit))) return null;
                    if (inside.Exists(w => w.Text is "=" or "<" or ">" or "≤" or "≥")) return null;
                    double left = start > 0 ? row[start - 1].Right : row[0].Left, right = at < row.Count ? row[at].Left : row[^1].Right;
                    cells.Add(new(i, c, 1, 1, inside, new(left, top, Math.Max(left, right), bottom)));
                }
            }
            return cells;
        }
    }

    /// <summary>Lines made of painted points.</summary>
    private List<Rule> Dotted(PageDrawing page, Frame frame, List<LayoutWord> words)
    {
        var output = new List<Rule>();
        if (page.Dots.Count < 10) return output;
        context.Work(page.Dots.Count);
        var dots = page.Dots.ConvertAll(d => frame.In(new(d.X0, d.Y0, d.X1, d.Y1)));
        dots.Sort((a, b) => Math.Round(a.Top) != Math.Round(b.Top) ? Math.Round(a.Top).CompareTo(Math.Round(b.Top)) : a.Left.CompareTo(b.Left));
        for (int from = 0, to; from < dots.Count; from = to)
        {
            for (to = from + 1; to < dots.Count && Math.Abs(dots[to].Top - dots[to - 1].Top) < 1 && dots[to].Left - dots[to - 1].Right is > -1 and < 4; to++) { }
            var line = new Rule(dots[from].Left, dots[from].Top, dots[to - 1].Right, dots[from].Top);
            if (to - from >= 10 && line.X1 - line.X0 > 30 && output.Count < MostRules && !Leads(line, words)) output.Add(line);
        }
        return output;
    }

    /// <summary>Lines written with full stops, and the words that they are made of.</summary>
    private List<(Rule Line, List<LayoutWord> Words)> WrittenLines(List<LayoutWord> words)
    {
        var output = new List<(Rule Line, List<LayoutWord> Words)>();
        foreach (var word in words.Where(w => w.Angle == 0 && w.Text.Length >= 10 && IsPoints(w)).OrderBy(w => Math.Round(w.Base)).ThenBy(w => w.Left).Take(MostRules))
            if (output.Count > 0 && output[^1] is var (line, points) && Math.Abs(line.Y0 - word.Base) < 1 && word.Left > line.X0 && word.Left < line.X1 + 100)
            {
                points.Add(word);
                output[^1] = (line with { X1 = Math.Max(line.X1, word.Right) }, points);
            }
            else output.Add((new(word.Left, word.Base, word.Right, word.Base), [word]));
        output.RemoveAll(o => Leads(o.Line, words));
        if (output.Count == 0) return output;
        // It parts rows only when texts of several columns stand over or under it. Under one text or none it is a place to fill in.
        var rows = LineBuilder.Rows(words.FindAll(w => !IsPoints(w)), context);
        var heights = rows.ConvertAll(r => r[0].Base);
        output.RemoveAll(o => Upper(heights, o.Line.Y0 + 1) is var below && !Strokes(o.Words).Exists(s => HasColumns(below - 1, s) || HasColumns(below, s)));
        return output;

        // Two places side by side are not one line.
        static List<Rule> Strokes(List<LayoutWord> points)
        {
            var strokes = new List<Rule>();
            foreach (var p in points)
                if (strokes.Count > 0 && strokes[^1] is var s && p.Left - s.X1 < 1.1 * p.Size) strokes[^1] = s with { X1 = Math.Max(s.X1, p.Right) };
                else strokes.Add(new(p.Left, p.Base, p.Right, p.Base));
            return strokes;
        }

        bool HasColumns(int row, Rule line)
        {
            if (row < 0 || row >= rows.Count || Math.Abs(rows[row][0].Base - line.Y0) > 3.5 * rows[row][0].Size) return false;
            context.Work(1 + rows[row].Count / 4);
            var inside = rows[row].FindAll(w => w.Middle > line.X0 - 5 && w.Middle < line.X1 + 5);
            return inside.Count > 1 && !IsSingle(inside, 1.1);
        }
    }

    private static bool IsPoints(LayoutWord word) => word.Text.AsSpan().IndexOfAnyExcept('.', '…', '·') < 0;

    /// <summary>Whether a line of points leads from one word to another, as in a table of contents.</summary>
    private bool Leads(Rule line, List<LayoutWord> words)
    {
        context.Work(words.Count / 8 + 1);
        return words.Exists(w => w.Top < line.Y0 - 1 && w.Bottom > line.Y0 - 1 && w.Base > line.Y0 - 0.5 * w.Size && w.Base < line.Y0 + 0.5 * w.Size
            && w.Right > line.X0 - 2 * w.Size && w.Left < line.X1 + 2 * w.Size && !IsPoints(w));
    }

    /// <summary>A heading that lines cut off from the table under it is put back.</summary>
    private void Stack(List<PlacedTable> tables)
    {
        if (tables.Count is < 2 or > 200) return;
        context.Work(tables.Count * tables.Count);
        var bottoms = tables.ConvertAll(t => t.Rows <= 8 && t.Words.Count is > 0 and < 2_000 ? t.Words.Max(w => w.Bottom) : double.NaN); // of their words
        for (var i = 0; i < tables.Count; i++)
        {
            var body = tables[i];
            var above = bottoms.FindIndex(b => Math.Abs(b - body.Bounds.Top) < 8);
            while (above >= 0 && (above == i || tables[above] is var t && (t.Columns != body.Columns || Math.Abs(t.Bounds.Left - body.Bounds.Left) >= 6 || Math.Abs(t.Bounds.Right - body.Bounds.Right) >= 6)))
                above = bottoms.FindIndex(above + 1, b => Math.Abs(b - body.Bounds.Top) < 8);
            if (above < 0) continue;
            var head = tables[above];
            if (head.Cells.Exists(c => IsNumber(c.Text)) || !body.Cells.Exists(c => IsNumber(c.Text))) continue;
            var cells = new List<TableCell>();
            var rows = head.Rows;
            // Headings of several lines, and none over more than one column, are one row.
            if (head.Cells.TrueForAll(c => c.ColumnSpan == 1))
            {
                rows = 1;
                foreach (var column in head.Cells.Where(c => c.Text.Length > 0).GroupBy(c => c.Column).OrderBy(g => g.Key)) cells.Add(One([.. column.OrderBy(c => c.Row)]) with { Row = 0, RowSpan = 1 });
            }
            else cells.AddRange(head.Cells);
            cells.AddRange(body.Cells.Select(c => c with { Row = c.Row + rows }));
            tables[i] = new(body.Bounds with { Top = head.Bounds.Top }, rows + body.Rows, body.Columns, cells, rows, [.. head.Words, .. body.Words]);
            bottoms[i] = double.NaN;
            tables.RemoveAt(above);
            bottoms.RemoveAt(above);
            if (above < i) i--;
        }

        static TableCell One(List<TableCell> parts)
        {
            var text = new System.Text.StringBuilder();
            var spans = new List<TextSpan>();
            foreach (var part in parts)
            {
                if (text.Length > 0) text.Append(' ');
                foreach (var span in part.Spans) spans.Add(span with { Start = span.Start + text.Length });
                text.Append(part.Text);
            }
            return parts[0] with { Text = text.ToString(), Spans = spans, Bounds = parts.Select(p => p.Bounds).Aggregate((a, b) => a is { } x && b is { } y ? x.Union(y) : a ?? b) };
        }
    }

    // ---- tags ----

    /// <summary>
    /// The tables that the program which made the file describes. It knows them better than anybody who looks at the page, unless its words lie elsewhere than its rows and columns say:
    /// then the tags are wrong, and the page is looked at. Their words are taken out of <paramref name="words"/>.
    /// </summary>
    public List<PlacedTable> Tagged(PageDrawing page, Frame frame, List<Tag?> tags, List<LayoutWord> words)
    {
        var tables = new List<PlacedTable>();
        _marks = tags;
        _uprights.Clear();
        if (!TableModel.IsBlind) foreach (var rule in page.Rules) if (frame.In(new(rule.X0, rule.Y0, rule.X1, rule.Y1)) is { Width: < 1, Height: > 5 } r) _uprights.Add(new(r.Left, r.Top, r.Right, r.Bottom));
        var parts = new Dictionary<TagTable, Dictionary<TagCell, List<LayoutWord>>>(ReferenceEqualityComparer.Instance);
        foreach (var word in words)
        {
            if (word.Mark < 0 || tags[word.Mark]?.Cell is not { } cell) continue;
            if (!parts.TryGetValue(cell.Table, out var cells)) parts[cell.Table] = cells = new(ReferenceEqualityComparer.Instance);
            if (!cells.TryGetValue(cell, out var list)) cells[cell] = list = [];
            list.Add(word);
        }
        context.Work(words.Count);
        foreach (var (source, cells) in parts.OrderBy(p => p.Value.Values.Min(w => w[0].Top)))
            if (Tagged(source, cells, words, frame.Turn == 0 ? page.Height : 0) is { } table)
            {
                tables.Add(table);
                Remove(words, cells.Values.SelectMany(w => w));
            }
        return tables;
    }

    /// <summary>Whether boxes drawn around the cells hold two rows of the tags or more, again and again: then these are lines of text and no rows.</summary>
    private bool AreBoxesCut(Bounds?[] rows, Bounds table)
    {
        var middles = rows.Where(r => r is not null).Select(r => (r!.Value.Top + r.Value.Bottom) / 2).ToArray();
        if (middles.Length < 6 || _uprights.Count is < 6 or > MostRules) return false;
        // How many sides of boxes go past the white under a row, and how many end there.
        int[] past = new int[middles.Length], end = new int[middles.Length];
        context.Work(_uprights.Count * 2);
        foreach (var side in _uprights)
        {
            if (side.X0 < table.Left - 20 || side.X0 > table.Right + 20) continue;
            int from = Array.BinarySearch(middles, side.Y0), to = Array.BinarySearch(middles, side.Y1);
            (from, to) = (from < 0 ? ~from : from, (to < 0 ? ~to : to) - 1);
            if (to < from || to - from > 3) continue;
            for (var i = from; i < to; i++) past[i]++;
            end[to]++;
        }
        var cut = 0;
        for (var i = 0; i + 1 < middles.Length; i++) if (past[i] >= 3 && past[i] > 2 * end[i] && (i == 0 || end[i - 1] > 0 || past[i - 1] > 0)) cut++;
        return cut >= 3 && cut * 4 > middles.Length;
    }

    private PlacedTable? Tagged(TagTable source, Dictionary<TagCell, List<LayoutWord>> filled, List<LayoutWord> words, double height)
    {
        int first = filled.Keys.Min(c => c.Row), last = filled.Keys.Max(c => c.Row), columns = filled.Keys.Max(c => c.Column + c.ColumnSpan);
        if (filled.Count < 3 || last == first && first == 0 || columns < 2 || (long)(last - first + 1) * columns > MostCells) return null;
        var places = filled.ToDictionary(f => f.Key, f => f.Value.Select(w => w.Bounds).Aggregate((a, b) => a.Union(b)), (IEqualityComparer<TagCell>)ReferenceEqualityComparer.Instance);
        // Rows have to stand under each other and columns side by side.
        var rows = new Bounds?[last - first + 1];
        var wrong = 0;
        foreach (var row in places.GroupBy(p => p.Key.Row).OrderBy(g => g.Key))
        {
            var inRow = row.OrderBy(p => p.Key.Column).ToList();
            for (var i = 1; i < inRow.Count; i++) if (inRow[i].Value.Left < inRow[i - 1].Value.Right - 2 || inRow[i].Value.Top > inRow[i - 1].Value.Bottom + 400) wrong++;
            foreach (var (cell, box) in inRow) if (cell.RowSpan == 1) rows[cell.Row - first] = rows[cell.Row - first] is { } other ? other.Union(box) : box;
        }
        // Some programs put whole pages into a table, together with the line at the top that has the number of the page in it.
        if (rows[0] is { } top && top.Bottom < 0.1 * height && rows.Skip(1).FirstOrDefault(r => r is not null) is { } second && second.Top - top.Bottom > 1.5 * top.Height
            && filled.Any(f => f.Key.Row == first && f.Value.Count <= 3 && Structure.IsPageNumber(string.Join(' ', f.Value.Select(w => w.Text))))) return null;
        Bounds? before = null;
        foreach (var row in rows)
        {
            if (row is not { } now) continue;
            if (before is { } above && (now.Top < above.Top + 1 || now.Top < above.Bottom - 0.6 * Math.Min(now.Height, above.Height))) wrong++;
            before = now;
        }
        var bounds = places.Values.Aggregate((a, b) => a.Union(b));
        var strangers = words.Count(w => w.Angle == 0 && (w.Mark < 0 || !IsHere(w)) && w.Middle > bounds.Left && w.Middle < bounds.Right && (w.Top + w.Bottom) / 2 > bounds.Top && (w.Top + w.Bottom) / 2 < bounds.Bottom);
        context.Work(words.Count + filled.Count * 2);
        if (wrong * 100 > filled.Count || strangers * 10 > filled.Values.Sum(w => w.Count)) return null;
        // Programs that guess the tags make a row of each line. Then no cell has two lines, but many rows are nearly empty.
        if (rows.Length >= 6 && filled.GroupBy(f => f.Key.Row).Count(g => g.Count() * 2 <= columns) * 4 > rows.Length && !filled.Values.Any(w => w.Max(v => v.Base) - w.Min(v => v.Base) > 0.8 * w[0].Size)) return null;
        if (AreBoxesCut(rows, bounds)) return null;
        // Where columns and rows lie, for the cells with nothing in them.
        var across = new Bounds?[columns];
        foreach (var (cell, box) in places) if (cell.ColumnSpan == 1) across[cell.Column] = across[cell.Column] is { } other ? other.Union(box) : box;
        var output = new List<GridCell>();
        for (var row = first; row <= last; row++) foreach (var cell in source.Row(row))
        {
            context.Work();
            if (cell.Column >= columns) continue;
            int from = row - first, down = Math.Min(cell.Row + cell.RowSpan - 1, last) - first - from + 1, width = Math.Min(cell.ColumnSpan, columns - cell.Column);
            var box = places.TryGetValue(cell, out var place) ? place : bounds;
            for (var i = 0; i < width; i++) if (across[cell.Column + i] is { } column) box = i == 0 && !filled.ContainsKey(cell) ? box with { Left = column.Left, Right = column.Right } : box with { Left = Math.Min(box.Left, column.Left), Right = Math.Max(box.Right, column.Right) };
            if (!filled.ContainsKey(cell) && rows[from] is { } level) box = box with { Top = level.Top, Bottom = level.Bottom };
            output.Add(new(from, cell.Column, down, width, filled.GetValueOrDefault(cell) ?? [], box));
        }
        var headers = 0;
        if (first == 0) while (headers < rows.Length && AreHeaders(source.Row(headers))) headers++;
        return Finished(output, rows.Length, columns, bounds, first == 0 && headers < rows.Length ? headers : -1) is { } table ? table with { Source = (source, first, last) } : null;

        static bool AreHeaders(ReadOnlySpan<TagCell> row)
        {
            foreach (var cell in row) if (!cell.IsHeader) return false;
            return !row.IsEmpty;
        }

        bool IsHere(LayoutWord word) => _marks[word.Mark]?.Cell?.Table == source;
    }

    // ---- lines on all sides ----

    /// <summary>For each painted box, whether it is one of three or more of the same height that touch each other: the cells of a row.</summary>
    private IEnumerable<(Bounds Box, bool IsRow)> Rows(List<Bounds> painted)
    {
        painted = [.. painted.OrderBy(p => Math.Round(p.Top)).ThenBy(p => Math.Round(p.Bottom)).ThenBy(p => p.Left)];
        context.Work(painted.Count);
        // The ground of a text inside the box of its cell says nothing more.
        var outer = new List<Bounds>();
        foreach (var p in painted) if (outer.Count == 0 || outer[^1] is var o && !(Math.Abs(p.Top - o.Top) < 1.5 && Math.Abs(p.Bottom - o.Bottom) < 1.5 && p.Left >= o.Left && p.Right <= o.Right)) outer.Add(p);
        painted = outer;
        // Two boxes side by side are the cells of a row when other pairs stand in the same columns.
        var pairs = new Dictionary<(double, double), int>();
        for (var i = 1; i < painted.Count; i++) if (IsNext(i)) pairs[Pair(i)] = pairs.GetValueOrDefault(Pair(i)) + 1;
        bool IsNext(int i) => Math.Abs(painted[i].Top - painted[i - 1].Top) < 1.5 && Math.Abs(painted[i].Bottom - painted[i - 1].Bottom) < 1.5 && Math.Abs(painted[i].Left - painted[i - 1].Right) < 3.5;
        (double, double) Pair(int i) => (Math.Round(painted[i - 1].Left), Math.Round(painted[i].Right));
        for (int from = 0, to; from < painted.Count; from = to)
        {
            for (to = from + 1; to < painted.Count && Math.Abs(painted[to].Top - painted[from].Top) < 1.5 && Math.Abs(painted[to].Bottom - painted[from].Bottom) < 1.5 && Math.Abs(painted[to].Left - painted[to - 1].Right) < 3.5; to++) { }
            for (var i = from; i < to; i++) yield return (painted[i], to - from >= 3 || to - from == 2 && pairs.GetValueOrDefault(Pair(to - 1)) >= 3);
        }
    }

    /// <summary>
    /// Many programs draw the lines between rows in pieces, one for each cell. Where the pieces of two lines meet at the same place, a column ends there, though no line shows it.
    /// </summary>
    private List<Rule> Seams(List<Rule> across, List<Rule> down, List<LayoutWord> words)
    {
        var output = new List<Rule>();
        var levels = new List<(Rule Whole, List<double> Seams)>();
        foreach (var r in across.OrderBy(r => Math.Round(r.Y0)).ThenBy(r => r.X0))
        {
            if (levels.Count > 0 && levels[^1] is var (whole, seams) && Math.Abs(whole.Y0 - r.Y0) < 1.5 && r.X0 - whole.X1 is > -1 and < 3.5)
            {
                seams.Add((r.X0 + whole.X1) / 2);
                levels[^1] = (whole with { X1 = Math.Max(whole.X1, r.X1) }, seams);
            }
            else levels.Add((r, []));
        }
        for (var i = 1; i < levels.Count; i++)
        {
            var below = levels[i];
            if (below.Seams.Count == 0) continue;
            // The line above it that is as long, whether it is in pieces or not.
            var k = i - 1;
            while (k > 0 && k > i - 8 && (Math.Abs(levels[k].Whole.X0 - below.Whole.X0) > 5 || Math.Abs(levels[k].Whole.X1 - below.Whole.X1) > 5)) k--;
            var above = levels[k];
            context.Work(12 + above.Seams.Count + below.Seams.Count);
            if (above.Seams.Count == 0 || Math.Abs(above.Whole.X0 - below.Whole.X0) > 5 || Math.Abs(above.Whole.X1 - below.Whole.X1) > 5) continue;
            var shared = below.Seams.FindAll(x => above.Seams.BinarySearch(x, Nearly.Same) >= 0);
            if (shared.Count == 0) continue;
            var between = Between(words, above.Whole, below.Whole);
            // Not over the white between two tables of the same width.
            if (between.Count == 0 || IsProse(between, above.Whole.X1 - above.Whole.X0) || !HasSides(down, above.Whole, below.Whole) && down.Count > 0 && HasSides(down, below.Whole, below.Whole with { Y0 = below.Whole.Y0 + 4 })) continue;
            context.Work((long)between.Count * shared.Count);
            context.Work((long)down.Count * shared.Count / 4);
            // Where other rows do have a line at this place, its absence here means a cell over both columns, unless there is something on both sides.
            foreach (var x in shared) if (!between.Exists(w => w.Left < x - 2 && w.Right > x + 2) && (between.Exists(w => w.Right <= x + 2) && between.Exists(w => w.Left >= x - 2) || !down.Exists(v => Math.Abs(v.X0 - x) < 2 && v.Y1 > above.Whole.Y0 - 200 && v.Y0 < below.Whole.Y0 + 200))) output.Add(new(x, above.Whole.Y0, x, below.Whole.Y0));
        }
        return output;
    }

    /// <summary>
    /// Lines under each cell with white between them: the white stands at the same places line after line, and that is where the columns end. A line under some of the cells only leaves the others open downwards.
    /// </summary>
    private void Apart(List<Rule> across, List<LayoutWord> words, List<PlacedTable> tables)
    {
        var levels = new List<List<Rule>>();
        foreach (var r in across.OrderBy(r => Math.Round(r.Y0)).ThenBy(r => r.X0))
            if (levels.Count > 0 && Math.Abs(levels[^1][0].Y0 - r.Y0) < 1.5)
            {
                if (r.X0 - levels[^1][^1].X1 < 3.5) levels[^1][^1] = levels[^1][^1] with { X1 = Math.Max(levels[^1][^1].X1, r.X1) };
                else levels[^1].Add(r);
            }
            else levels.Add([r]);
        for (int from = 0, to; from < levels.Count; from = to)
        {
            to = from + 1;
            if (levels[from].Count < 2) continue;
            // As long as the lines share their gaps, or are whole lines from one end to the other.
            var gaps = new List<(double End, double Start, int Times)>();
            double left = levels[from][0].X0, right = levels[from][^1].X1;
            var last = from;
            Count(levels[from]);
            for (; to < levels.Count && to - last <= 2 && gaps.Count < 100; to++)
            {
                var level = levels[to];
                context.Work(level.Count + 1);
                if (level[0].X0 < left - 60 || level[^1].X1 > right + 60) continue;
                if (!Count(level) && !level.Exists(r => Math.Abs(r.X0 - left) < 4 && Math.Abs(r.X1 - right) < 4)) continue;
                (left, right, last) = (Math.Min(left, level[0].X0), Math.Max(right, level[^1].X1), to);
            }
            to = last + 1;
            var part = levels.GetRange(from, to - from).FindAll(l => l[0].X0 > left - 4 && l[^1].X1 < right + 4);
            var walls = gaps.Where(g => g.Times >= 3).Select(g => (g.End + g.Start) / 2).Order().ToList();
            for (var i = walls.Count - 1; i > 0; i--) if (walls[i] - walls[i - 1] < 8) walls.RemoveAt(i);
            if (part.Count < 4 || walls.Count == 0 || part.Count(l => l.Count > 1) * 2 < part.Count) continue;
            if (Spread(part, walls, left, right, words) is { } table) tables.Add(table);

            bool Count(List<Rule> level)
            {
                var isShared = false;
                for (var i = 1; i < level.Count; i++)
                {
                    double end = level[i - 1].X1, start = level[i].X0;
                    if (start - end > 25) continue;
                    context.Work(gaps.Count / 4 + 1);
                    var known = gaps.FindIndex(g => Math.Abs(g.End - end) < 2 && Math.Abs(g.Start - start) < 2);
                    if (known >= 0) gaps[known] = gaps[known] with { Times = gaps[known].Times + 1 };
                    else gaps.Add((end, start, 1));
                    isShared |= known >= 0;
                }
                return isShared;
            }
        }
    }

    /// <summary>Makes a grid of such lines: they are drawn on to the middle of the white, and lines down stand there.</summary>
    private PlacedTable? Spread(List<List<Rule>> levels, List<double> walls, double left, double right, List<LayoutWord> words)
    {
        double first = levels[0][0].Y0, bottom = levels[^1][0].Y0;
        var near = words.FindAll(w => w.Angle == 0 && w.Bottom > first - 100 && w.Top < bottom);
        context.Work((long)words.Count + near.Count * walls.Count);
        // The headings stand over the first line.
        var top = first;
        var size = near.Count > 0 ? near.Max(w => w.Top > first ? w.Size : 0) : 0;
        foreach (var row in LineBuilder.Rows(near.FindAll(w => w.Middle > left && w.Middle < right && w.Bottom < first + 3), context).AsEnumerable().Reverse())
        {
            if (top - row.Max(w => w.Bottom) > 1.2 * row[0].Size || row[0].Size > 1.3 * size || Structure.IsCaption(string.Join(' ', row.Take(3).Select(w => w.Text)))) break;
            top = row.Min(w => w.Top) - 1;
        }
        var inside = near.FindAll(w => w.Middle > left && w.Middle < right && w.Bottom > top);
        // Sums of columns are drawn this way as well, but the names of what is summed stand beside them.
        if (inside.Count < 4 || near.Count(w => w.Top > top && w.Right < left && w.Right > left - 200) * 10 > inside.Count) return null;
        if (inside.Count(w => walls.Exists(x => w.Left < x - 2 && w.Right > x + 2)) * 10 > inside.Count) return null;
        List<double> xs = [left, .. walls, right], ys = [.. Snapped([top, .. levels.Select(l => l[0].Y0)])];
        if (ys.Count < 4 || (long)ys.Count * xs.Count > MostCells) return null;
        var level = new List<Rule> { new(left, ys[0], right, ys[0]), new(left, ys[^1], right, ys[^1]) };
        foreach (var r in levels.SelectMany(l => l)) level.Add(r with { X0 = xs.MinBy(x => Math.Abs(x - r.X0)), X1 = xs.MinBy(x => Math.Abs(x - r.X1)) });
        var upright = new List<Rule> { new(left, ys[0], left, ys[^1]), new(right, ys[0], right, ys[^1]) };
        context.Work((long)level.Count * walls.Count * 2);
        for (var i = 1; i < ys.Count; i++)
        {
            var under = level.FindAll(r => Math.Abs(r.Y0 - ys[i]) < Near);
            var here = inside.FindAll(w => w.Top + w.Bottom > 2 * ys[i - 1] && w.Top + w.Bottom < 2 * ys[i]);
            context.Work(level.Count / 4 + inside.Count / 4 + (long)here.Count * walls.Count / 4);
            // A line from one column into the next is that under a cell over both of them.
            foreach (var x in walls)
                if (!under.Exists(r => r.X0 < x - 5 && r.X1 > x + 5 && r.X1 - r.X0 < 0.95 * (right - left)) && !here.Exists(w => w.Left < x - 2 && w.Right > x + 2)) upright.Add(new(x, ys[i - 1], x, ys[i]));
        }
        // Where the words stand in more columns than that, or in many more rows, the lines part only groups of them.
        if (Grid(LineBuilder.Rows(inside, context), ys.GetRange(1, ys.Count - 2), true) is { } seen && (seen.Columns > xs.Count - 1 || seen.Rows > 2 * ys.Count)) return null;
        return Cells(level, upright, xs, ys, words, 0.2);
    }

    private sealed class Nearly : IComparer<double>
    {
        public static readonly Nearly Same = new();

        public int Compare(double a, double b) => Math.Abs(a - b) < 1.5 ? 0 : a.CompareTo(b);
    }

    /// <summary>A line between columns does not run through words. Where it does so again and again, it is the edge of a painted box, and no column ends there.</summary>
    private bool Unstruck(List<double> xs, List<Rule> upright, List<LayoutWord> words, double top, double bottom)
    {
        context.Work((long)words.Count * xs.Count / 8 + 1);
        for (var i = xs.Count - 2; i > 0; i--)
        {
            var x = xs[i];
            int struck = 0, near = 0;
            foreach (var w in words)
            {
                if (w.Angle != 0 || w.Left > x + 60 || w.Right < x - 60 || w.Top < top || w.Bottom > bottom) continue;
                near++;
                if (w.Left < x - 2 && w.Right > x + 2 && upright.Exists(v => Math.Abs(v.X0 - x) <= Near && v.Y0 <= w.Top + 2 && v.Y1 >= w.Bottom - 2)) struck++;
            }
            if (struck >= 2 && struck * 8 > near) xs.RemoveAt(i);
        }
        return xs.Count > 2;
    }

    /// <summary>Whether it found any.</summary>
    private bool Lattice(List<Rule> across, List<Rule> down, List<LayoutWord> words, List<PlacedTable> tables, double filled)
    {
        var before = tables.Count;
        if (across.Count < 2 || down.Count < 1) return false;
        across = Joined(across, true);
        down = Joined(down, false);
        context.Work((long)across.Count * down.Count / 4 + 1);
        var parent = new int[across.Count + down.Count];
        for (var i = 0; i < parent.Length; i++) parent[i] = i;
        int Find(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }
        for (var i = 0; i < across.Count; i++)
            for (var j = 0; j < down.Count; j++)
                if (down[j].X0 >= across[i].X0 - Near && down[j].X0 <= across[i].X1 + Near && across[i].Y0 >= down[j].Y0 - Near && across[i].Y0 <= down[j].Y1 + Near) parent[Find(i)] = Find(across.Count + j);
        foreach (var part in Enumerable.Range(0, parent.Length).GroupBy(Find).Select(g => g.ToList()).OrderBy(g => g.Min(i => i < across.Count ? across[i].Y0 : down[i - across.Count].Y0)))
        {
            var level = part.Where(i => i < across.Count).Select(i => across[i]).ToList();
            var upright = part.Where(i => i >= across.Count).Select(i => down[i - across.Count]).ToList();
            if (level.Count < 2 || upright.Count == 0) continue;
            var ys = Snapped(level.Select(h => h.Y0));
            var xs = Snapped(upright.Select(v => v.X0));
            // Many tables leave out the lines at their left and right ends.
            double left = level.Min(h => h.X0), right = level.Max(h => h.X1), top = upright.Min(v => v.Y0), bottom = upright.Max(v => v.Y1);
            if (left < xs[0] - 8) xs.Insert(0, left);
            if (right > xs[^1] + 8) xs.Add(right);
            if (top < ys[0] - 8) ys.Insert(0, top);
            if (bottom > ys[^1] + 8) ys.Add(bottom);
            if (ys.Count < 2 || xs.Count < 3 || (long)ys.Count * xs.Count > MostCells) continue;
            if (!Unstruck(xs, upright, words, ys[0], ys[^1])) continue;
            if (Cells(level, upright, xs, ys, words, filled) is { } table) tables.Add(table);
        }
        return tables.Count > before;
    }

    private PlacedTable? Cells(List<Rule> level, List<Rule> upright, List<double> xs, List<double> ys, List<LayoutWord> words, double filled)
    {
        int rows = ys.Count - 1, columns = xs.Count - 1;
        var levelAt = ByPlace(level, ys, r => r.Y0);
        var uprightAt = ByPlace(upright, xs, r => r.X0);
        var owner = new int[rows * columns];
        for (var i = 0; i < owner.Length; i++) owner[i] = i;
        int Own(int i)
        {
            while (owner[i] != i) i = owner[i] = owner[owner[i]];
            return i;
        }
        void Same(int a, int b)
        {
            (a, b) = (Own(a), Own(b));
            if (a < b) owner[b] = a; else owner[a] = b;
        }
        context.Work(owner.Length);
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                double x = (xs[c] + xs[c + 1]) / 2, y = (ys[r] + ys[r + 1]) / 2;
                if (c + 1 < columns && !Covers(uprightAt[c + 1], y, v => (v.Y0, v.Y1))) Same(r * columns + c, r * columns + c + 1);
                if (r + 1 < rows && !Covers(levelAt[r + 1], x, h => (h.X0, h.X1))) Same(r * columns + c, (r + 1) * columns + c);
            }
        var content = new Dictionary<int, List<LayoutWord>>();
        foreach (var word in words)
        {
            double x = word.Middle, y = (word.Top + word.Bottom) / 2;
            if (x < xs[0] || x > xs[^1] || y < ys[0] || y > ys[^1]) continue;
            var cell = Own(Math.Clamp(Upper(ys, y) - 1, 0, rows - 1) * columns + Math.Clamp(Upper(xs, x) - 1, 0, columns - 1));
            if (!content.TryGetValue(cell, out var list)) content[cell] = list = [];
            list.Add(word);
        }
        if (content.Count < 3 || content.Keys.Select(k => k % columns).Distinct().Count() < 2) return null;
        if (rows == 1 && (content.Values.Max(w => LineBuilder.Rows(w, context).Count) < 2 || _grounds.Where(g => g.Top > ys[0] + 5 && g.Bottom < ys[1] + 5 && g.Left > xs[0] - 5 && g.Right < xs[^1] + 5).Select(g => Math.Round(g.Top)).Distinct().Count() >= 2)) return null; // its rows are painted
        if (filled < 0.5 && GoesOn(xs, ys, words))
        {
            _isPainted = true;
            return null;
        }
        // The part of the grid each cell takes: from its corner as far right, then as far down, as it reaches.
        var cells = new List<GridCell>();
        var levels = new List<(GridCell, List<LayoutWord>, List<LayoutWord>[])>();
        var taken = new bool[rows * columns];
        for (var i = 0; i < owner.Length; i++)
        {
            if (taken[i]) continue;
            int r = i / columns, c = i % columns, w = 1, h = 1, of = Own(i);
            while (c + w < columns && !taken[r * columns + c + w] && Own(r * columns + c + w) == of) w++;
            while (r + h < rows && Enumerable.Range(c, w).All(k => !taken[(r + h) * columns + k] && Own((r + h) * columns + k) == of)) h++;
            for (var a = 0; a < h; a++) for (var b = 0; b < w; b++) taken[(r + a) * columns + c + b] = true;
            context.Work(w * h);
            content.Remove(of, out var inside);
            var box = new Bounds(xs[c], ys[r], xs[c + w], ys[r + h]);
            if (w > 1 && inside is not null && Parted(inside, xs, c, w) is { } parts) for (var k = 0; k < w; k++) cells.Add(new(r, c + k, h, 1, parts[k], box with { Left = xs[c + k], Right = xs[c + k + 1] }));
            else if (w > 1 && h == 1 && r < 4 && inside is not null && Levels(inside, xs, c, w) is var (above, under))
            {
                if (above.Count == 0) for (var k = 0; k < w; k++) cells.Add(new(r, c + k, h, 1, under[k], box with { Left = xs[c + k], Right = xs[c + k + 1] }));
                else
                {
                    cells.Add(new(r, c, h, w, inside, box));
                    levels.Add((cells[^1], above, under));
                }
            }
            else cells.Add(new(r, c, h, w, inside ?? [], box));
        }
        cells = TwoLevels(cells, levels, xs, ref rows);
        cells = SplitRows(cells, ref rows);
        // A frame around a drawing has cells too, but hardly anything is in them.
        if (cells.Count(c => c.Words.Count > 0) is var full && (full < 3 || full < filled * cells.Count)) return null;
        // Painted boxes with nothing but numbers in them are the bars of a chart.
        if (filled > 0.5 && !cells.Exists(c => c.Words.Exists(w => w.Text.Any(char.IsLetter)))) return null;
        if (IsPictures(cells, rows)) return null;
        var bounds = new Bounds(xs[0], ys[0], xs[^1], ys[^1]);
        if (Finished(cells, rows, columns, bounds, 0) is not { } table) return null;
        if (Finer(table, cells, xs, ys) is { } finer) table = finer;
        table = WithoutNote(WithoutCaption(table));
        Remove(words, table.Words);
        return table;
    }

    /// <summary>A first row that is nothing but "Table 3: ..." is no row. It stays among the words of the page.</summary>
    private static PlacedTable WithoutCaption(PlacedTable table)
    {
        if (table.Rows < 3 || table.Cells[0] is not { RowSpan: 1 } first || first.ColumnSpan < table.Columns || !Structure.IsCaption(first.Text) || first.Bounds is not { } box) return table;
        return table with
        {
            Rows = table.Rows - 1, Bounds = table.Bounds with { Top = box.Bottom }, HeaderRows = Math.Max(1, table.HeaderRows - 1),
            Cells = table.Cells.Skip(1).Select(c => c with { Row = c.Row - 1 }).ToList(), Words = table.Words.FindAll(w => (w.Top + w.Bottom) / 2 > box.Bottom),
        };
    }

    /// <summary>A last row that is nothing but "Source: ..." or "Note: ..." is none either.</summary>
    private static PlacedTable WithoutNote(PlacedTable table)
    {
        if (table.Rows < 3 || table.Cells[^1] is not { RowSpan: 1, Column: 0 } last || last.ColumnSpan < table.Columns || last.Row != table.Rows - 1 || last.Bounds is not { } box) return table;
        var colon = last.Text.IndexOf(':');
        if (colon is < 4 or > 8 || last.Text.AsSpan(0, colon).ToString().ToLowerInvariant() is not ("source" or "sources" or "note" or "notes" or "źródło" or "uwaga" or "uwagi" or "quelle")) return table;
        return table with
        {
            Rows = table.Rows - 1, Bounds = table.Bounds with { Bottom = box.Top },
            Cells = table.Cells.SkipLast(1).ToList(), Words = table.Words.FindAll(w => (w.Top + w.Bottom) / 2 < box.Top),
        };
    }

    /// <summary>Whether painted rows of cells go on over or under a grid, whose own rows are painted too.</summary>
    private bool GoesOn(List<double> xs, List<double> ys, List<LayoutWord> words)
    {
        if (_grounds.Count is < 4 or > 5_000) return false;
        context.Work(_grounds.Count * 3);
        var own = _grounds.FindAll(g => g.Left > xs[0] - 5 && g.Right < xs[^1] + 5);
        var rows = Snapped(own.Where(g => g.Top > ys[0] - 5 && g.Bottom < ys[^1] + 5).Select(g => g.Top)).Count;
        if (rows > ys.Count - 1) return true;
        if (rows * 5 < (ys.Count - 1) * 4) return false;
        foreach (var next in (List<Bounds>[])[own.FindAll(g => Math.Abs(g.Bottom - ys[0]) < 5), own.FindAll(g => Math.Abs(g.Top - ys[^1]) < 5)])
        {
            if (next.Count is < 2 or > 100) continue;
            context.Work((long)words.Count * next.Count / 4);
            if (next.Count(g => words.Exists(w => w.Middle > g.Left && w.Middle < g.Right && w.Top > g.Top - 2 && w.Bottom < g.Bottom + 2)) >= 2) return true;
        }
        return false;
    }

    /// <summary>Small charts in a grid, each under its title: rows of texts and much higher rows with nothing in them in turn.</summary>
    private static bool IsPictures(List<GridCell> cells, int rows)
    {
        if (rows is < 2 or > 60) return false;
        var texts = new List<double>();
        var empty = new List<double>();
        foreach (var row in cells.Where(c => c.RowSpan == 1).GroupBy(c => c.Row)) (row.Any(c => c.Words.Count > 0) ? texts : empty).Add(row.First().Bounds.Height);
        return texts.Count > 0 && empty.Count >= texts.Count && empty.Min() > 2.5 * texts.Max();
    }

    /// <summary>
    /// Where only some of the rows and columns of a table of numbers have lines between them, the words show the others. Lines down part what stands on both sides of them, lines across part rows.
    /// </summary>
    private PlacedTable? Finer(PlacedTable table, List<GridCell> cells, List<double> xs, List<double> ys)
    {
        var words = cells.SelectMany(c => c.Words).ToList();
        var rows = LineBuilder.Rows(words, context);
        if (rows.Count < 4 || rows.Count < ys.Count) return null;
        var walls = xs.GetRange(1, xs.Count - 2);
        int numbers = 0, all = 0, several = 0, two = 0;
        foreach (var row in rows)
        {
            var pieces = Pieces(row, 0.6, 0, walls);
            all += pieces.Count;
            numbers += pieces.Count(p => p.Words.TrueForAll(w => IsNumber(w.Text)));
            if (pieces.Count(p => p.Words.TrueForAll(w => IsNumber(w.Text))) >= 2) two++;
            // Two numbers in one cell that stand apart.
            if (pieces.Zip(pieces.Skip(1)).Any(p => p.First.Words.TrueForAll(w => IsNumber(w.Text)) && p.Second.Words.TrueForAll(w => IsNumber(w.Text)) && !walls.Exists(x => x > p.First.Right - 1 && x < p.Second.Left + 1))) several++;
        }
        var least = Math.Max(3, rows.Count / 2);
        // A list of names beside the lines of the table, one for each row of it.
        var isTall = cells.Exists(c => c.RowSpan >= 4 && c.Words.Count > 0 && LineBuilder.Rows(c.Words, context).Count is var lines && lines * 4 >= c.RowSpan * 3 && lines <= c.RowSpan + 1);
        if (numbers * 5 < all * 2 || several < least && !(two >= least && (isTall || rows.Count >= 2 * table.Rows))) return null;
        if (Grid(rows, ys.GetRange(1, ys.Count - 2), true, walls) is not { } finer || finer.Columns < table.Columns || finer.Rows * 5 < table.Rows * 4) return null;
        return finer.Columns > table.Columns || isTall || finer.Rows >= 2 * table.Rows ? finer with { Bounds = table.Bounds } : null;
    }

    /// <summary>The texts of the columns in a row where the lines between the columns are missing: one row of words, a piece of it in each column.</summary>
    private List<LayoutWord>[]? Parted(List<LayoutWord> words, List<double> xs, int first, int count)
    {
        if (words.Count < count || LineBuilder.Rows(words, context) is not [var row]) return null;
        var pieces = Pieces(row, 1.5);
        if (pieces.Count != count) return null;
        for (var i = 0; i < count; i++) if (pieces[i].Left < xs[first + i] - 1 || pieces[i].Right > xs[first + i + 1] + 1) return null;
        return [.. pieces.Select(p => p.Words)];
    }

    /// <summary>A heading over several columns with the headings of these columns under it, and no line between: what stands over all of them, and what stands in each.</summary>
    private (List<LayoutWord> Over, List<LayoutWord>[] Under)? Levels(List<LayoutWord> words, List<double> xs, int first, int count)
    {
        if (words.Count is < 2 or > 400 || count > 40 || LineBuilder.Rows(words, context) is not { Count: >= 2 and <= 8 } rows) return null;
        var under = new List<LayoutWord>[count];
        for (var i = 0; i < count; i++) under[i] = [];
        double middle = (xs[first] + xs[first + count]) / 2, width = xs[first + count] - xs[first];
        var k = rows.Count;
        for (; k > 0; k--)
        {
            var pieces = Pieces(rows[k - 1], 0.6);
            var places = pieces.ConvertAll(p => Enumerable.Range(0, count).FirstOrDefault(c => p.Left >= xs[first + c] - 1 && p.Right <= xs[first + c + 1] + 1, -1));
            if (places.Contains(-1) || places.Distinct().Count() < places.Count) break;
            // One text in the middle of all the columns stands over them, though it may be no wider than one.
            if (pieces is [var only] && Array.TrueForAll(under, u => u.Count > 0) && Math.Abs((only.Left + only.Right) / 2 - middle) < 0.05 * width) break;
            for (var i = 0; i < pieces.Count; i++) under[places[i]].InsertRange(0, pieces[i].Words);
        }
        return Array.TrueForAll(under, u => u.Count > 0) ? ([.. rows.Take(k).SelectMany(r => r)], under) : null;
    }

    /// <summary>Makes two rows of each of the first rows that has headings of two levels.</summary>
    private static List<GridCell> TwoLevels(List<GridCell> cells, List<(GridCell Cell, List<LayoutWord> Over, List<LayoutWord>[] Under)> levels, List<double> xs, ref int rows)
    {
        foreach (var level in levels.GroupBy(l => l.Cell.Row).OrderByDescending(g => g.Key))
        {
            var r = level.Key;
            var cut = level.Min(l => l.Under.Min(u => u.Min(w => w.Top)));
            var output = new List<GridCell>();
            foreach (var cell in cells)
            {
                if (cell.Row > r) output.Add(cell with { Row = cell.Row + 1 });
                else if (cell.Row + cell.RowSpan <= r) output.Add(cell);
                else if (level.FirstOrDefault(l => ReferenceEquals(l.Cell, cell)) is not { Cell: not null } parted) output.Add(cell with { RowSpan = cell.RowSpan + 1 });
                else
                {
                    output.Add(cell with { Words = parted.Over, Bounds = cell.Bounds with { Bottom = cut } });
                    for (var k = 0; k < parted.Under.Length; k++) output.Add(new(r + 1, cell.Column + k, 1, 1, parted.Under[k], new(xs[cell.Column + k], cut, xs[cell.Column + k + 1], cell.Bounds.Bottom)));
                }
            }
            cells = output;
            rows++;
        }
        return cells;
    }

    private sealed record GridCell(int Row, int Column, int RowSpan, int ColumnSpan, List<LayoutWord> Words, Bounds Bounds);

    /// <summary>Some tables have lines between columns but not between rows: when the texts in all the cells of a row stand on the same lines, each of these is a row.</summary>
    private List<GridCell> SplitRows(List<GridCell> cells, ref int rows)
    {
        var output = new List<GridCell>();
        var added = 0;
        var drawn = cells.GroupBy(c => c.Row).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        var texts = drawn.ConvertAll(list => list.TrueForAll(c => c.RowSpan == 1) && list.Count(c => c.Words.Count > 0) >= 2 ? LineBuilder.Rows([.. list.SelectMany(c => c.Words)], context) : []);
        var all = texts.Sum(t => t.Count);
        for (var at = 0; at < drawn.Count; at++)
        {
            var (list, lines) = (drawn[at], texts[at]);
            var full = list.Where(c => c.Words.Count > 0).ToList();
            var isSplit = false;
            if (lines.Count >= 3)
            {
                var of = new Dictionary<LayoutWord, int>(ReferenceEqualityComparer.Instance);
                for (var i = 0; i < full.Count; i++) foreach (var word in full[i].Words) of[word] = i;
                var filled = lines.Select(l => l.Select(w => of[w]).Distinct().Count()).ToList();
                // Headings of several lines stand side by side too, but their lines go on in the middle of a sentence.
                var starts = lines.Skip(1).SelectMany(l => l.GroupBy(w => of[w]).Select(g => g.First().Text[0])).ToList();
                isSplit = filled.Count(f => f >= Math.Max(2, full.Count * 0.6)) >= 0.75 * lines.Count && lines.Count(l => l.Exists(w => of[w] == 0)) >= 0.7 * lines.Count && starts.Count(char.IsLower) * 10 <= 4 * starts.Count;
                // Numbers do not run over several lines.
                isSplit |= full.Count >= 3 && lines.Count(l => l.GroupBy(w => of[w]).Count(g => g.All(w => IsNumber(w.Text))) >= 2) >= Math.Max(3, 0.5 * lines.Count);
                // Where nearly all the text stands between two of the lines drawn, these part the heading from the rest and not row from row.
                var starting = lines.Count >= 6 && lines.Count >= 0.6 * all ? Learned(lines, w => of[w], full.Count) : null;
                if (starting is not null) isSplit = false;
                else starting = isSplit ? null : Blocks(lines, w => of[w], full.Count);
                if (starting is not null) lines = [.. starting.Select((from, i) => lines.GetRange(from, (i + 1 < starting.Count ? starting[i + 1] : lines.Count) - from).SelectMany(l => l).ToList())];
                if (isSplit || starting is not null)
                {
                    isSplit = true;
                    var tops = lines.Select(l => l.Min(w => w.Top)).ToList();
                    foreach (var cell in list)
                    {
                        var number = cell.Words.Count > 0 ? of[cell.Words[0]] : -1;
                        for (var i = 0; i < lines.Count; i++)
                        {
                            double top = i == 0 ? cell.Bounds.Top : tops[i], bottom = i + 1 < lines.Count ? Math.Max(top, tops[i + 1]) : cell.Bounds.Bottom;
                            var inside = lines[i].FindAll(w => of[w] == number);
                            output.Add(cell with { Row = cell.Row + added + i, Words = inside, Bounds = cell.Bounds with { Top = top, Bottom = bottom } });
                            context.Work(lines[i].Count);
                        }
                    }
                    added += lines.Count - 1;
                }
            }
            if (!isSplit) output.AddRange(list.Select(c => c with { Row = c.Row + added }));
        }
        rows += added;
        output.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Column.CompareTo(b.Column));
        return output;
    }

    /// <summary>The first lines of the rows of a table, by what was learned; null when there would be only one row.</summary>
    private List<int>? Learned(List<List<LayoutWord>> lines, Func<LayoutWord, int> column, int columns)
    {
        var seen = lines.ConvertAll(l => new RowModel.Line(l[0].Base, l.Max(w => w.Size), l.TrueForAll(w => w.IsBold), false, []));
        double[] left = new double[columns], right = new double[columns];
        Array.Fill(left, double.MaxValue);
        for (var i = 0; i < lines.Count; i++)
            foreach (var part in lines[i].GroupBy(column))
            {
                var words = part.ToList();
                seen[i].Cells[part.Key] = (Said(words), words[0].Left, words[^1].Right, words[0].Right - words[0].Left);
                (left[part.Key], right[part.Key]) = (Math.Min(left[part.Key], words[0].Left), Math.Max(right[part.Key], words[^1].Right));
            }
        context.Work(lines.Count * WorkOfLine);
        var signs = RowModel.Look(seen, columns, left, right, new bool[lines.Count]);
        List<int> starts = [0];
        for (var i = 1; i < lines.Count; i++) if (RowModel.IsNew(signs[i - 1])) starts.Add(i);
        RowModel.Seen?.Invoke(seen, signs, [.. Enumerable.Range(0, lines.Count).Select(i => starts.Count(s => s <= i))]);
        return starts.Count > 1 ? starts : null;
    }

    /// <summary>Rows with white between them instead of lines: after each white, all the columns start again at one height. The numbers of the first lines of such rows, or null.</summary>
    private static List<int>? Blocks(List<List<LayoutWord>> lines, Func<LayoutWord, int> column, int columns)
    {
        if (columns < 2 || lines.Count < 4) return null;
        var tops = lines.ConvertAll(l => l.Min(w => w.Top));
        var steps = tops.Zip(tops.Skip(1), (a, b) => b - a).ToList();
        var step = steps.Order().ElementAt(steps.Count / 4);
        List<int> starts = [0];
        var several = 0;
        for (var i = 1; i < lines.Count; i++)
        {
            if (steps[i - 1] < 1.6 * step) continue;
            // Only a heading of the rows under it may stand alone, and only in the first column.
            var filled = lines[i].Select(column).Distinct().ToList();
            if (filled.Count < columns && filled is not [0]) return null;
            if (filled.Count == columns) several++;
            starts.Add(i);
        }
        return several >= 2 || several == 1 && lines[0].Select(column).Distinct().Count() == columns ? starts : null;
    }

    /// <summary>Leaves out rows and columns that hold nothing, and writes the texts.</summary>
    private PlacedTable? Finished(List<GridCell> cells, int rows, int columns, Bounds bounds, int headers)
    {
        int[] row = new int[rows + 1], column = new int[columns + 1];
        foreach (var cell in cells) if (cell.Words.Count > 0) (row[cell.Row], column[cell.Column]) = (1, 1);
        Number(row);
        Number(column);
        rows = row[^1];
        columns = column[^1];
        if (rows < 2 && cells.Count < 4 || columns < 2) return null;
        var output = new List<TableCell>();
        foreach (var cell in cells)
        {
            int r = row[cell.Row], c = column[cell.Column], h = row[cell.Row + cell.RowSpan] - r, w = column[cell.Column + cell.ColumnSpan] - c;
            if (h <= 0 || w <= 0) continue;
            var text = new TextMaker();
            foreach (var line in LineBuilder.Lines(cell.Words, context)) text.Add(line);
            var (written, spans) = text.Done();
            output.Add(new(r, c, written) { RowSpan = h, ColumnSpan = w, Spans = spans, Bounds = cell.Bounds });
        }
        output.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Column.CompareTo(b.Column));
        if (headers >= 0 && IsChart(output, rows, columns)) return null;
        for (var i = 1; i < output.Count; i++) if (output[i].Row == output[i - 1].Row && output[i].Column == output[i - 1].Column) output.RemoveAt(i--);
        if (headers == 0) headers = output.Where(c => c.Row == 0).ToList() is var first && first.Exists(c => c.Text.Length > 0) && first.TrueForAll(c => !IsNumber(c.Text)) ? 1 : 0;
        return new(bounds, rows, columns, output, Math.Max(0, headers), [.. cells.SelectMany(c => c.Words)]);

        // Turns "is something in it" into "how many before it have something".
        static void Number(int[] used)
        {
            for (int i = 0, count = 0; i < used.Length; i++) (used[i], count) = (count, count + used[i]);
        }
    }

    private static List<double> Snapped(IEnumerable<double> values)
    {
        var output = new List<double>();
        foreach (var v in values.Order()) if (output.Count == 0 || v - output[^1] > Near) output.Add(v);
        return output;
    }

    private static List<Rule>[] ByPlace(List<Rule> rules, List<double> places, Func<Rule, double> place)
    {
        var output = new List<Rule>[places.Count];
        for (var i = 0; i < output.Length; i++) output[i] = [];
        foreach (var rule in rules) output[Math.Clamp(Upper(places, place(rule) + 0.001) - 1, 0, places.Count - 1)].Add(rule);
        return output;
    }

    private bool Covers(List<Rule> rules, double at, Func<Rule, (double From, double To)> range)
    {
        context.Work(1 + rules.Count / 8);
        foreach (var rule in rules) if (range(rule) is var (from, to) && from <= at && to >= at) return true;
        return false;
    }

    /// <summary>How many of the sorted values are not above this one.</summary>
    private static int Upper(List<double> sorted, double value)
    {
        int low = 0, high = sorted.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (sorted[middle] <= value) low = middle + 1; else high = middle;
        }
        return low;
    }

    /// <summary>Puts lines that were drawn in pieces back together.</summary>
    private static List<Rule> Joined(List<Rule> rules, bool level)
    {
        var output = new List<Rule>();
        var sorted = rules.OrderBy(r => level ? r.Y0 : r.X0).ToList();
        for (int from = 0, to; from < sorted.Count; from = to)
        {
            // Lines at one place, though not to a hair.
            double Place(int i) => level ? sorted[i].Y0 : sorted[i].X0;
            for (to = from + 1; to < sorted.Count && Place(to) - Place(from) < 1.5; to++) { }
            var first = output.Count;
            foreach (var r in sorted.GetRange(from, to - from).OrderBy(r => level ? r.X0 : r.Y0))
                if (output.Count > first && output[^1] is var o && (level ? r.X0 <= o.X1 + Near : r.Y0 <= o.Y1 + Near)) output[^1] = level ? o with { X1 = Math.Max(o.X1, r.X1) } : o with { Y1 = Math.Max(o.Y1, r.Y1) };
                else output.Add(r);
        }
        return output;
    }

    private void Remove(List<LayoutWord> words, IEnumerable<LayoutWord> used)
    {
        context.Work(words.Count / 4 + 1);
        var set = new HashSet<LayoutWord>(used, ReferenceEqualityComparer.Instance);
        words.RemoveAll(set.Contains);
    }

    // ---- lines only between rows ----

    private void Open(List<Rule> across, List<Rule> down, List<LayoutWord> words, List<PlacedTable> tables)
    {
        // Lines at one height with small gaps between them belong together: one under each heading of a column.
        var rules = new List<Rule>();
        foreach (var r in across.OrderBy(r => Math.Round(r.Y0)).ThenBy(r => r.X0))
            if (rules.Count > 0 && rules[^1] is var o && Math.Abs(o.Y0 - r.Y0) < 1.5 && r.X0 <= o.X1 + 12) rules[^1] = o with { X1 = Math.Max(o.X1, r.X1) };
            else rules.Add(r);
        rules.RemoveAll(r => r.X1 - r.X0 < 60);
        var used = new bool[rules.Count];
        for (var i = 0; i < rules.Count; i++)
        {
            if (used[i]) continue;
            var chain = new List<int> { i };
            var letters = 0.0; // the largest so far
            bool? isFramed = null;
            for (var j = i + 1; j < rules.Count; j++)
            {
                context.Work();
                if (used[j] || Math.Abs(rules[j].X0 - rules[i].X0) > 5 || Math.Abs(rules[j].X1 - rules[i].X1) > 5) continue;
                var between = Between(words, rules[chain[^1]], rules[j]);
                // The line may be one far down the page; then only what stands over the text is asked about.
                if (IsProse(between, rules[i].X1 - rules[i].X0) && (chain.Count < 2 || Short(words, rules[chain[^1]], rules[j]) is not { } over || IsProse(between.FindAll(w => w.Bottom < over), rules[i].X1 - rules[i].X0)) || Sticks(words, between, rules[chain[^1]], rules[j])) break;
                // Two tables of the same width with a headline between them. Or with something between them that the lines at their sides leave out.
                if (letters > 0 && between.Exists(w => w.Size > 1.3 * letters) || HasCaption(between) || letters > 0 && IsTitleOfNext(between, rules[chain[^1]], rules[j])) break;
                var hasSides = HasSides(down, rules[chain[^1]], rules[j]);
                if (between.Count > 0 && isFramed is { } before && before != hasSides && (before || chain.Count > 2)) break; // the heading of a table may be left open
                if (between.Count > 0) (letters, isFramed) = (Math.Max(letters, between.Max(w => w.Size)), hasSides);
                chain.Add(j);
            }
            if (chain.Count < 2) continue;
            Rule first = rules[chain[0]], last = rules[chain[^1]];
            // Many tables have lines around their headings and none at their end; then the next line is that of another table, or far down the page.
            if (Short(words, rules[chain[^2]], last) is { } end) last = last with { Y0 = end, Y1 = end };
            var inside = Between(words, first, last);
            if (inside.Count < 4 || inside.Count(IsPoints) * 2 > inside.Count) continue; // places to fill in are no cells
            var rows = LineBuilder.Rows(inside, context);
            // The last line may be one much further down, such as that over the footer: the text in front of it is no part of the table.
            var width = first.X1 - first.X0;
            var kept = rows.Count;
            while (kept > 0 && Pieces(rows[kept - 1], 0.9) is [var piece] && (piece.Right - piece.Left > 0.4 * width || rows[kept - 1][0].Top - (kept > 1 ? rows[kept - 2][0].Bottom : 0) > 1.5 * piece.Words[0].Size)) kept--;
            if (rows.Count - kept >= 2)
            {
                rows.RemoveRange(kept, rows.Count - kept);
                inside = [.. rows.SelectMany(r => r)];
                if (inside.Count < 4) continue;
                last = last with { Y0 = inside.Max(w => w.Bottom), Y1 = inside.Max(w => w.Bottom) };
            }
            if (rows.Count < 2) continue; // the head of a page between two lines
            var cuts = chain.Skip(1).SkipLast(1).Select(k => rules[k].Y0).ToList();
            if (Grid(rows, cuts, true) is not { } table) continue;
            foreach (var k in chain) used[k] = rules[k].Y0 <= last.Y0 + 1;
            var bounds = table.Bounds.Union(new(first.X0, first.Y0, last.X1, last.Y1));
            // The headings may stand above the first line and more rows under the last one.
            var (above, below) = (Next(words, bounds, table, true), Next(words, bounds, table, false));
            if (above.Count + below.Count > 0 && Grid([.. above, .. rows, .. below], [.. above.Count > 0 ? [first.Y0] : (double[])[], .. cuts, .. below.Count > 0 ? [last.Y0] : (double[])[]], true) is { } more && more.Columns == table.Columns)
            {
                table = more;
                bounds = bounds.Union(more.Bounds);
                inside.AddRange(above.Concat(below).SelectMany(r => r));
            }
            tables.Add(table with { Bounds = bounds });
            Remove(words, inside);
        }
    }

    /// <summary>Where a table ends whose last line is not its own: at the wide white under rows that stand in columns, when what follows does not. Null when it goes down to the line.</summary>
    private double? Short(List<LayoutWord> words, Rule above, Rule below)
    {
        var rows = LineBuilder.Rows(Between(words, above, below), context);
        var width = above.X1 - above.X0;
        var several = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var size = rows[i].Max(w => w.Size);
            if (i > 0 && several >= 2 && rows[i].Min(w => w.Top) - rows[i - 1].Max(w => w.Bottom) > 1.6 * size)
            {
                // Under the white: a title, a line from side to side, or text in two columns whose lines are full.
                var rest = rows.GetRange(i, Math.Min(8, rows.Count - i));
                context.Work(rest.Sum(r => r.Count));
                var isText = rest.Count(r => Pieces(r, 0.9) is var p && p.Count <= 2 && p.Sum(q => q.Right - q.Left) > 0.8 * width) * 2 >= rest.Count;
                if (isText) return rows[i - 1].Max(w => w.Bottom) + 1;
            }
            if (Pieces(rows[i], 0.9).Count >= 2) several++;
        }
        return null;
    }

    /// <summary>Rows right above or below a table that stand in its columns.</summary>
    private List<List<LayoutWord>> Next(List<LayoutWord> words, Bounds bounds, PlacedTable table, bool isAbove)
    {
        var output = new List<List<LayoutWord>>();
        var near = LineBuilder.Rows(words.FindAll(w => w.Angle == 0 && w.Middle >= bounds.Left - 5 && w.Middle <= bounds.Right + 5 && Math.Min(3, 0.5 * w.Size) is var slack && (isAbove ? w.Bottom <= bounds.Top + slack && w.Bottom > bounds.Top - 60 : w.Top >= bounds.Bottom - slack)), context);
        context.Work(words.Count / 4 + 1);
        if (isAbove) near.Reverse();
        var edge = isAbove ? bounds.Top : bounds.Bottom;
        // Where the columns begin and end, by the cells that take one of them.
        var lanes = table.Cells.Where(c => c.ColumnSpan == 1 && c.Bounds is not null).GroupBy(c => c.Column).ToDictionary(g => g.Key, g => (Left: g.Min(c => c.Bounds!.Value.Left), Right: g.Max(c => c.Bounds!.Value.Right)));
        foreach (var row in near)
        {
            var pieces = Pieces(row, 0.6);
            double top = row.Min(w => w.Top), bottom = row.Max(w => w.Bottom);
            if ((isAbove ? edge - bottom : top - edge) > 1.2 * row[0].Size || pieces.Count < 2 || pieces.Count < 0.5 * table.Columns) break;
            var taken = pieces.Select(p => lanes.Where(l => (p.Left + p.Right) / 2 >= l.Value.Left && (p.Left + p.Right) / 2 < l.Value.Right && p.Left >= l.Value.Left - 3 && p.Right <= l.Value.Right + 3).Select(l => l.Key).DefaultIfEmpty(-1).First()).ToList();
            if (taken.Contains(-1) || taken.Distinct().Count() < taken.Count) break;
            output.Add(row);
            edge = isAbove ? top : bottom;
            if (isAbove && output.Count == 3) break;
        }
        if (isAbove) output.Reverse();
        return output;
    }

    private List<LayoutWord> Between(List<LayoutWord> words, Rule top, Rule bottom)
    {
        context.Work(1 + words.Count / 4);
        return words.FindAll(w => w.Angle == 0 && w.Middle >= top.X0 - 5 && w.Middle <= top.X1 + 5 && (w.Top + w.Bottom) / 2 is var y && y > top.Y0 && y < bottom.Y0);
    }

    /// <summary>Whether a line of text goes on past the ends of the rules, as the note under a chart does. Then the rules are not those of a table.</summary>
    private bool Sticks(List<LayoutWord> words, List<LayoutWord> between, Rule top, Rule bottom)
    {
        context.Work(1 + words.Count / 4);
        if (between.Count == 0) return false;
        foreach (var w in words)
        {
            if (w.Angle != 0 || w.Middle >= top.X0 - 5 && w.Middle <= top.X1 + 5 || (w.Top + w.Bottom) / 2 is var y && (y <= top.Y0 || y >= bottom.Y0) || w.Right < top.X0 - 3 * w.Size || w.Left > top.X1 + 3 * w.Size) continue;
            context.Work(between.Count / 8);
            if (between.Exists(b => Math.Abs(b.Base - w.Base) < 0.2 * w.Size && b.Left - w.Right < 0.5 * w.Size && w.Left - b.Right < 0.5 * w.Size)) return true;
        }
        return false;
    }

    /// <summary>Whether the title of a table is among the words, so that what stands above it belongs to something else.</summary>
    private bool HasCaption(List<LayoutWord> words) => words.Count is > 0 and < 2_000 && LineBuilder.Rows(words, context).Exists(r => r.Count > 1 && Structure.IsCaption(string.Join(' ', r.Take(3).Select(w => w.Text))));

    /// <summary>Whether a line down closes the space between two rules at one of its ends.</summary>
    private bool HasSides(List<Rule> down, Rule top, Rule bottom)
    {
        context.Work(1 + down.Count / 8);
        var middle = (top.Y0 + bottom.Y0) / 2;
        foreach (var v in down) if (v.Y0 <= middle && v.Y1 >= middle && (Math.Abs(v.X0 - top.X0) < 5 || Math.Abs(v.X0 - top.X1) < 5)) return true;
        return false;
    }

    /// <summary>Whether there is only a line or two of text between two lines, far from the upper one and near the lower one: the end of a table and the title of the next.</summary>
    private bool IsTitleOfNext(List<LayoutWord> between, Rule above, Rule below)
    {
        if (between.Count is 0 or > 60) return false;
        double top = between.Min(w => w.Top) - above.Y0, bottom = below.Y0 - between.Max(w => w.Bottom), size = between.Max(w => w.Size);
        return top > 2 * size && top > 1.5 * bottom && LineBuilder.Rows(between, context) is { Count: <= 2 } rows && rows.TrueForAll(r => IsSingle(r, 0.9));
    }

    /// <summary>Whether the words are text in the columns of a page: as wide as each other, and most of their lines full, which those of cells are not.</summary>
    private bool AreFullColumns(List<LayoutWord> words, double width)
    {
        if (words.Count < 60) return false;
        context.Work(words.Count);
        // The notes of the table above go over all the columns.
        var notes = 0;
        var all = LineBuilder.Rows(words, context);
        while (notes < Math.Min(8, all.Count) && IsSingle(all[notes], 0.9) && all[notes][^1].Right - all[notes][0].Left > (notes == 0 ? 0.55 : 0.2) * width) notes++;
        if (notes > 0) words = [.. all.Skip(notes).SelectMany(r => r)];
        if (words.Count < 60) return false;
        var columns = new List<(double Left, double Right, List<LayoutWord> Words)>();
        foreach (var word in words.OrderBy(w => w.Left))
            if (columns.Count > 0 && columns[^1] is var last && word.Left < last.Right + 0.7 * word.Size)
            {
                last.Words.Add(word);
                columns[^1] = last with { Right = Math.Max(last.Right, word.Right) };
            }
            else if (columns.Count == 4) return false;
            else columns.Add((word.Left, word.Right, [word]));
        if (columns.Count < 2 || columns[^1].Right - columns[0].Left < 0.9 * width || columns.Max(c => c.Right - c.Left) > 1.12 * columns.Min(c => c.Right - c.Left)) return false;
        var most = 0;
        return columns.TrueForAll(column =>
        {
            var rows = LineBuilder.Rows(column.Words, context);
            // They are about as long as each other too.
            most = Math.Max(most, rows.Count);
            return rows.Count >= 4 && rows.Count * 2 > most && rows.Count(r => IsSingle(r, 0.9) && r[^1].Right - r[0].Left > 0.8 * (column.Right - column.Left)) >= 0.6 * rows.Count;
        });
    }

    /// <summary>Whether most rows are one text from side to side, or go through columns of text that are all full.</summary>
    private bool IsProse(List<LayoutWord> words, double width)
    {
        if (words.Count == 0) return false;
        var rows = LineBuilder.Rows(words, context);
        int whole = 0, single = 0, run = 0, longest = 0, all = 0;
        var isWide = false;
        var left = words.Min(w => w.Left);
        foreach (var row in rows)
        {
            var isSingle = IsSingle(row, 0.9);
            var part = row[^1].Right - row[0].Left;
            isWide |= part > 0.5 * width;
            if (isSingle) single++;
            // Long lines that all begin further in are those of a wide column beside a narrow one.
            var isAtSide = isSingle && row[0].Left - left < 0.06 * width;
            if (isAtSide && part > 0.7 * width) whole++;
            var isWhole = isAtSide && part > 0.8 * width;
            longest = Math.Max(longest, run = isWhole ? run + 1 : 0);
            if (isWhole) all++;
        }
        if (whole >= 3 && whole * 2 > rows.Count) return true;
        // Paragraphs among other things: lines from side to side that stand under each other.
        if (longest >= 2 && all >= 3) return true;
        if (AreFullColumns(words, width)) return true;
        return rows.Count >= 2 && single == rows.Count && isWide; // a note and the title of the next table
    }

    // ---- columns made by the words alone ----

    private sealed record Piece(int Row, double Left, double Right, List<LayoutWord> Words)
    {
        public int Length => Words.Sum(w => w.Text.Length) + Words.Count - 1;
    }

    /// <summary>Whether no gap parts a row.</summary>
    private static bool IsSingle(List<LayoutWord> row, double apart)
    {
        for (var i = 1; i < row.Count; i++) if (IsApart(row[i - 1], row[i], apart)) return false;
        return true;
    }

    private static bool IsApart(LayoutWord before, LayoutWord word, double apart) =>
        !(word.Left - before.Right <= (word.IsMono && before.IsMono ? Math.Max(apart, 0.9) : apart) * Math.Max(word.Size, before.Size));

    private static List<Piece> Pieces(List<LayoutWord> row, double apart, int number = 0, List<double>? walls = null)
    {
        var output = new List<Piece>();
        var from = 0;
        for (var i = 1; i <= row.Count; i++)
        {
            if (i < row.Count && !IsApart(row[i - 1], row[i], apart) && (walls is null || !walls.Exists(x => x > row[i - 1].Middle && x < row[i].Middle))) continue;
            var words = row.GetRange(from, i - from);
            output.Add(new(number, words[0].Left, words.Max(w => w.Right), words));
            from = i;
        }
        return output;
    }

    private sealed class Lane(double left, double right)
    {
        public double Left = left, Right = right;
        public bool Overlaps(Piece p) => p.Left < Right - 0.5 && p.Right > Left + 0.5;
    }

    /// <summary>Finds the columns in rows of words and makes a table of them, or says that it is none.</summary>
    /// <param name="rows">Rows of words.</param>
    /// <param name="cuts">Heights of lines between the rows.</param>
    /// <param name="isRuled">Whether lines above and below say that it is a table.</param>
    /// <param name="walls">Where lines down part the columns.</param>
    public PlacedTable? Grid(List<List<LayoutWord>> rows, List<double> cuts, bool isRuled, List<double>? walls = null)
    {
        if (rows.Count < 2) return null;
        var pieces = rows.Select((r, i) => Pieces(r, isRuled ? 0.6 : 0.95, i, walls)).ToList();
        context.Work(rows.Sum(r => r.Count) * 4L);
        if (pieces.Count(p => p.Count >= 2) < 2) return null;
        var lanes = Lanes(pieces);
        if (lanes.Count is < 2 or > MostLanes) return null;

        // Which columns each piece takes.
        var placed = new List<(Piece Piece, int First, int Last)>();
        foreach (var row in pieces)
            foreach (var piece in row)
            {
                int first = lanes.FindIndex(l => l.Overlaps(piece)), last = lanes.FindLastIndex(l => l.Overlaps(piece));
                if (first < 0) first = last = Nearest(lanes, piece);
                if (last > first && Each(piece, lanes, first, last) is { } parts) for (var i = 0; i < parts.Count; i++) placed.Add((parts[i], first + i, first + i));
                else placed.Add((piece, first, last));
            }
        context.Work((long)placed.Count * lanes.Count);
        if (!isRuled)
        {
            if (IsList(rows, placed, lanes) || cuts.Count == 0 && lanes.Count == 2 && IsOutline(placed) || IsNoise(rows)) return null;
            var shape = Shape(rows, placed, lanes);
            TableModel.Seen?.Invoke(rows.SelectMany(r => r), shape);
            if (!TableModel.IsTable(shape)) return null;
        }
        if (isRuled && cuts.Count == 0 && IsText(placed, lanes)) return null;
        if (IsChart(rows, placed, lanes)) return null;

        var target = Merged(rows, placed, lanes, cuts);
        var count = target[^1] + 1;
        var cells = new Dictionary<(int Row, int Column), (int Last, List<LayoutWord> Words)>();
        foreach (var (piece, first, last) in placed)
        {
            var key = (target[piece.Row], first);
            // A piece over several columns goes before those under it.
            if (cells.TryGetValue(key, out var there)) cells[key] = (Math.Max(there.Last, last), [.. there.Words, .. piece.Words]);
            else cells[key] = (last, [.. piece.Words]);
        }
        double left = rows.Min(r => r[0].Left), right = rows.Max(r => r.Max(w => w.Right));
        var tops = new double[count + 1];
        Array.Fill(tops, double.MaxValue);
        for (var i = 0; i < rows.Count; i++) tops[target[i]] = Math.Min(tops[target[i]], rows[i].Min(w => w.Top));
        tops[count] = rows.Max(r => r.Max(w => w.Bottom));
        var output = new List<GridCell>();
        for (var r = 0; r < count; r++)
            for (var c = 0; c < lanes.Count;)
            {
                var span = 1;
                List<LayoutWord> words = [];
                if (cells.TryGetValue((r, c), out var cell))
                {
                    words = cell.Words;
                    while (c + span <= cell.Last && !cells.ContainsKey((r, c + span))) span++;
                }
                output.Add(new(r, c, 1, span, words, new(c == 0 ? left : lanes[c].Left, tops[r], c + span == lanes.Count ? right : lanes[c + span].Left, tops[r + 1])));
                c += span;
            }
        var headers = 0;
        if (isRuled && cuts.Count > 0) for (var i = 0; i < rows.Count && rows[i][0].Base < cuts[0]; i++) headers = target[i] + 1;
        return Finished(output, count, lanes.Count, new(left, tops[0], right, tops[count]), headers < count ? headers : 0) is { } table ? table with { HeaderRows = BeforeAmounts(table) } : null;
    }

    /// <summary>
    /// The rows over the first line, as long as they are a header. The rest of a table that was cut by a page or by its own header begins with a row like any other: with numbers in all of its cells, or
    /// with one below nought or with groups, as 3,062.2, which no header has. "Dose | 0.1 | 0.5" may be one.
    /// </summary>
    private static int BeforeAmounts(PlacedTable table)
    {
        var values = new Values.TextValues();
        for (var row = 0; row < table.HeaderRows; row++)
        {
            int filled = 0, amounts = 0;
            bool isSure = false, hasFirst = false;
            foreach (var cell in table.Cells)
            {
                if (cell.Row > row) break;
                if (cell.Row < row || string.IsNullOrWhiteSpace(cell.Text)) continue;
                filled++;
                hasFirst |= cell.Column == 0;
                values.Read(cell.Text, true);
                if (cell.Text.Length < 3 && cell.Text != "0" || values.Content != Values.CellContent.Amount) continue;
                amounts++;
                isSure |= values.Numbers[0] is var number && (number.Sign == Values.Sign.Minus || number.Value >= 1000 && number.End - number.Start > 4);
            }
            if (amounts > 0 && isSure || amounts >= 2 && amounts == filled && hasFirst) return row;
        }
        return table.HeaderRows;
    }

    private List<Lane> Lanes(List<List<Piece>> rows)
    {
        // The rows with the most pieces say where the columns are; a piece that reaches over several of them is a heading of more than one column.
        var lanes = new List<Lane>();
        foreach (var row in rows.OrderByDescending(r => r.Count))
            foreach (var piece in row)
            {
                context.Work(1 + lanes.Count / 4);
                Lane? only = null;
                var hits = 0;
                foreach (var lane in lanes) if (lane.Overlaps(piece)) (only, hits) = (lane, hits + 1);
                if (hits == 0 && lanes.Count <= MostLanes) lanes.Insert(lanes.TakeWhile(l => l.Left < piece.Left).Count(), new(piece.Left, piece.Right));
                else if (hits == 1) (only!.Left, only.Right) = (Math.Min(only.Left, piece.Left), Math.Max(only.Right, piece.Right));
            }
        // Two neighbours are one column when texts run over both more often than they stand in each, or when no row has something in both.
        for (var i = 0; i + 1 < lanes.Count;)
        {
            context.Work(rows.Count);
            int over = 0, both = 0, onlyA = 0, onlyB = 0;
            double size = 0;
            foreach (var row in rows)
            {
                var a = row.Find(lanes[i].Overlaps);
                var b = row.Find(lanes[i + 1].Overlaps);
                if (a is not null && ReferenceEquals(a, b)) over++;
                else if (a is not null && b is not null) both++;
                else if (a is not null) onlyA++;
                else if (b is not null) onlyB++;
                size = Math.Max(size, (a ?? b)?.Words[0].Size ?? 0);
            }
            var isOne = over > both || both == 0 && Math.Min(onlyA, onlyB) <= 2 && lanes[i + 1].Left - lanes[i].Right < 2 * size;
            if (!isOne)
            {
                i++;
                continue;
            }
            lanes[i].Right = Math.Max(lanes[i].Right, lanes[i + 1].Right);
            lanes.RemoveAt(i + 1);
        }
        return lanes;
    }

    /// <summary>
    /// The headings of several columns that stand so close that they look like one text, "2000-2004 2005-2009 2010-2014": each of them stands over the middle of its column, which the words of one long heading do not.
    /// </summary>
    private static List<Piece>? Each(Piece piece, List<Lane> lanes, int first, int last)
    {
        if (piece.Words.Count < last - first + 1) return null;
        var parts = new List<Piece>();
        var at = 0;
        for (var i = first; i <= last; i++)
        {
            var end = at;
            // Up to the middle of the white between this column and the next.
            while (end < piece.Words.Count && (i == last || piece.Words[end].Middle < (lanes[i].Right + lanes[i + 1].Left) / 2)) end++;
            if (end == at) return null;
            var part = new Piece(piece.Row, piece.Words[at].Left, piece.Words[end - 1].Right, piece.Words.GetRange(at, end - at));
            var width = lanes[i].Right - lanes[i].Left;
            var isCentred = Math.Abs(part.Left + part.Right - lanes[i].Left - lanes[i].Right) / 2 < 0.2 * width;
            if (!isCentred && Math.Abs(part.Left - lanes[i].Left) > 2 && Math.Abs(part.Right - lanes[i].Right) > 2) return null;
            parts.Add(part);
            at = end;
        }
        return at == piece.Words.Count ? parts : null;
    }

    private static int Nearest(List<Lane> lanes, Piece piece)
    {
        var best = 0;
        for (var i = 1; i < lanes.Count; i++) if (Distance(lanes[i]) < Distance(lanes[best])) best = i;
        return best;
        double Distance(Lane l) => Math.Max(l.Left - piece.Right, piece.Left - l.Right);
    }

    /// <summary>A chart with lines across it looks like a table with lines between its rows. Its axis gives it away: numbers in even steps, and hardly anything next to them.</summary>
    private static bool IsChart(List<List<LayoutWord>> rows, List<(Piece Piece, int First, int Last)> placed, List<Lane> lanes)
    {
        if (placed.Count > 0.62 * rows.Count * lanes.Count) return false;
        foreach (var column in (int[])[0, lanes.Count - 1])
        {
            var axis = new List<double>();
            foreach (var (piece, first, last) in placed) if (first == column && last == column && piece.Words.Count == 1 && double.TryParse(piece.Words[0].Text.TrimEnd('%').Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture, out var value)) axis.Add(value);
            if (axis.Count >= 3 && axis[0] - axis[1] is var step && (step > 0 || step < 0 && axis.Count >= 4) && axis.Zip(axis.Skip(1), (a, b) => a - b).All(d => Math.Abs(d - step) < 0.01 * Math.Abs(step) + 1e-9)) return true;
        }
        return false;
    }

    /// <summary>The same for a grid of lines: hardly anything is in it, and the numbers at its left or right edge go down in even steps.</summary>
    private static bool IsChart(List<TableCell> cells, int rows, int columns)
    {
        if (rows < 5 || cells.Count(c => c.Text.Length > 0) > 0.62 * rows * columns) return false;
        foreach (var column in (int[])[0, columns - 1])
        {
            double last = double.NaN, step = 0;
            var even = 0;
            foreach (var cell in cells)
            {
                if (cell.Column != column || cell.Text.Length == 0) continue;
                if (!double.TryParse(cell.Text.TrimEnd('%').Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture, out var value)) continue;
                var next = last - value;
                even = next > 0 && Math.Abs(next - step) < 0.01 * next && !(next == 1 && value > 1900) ? even + 1 : 0; // years are no axis
                (last, step) = (value, next);
                if (even >= 2) return true; // three steps alike
            }
        }
        return false;
    }

    private static bool IsText(List<(Piece Piece, int First, int Last)> placed, List<Lane> lanes)
    {
        // Columns of a newspaper: long pieces that fill their column.
        var prose = 0;
        for (var c = 0; c < lanes.Count; c++)
        {
            var inside = placed.Where(p => p.First == c && p.Last == c).Select(p => p.Piece).ToList();
            if (inside.Count >= 3 && inside.Average(p => p.Length) > 26 && inside.Average(p => p.Right - p.Left) > 0.72 * (lanes[c].Right - lanes[c].Left)) prose++;
        }
        return prose >= 2;
    }

    private double[] Shape(List<List<LayoutWord>> rows, List<(Piece Piece, int First, int Last)> placed, List<Lane> lanes)
    {
        var (lines, signs) = Look(rows, placed, lanes, []);
        var wide = placed.Where(p => p.Last > p.First).ToList();
        return TableModel.Look(lines, [true, .. signs.Select(RowModel.IsNew)], lanes.Count, [.. lanes.Select(l => l.Left)], [.. lanes.Select(l => l.Right)], (wide.Count, wide.Select(w => w.Piece.Length).DefaultIfEmpty(0).Max()),
            placed.Count(p => p.First == 0 && p.Last == 0 && Lists.IsMark(p.Piece.Words)), Place(rows[0].Min(w => w.Top), rows[^1].Max(w => w.Bottom)));

        (double, double) Place(double top, double bottom) => ((top - Text.Top) / Math.Max(1, Text.Bottom - Text.Top), (bottom - Text.Top) / Math.Max(1, Text.Bottom - Text.Top));
    }

    /// <summary>The labels of a chart, a list, a table of contents: they stand in columns too, but nobody would call them a table.</summary>
    private static bool IsList(List<List<LayoutWord>> rows, List<(Piece Piece, int First, int Last)> placed, List<Lane> lanes)
    {
        if (!placed.Exists(p => p.Piece.Words.Exists(w => w.Text.Any(char.IsLetter)))) return true;
        // The index of a book: in every column most of the entries end with the numbers of their pages.
        if (rows.Count >= 6 && Enumerable.Range(0, lanes.Count).All(c => placed.Where(p => p.First == c && p.Last == c).ToList() is { Count: >= 4 } own && own.Count(p => IsEntry(p.Piece.Words) || IsReference(p.Piece.Words)) * 2 > own.Count)) return true;
        // One whose entries name sections: "Air changes 10.6", "See also Ventilation".
        if (rows.Count >= 6 && placed.Count(p => IsSee(p.Piece.Words)) >= 2 && placed.Count(p => IsSee(p.Piece.Words) || IsReference(p.Piece.Words)) * 3 > placed.Count) return true;
        // The marks of a list, or the dots of a table of contents.
        var marks = placed.Count(p => p.First == 0 && p.Last == 0 && Lists.IsMark(p.Piece.Words));
        if (marks * 10 > 6 * rows.Count) return true;
        // Page numbers behind the titles of a table of contents.
        if (lanes.Count == 2)
        {
            var numbers = placed.Where(p => p.First == 1 && p.Last == 1).Select(p => p.Piece.Words is [var one] ? one.Text : "").ToList();
            if (numbers.Count >= 4 && numbers.Count(n => n.Length is > 0 and < 6 && (!n.AsSpan().ContainsAnyExceptInRange('0', '9') || !n.AsSpan().ContainsAnyExcept("ivxlc"))) >= 0.8 * numbers.Count)
            {
                var values = numbers.Where(n => n.Length is > 0 and < 6 && !n.AsSpan().ContainsAnyExceptInRange('0', '9')).Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToList();
                if (values.Zip(values.Skip(1), (a, b) => a <= b).Count(ok => ok) >= 0.9 * (values.Count - 1)) return true;
            }
        }
        return rows.Count(r => r.Exists(w => w.Text.Contains("....", StringComparison.Ordinal) || w.Text.Contains("……", StringComparison.Ordinal))) * 3 >= rows.Count;

        static bool IsSee(List<LayoutWord> words) => words is [{ Text: "See" or "see" }, _, ..];
    }

    /// <summary>Titles of sections with nothing between them: "4 Results", "4.1 Who is affected", "4.1.1 The model". Each number follows the one before it as in a book.</summary>
    private static bool IsOutline(List<(Piece Piece, int First, int Last)> placed)
    {
        string? before = null;
        var count = 0;
        var isDeep = false;
        foreach (var (piece, first, _) in placed.OrderBy(p => p.Piece.Row))
        {
            if (first != 0)
            {
                if (count == 0 || !char.IsLetter(piece.Words[0].Text[0])) return false;
                continue;
            }
            if (piece.Words is not [{ Text: { Length: <= 12 } text }] || !char.IsAsciiDigit(text[0]) || text.AsSpan().ContainsAnyExcept("0123456789.")) return false;
            text = text.TrimEnd('.');
            if (before is not null && !Follows(before, text)) return false;
            isDeep |= text.Contains('.');
            before = text;
            count++;
        }
        return count >= 2 && isDeep;

        static bool Follows(string a, string b)
        {
            if (b.Length == a.Length + 2 && b.StartsWith(a, StringComparison.Ordinal) && b.EndsWith(".1", StringComparison.Ordinal)) return true;
            var (from, to) = (a.Split('.'), b.Split('.'));
            if (to.Length > from.Length) return false;
            for (var i = 0; i < to.Length - 1; i++) if (from[i] != to[i]) return false;
            return int.TryParse(from[to.Length - 1], CultureInfo.InvariantCulture, out var x) && int.TryParse(to[^1], CultureInfo.InvariantCulture, out var y) && y == x + 1;
        }
    }

    /// <summary>Whether many of the signs are neither letters nor digits nor what goes with them: the font does not say what its letters are, and columns found among them are chance.</summary>
    private bool IsNoise(List<List<LayoutWord>> rows)
    {
        int all = 0, strange = 0;
        foreach (var row in rows)
            foreach (var word in row)
                foreach (var c in word.Text)
                {
                    all++;
                    // The vowels and tones of Hindi or Thai are marks and not letters.
                    if (!char.IsLetterOrDigit(c) && !char.IsSurrogate(c) && !Usual.Contains(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)) strange++;
                }
        context.Work(all / 4);
        return strange * 5 > all * 2;
    }

    private static readonly System.Buffers.SearchValues<char> Usual = System.Buffers.SearchValues.Create(" .,:;-+%$€£()[]{}±*/~<>='\"’‘“”„–−&#|_•·…✓✔✗✘×� ");

    /// <summary>"Effect on escape routes 2.8": words, and then a section.</summary>
    private static bool IsReference(List<LayoutWord> words) => words.Count >= 2 && char.IsLetter(words[0].Text[0]) && words[^1].Text is var last && char.IsAsciiDigit(last[0]) && !last.AsSpan().ContainsAnyExcept("0123456789.,-\u2013");

    /// <summary>"landlord, duties of, 12, 45–47": words, and then the numbers of pages.</summary>
    private static bool IsEntry(List<LayoutWord> words) =>
        words.Count >= 2 && words[0].Text.Any(char.IsLetter) && words[^1].Text is var last && char.IsAsciiDigit(last[0]) && (!last.AsSpan().ContainsAnyExcept("0123456789.,-\u2013n") && (words[^2].Text[^1] == ',' || last[^1] == ',') || last.TrimEnd(',')[^1] == ')' && last.Contains('(') && last.Contains('.')); // or "7.6(273)"

    /// <summary>For each row of words, the row of the table it belongs to: texts in cells may take more than one line.</summary>
    private int[] Merged(List<List<LayoutWord>> rows, List<(Piece Piece, int First, int Last)> placed, List<Lane> lanes, List<double> cuts)
    {
        var (lines, signs) = Look(rows, placed, lanes, cuts);
        var target = new int[rows.Count];
        var head = Head(lines, cuts);
        var over = placed.Where(p => p.Last > p.First).ToLookup(p => p.Piece.Row);
        var isOver = false; // whether the row being built has a heading over several columns
        var taken = new HashSet<int>(); // the columns with something in them in the row of the table that is being built
        var start = 0; // its first line
        for (int i = 1, group = 0; i < rows.Count; i++)
        {
            foreach (var column in lines[i - 1].Cells.Keys) taken.Add(column);
            var isCut = false;
            for (; group < cuts.Count && lines[i].Base > cuts[group]; group++) isCut |= lines[i - 1].Base <= cuts[group];
            // A text set in the middle of the height of its row stands half a line lower than those beside it.
            isOver |= over[i - 1].Any(h => lines[i].Cells.Keys.Count(c => c >= h.First && c <= h.Last) >= 2);
            var goesOn = !isCut && (lines[i].Base - lines[start].Base < 0.8 * lines[i].Size && !taken.Overlaps(lines[i].Cells.Keys) || i < head && !isOver || !RowModel.IsNew(signs[i - 1]));
            target[i] = target[i - 1] + (goesOn ? 0 : 1);
            if (goesOn) continue;
            start = i;
            isOver = false;
            taken.Clear();
        }
        RowModel.Seen?.Invoke(lines, signs, target);
        return target;
    }

    /// <summary>How many lines at the top are one row of headings: those over the first line across the page, close together and few of them with something in the first column.</summary>
    private static int Head(List<RowModel.Line> lines, List<double> cuts)
    {
        if (cuts.Count == 0) return 0;
        var head = lines.FindIndex(l => l.Base > cuts[0]);
        if (head is < 2 or > 8 || head * 3 > lines.Count) return 0;
        var named = 0;
        for (var i = 0; i < head; i++)
        {
            if (lines[i].Cells.ContainsKey(0)) named++;
            // Sums with nothing in front of them are rows; years are headings.
            foreach (var cell in lines[i].Cells.Values) if (IsNumber(cell.Text) && !(cell.Text.Length <= 4 && !cell.Text.AsSpan().ContainsAnyExceptInRange('0', '9'))) return 0;
            if (i > 0 && lines[i].Base - lines[i - 1].Base > 1.7 * lines[i].Size) return 0;
        }
        return named > Math.Max(1, head / 2) ? 0 : head;
    }

    private (List<RowModel.Line> Lines, List<double[]> Signs) Look(List<List<LayoutWord>> rows, List<(Piece Piece, int First, int Last)> placed, List<Lane> lanes, List<double> cuts)
    {
        context.Work(rows.Count * WorkOfLine);
        var lines = rows.ConvertAll(r => new RowModel.Line(r[0].Base, r.Max(w => w.Size), r.TrueForAll(w => w.IsBold), false, []));
        foreach (var (piece, first, last) in placed)
        {
            var line = lines[piece.Row];
            var text = Said(piece.Words);
            line.Cells[first] = line.Cells.TryGetValue(first, out var before) ? (Longer(before.Text, text), before.Left, piece.Right, before.FirstWord) : (text, piece.Left, piece.Right, piece.Words[0].Right - piece.Words[0].Left);
            if (last > first) lines[piece.Row] = line with { HasWide = true };
        }
        var isCut = new bool[rows.Count];
        for (int i = 1, k = 0; i < rows.Count; i++) while (k < cuts.Count && rows[i][0].Base > cuts[k]) { isCut[i] |= rows[i - 1][0].Base <= cuts[k]; k++; }
        return (lines, RowModel.Look(lines, lanes.Count, [.. lanes.Select(l => l.Left)], [.. lanes.Select(l => l.Right)], isCut));

        // A row may have a hundred thousand pieces in one column.
        string Longer(string text, string more)
        {
            context.Work((text.Length + more.Length) / 8 + 1);
            return text + " " + more;
        }
    }

    private const int WorkOfLine = 200; // what the models do for each line of a table

    private string Said(List<LayoutWord> words)
    {
        var text = string.Join(' ', words.Select(w => w.Text));
        context.Work(text.Length / 8);
        return text;
    }

    internal static bool IsNumber(string text)
    {
        var digits = 0;
        foreach (var c in text)
            if (char.IsAsciiDigit(c)) digits++;
            else if (c is not ('.' or ',' or ' ' or '\u00A0' or '-' or '\u2212' or '+' or '%' or '$' or '€' or '£' or '(' or ')' or '±' or '*' or '/' or ':' or '~' or '<' or '>')) return false;
        return digits > 0;
    }
}
