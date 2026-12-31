using System.Buffers.Binary;
using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Reads Word 97–2003 documents ([MS-DOC]). The text of such a file is one long string with marks in it; what a stretch of it is, tables of places tell.</summary>
internal sealed class DocReader
{
    private const int MostNested = 16, LongestCode = 4_096, LongestStretch = 4_096;

    private readonly ReadContext _context;
    private readonly DocFile _file;
    private readonly DocDrawings _drawings;
    private readonly Dictionary<int, string> _marks = []; // the numbers of notes, by their places in the text
    private readonly Dictionary<int, int> _shapes = []; // the shapes that float, by the places they are tied to
    private readonly Dictionary<int, (int From, int To)> _boxes = []; // the text in shapes

    private DocReader(ReadOnlyMemory<byte> data, ReadContext context)
    {
        _context = context;
        _file = new(data, context);
        _drawings = new(_file, context);
    }

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => new DocReader(data, context).Read();

    private Document Read()
    {
        var footnotes = Marks(DocFile.FootnoteMarks, ListNumbers.Plain);
        var endnotes = Marks(DocFile.EndnoteMarks, ListNumbers.Roman);
        var (places, records) = _file.Places(DocFile.Shapes, 26);
        _context.Held(places.Length * 40L);
        for (var i = 0; i < places.Length - 1; i++) _shapes.TryAdd(places[i], DocFile.I32(records, i * 26));
        (places, records) = _file.Places(DocFile.BoxTexts, 22);
        var boxes = _file.Range(6);
        _context.Held(places.Length * 40L);
        for (var i = 0; i < places.Length - 1; i++) _boxes.TryAdd(DocFile.I32(records, i * 22 + 14), Within(boxes, places[i], places[i + 1]));

        var known = _boxes.Count > 0; // they are taken out as they are read
        var text = new List<Block>();
        var (from, to) = _file.Range(0);
        new Story(this, text, BlockRole.Body, true).Read(from, to);
        // Boxes whose place is not known, because they are part of a group.
        if (!known) new Story(this, text, BlockRole.Body).Read(boxes.From, boxes.To);
        foreach (var box in _boxes.Values) new Story(this, text, BlockRole.Body).Read(box.From, box.To);
        Notes(text, 1, DocFile.FootnoteTexts, footnotes);
        Notes(text, 5, DocFile.EndnoteTexts, endnotes);
        (from, to) = _file.Range(4);
        new Story(this, text, BlockRole.Comment).Read(from, to);

        var before = new List<Block>();
        Headers(before, text);
        (from, to) = _file.Range(7);
        new Story(this, before, BlockRole.PageHeader).Read(from, to);
        text.InsertRange(0, before);
        return new() { Format = DocumentFormat.Doc, Blocks = text, Info = _file.Info };
    }

    private static (int From, int To) Within((int From, int To) range, int from, int to)
    {
        from = (int)Math.Clamp((long)range.From + from, range.From, range.To);
        return (from, (int)Math.Clamp((long)range.From + to, from, range.To));
    }

    private List<string?> Marks(int part, Func<int, string> format)
    {
        var (places, records) = _file.Places(part, 2);
        var marks = new List<string?>();
        var number = 0;
        _context.Held(places.Length * 80L); // the number as text, and twice where it is kept
        for (var i = 0; i < places.Length - 1; i++)
        {
            // A zero says that the note has a mark of its own, which stands in the text.
            marks.Add(DocFile.U16(records, i * 2) != 0 ? format(++number) : null);
            if (marks[i] is { } mark) _marks.TryAdd(places[i], mark);
        }
        return marks;
    }

    private void Notes(List<Block> to, int kind, int part, List<string?> marks)
    {
        var range = _file.Range(kind);
        if (range.To <= range.From) return;
        var (places, _) = _file.Places(part, 0);
        if (places.Length < marks.Count + 1 || marks.Count == 0) new Story(this, to, BlockRole.Footnote).Read(range.From, range.To);
        else
            for (var i = 0; i < marks.Count; i++)
            {
                var (from, end) = Within(range, places[i], places[i + 1]);
                new Story(this, to, BlockRole.Footnote) { Mark = marks[i] }.Read(from, end);
            }
    }

    /// <summary>Every section has six headers and footers, and most only repeat those before.</summary>
    private void Headers(List<Block> before, List<Block> after)
    {
        var range = _file.Range(2);
        var (places, _) = _file.Places(DocFile.HeaderTexts, 0);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 6; i < places.Length - 1; i++) // the first six are the lines above notes
        {
            var (from, to) = Within(range, places[i], places[i + 1]);
            if (to <= from) continue;
            var header = (i % 6) is 0 or 1 or 4;
            var blocks = new List<Block>();
            new Story(this, blocks, header ? BlockRole.PageHeader : BlockRole.PageFooter).Read(from, to);
            foreach (var block in blocks)
                if (block is not TextBlock text || seen.Add((header ? "h" : "f") + text.Text)) (header ? before : after).Add(block);
        }
    }

    /// <summary>A row of a table with the edges of its cells.</summary>
    private sealed record Row(List<(string Text, IReadOnlyList<TextSpan> Spans)> Cells, int[]? Edges, int[]? Merged, bool Header);

    /// <summary>A table that is being read.</summary>
    private sealed class Open
    {
        public List<Row> Rows { get; } = [];
        public List<(string Text, IReadOnlyList<TextSpan> Spans)> Cells { get; set; } = [];
        public List<Block> Cell { get; } = [];
        public bool AfterCell { get; set; }
    }

    private sealed class Field
    {
        public StringBuilder Code { get; } = new();
        public bool Result { get; set; }
        public string? Outer { get; init; }
    }

    /// <summary>One run of paragraphs: the text itself, a note, a header, a box.</summary>
    private sealed class Story(DocReader reader, List<Block> to, BlockRole role, bool main = false)
    {
        private readonly ReadContext _context = reader._context;
        private readonly DocFile _file = reader._file;
        private readonly TextBuilder _text = new();
        private readonly StringBuilder _unseen = new();
        private readonly List<Block> _after = [];
        private readonly List<Open> _tables = [];
        private readonly Stack<Field> _fields = new();
        private int _codes; // how many open fields are still in their code
        private string? _link;
        private HiddenReason _reason;
        private DocFile.Setting _setting;
        private bool _floating;

        public string? Mark { get; set; }

        public void Read(int from, int end)
        {
            var fresh = true;
            for (var place = from; place < end;)
            {
                _context.Work();
                if (_file.PieceAt(place) is not { } piece) break;
                if (piece.Start > place) { place = piece.Start; continue; }
                var at = piece.Offset + (long)(place - piece.Start) * piece.Width;
                var until = (int)Math.Min(Math.Min(piece.End, end), place + (_file.Word.Length - at) / piece.Width);
                if (until <= place)
                {
                    _context.Warn(WarningKind.Damaged, "Some of the text lies outside of the file.");
                    place = piece.End;
                    continue;
                }
                if (fresh) _setting = _file.SettingAt((uint)at, piece);
                var letter = _file.LetterAt((uint)at, _setting.Style, piece, out var limit);
                until = (int)Math.Min(until, place + Math.Max(1, (limit - at + piece.Width - 1) / piece.Width));
                until = Math.Min(until, place + LongestStretch); // so that the limits are looked at in between
                var bytes = _file.Word.Slice((int)at, (until - place) * piece.Width);
                fresh = false;
                var first = place;
                for (; place < until && !fresh; place++)
                {
                    var sign = piece.Width == 1 ? Wide(bytes[place - first]) : (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[((place - first) * 2)..]);
                    if (sign is '\r' or '\a' or '\f' or '\u000E')
                    {
                        // What a paragraph is, its end says; it may lie in another piece than its beginning.
                        _setting = _file.SettingAt((uint)(at + (place - first) * piece.Width), piece);
                        if (sign is '\f') _floating = false;
                        if (!letter.Deleted || sign == '\a') Finish(sign);
                        else Put(" ", letter);
                        fresh = true;
                    }
                    else if (!letter.Deleted) Sign(sign, place, letter);
                    else if (!_context.Warnings.Exists(static w => w.Kind == WarningKind.LeftOut)) _context.Warn(WarningKind.LeftOut, "Text that was deleted while changes were tracked was left out.");
                }
                _context.Characters(place - first);
            }
            Finish('\r');
            Close(0);
            if (_codes > 0) _context.Warn(WarningKind.LeftOut, "A field has no end, so the text after it could not be told from its code.");
        }

        private void Sign(char sign, int place, in DocFile.Letter letter)
        {
            switch (sign)
            {
                case '\u0013':
                    _context.Held(200);
                    _fields.Push(new() { Outer = _link });
                    _codes++;
                    return;
                case '\u0014':
                    if (!_fields.TryPeek(out var open) || open.Result) return;
                    open.Result = true;
                    _codes--;
                    _link = Links.OfField(open.Code.ToString()) ?? _link;
                    return;
                case '\u0015':
                    if (!_fields.TryPop(out var closed)) return;
                    if (!closed.Result) _codes--;
                    _link = closed.Outer;
                    return;
                case '\u0001' when letter.Special:
                    if (letter is { IsData: true, Picture: { } data }) Tick(data, letter);
                    else if (letter.Picture is { } picture && _codes == 0 && letter.Look.Hidden != true && reader._drawings.Inline(picture, role) is { } drawn) _after.Add(drawn);
                    return;
                case '\b' when letter.Special:
                    if (!main || !reader._shapes.TryGetValue(place, out var shape)) return;
                    _floating = true;
                    Shape(shape);
                    return;
            }
            if (_codes > 0)
            {
                if (_fields.Peek() is { Result: false, Code: { Length: < LongestCode } code }) code.Append(sign);
                return;
            }
            switch (sign)
            {
                case '\u0002' when letter.Special:
                    if (main && reader._marks.TryGetValue(place, out var mark)) _text.Append(mark, TextStyle.Superscript);
                    return;
                case '(' when letter is { Special: true, Symbol: not 0 }:
                    Put(Symbols.Text(letter.Symbol) ?? (letter.Symbol is > 32 and < 0xD800 ? ((char)letter.Symbol).ToString() : null), letter);
                    return;
                case '\v': Put("\n", letter); return;
                case '\u001E': Put("-", letter); return;
                case '\t': Put("\t", letter); return;
                case < ' ': return; // places of comments, numbers of pages, and hyphens that show only at the end of a line
                case >= '\uF000' and <= '\uF0FF' when Symbols.Text(sign) is { } known: Put(known, letter); return;
            }
            if (Mark is not null)
            {
                if (sign == ' ') return;
                _text.Append(Mark, TextStyle.Superscript);
                _text.Text.Append(' ');
                Mark = null;
            }
            Put(new ReadOnlySpan<char>(in sign), letter);
        }

        private void Put(ReadOnlySpan<char> text, in DocFile.Letter letter)
        {
            if (text.IsEmpty || _codes > 0) return;
            var blank = char.IsWhiteSpace(text[0]);
            // The shade of a cell is kept apart from the text, so what is behind it cannot be told in a table.
            var behind = _floating || _setting.InTable || role != BlockRole.Body || !main ? _setting.Behind ?? Look.Unknown : _setting.Behind ?? 0xFFFFFF;
            if (letter.Look.Unseen(behind) is { } why && (why == HiddenReason.Marked || !blank))
            {
                if (why != _reason) Reveal();
                _reason = why;
                _unseen.Append(text);
                if (!_context.KeepHidden) return;
            }
            else if (_unseen.Length > 0 && !blank) Reveal();
            var from = _text.Length;
            _text.Text.Append(text);
            _text.Mark(from, letter.Look.Style, _link);
        }

        private void Reveal()
        {
            if (_unseen.Length > 0) _context.Hide(Whole(_unseen.ToString().Trim()), _reason);
            _unseen.Clear();
        }

        /// <summary>A box of a form that is ticked or not. Its state lies among the data, after a header like that of a picture.</summary>
        private void Tick(int place, in DocFile.Letter letter)
        {
            var data = _file.Data;
            if (place < 0 || place + 80 > data.Length || _codes != 1) return;
            data = data[Math.Min(place + DocFile.U16(data, place + 4), data.Length)..];
            var bits = DocFile.U16(data, 4);
            if (DocFile.U32(data, 0) != uint.MaxValue || (bits & 3) != 1) return;
            var state = bits >> 2 & 31;
            if (state == 25) state = DocFile.U16(data, 10 + 2 + DocFile.U16(data, 10) * 2 + 2); // as it was at first
            _text.Append(state == 1 ? "☒" : "☐", letter.Look.Style);
        }

        private void Shape(int shape)
        {
            if (reader._drawings.Floating(shape, role) is { } picture) _after.Add(picture);
            if (reader._boxes.Remove(shape, out var box)) new Story(reader, _after, role).Read(box.From, box.To);
        }

        private void Finish(char sign)
        {
            Reveal();
            var (text, spans) = _text.Take();
            text = Whole(text);
            var depth = Math.Min(_setting.Depth > 0 ? _setting.Depth : _setting.InTable || sign == '\a' ? 1 : 0, MostNested);
            if (sign == '\a' && depth == 0) depth = 1;
            Close(depth);
            while (_tables.Count < depth) _tables.Add(new());
            var target = depth > 0 ? _tables[^1].Cell : to;
            string? mark = null;
            var item = _setting.List is > 0 and < 0x7FF and var list && !_setting.RowEnd && _file.Numbering.Next(ListNumbers.Plain(list), _setting.Level ?? 0, out mark);
            if (text.Length > 0)
            {
                _context.Work(8);
                if (depth == 0 && _file.HeadingOf(_setting) is { } level) target.Add(Heading(text, spans, Math.Min(level, 6), mark));
                else target.Add(item ? new ListItem(text) { Spans = spans, Level = Math.Clamp(_setting.Level ?? 0, 0, 8), Marker = mark, Role = role } : new Paragraph(text) { Spans = spans, Role = role });
            }
            // Pictures and boxes cannot lie in a cell of the model, so they come after the table.
            if (depth == 0)
            {
                target.AddRange(_after);
                _after.Clear();
            }
            if (depth == 0 || sign != '\a' && !_setting.CellEnd && !_setting.RowEnd) return;
            var table = _tables[^1];
            // Without properties, a second mark right after that of a cell must be the end of the row.
            if (_setting.RowEnd || sign == '\a' && !_setting.InTable && table.AfterCell && text.Length == 0)
            {
                if (table.Cell.Count > 0) table.Cells.Add(Taken(table));
                table.Rows.Add(new(table.Cells, _setting.Edges, _setting.Merged, _setting.Header));
                (table.Cells, table.AfterCell) = ([], false);
            }
            else
            {
                table.Cells.Add(Taken(table));
                table.AfterCell = true;
            }
        }

        /// <summary>The text with a sign for every half of a letter that has lost its other half, which no program could write down.</summary>
        private static string Whole(string text)
        {
            if (!text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF')) return text;
            var signs = text.ToCharArray();
            for (var i = 0; i < signs.Length; i++)
                if (char.IsHighSurrogate(signs[i]) && i + 1 < signs.Length && char.IsLowSurrogate(signs[i + 1])) i++;
                else if (char.IsSurrogate(signs[i])) signs[i] = '\uFFFD';
            return new(signs);
        }

        private Heading Heading(string text, IReadOnlyList<TextSpan> spans, int level, string? mark)
        {
            text = text.Replace('\n', ' ');
            return mark is null ? new(text, level) { Spans = spans, Role = role }
                : new(mark + " " + text, level) { Spans = [.. spans.Select(s => s with { Start = s.Start + mark.Length + 1 })], Role = role };
        }

        private (string, IReadOnlyList<TextSpan>) Taken(Open table)
        {
            var cell = TableBuilder.Flat(table.Cell, _context, _after);
            table.Cell.Clear();
            return cell;
        }

        /// <summary>Ends the tables that lie deeper than this.</summary>
        private void Close(int depth)
        {
            while (_tables.Count > depth)
            {
                var table = _tables[^1];
                _tables.RemoveAt(_tables.Count - 1);
                if (table.Cell.Count > 0) table.Cells.Add(Taken(table));
                if (table.Cells.Count > 0) table.Rows.Add(new(table.Cells, null, null, false));
                var target = _tables.Count > 0 ? _tables[^1].Cell : to;
                if (Build(table.Rows) is { } made)
                {
                    // A table of one cell is a frame around text.
                    if (made is { RowCount: 1, ColumnCount: 1 }) target.Add(new Paragraph(made.Cells[0].Text) { Spans = made.Cells[0].Spans, Role = role });
                    else target.Add(made);
                }
                if (_tables.Count > 0) continue;
                to.AddRange(_after);
                _after.Clear();
            }
        }

        /// <summary>Puts rows together by the edges of their cells, which differ by a hair from row to row.</summary>
        private Table? Build(List<Row> rows)
        {
            const int Hair = 20; // twentieths of a point
            var edges = new List<int>();
            foreach (var row in rows) if (Fits(row)) edges.AddRange(row.Edges!);
            _context.Work(edges.Count);
            edges.Sort();
            var kept = 0;
            for (var i = 0; i < edges.Count; i++) if (kept == 0 || edges[i] - edges[kept - 1] > Hair) edges[kept++] = edges[i];
            edges.RemoveRange(kept, edges.Count - kept);
            var table = new TableBuilder(_context);
            var headers = 0;
            foreach (var row in rows)
            {
                table.Row();
                if (row.Header && headers == table.Rows - 1) headers++;
                if (!Fits(row))
                {
                    foreach (var (text, spans) in row.Cells) table.Add(text, spans);
                    continue;
                }
                table.Skip(Column(row.Edges![0]));
                for (var i = 0; i < row.Cells.Count; i++)
                {
                    int first = i, columns, merged = row.Merged?[i] ?? 0;
                    var (text, spans) = row.Cells[i];
                    // The specification marks the first cell of a merged set with 2 and the others with 1, and Word is said to write it the other way round. Either way the others are not shown.
                    for (var set = merged & 3; set != 0 && i + 1 < row.Cells.Count && (row.Merged![i + 1] & 3) is not 0 and var next && next == 1 != (set == 1); i++)
                        _context.Hide(row.Cells[i + 1].Text, HiddenReason.Marked);
                    columns = Column(row.Edges[i + 1]) - Column(row.Edges[first]);
                    if ((merged >> 5 & 3) == 1 && text.Length == 0) table.Below(columns); else table.Add(text, spans, columns);
                }
            }
            return table.Build(headers: headers, role: role);

            static bool Fits(Row row) => row.Edges is { } e && e.Length == row.Cells.Count + 1;

            int Column(int edge)
            {
                var at = edges.BinarySearch(edge);
                return at >= 0 ? at : Math.Max(0, ~at - 1);
            }
        }
    }

    /// <summary>A letter written as one byte: those of windows-1252.</summary>
    private static char Wide(byte value) => value is >= 0x80 and < 0xA0 ? "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008DŽ\u008F\u0090‘’“”•–—˜™š›œ\u009DžŸ"[value - 0x80] : (char)value;
}
