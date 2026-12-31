using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// Makes tables of the cells of a sheet. People put several tables on one sheet with nothing but empty space between them. Two empty rows part them; empty columns only where both sides
/// are plainly tables of their own, because a form also has empty columns between a name and its value. Rows and columns with nothing in them are left out: the address of a cell says where it was.
/// </summary>
internal static class SheetTables
{
    private const int EmptyRowsBetween = 2, MostHeaders = 5;

    internal readonly record struct Area(int Top, int Left, int Bottom, int Right);

    internal readonly record struct Cell(int Row, int Column, string Text, IReadOnlyList<TextSpan> Spans, double? Number, string? Formula, HiddenReason? Unseen);

    /// <summary>Cells that follow one another.</summary>
    private readonly record struct Run(PieceList<Cell> Cells, int From, int Count)
    {
        public ref Cell this[int index] => ref Cells[From + index];
    }

    public static IEnumerable<Table> Make(PieceList<Cell> cells, List<Area> merged, List<Area> headers, int frozen, Dictionary<(int, int), object>? exact, string name, int page, ReadContext context)
    {
        var spans = new Dictionary<(int, int), Area>();
        foreach (var area in merged) spans.TryAdd((area.Top, area.Left), area);
        foreach (var band in Bands(new(cells, 0, cells.Count), spans, context))
            foreach (var part in Sides(band, spans, context))
                yield return Make(part, spans, headers, frozen, exact, name, page, context);
    }

    /// <summary>Parts cells at every gap of empty rows.</summary>
    private static List<Run> Bands(Run cells, Dictionary<(int, int), Area> spans, ReadContext context)
    {
        var bands = new List<Run>();
        var columns = new HashSet<int>();
        int from = 0, last = 0, rows = 0, row = 0;
        for (var i = 0; i < cells.Count; i++)
        {
            ref readonly var cell = ref cells[i];
            // Cells strewn about would make a table with far more empty places than cells, so such a sheet is cut into several.
            if (i > from && cell.Row > last && (cell.Row - last > EmptyRowsBetween || (long)rows * columns.Count > 10_000 + 10L * (i - from)))
            {
                bands.Add(new(cells.Cells, cells.From + from, i - from));
                (from, rows) = (i, 0);
                columns.Clear();
            }
            if (i == from || cell.Row != row) rows++;
            row = cell.Row;
            columns.Add(cell.Column);
            last = Math.Max(last, spans.Count > 0 && spans.TryGetValue((cell.Row, cell.Column), out var area) ? area.Bottom : cell.Row);
        }
        if (cells.Count > from) bands.Add(new(cells.Cells, cells.From + from, cells.Count - from));
        context.Work(cells.Count);
        return bands;
    }

    /// <summary>What a column, or all columns on one side of a gap, hold.</summary>
    private record struct Extent(int Cells, int Columns, int Top, int Bottom)
    {
        public static Extent None => new(0, 0, int.MaxValue, 0);
        public readonly Extent With(Extent other) => new(Cells + other.Cells, Columns + other.Columns, Math.Min(Top, other.Top), Math.Max(Bottom, other.Bottom));
        public readonly bool IsTable => Columns >= 2 && Bottom > Top && Cells >= 0.6 * Columns * (Bottom - Top + 1);
    }

    /// <summary>Parts a band where an empty column has a full table on both sides, and the two do not go row by row together.</summary>
    private static List<Run> Sides(Run band, Dictionary<(int, int), Area> spans, ReadContext context)
    {
        var columns = new Dictionary<int, (Extent Extent, int Right)>();
        for (var i = 0; i < band.Count; i++)
        {
            ref readonly var cell = ref band[i];
            var area = spans.Count > 0 && spans.TryGetValue((cell.Row, cell.Column), out var found) ? found : new(cell.Row, cell.Column, cell.Row, cell.Column);
            var here = columns.TryGetValue(cell.Column, out var known) ? known : (Extent.None with { Columns = 1 }, cell.Column);
            columns[cell.Column] = (here.Item1.With(new(1, 0, area.Top, area.Bottom)), Math.Max(here.Item2, area.Right));
        }
        var list = columns.OrderBy(c => c.Key).ToArray();
        var after = new Extent[list.Length + 1];
        after[^1] = Extent.None;
        for (var i = list.Length - 1; i >= 0; i--) after[i] = after[i + 1].With(list[i].Value.Extent);
        var before = Extent.None;
        var right = 0;
        var cuts = new List<int>();
        foreach (var (i, (column, (extent, reach))) in list.Index())
        {
            var gap = column - right - 1;
            if (gap >= 1 && i > 0 && before.IsTable && after[i].IsTable && (gap >= 2 || before.Top != after[i].Top || before.Bottom != after[i].Bottom))
            {
                cuts.Add(column);
                before = Extent.None;
            }
            before = before.With(extent);
            right = Math.Max(right, reach);
        }
        if (cuts.Count == 0) return [band];
        var sides = new List<PieceList<Cell>>();
        for (var i = 0; i <= cuts.Count; i++) sides.Add(new());
        context.Work(band.Count);
        for (var i = 0; i < band.Count; i++)
        {
            ref readonly var cell = ref band[i];
            var side = cuts.BinarySearch(cell.Column);
            sides[side >= 0 ? side + 1 : ~side].Add(cell);
        }
        // A side may be lower than the other and so have a gap of rows of its own.
        return [.. sides.SelectMany(side => Bands(new(side, 0, side.Count), spans, context))];
    }

    private static Table Make(Run cells, Dictionary<(int, int), Area> spans, List<Area> headers, int frozen, Dictionary<(int, int), object>? exact, string name, int page, ReadContext context)
    {
        var rows = new List<int>();
        var known = new HashSet<int>();
        for (var i = 0; i < cells.Count; i++)
        {
            ref readonly var cell = ref cells[i];
            if (rows.Count == 0 || rows[^1] != cell.Row) rows.Add(cell.Row);
            known.Add(cell.Column);
        }
        List<int> columns = [.. known.Order()];
        var made = new List<TableCell>(cells.Count);
        var row = 0;
        for (var i = 0; i < cells.Count; i++)
        {
            ref readonly var cell = ref cells[i];
            while (rows[row] != cell.Row) row++;
            if ((i & 0xFFF) == 0) cells.Cells.Leave(cells.From + i); // the tables are made in the order of the cells, and hold millions of them once more
            var column = columns.BinarySearch(cell.Column);
            var one = new TableCell(row, column, cell.Text) { Number = cell.Number, Formula = cell.Formula, Address = SheetCells.Address(cell.Row, cell.Column), Spans = cell.Spans, Page = null };
            if (exact is not null && exact.TryGetValue((cell.Row, cell.Column), out var whole)) one = one with { Exact = whole };
            if (spans.Count > 0 && spans.TryGetValue((cell.Row, cell.Column), out var area)) one = one with { RowSpan = Upto(rows, area.Bottom) - row, ColumnSpan = Upto(columns, area.Right) - column };
            made.Add(one);
        }
        var top = 0;
        context.Work(headers.Count);
        foreach (var header in headers)
            if (header.Top == rows[0] && header.Left <= columns[^1] && header.Right >= columns[0]) top = Upto(rows, header.Bottom);
        if (top == 0 && frozen > 0 && Upto(rows, frozen) is >= 1 and <= MostHeaders and var above && above < rows.Count) top = above;
        return new(rows.Count, columns.Count, made) { Name = name.Length > 0 ? name : null, HeaderRows = top, Page = page };
    }

    /// <summary>How many of the numbers, which are in order, are not over this one.</summary>
    private static int Upto(List<int> numbers, int most)
    {
        var at = numbers.BinarySearch(most);
        return at < 0 ? ~at : at + 1;
    }
}
