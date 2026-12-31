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
    private readonly List<(int Place, int Order, MarkKind Kind, string Comment)> _bounds = []; // where the texts that comments are about begin and end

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

        var remarks = Remarks();
        var known = _boxes.Count > 0; // they are taken out as they are read
        var text = new List<Block>();
        var (from, to) = _file.Range(0);
        new Story(this, text, BlockRole.Body, true).Read(from, to);
        // Boxes whose place is not known, because they are part of a group.
        if (!known) new Story(this, text, BlockRole.Body).Read(boxes.From, boxes.To);
        foreach (var box in _boxes.Values) new Story(this, text, BlockRole.Body).Read(box.From, box.To);
        Notes(text, 1, DocFile.FootnoteTexts, footnotes);
        Notes(text, 5, DocFile.EndnoteTexts, endnotes);
        Comments(text, remarks);

        var before = new List<Block>();
        Headers(before, text);
        (from, to) = _file.Range(7);
        new Story(this, before, BlockRole.PageHeader).Read(from, to);
        text.InsertRange(0, before);
        return MarkCollector.Collect(new() { Format = DocumentFormat.Doc, Blocks = text, Info = _file.Info }, _context);
    }

    /// <summary>Who wrote the comments, and where in the text they belong.</summary>
    private List<Remark> Remarks()
    {
        var remarks = new List<Remark>();
        var (places, records) = _file.Places(DocFile.CommentMarks, 30);
        if (places.Length < 2) return remarks;
        var authors = _file.Names(_file.Part(DocFile.CommentAuthors), true);
        // The stretch of text a comment is about is a bookmark, found by a number that both have.
        var (starts, ends) = (_file.Places(DocFile.CommentStarts, 4), _file.Places(DocFile.CommentEnds, 0).Places);
        var ranges = new Dictionary<int, (int From, int To)>();
        var names = _file.Part(DocFile.CommentRanges);
        var more = _file.Part(DocFile.CommentDates); // when each was written, and how far away the one is that it answers
        for (int i = 0, at = 6; i < starts.Places.Length - 1 && at + 12 <= names.Length; i++, at += 12 + DocFile.U16(names, at) * 2)
        {
            _context.Work(4);
            _context.Held(50);
            var end = DocFile.U16(starts.Records, i * 4);
            if (end < ends.Length) ranges.TryAdd(DocFile.I32(names, at + 2 + DocFile.U16(names, at) * 2 + 2), (starts.Places[i], ends[end]));
        }
        _context.Held(places.Length * 400L);
        for (var i = 0; i < places.Length - 1; i++)
        {
            var id = ListNumbers.Plain(i + 1);
            var author = DocFile.U16(records, i * 30 + 20);
            var about = i * 18;
            var above = DocFile.I32(more, about + 6) > 0 && (long)i + DocFile.I32(more, about + 10) is >= 0 and var other && other < places.Length - 1 && other != i ? ListNumbers.Plain((int)other + 1) : null;
            remarks.Add(new() { Id = id, Thread = id, Parent = above, Author = author < authors.Count ? authors[author] : null, Date = Revision.When(DocFile.I32(more, about)) });
            _bounds.Add((places[i], _bounds.Count, MarkKind.Here, id));
            if (!ranges.TryGetValue(DocFile.I32(records, i * 30 + 26), out var range) || range.To <= range.From) continue;
            _bounds.Add((range.From, _bounds.Count, MarkKind.From, id));
            _bounds.Add((range.To, _bounds.Count, MarkKind.To, id));
        }
        _bounds.Sort();
        return remarks;
    }

    private void Comments(List<Block> to, List<Remark> remarks)
    {
        var range = _file.Range(4);
        if (range.To <= range.From) return;
        var (places, _) = _file.Places(DocFile.CommentTexts, 0);
        // One after another, so that each text gets to its author; all at once, when the file does not say where they part.
        var together = remarks.Count == 0 || places.Length < remarks.Count + 1 || places[0] != 0;
        for (var i = 1; i <= remarks.Count && !together; i++) together = places[i] <= places[i - 1];
        if (together || places[remarks.Count] < range.To - range.From - 1)
        {
            new Story(this, to, BlockRole.Comment).Read(range.From, range.To);
            return;
        }
        for (var i = 0; i < remarks.Count; i++)
        {
            var (from, end) = Within(range, places[i], places[i + 1]);
            to.Add(new Trace([]) { Role = BlockRole.Comment, Remark = remarks[i] });
            new Story(this, to, BlockRole.Comment).Read(from, end);
        }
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

    /// <summary>A table that is being read.</summary>
    private sealed class Open
    {
        public List<EdgeRow> Rows { get; } = [];
        public List<(string Text, IReadOnlyList<TextSpan> Spans, IReadOnlyList<TextMark> Marks)> Cells { get; set; } = [];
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
        private readonly List<TextMark> _loose = []; // of paragraphs that have no text any more; the next one in the same cell takes them
        private readonly List<Open> _tables = [];
        private readonly Stack<Field> _fields = new();
        private int _codes; // how many open fields are still in their code
        private string? _link;
        private HiddenReason _reason;
        private DocFile.Setting _setting;
        private bool _floating;
        private int _bound; // the next of the bounds of comments
        private readonly Stack<bool> _lost = new(); // fields that are gone, and whether each is in its code
        private int _lostCodes;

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
                    for (; main && _bound < reader._bounds.Count && reader._bounds[_bound].Place <= place; _bound++) _text.Comment(_context, reader._bounds[_bound].Kind, reader._bounds[_bound].Comment);
                    var sign = piece.Width == 1 ? Wide(bytes[place - first]) : (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[((place - first) * 2)..]);
                    if (sign is '\r' or '\a' or '\f' or '\u000E')
                    {
                        // What a paragraph is, its end says; it may lie in another piece than its beginning.
                        _setting = _file.SettingAt((uint)(at + (place - first) * piece.Width), piece);
                        if (sign is '\f') _floating = false;
                        if (!letter.Deleted || sign == '\a') Finish(sign);
                        else
                        {
                            _text.Gone(_context, _file.Revised(letter, true), "\n");
                            Put(" ", letter);
                        }
                        fresh = true;
                    }
                    else if (!letter.Deleted) Sign(sign, place, letter);
                    else Lost(sign, letter);
                }
                _context.Characters(place - first);
            }
            Finish('\r');
            Close(0);
            if (_loose.Count > 0) to.Add(new Trace([.. _loose]) { Role = role });
            _loose.Clear();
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
                    if (main && reader._marks.TryGetValue(place, out var mark)) Number(mark, letter);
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

        /// <summary>Takes a letter that was deleted while changes were tracked.</summary>
        private void Lost(char sign, in DocFile.Letter letter)
        {
            switch (sign)
            {
                case '\u0013':
                    _context.Held(16);
                    _lost.Push(true);
                    _lostCodes++;
                    return;
                case '\u0014':
                    if (!_lost.TryPop(out var code)) return;
                    if (code) _lostCodes--;
                    _lost.Push(false);
                    return;
                case '\u0015':
                    if (_lost.TryPop(out var last) && last) _lostCodes--;
                    return;
            }
            if (_lostCodes > 0 || _codes > 0) return;
            if (sign == '\u0001' && letter.Special)
            {
                _context.Warn(WarningKind.LeftOut, "A picture that was deleted while changes were tracked was left out.");
                return;
            }
            if (sign < ' ') sign = sign switch { '\v' => '\n', '\t' => '\t', '\u001E' => '-', _ => '\0' };
            if (sign == '\0') return;
            var known = letter is { Special: true, Symbol: not 0 } ? Symbols.Text(letter.Symbol) : sign is >= '\uF000' and <= '\uF0FF' ? Symbols.Text(sign) : null;
            _text.Gone(_context, _file.Revised(letter, true), known is null ? new ReadOnlySpan<char>(in sign) : known);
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
            if (letter.Inserted) _text.Changed(_context, from, _file.Revised(letter, false));
        }

        private void Number(string mark, in DocFile.Letter letter)
        {
            var from = _text.Length;
            _text.Append(mark, TextStyle.Superscript);
            if (letter.Inserted) _text.Changed(_context, from, _file.Revised(letter, false));
        }

        private void Reveal()
        {
            if (_unseen.Length > 0) _context.Hide(MarkCollector.Whole(_unseen.ToString().Trim()), _reason);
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
            var (text, spans) = _text.Take(out _, out var marks);
            text = MarkCollector.Whole(text);
            var depth = Math.Min(_setting.Depth > 0 ? _setting.Depth : _setting.InTable || sign == '\a' ? 1 : 0, MostNested);
            if (sign == '\a' && depth == 0) depth = 1;
            Close(depth);
            if (depth > 0 && _tables.Count == 0 && _loose.Count > 0)
            {
                to.Add(new Trace([.. _loose]) { Role = role }); // it stood in front of the table and not in its first cell
                _loose.Clear();
            }
            while (_tables.Count < depth) _tables.Add(new());
            var target = depth > 0 ? _tables[^1].Cell : to;
            string? mark = null;
            var item = _setting.List is > 0 and < 0x7FF and var list && !_setting.RowEnd && _file.Numbering.Next(ListNumbers.Plain(list), _setting.Level ?? 0, out mark, text.Length > 0);
            if (text.Length == 0) _loose.AddRange(marks);
            else
            {
                if (_loose.Count > 0)
                {
                    marks = [.. _loose.Select(static m => m with { At = 0 }), .. marks];
                    _loose.Clear();
                }
                _context.Work(8);
                if (depth == 0 && _file.HeadingOf(_setting) is { } level) target.Add(Heading(text, spans, Math.Min(level, 6), mark, marks));
                else target.Add(item ? new ListItem(text) { Spans = spans, Level = Math.Clamp(_setting.Level ?? 0, 0, 8), Marker = mark, Role = role, Marks = marks } : new Paragraph(text) { Spans = spans, Role = role, Marks = marks });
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
                table.Rows.Add(new(table.Cells, _setting.Edges, OneWay(table.Cells, _setting.Merged), _setting.Header));
                (table.Cells, table.AfterCell) = ([], false);
            }
            else
            {
                table.Cells.Add(Taken(table));
                table.AfterCell = true;
            }
        }

        private Heading Heading(string text, IReadOnlyList<TextSpan> spans, int level, string? mark, IReadOnlyList<TextMark> marks)
        {
            text = text.Replace('\n', ' ');
            return mark is null ? new(text, level) { Spans = spans, Role = role, Marks = marks }
                : new(mark + " " + text, level) { Spans = [.. spans.Select(s => s with { Start = s.Start + mark.Length + 1 })], Role = role, Marks = TextBuilder.Moved(marks, mark.Length + 1) };
        }

        private (string, IReadOnlyList<TextSpan>, IReadOnlyList<TextMark>) Taken(Open table)
        {
            var (text, spans) = TableBuilder.Flat(table.Cell, _context, _after, out var marks);
            table.Cell.Clear();
            if (_loose.Count > 0) marks = [.. marks, .. _loose.Select(m => m with { At = text.Length })];
            _loose.Clear();
            return (text, spans, marks);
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
                if (EdgeTable.Build(table.Rows, _context, role, out var left) is { } made) target.Add(made is { RowCount: 1, ColumnCount: 1 } ? made.Unframed() : made); // a table of one cell is a frame around text
                else if (left is not null) _loose.AddRange(left.Marks);
                if (_tables.Count > 0) continue;
                to.AddRange(_after);
                _after.Clear();
            }
        }

        /// <summary>
        /// The specification marks the first cell of a merged set with 2 and the others with 1, and Word is said to write it the other way round. Either way the others are not shown: here they all get the same mark, and their text is set apart.
        /// </summary>
        private IReadOnlyList<int>? OneWay(List<(string Text, IReadOnlyList<TextSpan> Spans, IReadOnlyList<TextMark> Marks)> cells, int[]? merged)
        {
            if (merged is null || merged.Length != cells.Count || !merged.Any(m => (m & 3) != 0)) return merged;
            var same = new int[merged.Length];
            for (var i = 0; i < same.Length; i++)
            {
                var set = merged[i] & 3;
                same[i] = merged[i] & ~3;
                for (; set != 0 && i + 1 < same.Length && (merged[i + 1] & 3) is not 0 and var next && next == 1 != (set == 1); i++)
                {
                    same[i + 1] = merged[i + 1] & ~3 | EdgeRow.WithBefore;
                    _context.Hide(cells[i + 1].Text, HiddenReason.Marked);
                }
            }
            return same;
        }
    }

    /// <summary>A letter written as one byte: those of windows-1252.</summary>
    private static char Wide(byte value) => value is >= 0x80 and < 0xA0 ? "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008DŽ\u008F\u0090‘’“”•–—˜™š›œ\u009DžŸ"[value - 0x80] : (char)value;
}
