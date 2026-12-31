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
        return new Table(Rows, width, cells) { Name = name, HeaderRows = Math.Min(headers, Rows), Page = page, Role = role, Bounds = bounds };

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
    public static (string Text, IReadOnlyList<TextSpan> Spans) Flat(List<Block> blocks, ReadContext context, List<Block>? pictures = null)
    {
        if (blocks is [TextBlock and not ListItem { Marker: not null } and var only]) return (only.Text, only.Spans);
        var text = new TextBuilder();
        foreach (var block in blocks)
        {
            if (block is Picture) { pictures?.Add(block); continue; }
            if (text.Length > 0) text.Text.Append('\n');
            switch (block)
            {
                case ListItem item:
                    text.Append((item.Marker ?? "•") + " ");
                    text.Append(item.Text, item.Spans);
                    break;
                case TextBlock other: text.Append(other.Text, other.Spans); break;
                case Table table: Lines(table, text); break;
            }
        }
        context.Work(text.Length / 16);
        return text.Take();
    }

    private static void Lines(Table table, TextBuilder to)
    {
        var row = table.Cells[0].Row;
        for (var i = 0; i < table.Cells.Count; i++)
        {
            var cell = table.Cells[i];
            if (i > 0) to.Text.Append(cell.Row == row ? '\t' : '\n');
            row = cell.Row;
            to.Append(cell.Text, cell.Spans);
        }
    }
}
