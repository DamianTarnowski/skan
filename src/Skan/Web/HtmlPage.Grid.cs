using System.Text;
using Skan.Reading;

namespace Skan.Web;

internal sealed partial class HtmlPage
{
    /// <summary>
    /// A table that is being read. The blocks of its cells go to the page as they come; the table only notes where each cell begins and ends. When it turns out to hold data, the blocks become
    /// its cells; when it only lays out the page, as in most mails, they are already where they belong.
    /// </summary>
    private sealed class Grid(int start)
    {
        private const int LongestDataCell = 1_000;

        private readonly record struct Cell(int Row, int Column, int Rows, int Columns, int Group, bool Header, int Start, int End);

        private readonly List<Cell> _cells = [];
        private readonly List<int> _groups = [];
        private int[] _busy = new int[8];
        private Cell _cell;
        private int _row = -1, _column, _groupStart, _head, _width, _caption;
        private string? _name;

        public void StartRow()
        {
            _row++;
            _column = 0;
        }

        public void StartGroup(ReadContext context)
        {
            if (_row + 1 > _groupStart) EndGroup(false, context);
        }

        public void EndGroup(bool head, ReadContext context)
        {
            context.Work(_busy.Length / 16);
            if (head && _head == _groupStart) _head = _row + 1;
            _groupStart = _row + 1;
            _groups.Add(_groupStart);
            Array.Clear(_busy); // a cell never reaches into the next group
        }

        public void StartCell(bool header, int columns, int rows, int at, ReadContext context)
        {
            while (_column < _busy.Length && _busy[_column] > _row)
            {
                _column++;
                context.Work();
            }
            context.Work(columns);
            context.Held(150); // for the cell and the paragraph in it; "<td>a" has five bytes
            if (_column + columns > _busy.Length)
            {
                var length = Math.Max(_busy.Length * 2, _column + columns);
                context.Held((length - _busy.Length) * 8L); // once here, and once more for the numbers of the columns
                Array.Resize(ref _busy, length);
            }
            var width = 1;
            while (width < columns && _busy[_column + width] <= _row) width++;
            rows = rows <= 0 ? int.MaxValue / 2 : Math.Min(rows, 65_534);
            if (rows > 1) _busy.AsSpan(_column, width).Fill(_row + rows);
            _cell = new(_row, _column, rows, width, _groups.Count, header, at, at);
            _column += width;
            _width = Math.Max(_width, _column);
        }

        public void EndCell(int at) => _cells.Add(_cell with { End = at });

        public void StartCaption(int at) => _caption = at;

        public void EndCaption(List<Block> blocks, ReadContext context)
        {
            context.Work(1 + blocks.Count - _caption);
            if (_name is null)
            {
                _name = Join(blocks, _caption, blocks.Count).Text.Replace('\n', ' ');
                context.Work(_name.Length / 8); // a caption in a caption is written out again
            }
            blocks.RemoveRange(_caption, blocks.Count - _caption);
        }

        /// <summary>The number of the first block after the start of the table.</summary>
        public int Start => start;

        /// <param name="blocks">The blocks of the page.</param>
        /// <param name="context">Limits.</param>
        /// <param name="onlyLooks">Whether it is known that the table only lays out the page.</param>
        /// <returns>Whether it holds data and its blocks became one.</returns>
        public bool Finish(List<Block> blocks, ReadContext context, bool onlyLooks)
        {
            EndGroup(false, context);
            context.Work(blocks.Count - start); // what stands in the table is moved once for every table around it
            if (_name is { Length: 0 }) _name = null;
            if (onlyLooks || !HoldsData(blocks, context))
            {
                if (_name is not null) blocks.Insert(start, new Paragraph(_name));
                return false;
            }

            var columns = Columns(context);
            var cells = new List<TableCell>(_cells.Count);
            List<Block>? outside = null;
            int next = start, width = 0, plain = _row + 1;
            foreach (var cell in _cells)
            {
                context.Work(1 + cell.End - cell.Start);
                for (; next < cell.Start; next++) (outside ??= []).Add(blocks[next]);
                next = Math.Max(next, cell.End);
                var (text, spans) = Join(blocks, cell.Start, cell.End);
                context.Work(text.Length / 8 + spans.Count); // a table in a table is written out again for every one around it
                var column = columns[cell.Column];
                width = Math.Max(width, column + 1);
                if (text.Length == 0)
                {
                    for (var i = cell.Start; i < cell.End; i++) (outside ??= []).Add(blocks[i]); // pictures nobody described
                    continue;
                }
                if (!cell.Header) plain = Math.Min(plain, cell.Row);
                var last = cell.Column + cell.Columns < columns.Length ? columns[cell.Column + cell.Columns] : columns[^1];
                cells.Add(new(cell.Row, column, text) { Spans = spans, ColumnSpan = Math.Max(1, last - column), RowSpan = Math.Min(cell.Rows, _groups[cell.Group] - cell.Row) });
            }
            for (; next < blocks.Count; next++) (outside ??= []).Add(blocks[next]);
            blocks.RemoveRange(start, blocks.Count - start);
            if (outside is not null) blocks.AddRange(outside);
            // A table is nothing but headers only when somebody used them for their looks.
            var headers = _head > 0 ? _head : plain;
            blocks.Add(new Table(_row + 1, width, cells) { Name = _name, HeaderRows = headers > _row ? 0 : headers });
            return true;
        }

        /// <summary>The number of each column when those in which no cell begins are left out; Word and Excel make many of them.</summary>
        private int[] Columns(ReadContext context)
        {
            context.Work(_width);
            var numbers = new int[_width + 1];
            foreach (var cell in _cells) numbers[cell.Column + 1] = 1;
            for (var i = 1; i < numbers.Length; i++) numbers[i] += numbers[i - 1];
            // numbers[c] is now how many columns begin before c, which is the number of column c.
            return numbers;
        }

        private bool HoldsData(List<Block> blocks, ReadContext context)
        {
            // Tables in tables look at the same blocks again and again, so one that has a single column, as those that only frame something do, is not looked at.
            context.Work(_cells.Count);
            if (!_cells.Exists(c => c.Column != _cells[0].Column)) return false;
            int first = -1, firstRow = -1;
            bool columns = false, rows = false, header = false, rich = false, item = false, wordy = false;
            foreach (var cell in _cells)
            {
                context.Work(1 + (cell.End - cell.Start) / 4); // tables in tables look at the same blocks again
                var length = 0;
                for (var i = cell.Start; i < cell.End; i++)
                {
                    rich |= blocks[i] is Table or Heading or Code;
                    item |= blocks[i] is ListItem;
                    length += blocks[i] switch { TextBlock text => text.Text.Length, Picture { Description: { } words } => words.Length, Table => 1, _ => 0 };
                }
                if (length == 0) continue;
                header |= cell.Header;
                wordy |= length > LongestDataCell;
                if (first < 0) (first, firstRow) = (cell.Column, cell.Row);
                columns |= cell.Column != first;
                rows |= cell.Row != firstRow;
            }
            if (!columns) return false;
            if (header || _head > 0) return true;
            return !rich && !wordy && (rows || !item);
        }

        /// <summary>The text of a cell: its blocks, each on its own line.</summary>
        private static (string Text, IReadOnlyList<TextSpan> Spans) Join(List<Block> blocks, int from, int to)
        {
            if (from == to) return ("", []);
            if (to - from == 1 && blocks[from] is Paragraph only) return (only.Text, only.Spans);
            var text = new StringBuilder();
            var spans = new List<TextSpan>();
            for (var i = from; i < to; i++)
            {
                var line = text.Length;
                if (line > 0) text.Append('\n');
                var body = text.Length;
                switch (blocks[i])
                {
                    case ListItem item:
                        text.Append(' ', Math.Min(item.Level, 12) * 2).Append(item.Marker ?? "-").Append(' ');
                        Body(item);
                        break;
                    case TextBlock block: Body(block); break;
                    case Picture { Description: { } description }: text.Append(description); break;
                    case Table inner: Inner(inner); break;
                }
                if (text.Length == body) text.Length = line;
            }
            return (text.ToString(), spans);

            void Body(TextBlock block)
            {
                foreach (var span in block.Spans) spans.Add(span with { Start = span.Start + text.Length });
                text.Append(block.Text);
            }

            void Inner(Table table)
            {
                var row = -1;
                foreach (var cell in table.Cells)
                {
                    if (row >= 0) text.Append(cell.Row == row ? " | " : "\n");
                    row = cell.Row;
                    foreach (var span in cell.Spans) spans.Add(span with { Start = span.Start + text.Length });
                    text.Append(cell.Text);
                }
            }
        }
    }
}
