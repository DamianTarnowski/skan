using System.Text;
using Skan.Output;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Reads Excel 97–2003 workbooks, and those of Excel 5 and 95, whose cells are written the same way ([MS-XLS]). What comes out is the same as for .xlsx.</summary>
internal sealed class XlsReader
{
    // Kinds of records ([MS-XLS], 2.3.1).
    private const int Formula = 0x06, Header = 0x14, Footer = 0x15, Note = 0x1C, Pane = 0x41, Object = 0x5D, ColumnInfo = 0x7D, ManyRk = 0xBD, RichText = 0xD6, Merged = 0xE5, Drawing = 0xEC, SharedText = 0xFD,
        ViewBegin = 0x1AA, ViewEnd = 0x1AB, Rules = 0x1B0, TextObject = 0x1B6, Link = 0x1B8, NumberCell = 0x203, TextCell = 0x204, BoolOrError = 0x205, Result = 0x207, RowInfo = 0x208, ArrayFormula = 0x221,
        Window = 0x23E, Rk = 0x27E, SharedFormula = 0x4BC, List = 0x872, NewRules = 0x879;

    private static ReadOnlySpan<byte> WebAddress => [0xE0, 0xC9, 0xEA, 0x79, 0xF9, 0xBA, 0xCE, 0x11, 0x8C, 0x82, 0x00, 0xAA, 0x00, 0x4B, 0xA9, 0x0B];

    private readonly ReadContext _context;
    private readonly XlsBook _book;
    private readonly XlsRecords _records;
    private readonly XlsFormula _formulas;
    private readonly List<Block> _blocks = [];
    private readonly List<DocumentPage> _pages = [];
    private List<(byte[] Bytes, int At, int Length)>? _pictures;

    private XlsReader(ReadOnlyMemory<byte> data, ReadContext context)
    {
        _context = context;
        _book = new(data, context);
        _records = _book.Records;
        _formulas = new(_book, context);
    }

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => new XlsReader(data, context).Read();

    private Document Read()
    {
        var sheets = _book.Sheets;
        _context.Pages(sheets.Count);
        for (var number = _context.Options.FirstPage; number <= sheets.Count && _context.Options.Wants(number); number++) Sheet(sheets[number - 1], number);
        if (_blocks.Count == 0 && _context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The sheets are damaged.");
        return MarkCollector.Collect(new() { Format = DocumentFormat.Xls, Blocks = _blocks, Pages = _pages, PageCount = sheets.Count, Info = _book.Info }, _context);
    }

    private void Sheet(XlsBook.Sheet sheet, int number)
    {
        var blocks = new List<Block>();
        _records.Go((int)Math.Min(sheet.Place, int.MaxValue));
        if (sheet.Kind == 6) _context.Warn(WarningKind.LeftOut, "A module of Visual Basic was left out.", number);
        else if (!_records.Next() || _records.Type != XlsBook.Begin) _context.Warn(WarningKind.Damaged, "A sheet is missing from the file.", number);
        // The list of sheets may call a sheet of cells a chart, so the sheet has the last word; the larger number is that of Microsoft Graph.
        else if (XlsRecords.U16At(_records.Rest, 2) is 0x20 or 0x8000) _context.Warn(WarningKind.LeftOut, "A chart was left out.", number);
        else blocks = new Grid(this, sheet, number).Read();
        if (sheet.Hidden)
        {
            _context.Hide(MarkdownWriter.Plain(blocks, new() { PageHeadersAndFooters = true }).Trim(), HiddenReason.Marked, number);
            if (!_context.KeepHidden) blocks.Clear();
        }
        _blocks.AddRange(blocks);
        _pages.Add(new(number) { Name = sheet.Name, Content = blocks.Count == 0 ? PageContent.Empty : PageContent.Text });
    }

    /// <summary>The bytes of a picture by its number, from 1, when pictures were asked for.</summary>
    private byte[]? Picture(int number)
    {
        if (!_context.Options.PictureData || number < 1) return null;
        if (_pictures is null)
        {
            _pictures = [];
            // One list of records in records, which Excel cuts into several records of its own kind.
            var all = _book.Drawings.Count == 1 ? _book.Drawings[0] : [.. _book.Drawings.SelectMany(d => d)];
            for (var at = 0; at + 8 <= all.Length;)
            {
                _context.Work(2);
                var length = (int)Math.Min(XlsRecords.U32At(all, at + 4), (uint)(all.Length - at - 8));
                if (XlsRecords.U16At(all, at + 2) == 0xF007) _pictures.Add((all, at, 8 + length));
                at += (all[at] & 15) == 15 ? 8 : 8 + length;
            }
        }
        return number <= _pictures.Count && _pictures[number - 1] is var (bytes, from, size) ? DocDrawings.Bytes(bytes.AsSpan(from, size), _context) : null;
    }

    /// <summary>One sheet of cells while it is being read.</summary>
    private sealed class Grid(XlsReader book, XlsBook.Sheet sheet, int number)
    {
        private readonly ReadContext _context = book._context;
        private readonly XlsBook _book = book._book;
        private readonly XlsRecords _records = book._records;
        private readonly SheetCells _cells = new(book._context, number);
        private readonly List<Block> _headers = [], _footers = [], _shapes = [];
        private readonly List<(int Row, int Column, int Object, StringBuilder? Text, string? Author)> _notes = [];
        private readonly Dictionary<int, string> _noteTexts = [];
        private readonly Dictionary<(int, int), byte[]> _shared = [];
        private DocDrawings.Found _shape = new();
        private (int Kind, int Id) _object;
        private bool _isFrozen;

        // A formula waits for the records after it: they may bring its text, and the steps that it shares with others.
        private (int Row, int Column, int Style, CellValue Value, byte[] Steps, byte[] After, bool IsText)? _waiting;

        public List<Block> Read()
        {
            int depth = 0, frozen = 0;
            var inView = false;
            while (true)
            {
                if (!_records.Next())
                {
                    _context.Warn(WarningKind.Damaged, "A sheet has no end.", number);
                    break;
                }
                // A chart lies in the sheet as a whole little sheet of its own.
                if (_records.Type == XlsBook.Begin)
                {
                    depth++;
                    _context.Warn(WarningKind.LeftOut, "A chart was left out.", number);
                    continue;
                }
                if (_records.Type == XlsBook.End)
                {
                    if (depth-- == 0) break;
                    continue;
                }
                if (depth > 0) continue;
                // The settings of others who looked at the sheet repeat its headers and more.
                if (_records.Type is ViewBegin or ViewEnd) inView = _records.Type == ViewBegin;
                if (inView) continue;
                if (_waiting is not null && _records.Type is not (Result or SharedFormula or ArrayFormula or 0x236)) Settle();
                switch (_records.Type)
                {
                    case NumberCell: One(new() { Number = double.NaN }); break;
                    case Rk: One(new() { Number = 0 }); break;
                    case SharedText or TextCell or RichText or BoolOrError: One(new()); break;
                    case ManyRk:
                        int row = _records.U16(), column = _records.U16();
                        while (_records.Length >= 8)
                        {
                            var style = _records.U16();
                            Add(row, column++, style, new() { Number = Short(_records.U32()) });
                        }
                        break;
                    case Formula or 0x206 or 0x406: ReadFormula(); break; // the other two are of older files, and yet found in newer ones
                    case Result: if (_waiting is { IsText: true } waiting) _waiting = waiting with { Value = waiting.Value with { Text = _records.Text() } }; break;
                    case SharedFormula: Share(8, true); break;
                    case ArrayFormula: Share(12, false); break;
                    case RowInfo:
                        var body = _records.Rest;
                        if ((XlsRecords.U16At(body, 12) & 0x20) != 0 || body.Length >= 8 && XlsRecords.U16At(body, 6) == 0) _cells.HideRow(XlsRecords.U16At(body, 0) + 1);
                        break;
                    case ColumnInfo:
                        int first = _records.U16(), last = _records.U16(), width = _records.U16();
                        _records.U16();
                        if ((_records.U16() & 1) != 0 || width == 0) _cells.HideColumns(first + 1, last + 1);
                        break;
                    case Merged:
                        for (int i = 0, count = _records.U16(); i < count && _records.Length >= 8; i++) _cells.Merge(Area());
                        break;
                    case Link: ReadLink(); break;
                    case Window: _isFrozen = (_records.U16() & 8) != 0; break;
                    case Pane:
                        _records.U16();
                        frozen = _records.U16();
                        break;
                    case Rules or NewRules: _cells.PaintedByRules = true; break;
                    case List: ReadList(); break;
                    case Header or Footer:
                        if (_records.Length == 0 || SheetCells.Printed(_records.Text(_book.IsOld)) is not { Length: > 0 } printed) break;
                        _context.Characters(printed.Length);
                        (_records.Type == Header ? _headers : _footers).Add(new Paragraph(printed) { Page = number, Role = _records.Type == Header ? BlockRole.PageHeader : BlockRole.PageFooter });
                        break;
                    case Note: ReadNote(); break;
                    case Drawing: ReadDrawing(); break;
                    case Object: ReadObject(); break;
                    case TextObject: ReadText(); break;
                }
            }
            Settle();
            if (_isFrozen) _cells.Frozen = frozen;
            // A block has no place for the cell a comment belongs to, so it is said in the text.
            var comments = new List<Block>();
            foreach (var (row, column, id, own, author) in _notes)
            {
                if ((own?.ToString() ?? _noteTexts.GetValueOrDefault(id)) is not { Length: > 0 } text) continue;
                if (own is null) _context.Characters(text.Length); // a hundred thousand comments may name one text
                var address = SheetCells.Letters(column + 1) + ListNumbers.Plain(row + 1);
                _context.Held(300);
                comments.Add(new Trace([]) { Role = BlockRole.Comment, Page = number, Remark = new Remark { Author = author, Address = address }.With(text) });
                comments.Add(new Paragraph($"{address}: {text}") { Role = BlockRole.Comment, Page = number });
            }
            return [.. _headers, .. _cells.Tables(sheet.Name), .. _footers, .. _shapes, .. comments];
        }

        /// <summary>A number in four bytes: a whole one, or the upper half of a double, and perhaps a hundred times too large.</summary>
        private static double Short(uint bits)
        {
            var value = (bits & 2) != 0 ? (int)bits >> 2 : BitConverter.Int64BitsToDouble((long)(bits & ~3u) << 32);
            return (bits & 1) != 0 ? value / 100 : value;
        }

        private SheetTables.Area Area()
        {
            int top = _records.U16(), bottom = _records.U16(), left = _records.U16(), right = _records.U16();
            return new(top + 1, left + 1, bottom + 1, right + 1);
        }

        /// <summary>Reads a cell with a record of its own, which starts with its place and its style.</summary>
        private void One(CellValue value)
        {
            int row = _records.U16(), column = _records.U16(), style = _records.U16();
            switch (_records.Type)
            {
                case NumberCell: value.Number = _records.F64(); break;
                case Rk: value.Number = Short(_records.U32()); break;
                case SharedText:
                    if (_book.Text(_records.U32()) is { } shared && !_records.Ended) (value.Text, value.Spans, value.Parts) = shared;
                    else _context.Warn(WarningKind.Damaged, "A cell points to a text that is not in the file.", number);
                    break;
                case RichText:
                    var letters = new StringBuilder();
                    var count = _records.U16();
                    _records.Letters(count, !_book.IsOld && (_records.U8() & 1) != 0, letters);
                    var runs = _book.IsOld ? _records.U8() : _records.U16();
                    (value.Text, value.Spans, value.Parts) = _book.Rich(letters, runs, _book.IsOld);
                    break;
                case BoolOrError:
                    int what = _records.U8(), isError = _records.U8();
                    (value.Text, value.IsShown) = (isError != 0 ? XlsFormula.Error(what) : what != 0 ? "TRUE" : "FALSE", true);
                    break;
                default: value.Text = _records.Text().Trim(); break;
            }
            Add(row, column, style, value);
        }

        private void Add(int row, int column, int style, CellValue value)
        {
            if (column >= SheetCells.LastColumn) return;
            // Bytes that are no number are what some programs write for an error.
            if (value.Number is { } number && !double.IsFinite(number)) (value.Number, value.Text, value.IsShown) = (null, "#NUM!", true);
            _cells.Add(row + 1, column + 1, value, _book.Style(style), _book.Since1904);
        }

        private void ReadFormula()
        {
            var body = _records.Rest;
            if (body.Length < 14) { _context.Warn(WarningKind.Damaged, "A formula is broken off.", number); return; }
            var value = new CellValue();
            var isText = false;
            if (XlsRecords.U16At(body, 12) != 0xFFFF) value.Number = BitConverter.ToDouble(body[6..14]);
            else
                switch (body[6])
                {
                    case 0: isText = true; value.IsEmptyText = true; break;
                    case 1: (value.Text, value.IsShown) = (body[8] != 0 ? "TRUE" : "FALSE", true); break;
                    case 2: (value.Text, value.IsShown) = (XlsFormula.Error(body[8]), true); break;
                    default: value.IsEmptyText = true; break;
                }
            byte[] steps = [], after = [];
            if (!_book.IsOld && body.Length > 22)
            {
                var length = Math.Min(XlsRecords.U16At(body, 20), body.Length - 22);
                (steps, after) = (body.Slice(22, length).ToArray(), body[(22 + length)..].ToArray());
            }
            _waiting = (XlsRecords.U16At(body, 0), XlsRecords.U16At(body, 2), XlsRecords.U16At(body, 4), value, steps, after, isText);
        }

        /// <summary>Keeps the steps that several formulas have in common, or those of an array.</summary>
        private void Share(int skip, bool isShared)
        {
            var body = _records.Rest;
            if (_waiting is not { } cell || _book.IsOld || body.Length < skip + 2) return;
            var length = Math.Min(XlsRecords.U16At(body, skip), body.Length - skip - 2);
            var steps = body.Slice(skip + 2, length).ToArray();
            if (isShared)
            {
                _shared[(cell.Row, cell.Column)] = steps;
                _shared[(XlsRecords.U16At(body, 0), body[4])] = steps;
            }
            // An array belongs to the first of its cells.
            else if (cell.Steps is [1, ..]) _waiting = cell with { Steps = steps, After = body[(skip + 2 + length)..].ToArray() };
        }

        /// <summary>Puts the formula that waited into the sheet.</summary>
        private void Settle()
        {
            if (_waiting is not { } cell) return;
            _waiting = null;
            var steps = cell.Steps;
            if (steps is [1, _, _, _, _]) steps = _shared.GetValueOrDefault((XlsRecords.U16At(steps, 1), XlsRecords.U16At(steps, 3))) ?? [];
            if (book._formulas.Text(steps, cell.After, cell.Row, cell.Column, number) is { } formula)
            {
                _context.Characters(formula.Length);
                cell.Value.Formula = formula;
            }
            Add(cell.Row, cell.Column, cell.Style, cell.Value);
        }

        /// <summary>A link ([MS-OSHARED], 2.3.7.1): parts that are there or not, as the flags say, with the address among them.</summary>
        private void ReadLink()
        {
            var area = Area();
            _records.Skip(20);
            var flags = _records.U32();
            if ((flags & 0x10) != 0) _records.Skip(_records.U32() * 2L);
            if ((flags & 0x80) != 0) _records.Skip(_records.U32() * 2L);
            if ((flags & 1) == 0) return;
            uint length;
            if ((flags & 0x100) != 0) length = _records.U32() * 2;
            else
            {
                var isWeb = _records.Rest.StartsWith(WebAddress);
                _records.Skip(16);
                if (!isWeb) return; // a file on a disk
                length = _records.U32();
            }
            var text = new StringBuilder();
            _records.Letters((int)Math.Min(length / 2, 5_000), true, text);
            var address = text.ToString();
            // An end that is written, a zero, has become a space, and after it stand things of no use here.
            if (address.IndexOf(' ') is >= 0 and var end) address = address[..end];
            if (Links.Safe(address) is { } link) _cells.Link(area, link);
        }

        /// <summary>The rows at the top of a table that was made as such in Excel ([MS-XLS], 2.4.114).</summary>
        private void ReadList()
        {
            _cells.PaintedByRules = true;
            _records.Skip(12);
            if (_records.U16() != 5) return;
            _records.Skip(5);
            var areas = _records.U16();
            _records.Skip(6);
            if (areas != 1) return;
            var area = Area();
            _records.Skip(8);
            if (_records.U32() == 1 && !_records.Ended) _cells.Header(area with { Bottom = area.Top });
        }

        private void ReadNote()
        {
            int row = _records.U16(), column = _records.U16();
            if (!_book.IsOld)
            {
                _records.U16();
                _notes.Add((row, column, _records.U16(), null, Revision.Who(_records.Length > 2 ? _records.Text() : null)));
                return;
            }
            var length = _records.U16();
            var text = new StringBuilder();
            _records.Letters(Math.Min(length, _records.Length), false, text);
            _context.Characters(text.Length);
            // A long one goes on in records that name no cell.
            if (row == 0xFFFF && _notes.Count > 0) _notes[^1].Text!.Append(text);
            else _notes.Add((row, column, 0, text, null));
        }

        /// <summary>What is drawn next: its description and the number of its picture. The records are cut between the shapes, so those that hold others are entered as if they held nothing.</summary>
        private void ReadDrawing()
        {
            var body = _records.Rest;
            for (var at = 0; at + 8 <= body.Length;)
            {
                _context.Work(2);
                int head = XlsRecords.U16At(body, at), type = XlsRecords.U16At(body, at + 2), length = (int)Math.Min(XlsRecords.U32At(body, at + 4), (uint)(body.Length - at - 8));
                if (type == 0xF004) _shape = new();
                else if (type is 0xF00B or 0xF122) DocDrawings.Set(body.Slice(at + 8, length), head >> 4, _shape, _context);
                at += (head & 15) == 15 ? 8 : 8 + length;
            }
        }

        private void ReadObject()
        {
            var body = _records.Rest;
            _object = (XlsRecords.U16At(body, 4), XlsRecords.U16At(body, 6));
            if (_book.IsOld)
            {
                if (_object.Kind is 6 or 7 or 14) _context.Warn(WarningKind.LeftOut, "The texts of boxes drawn in Excel 5 or 95 were left out.", number);
                return;
            }
            if (_object.Kind != 8 || XlsRecords.U16At(body, 0) != 0x15) return;
            _shapes.Add(DocDrawings.Made(_shape.Description, book.Picture(_shape.Picture), BlockRole.Body, _context) with { Page = number });
        }

        /// <summary>The text of a comment or of a shape, which stands in the records that continue this one.</summary>
        private void ReadText()
        {
            _records.Skip(10);
            var count = _records.U16();
            _records.SkipRest();
            if (count == 0) return;
            var letters = new StringBuilder();
            _records.Letters(count, false, letters);
            if (letters.ToString().Trim() is not { Length: > 0 } text) return;
            if (_object.Kind == 0x19) { _noteTexts[_object.Id] = text; return; } // counted for each comment that names it
            _context.Characters(letters.Length);
            _shapes.Add(new Paragraph(text) { Page = number });
        }
    }
}
