using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Puts a table together from rows of cells, as the formats list them.</summary>
internal sealed class TableBuilder(ReadContext context)
{
    private const int WidestCell = 1_000, WidestGap = 1 << 14, MostColumns = 1_000_000;

    private record struct Slot(int Row, int Column, int Rows, int Columns, string Text, IReadOnlyList<TextSpan> Spans);

    private readonly List<Slot> _slots = [];
    private readonly Dictionary<int, int> _above = []; // the last cell that starts in a column
    private readonly List<CellMark> _marks = [];
    private int _row = -1, _column;
    private bool _merged;

    public int Rows => _row + 1;

    /// <summary>How many cells there are, the empty ones included.</summary>
    public int Count => _slots.Count;

    public void Row() => (_row, _column) = (_row + 1, 0);

    /// <summary>Leaves columns out, because nothing is there or a cell before covers them.</summary>
    public void Skip(int columns)
    {
        if (columns <= 0) return;
        _merged = true;
        Move(Math.Min(columns, WidestGap));
    }

    /// <summary>Adds a cell. Listed says whether the format also lists the places a merged cell covers, so that they are left out one by one with <see cref="Skip"/>.</summary>
    public void Add(string text, IReadOnlyList<TextSpan> spans, int columns = 1, int rows = 1, bool listed = false)
    {
        context.Work(4);
        context.Held(200); // the cell that comes of it, without its text
        if (_row < 0) _row = 0;
        (columns, rows) = (Math.Clamp(columns, 1, WidestCell), Math.Max(rows, 1));
        _merged |= columns > 1;
        _above[_column] = _slots.Count;
        _slots.Add(new(_row, _column, rows, columns, text, spans));
        Move(listed ? 1 : columns);
    }

    /// <summary>Takes what was noted about places in the cell that comes next.</summary>
    public void Mark(IReadOnlyList<TextMark> marks)
    {
        foreach (var mark in marks) _marks.Add(new(Math.Max(_row, 0), _column, mark));
    }

    /// <summary>Notes a row that was taken out while changes were tracked, in front of the one that comes next.</summary>
    public void Gone(Revision revision, StringBuilder text)
    {
        if (text.Length == 0) return;
        context.Held(200);
        _marks.Add(new(_row + 1, -1, new(MarkKind.Change, 0) { Revision = revision, Gone = text }));
    }

    /// <summary>Notes comments that were tied to rows or cells that are gone.</summary>
    public void Here(IReadOnlyList<string> comments)
    {
        foreach (var comment in comments) _marks.Add(new(_row + 1, -1, new(MarkKind.Here, 0) { Comment = comment }));
    }

    /// <summary>Notes that a comment is about the cells from the next one on.</summary>
    public void From(string comment, bool isInRow)
    {
        context.Held(150);
        _marks.Add(isInRow ? new(Math.Max(_row, 0), _column, new(MarkKind.From, 0) { Comment = comment }) : new(_row + 1, 0, new(MarkKind.From, 0) { Comment = comment }));
    }

    /// <summary>Notes that it is about nothing behind the last cell.</summary>
    public void To(string comment)
    {
        context.Held(150);
        if (_slots.Count > 0) _marks.Add(new(_slots[^1].Row, _slots[^1].Column, new(MarkKind.To, _slots[^1].Text.Length) { Comment = comment }));
    }

    /// <summary>What was noted, for a table of which nothing else is left; null when there is nothing.</summary>
    public Trace? Left(BlockRole role) => _marks.Count == 0 ? null : Loose(_marks, role);

    /// <summary>What was taken out in front of the only cell or after it, in rows and in cells that are gone.</summary>
    public Trace? Left(BlockRole role, bool after)
    {
        var only = (_slots[0].Row, _slots[0].Column);
        return _marks.FindAll(m => (m.Row, m.Column) != only && (m.Row, m.Column).CompareTo(only) > 0 == after) is { Count: > 0 } marks ? Loose(marks, role) : null;
    }

    private static Trace Loose(List<CellMark> marks, BlockRole role)
    {
        for (var i = 1; i < marks.Count; i++) Part(marks[i - 1], marks[i]);
        return new([.. marks.Select(m => m.Mark with { At = 0 })]) { Role = role };
    }

    /// <summary>Keeps apart what was taken out of two cells, or two rows, when nothing is left between them.</summary>
    private static void Part(CellMark one, CellMark next)
    {
        if (one.Mark.Gone is { } gone && Between(one, next) is not '\0' and var sign) gone.Append(sign);
    }

    /// <summary>The sign between what was taken out of two places, when it makes one change; otherwise 0.</summary>
    private static char Between(CellMark one, CellMark next)
    {
        if (one.Mark.Gone is null || next.Mark.Gone is null || next.Mark.Revision is not { } revision || one.Mark.Revision?.Joins(revision) != true) return '\0';
        return one.Column >= 0 && (one.Row, one.Column) == (next.Row, next.Column) ? '\0' : one.Row == next.Row && one.Column >= 0 ? '\t' : '\n';
    }

    // No program makes a table so wide, and the number of the column must not run over.
    private void Move(int columns)
    {
        if ((_column += columns) > MostColumns) throw new ReadStopped(ReadRejection.TooLarge, $"A table has more than {MostColumns} columns.");
    }

    /// <summary>A cell that only goes on with the one above it.</summary>
    public void Below(int columns)
    {
        if (_above.TryGetValue(_column, out var index) && _slots[index] is var above && above.Row + above.Rows == _row)
        {
            _slots[index] = above with { Rows = above.Rows + 1 };
            Move(above.Columns);
        }
        else Add("", [], columns);
    }

    /// <summary>A cell that only goes on with the one to its left.</summary>
    public void Beside(int columns)
    {
        if (_slots.Count == 0 || _slots[^1] is var left && left.Row != _row)
        {
            Add("", [], columns);
            return;
        }
        columns = Math.Clamp(columns, 1, WidestCell);
        _slots[^1] = left with { Columns = left.Columns + columns };
        _merged = true;
        Move(columns);
    }

    /// <summary>The table, or null when there is no text in it.</summary>
    public Table? Build(string? name = null, int headers = 0, int? page = null, BlockRole role = BlockRole.Body, Bounds? bounds = null)
    {
        if (!_slots.Exists(s => s.Text.Length > 0)) return null;
        if (_merged) context.Work(_slots.Count * 4L);
        var starts = _merged ? Starts() : null;
        var cells = new List<TableCell>(_slots.Count(s => s.Text.Length > 0));
        var width = 0;
        foreach (var slot in _slots)
        {
            var column = Rank(slot.Column);
            var end = Math.Max(column + 1, Rank(slot.Column + slot.Columns));
            width = Math.Max(width, end);
            if (slot.Text.Length == 0) continue;
            cells.Add(new(slot.Row, column, slot.Text) { Spans = slot.Spans, RowSpan = Math.Min(slot.Rows, Rows - slot.Row), ColumnSpan = end - column });
        }
        return new Table(Rows, width, cells)
        {
            Name = name, HeaderRows = Math.Min(headers, Rows), Page = page, Role = role, Bounds = bounds,
            Marks = _marks.Count == 0 ? [] : _marks.ConvertAll(m => m.Column < 0 ? m : m with { Column = Math.Min(Rank(m.Column), width - 1) }),
        };

        int Rank(int column)
        {
            if (starts is null) return column;
            var at = starts.BinarySearch(column);
            return at < 0 ? ~at : at;
        }
    }

    /// <summary>Columns in which some cell starts. The grid of a Word table has more, for example where the edges of two rows are a hair apart.</summary>
    private List<int> Starts()
    {
        var starts = _slots.Select(s => s.Column).Distinct().ToList();
        starts.Sort();
        return starts;
    }

    /// <summary>Writes what lies in a cell as one text. A table in a cell becomes lines with tabs, since cells hold only text.</summary>
    public static (string Text, IReadOnlyList<TextSpan> Spans) Flat(List<Block> blocks, ReadContext context, List<Block>? pictures = null) => Flat(blocks, context, pictures, out _);

    public static (string Text, IReadOnlyList<TextSpan> Spans) Flat(List<Block> blocks, ReadContext context, List<Block>? pictures, out IReadOnlyList<TextMark> marks)
    {
        if (blocks is [TextBlock and not ListItem { Marker: not null } and var only])
        {
            marks = only.Marks;
            return (only.Text, only.Spans);
        }
        var text = new TextBuilder();
        // An item of a list is written with its bullet only when there is more in the cell, and what is gone is not more.
        var alone = blocks.Count(b => b is not Trace) == 1;
        var isAfterTrace = false;
        foreach (var block in blocks)
        {
            if (block is Picture) { pictures?.Add(block); continue; }
            if (block is Trace trace) { text.Append(context, text.Length, trace.Marks, '\n'); isAfterTrace = true; continue; }
            var between = isAfterTrace ? '\n' : '\0'; // what is gone from the start of this paragraph does not run into the one that is gone in front of it
            isAfterTrace = false;
            if (alone && block is ListItem { Marker: null } bare)
            {
                text.Append(bare.Text, bare.Spans, bare.Marks, context, between);
                continue;
            }
            if (text.Length > 0) text.Text.Append('\n');
            switch (block)
            {
                case ListItem item:
                    text.Append((item.Marker ?? "•") + " ");
                    text.Append(item.Text, item.Spans, item.Marks, context, between);
                    break;
                case TextBlock other: text.Append(other.Text, other.Spans, other.Marks, context, between); break;
                case Table table: Lines(table, text, context); break;
            }
        }
        context.Work(text.Length / 16);
        return text.Take(out _, out marks);
    }

    private static void Lines(Table table, TextBuilder to, ReadContext context)
    {
        var row = table.Cells[0].Row;
        var (mark, last) = (0, -1);
        for (var i = 0; i < table.Cells.Count; i++)
        {
            var cell = table.Cells[i];
            if (i > 0) to.Text.Append(cell.Row == row ? '\t' : '\n');
            row = cell.Row;
            // What was noted about rows that are gone and cells that are empty now belongs where the next text begins.
            for (; mark < table.Marks.Count && table.Marks[mark] is var (markRow, markColumn, one) && (markRow < cell.Row || markRow == cell.Row && markColumn <= cell.Column); mark++)
                Put(markRow == cell.Row && markColumn == cell.Column ? to.Length : to.Length - one.At);
            to.Append(cell.Text, cell.Spans);
        }
        for (; mark < table.Marks.Count; mark++) Put(to.Length - table.Marks[mark].Mark.At);

        void Put(int at)
        {
            var sign = last == to.Length ? Between(table.Marks[mark - 1], table.Marks[mark]) : '\0';
            last = to.Length;
            to.Append(context, at, [table.Marks[mark].Mark], sign);
        }
    }
}
