using Skan.Reading;

namespace Skan.Pdf.Layout;

/// <summary>A part of a page in the order of reading: lines that stand under each other, or a table.</summary>
internal sealed class Region
{
    public List<LayoutLine> Lines { get; init; } = [];
    public PlacedTable? Table { get; init; }
    public Bounds Bounds { get; init; }

    /// <summary>How it is turned, when not like the rest of its page: a table printed sideways beside a column of level text.</summary>
    public Frame? Frame { get; init; }
}

/// <summary>Finds the order in which the parts of a page are read: columns, headlines over them, and tables.</summary>
internal sealed class PageLayout(ReadContext context)
{
    private const int Deepest = 48;

    private readonly TableFinder _tables = new(context);
    private double _body = 10;

    private readonly record struct Item(Bounds Box, LayoutLine? Line, PlacedTable? Table, List<Region>? Aside = null);

    /// <param name="page">The page.</param>
    /// <param name="frame">How it is turned.</param>
    /// <param name="words">Its words. Those that end up in tables are taken out.</param>
    /// <param name="tags">What the tags of the file say of its marks, when they describe tables.</param>
    public List<Region> Read(PageDrawing page, Frame frame, List<LayoutWord> words, List<Tag?>? tags)
    {
        var output = new List<Region>();
        var items = new List<Item>();
        List<Region> last = [];
        int Turned(short angle) => words.Count(w => w.Angle == angle);
        var (up, down) = (Turned(270), Turned(90));
        if (tags is not null) foreach (var table in _tables.Tagged(page, frame, tags, words)) items.Add(new(table.Bounds, null, table));
        context.Work(words.Count / 2);
        foreach (var (angle, count) in ((short, int)[])[(90, down), (270, up)])
        {
            // Words that the tags put into a table are gone, and the letters of the page would bring them back.
            if (count < 12 || Turned(angle) != count || Sideways(page, frame, words, angle) is not var (box, inside, rest)) continue;
            items.Add(new(box, null, null, inside));
            last.AddRange(rest);
        }
        var ledgers = _tables.Ledgers(page, frame, words);
        List<PlacedTable> ruled = [.. _tables.Ruled(page, frame, words), .. _tables.Barred(words)];
        if (ledgers.Count > 0) _tables.Settle(ledgers, ruled, words);
        foreach (var table in ruled) items.Add(new(table.Bounds, null, table));
        var lines = LineBuilder.Lines(words, context);
        _body = Body(lines);
        _tables.Text = lines.Count > 0 ? (lines.Min(l => l.Top), lines.Max(l => l.Bottom)) : (0, 1);
        // What stands at an angle is not part of any column. It is read after the rest.
        foreach (var line in lines) if (line.Angle == 0) items.Add(new(line.Bounds, line, null));
        Cut(items, output, 0);
        foreach (var line in lines) if (line.Angle != 0) output.Add(new() { Lines = [line], Bounds = line.Bounds });
        output.AddRange(last);
        return output;
    }

    /// <summary>
    /// A table that runs up or down a page whose other text is level. Its words are laid out in their own direction, together with the title over it and the notes under it, and taken out of the words of the page.
    /// </summary>
    private (Bounds Box, List<Region> Inside, List<Region> Others)? Sideways(PageDrawing page, Frame frame, List<LayoutWord> words, short angle)
    {
        var turned = new Frame((short)((frame.Turn + angle) % 360));
        var own = WordBuilder.Words(page, turned.Turn, (in g) => !g.IsCopy && g.Angle == turned.Turn && (context.KeepHidden || g.Hidden is null));
        context.Work(own.Count);
        foreach (var word in own) PdfReader.Link(word, turned, page, context);
        var regions = Read(page, turned, own, null).ConvertAll(r => new Region { Lines = r.Lines, Table = r.Table, Bounds = r.Bounds, Frame = turned });
        if (regions.Find(r => r.Table is not null) is not { } first) return null;
        // What stands far from the tables, such as a stamp along the edge of the page, is read after everything else.
        var (box, inside, rest) = (first.Bounds, new List<Region>(), new List<Region>());
        foreach (var region in regions) if (region.Table is not null) box = box.Union(region.Bounds);
        foreach (var region in regions)
        {
            var b = region.Bounds;
            var isNear = b.Left < box.Right && b.Right > box.Left && b.Top < box.Bottom + 4 * _body && b.Bottom > box.Top - 4 * _body;
            (isNear ? inside : rest).Add(region);
            if (isNear) box = box.Union(b);
        }
        var place = frame.In(turned.Out(box));
        // Level text all over it means that it does not stand beside the text but behind it.
        if (words.Count(w => w.Angle == 0 && w.Middle > place.Left && w.Middle < place.Right && (w.Top + w.Bottom) / 2 is var y && y > place.Top && y < place.Bottom) > 5) return null;
        words.RemoveAll(w => w.Angle == angle);
        return (place, inside, rest);
    }

    private static double Body(List<LayoutLine> lines)
    {
        var sizes = new Dictionary<double, int>();
        foreach (var line in lines) foreach (var word in line.Words) sizes[Math.Round(word.Size * 2) / 2] = sizes.GetValueOrDefault(Math.Round(word.Size * 2) / 2) + word.Text.Length;
        return sizes.Count == 0 ? 10 : Math.Max(1, sizes.OrderByDescending(s => s.Value).ThenBy(s => s.Key).First().Key);
    }

    private void Cut(List<Item> items, List<Region> output, int depth)
    {
        if (items.Count == 0) return;
        context.Work(items.Count * 4L);
        if (items.Count > 1 && depth < Deepest)
        {
            if (Unruled(items) is { } split)
            {
                Cut(split.Before, output, depth + 1);
                output.Add(new() { Table = split.Table, Bounds = split.Table.Bounds });
                Cut(split.After, output, depth + 1);
                return;
            }
            if (Columns(items) is { } lane)
            {
                if (Hanging(items, lane) is { } bound)
                {
                    Cut(bound, output, depth + 1);
                    return;
                }
                Cut(items.FindAll(i => i.Box.Right <= lane), output, depth + 1);
                Cut(items.FindAll(i => i.Box.Right > lane), output, depth + 1);
                return;
            }
            // A headline over two columns hides the lane between them, so the rows are taken apart where that brings columns to light, or where the gap is wide.
            if (Gap(items, false, _body * 0.25) is { } row)
            {
                var above = items.FindAll(i => i.Box.Bottom <= row.Middle);
                var below = items.FindAll(i => i.Box.Bottom > row.Middle);
                if (row.Width > _body * 0.9 || Columns(above) is not null || Columns(below) is not null)
                {
                    Cut(above, output, depth + 1);
                    Cut(below, output, depth + 1);
                    return;
                }
            }
            if (Headline(items) is { } head)
            {
                Cut(items.FindAll(i => i.Box.Top < head), output, depth + 1);
                Cut(items.FindAll(i => i.Box.Top >= head), output, depth + 1);
                return;
            }
        }
        // Tables that no lane parts from the text next to them: the text above, the table, the text below.
        foreach (var table in items.Where(i => i.Line is null).OrderBy(i => i.Box.Top).ToList())
        {
            context.Work(items.Count);
            var middle = (table.Box.Top + table.Box.Bottom) / 2;
            Lines(items.FindAll(i => i.Line is not null && (i.Box.Top + i.Box.Bottom) / 2 < middle), output);
            if (table.Aside is { } aside) output.AddRange(aside); else output.Add(new() { Table = table.Table, Bounds = table.Box });
            items = items.FindAll(i => i.Line is not null && (i.Box.Top + i.Box.Bottom) / 2 >= middle);
        }
        Lines(items.FindAll(i => i.Line is not null), output);
    }

    private void Lines(List<Item> items, List<Region> output)
    {
        if (items.Count == 0) return;
        var lines = items.Select(i => i.Line!).OrderBy(l => l.Base).ThenBy(l => l.Left).ToList();
        // Pieces of one row that stand far apart but in no column are read together.
        var rows = new List<LayoutLine>(lines.Count);
        for (int from = 0, end; from < lines.Count; from = end)
        {
            var (row, isSpread) = (lines[from], false);
            var (left, right, level) = (row.Left, row.Right, row);
            for (end = from + 1; end < lines.Count && Math.Abs(lines[end].Base - level.Base) < 0.35 * _body; end++)
            {
                var next = lines[end];
                isSpread |= Math.Max(next.Left - right, left - next.Right) > 2.5 * _body; // nearer than that are the number of a note and its text
                (left, right) = (Math.Min(left, next.Left), Math.Max(right, next.Right));
                if (next.Size > level.Size) level = next; // the largest letters say where the row stands
            }
            if (end > from + 1)
            {
                var pieces = lines.GetRange(from, end - from);
                var startsClause = isSpread && HasNumberInMargin(pieces);
                row = new LayoutLine { IsSpread = isSpread && !startsClause || pieces.Exists(p => p.IsSpread), StartsClause = startsClause || pieces.Exists(p => p.StartsClause) };
                foreach (var word in pieces.SelectMany(p => p.Words).OrderBy(w => w.Left)) row.Add(word);
                row.Finish();
            }
            rows.Add(row);
        }
        output.Add(new() { Lines = rows, Bounds = Around(items) });
    }

    /// <summary>Whether all that stands in the first of two columns are numbers of clauses: "(a)", "1.1". That is a list and no table.</summary>
    private static bool AreClauses(List<List<LayoutLine>> rows, int from, int to)
    {
        var numbers = new List<string>();
        for (var i = from; i <= to; i++)
        {
            if (rows[i].Count < 2) continue;
            var first = rows[i].MinBy(l => l.Left)!;
            if (!Lists.IsNumber(first.Words, out var isPlain) || isPlain) return false;
            numbers.Add(first.Words[^1].Text);
        }
        return Lists.CountOn(numbers); // 1.50, 2.50 and 3.50 are prices
    }

    /// <summary>Whether the only wide gap in a row is that after the number of a clause.</summary>
    private bool HasNumberInMargin(List<LayoutLine> pieces)
    {
        pieces.Sort((a, b) => a.Left.CompareTo(b.Left));
        if (!Lists.IsNumber(pieces[0].Words, out var isPlain) || isPlain) return false;
        for (var i = 2; i < pieces.Count; i++) if (pieces[i].Left - pieces[i - 1].Right > 2.5 * _body) return false;
        return true;
    }

    /// <summary>
    /// The items with the numbers of clauses at the start of their rows, where the numbers hang so far out in the margin that they look like a column: "1.1" and a hand's breadth away its paragraph.
    /// Null when something else stands left of the lane.
    /// </summary>
    private List<Item>? Hanging(List<Item> items, double lane)
    {
        context.Work(items.Count * 4L);
        var (marks, others, plain) = (new List<LayoutLine>(), new List<Item>(), 0);
        foreach (var item in items)
        {
            if (item.Box.Right > lane) { others.Add(item); continue; }
            if (item.Line is not { } line || !Lists.IsNumber(line.Words, out var isPlain)) return null;
            marks.Add(line);
            if (isPlain) plain++;
        }
        var rows = others.Where(i => i.Line is not null).OrderBy(i => i.Line!.Base).ThenBy(i => i.Box.Left).ToList();
        // A paper may count its lines in the margin, or every fifth of them. Those numbers stand for nothing in the text.
        if (plain == marks.Count && marks.Count * 2 > rows.Count) return null;
        marks.Sort((a, b) => a.Base.CompareTo(b.Base));
        if (!Lists.CountOn(marks.ConvertAll(m => m.Words[^1].Text))) return null;
        var bound = new Dictionary<LayoutLine, LayoutLine>(ReferenceEqualityComparer.Instance);
        var at = 0;
        var alone = new List<LayoutLine>();
        foreach (var mark in marks)
        {
            while (at < rows.Count && rows[at].Line!.Base < mark.Base - 0.4 * _body) at++;
            LayoutLine? first = null;
            for (var k = at; k < rows.Count && k < at + 20 && rows[k].Line!.Base <= mark.Base + 0.4 * _body; k++)
                if (rows[k].Line is { } line && (first is null || line.Left < first.Left) && !bound.ContainsKey(line)) first = line;
            if (first is null) alone.Add(mark); else bound[first] = mark;
        }
        if (bound.Count < 2 || alone.Count * 3 > bound.Count) return null;
        var all = new List<Item>(items.Count);
        foreach (var mark in alone) all.Add(new(mark.Bounds, mark, null));
        foreach (var item in others)
        {
            if (item.Line is not { } line || !bound.TryGetValue(line, out var mark)) { all.Add(item); continue; }
            var whole = new LayoutLine { IsSpread = line.IsSpread, StartsClause = true, Role = line.Role };
            foreach (var word in mark.Words) whole.Add(word);
            foreach (var word in line.Words) whole.Add(word);
            whole.Finish();
            all.Add(new(whole.Bounds, whole, null));
        }
        return all;
    }

    private static Bounds Around(IEnumerable<Item> items) => items.Select(i => i.Box).Aggregate((a, b) => a.Union(b));

    /// <summary>The lane between two columns, when there are two.</summary>
    private double? Columns(List<Item> items)
    {
        if (items.Count < 4 || Gap(items, true, _body * 0.9) is not { } lane) return null;
        return IsColumn(items.Where(i => i.Box.Right <= lane.Middle)) && IsColumn(items.Where(i => i.Box.Right > lane.Middle)) && StandSideBySide(items, lane.Middle) ? lane.Middle : null;

        static bool IsColumn(IEnumerable<Item> side)
        {
            var count = 0;
            foreach (var item in side) if (item.Line is null || ++count >= 3) return true;
            return false;
        }
    }

    /// <summary>Whether something left of the lane shares a row with something right of it. Titles in the middle of the page over short lines at its left edge do not.</summary>
    private bool StandSideBySide(List<Item> items, double lane)
    {
        context.Work(items.Count * 4L);
        double left = double.MinValue, right = double.MinValue; // how far down each side has come
        foreach (var item in items.OrderBy(i => i.Box.Top))
        {
            var isLeft = item.Box.Right <= lane;
            if (item.Box.Top < (isLeft ? right : left) - 1) return true;
            if (isLeft) left = Math.Max(left, item.Box.Bottom); else right = Math.Max(right, item.Box.Bottom);
        }
        return false;
    }

    /// <summary>The widest white lane between items, upright or level.</summary>
    private (double Middle, double Width)? Gap(List<Item> items, bool upright, double least)
    {
        if (items.Count < 2) return null;
        context.Work(items.Count * 2L);
        var spans = new (double From, double To)[items.Count];
        for (var i = 0; i < spans.Length; i++) spans[i] = upright ? (items[i].Box.Left, items[i].Box.Right) : (items[i].Box.Top, items[i].Box.Bottom);
        Array.Sort(spans);
        (double, double)? best = null;
        var end = spans[0].To;
        foreach (var (from, to) in spans)
        {
            if (from - end > least) (least, best) = (from - end, ((from + end) / 2, from - end));
            end = Math.Max(end, to);
        }
        return best;
    }

    /// <summary>
    /// The height where columns begin under lines that run over both, when no white row shows it: the first line from which on, for several rows, a lane stays white.
    /// </summary>
    private double? Headline(List<Item> items)
    {
        if (items.Count is < 8 or > 2_000) return null;
        var sorted = items.OrderBy(i => i.Box.Top).ToList();
        // The bottom part has columns; add rows from below until something closes the lane.
        for (var from = 1; from <= Math.Min(12, sorted.Count - 6); from++)
        {
            if (sorted[from].Box.Top <= sorted[from - 1].Box.Top + 1) continue;
            if (Columns(sorted.GetRange(from, sorted.Count - from)) is not null) return sorted[from].Box.Top;
        }
        return null;
    }

    /// <summary>A table without lines: rows one under another whose pieces stand in the same columns.</summary>
    private (List<Item> Before, PlacedTable Table, List<Item> After)? Unruled(List<Item> items)
    {
        var lines = items.Where(i => i.Line is not null).Select(i => i.Line!).OrderBy(l => l.Base).ToList();
        if (lines.Count < 6) return null;
        var rows = new List<List<LayoutLine>>();
        foreach (var line in lines) if (rows.Count > 0 && Math.Abs(rows[^1][0].Base - line.Base) < 0.4 * _body) rows[^1].Add(line); else rows.Add([line]);
        // Whether there are numbers in each row, and in what of it is not bold: asked for again and again.
        var numbers = rows.ConvertAll(r => (Any: r.Exists(l => l.Text.Any(char.IsAsciiDigit)), Plain: r.Exists(l => !l.IsBold && l.Text.Any(char.IsAsciiDigit))));
        for (var from = 0; from < rows.Count; from++)
        {
            if (rows[from].Count < 2) continue;
            int to = from, alone = 0, many = 0;
            var lanes = new List<(double From, double To)>();
            for (var k = from; k < rows.Count; k++)
            {
                context.Work(4 + rows[k].Count * 2 + lanes.Count * 2L);
                var next = Merge(lanes, rows[k]);
                // Several columns that all go on under a wider gap are one table still.
                var gap = k > from ? rows[k].Min(l => l.Top) - rows[k - 1].Max(l => l.Bottom) : 0;
                if (gap > 2.2 * _body && !(gap < 5 * _body && lanes.Count >= 4 && next.Count == lanes.Count && rows[k].Count >= 3 && !IsHeading(rows, numbers, k))) break;
                // The text of one cell may go on for some lines beside empty ones, as long as it keeps to its column.
                if (rows[k].Count >= 2) alone = 0; else if (++alone > (lanes.Count >= 3 && next.Count == lanes.Count && (many >= 2 || lanes.Count >= 5) ? 12 : 1)) break;
                if (next.Count < 2 || next.Count < lanes.Count - 1 && k > from + 1) break;
                lanes = next;
                if (rows[k].Count < 2) continue;
                to = k;
                many++;
            }
            if (many < 3 && !(many == 2 && to == from + 1 && IsPair(rows[from], rows[to]))) continue;
            if (lanes.Count == 2 && AreClauses(rows, from, to))
            {
                from = to;
                continue;
            }
            var inside = rows.GetRange(from, to - from + 1).SelectMany(r => r).ToList();
            var words = LineBuilder.Rows([.. inside.SelectMany(l => l.Words)], context);
            if (_tables.Grid(words, [], false) is not { } table)
            {
                from = to;
                continue;
            }
            var used = new HashSet<LayoutLine>(inside, ReferenceEqualityComparer.Instance);
            var rest = items.FindAll(i => i.Line is null || !used.Contains(i.Line));
            if (rest.Exists(i => i.Box.Bottom > table.Bounds.Top + 1 && i.Box.Top < table.Bounds.Bottom - 1))
            {
                from = to;
                continue;
            }
            return (rest.FindAll(i => i.Box.Top < table.Bounds.Top), table, rest.FindAll(i => i.Box.Top >= table.Bounds.Top));
        }
        return null;
    }

    /// <summary>Whether a row begins another table: titles, with numbers or something less bold in the rows before and after it.</summary>
    private static bool IsHeading(List<List<LayoutLine>> rows, List<(bool Any, bool Plain)> numbers, int at)
    {
        if (at == 0 || at + 1 >= rows.Count || numbers[at].Plain || rows[at].Exists(l => !char.IsLetter(l.Text[0]))) return false;
        return rows[at].TrueForAll(l => l.IsBold) && !rows[at - 1].Exists(l => l.IsBold) && !rows[at + 1].TrueForAll(l => l.IsBold) || numbers[at - 1].Any && numbers[at + 1].Any;
    }

    /// <summary>Two rows make a table when four or more titles stand each over its own value, and most of the values are numbers.</summary>
    private static bool IsPair(List<LayoutLine> titles, List<LayoutLine> values)
    {
        if (titles.Count < 4 || titles.Count != values.Count) return false;
        var (above, under) = (titles.OrderBy(l => l.Left).ToList(), values.OrderBy(l => l.Left).ToList());
        var numbers = 0;
        for (var i = 0; i < above.Count; i++)
        {
            var (a, b) = (above[i], under[i]);
            if (Math.Abs(a.Left - b.Left) > 2 && Math.Abs(a.Right - b.Right) > 2 && Math.Abs(a.Left + a.Right - b.Left - b.Right) > 4) return false;
            if (!char.IsLetter(a.Text[0])) return false;
            if (char.IsAsciiDigit(b.Text[0]) || b.Text.Length > 1 && char.IsAsciiDigit(b.Text[1]) && !b.Text.Any(char.IsLetter)) numbers++; // "$5", "-5", but not "(95%CI)"
        }
        return numbers * 2 > above.Count;
    }

    private static List<(double From, double To)> Merge(List<(double From, double To)> lanes, List<LayoutLine> more)
    {
        var output = new List<(double From, double To)>();
        foreach (var lane in lanes.Concat(more.Select(l => (From: l.Left, To: l.Right))).OrderBy(l => l.From))
            if (output.Count > 0 && lane.From < output[^1].To + 1) output[^1] = (output[^1].From, Math.Max(output[^1].To, lane.To)); else output.Add(lane);
        return output;
    }
}
