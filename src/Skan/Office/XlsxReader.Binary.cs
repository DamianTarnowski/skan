using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>The parts of a workbook that .xlsb keeps as records instead of XML ([MS-XLSB]). Drawings, threads of comments and what belongs to what are written as in .xlsx.</summary>
internal sealed partial class XlsxReader
{
    // Kinds of records ([MS-XLSB], 2.3.2).
    private const int RowInfo = 0, CellBlank = 1, CellRk = 2, CellError = 3, CellBool = 4, CellReal = 5, CellText = 6, CellShared = 7, FormulaText = 8, FormulaNumber = 9, FormulaBool = 10, FormulaError = 11, NextBlank = 12, NextShared = 18, SharedText = 19, DefinedName = 39,
        ColumnInfo = 60, CellRich = 62, BookBegin = 131, Pane = 151, BookProperties = 153, SheetEntry = 156, Merged = 176, ListBegin = 343, ListColumn = 347, OtherBook = 355, OwnBook = 357, SameSheet = 358, AddInName = 361,
        SheetReaches = 362, OwnViewBegin = 423, OwnViewEnd = 424, ArrayFormula = 426, SharedFormula = 427, Rules = 461, PrintedAround = 479, CellLink = 494, CommentAuthor = 632, CommentBegin = 635, CommentWords = 637, ListParts = 660, AddIns = 667;

    private sealed class FormulaBook(XlsxReader reader) : IFormulaBook
    {
        private Dictionary<uint, (string, List<string>)>? _tables;

        public bool IsWide => true;
        public bool CanRead => true;
        public List<(string Text, int Sheet)> Names { get; } = [];
        public List<XlsBook.Source> Sources { get; } = [];
        public List<(int Source, int First, int Last)> Reaches { get; } = [];
        public List<string> SheetNames { get; } = [];
        public int SheetCount => SheetNames.Count;
        public string SheetName(int index) => SheetNames[index];
        public (string Name, List<string> Columns)? Table(uint number) => (_tables ??= reader.BinaryTables()).TryGetValue(number, out var table) ? table : null;
    }

    private bool IsBinary => _formulaBook is not null;

    private FormulaBook? _formulaBook;
    private XlsFormula _formulas = null!;

    /// <summary>Whether a part is the first one of a binary workbook.</summary>
    public static bool IsBinaryBook(byte[]? start) => start is [0x83, 0x01, ..];

    private XlsbRecords? Records(string path) => _package.Has(path) && _package.Bytes(path) is { } bytes ? new(bytes, _context) : null;

    private void ReadBinaryBook(List<SheetName> sheets)
    {
        var book = _formulaBook = new(this);
        _formulas = new(book, _context);
        var records = Records(_main) ?? throw ReadStopped.Damaged("The part with the list of sheets is missing.");
        while (records.Next())
            switch (records.Type)
            {
                case BookProperties: _since1904 = (records.U32() & 1) != 0; break;
                case SheetEntry:
                    var state = records.U32();
                    records.U32();
                    string relation = records.Text(), name = records.Text().Trim();
                    if (records.Ended) _context.Warn(WarningKind.Damaged, "The name of a sheet is broken off.");
                    _context.Held(200 + 2L * (name.Length + relation.Length));
                    sheets.Add(new(name, state is 1 or 2, relation));
                    book.SheetNames.Add(name);
                    break;
                case DefinedName:
                    records.Skip(5);
                    var sheet = records.U32();
                    var called = records.Text();
                    _context.Held(64 + 2L * called.Length);
                    // The names of what is given to a LAMBDA have a mark that Excel does not show.
                    book.Names.Add((called.StartsWith("_xlpm.", StringComparison.Ordinal) ? called[6..] : called, sheet < int.MaxValue ? (int)sheet + 1 : 0));
                    break;
                case OtherBook or OwnBook or SameSheet or AddIns:
                    _context.Held(100);
                    book.Sources.Add(new(records.Type is OwnBook or SameSheet, records.Type == AddIns, []));
                    break;
                case AddInName when book.Sources.Count > 0:
                    var function = records.Text();
                    _context.Held(64 + 2L * function.Length);
                    book.Sources[^1].Names.Add(function);
                    break;
                case SheetReaches:
                    for (var count = records.U32(); count > 0; count--)
                    {
                        int source = (int)Math.Min(records.U32(), int.MaxValue), first = Sheet(records.U32()), last = Sheet(records.U32());
                        if (records.Ended) break;
                        _context.Held(16);
                        book.Reaches.Add((source, first, last));
                    }
                    break;
            }
        if (sheets.Count == 0) throw ReadStopped.Damaged("The file has no list of its sheets.");

        // Less than nothing says that the sheet is gone, or that the whole workbook is meant; the old files have room for two bytes.
        static int Sheet(uint number) => number == uint.MaxValue ? 0xFFFF : (int)Math.Min(number, 0xFFFE);
    }

    private void ReadBinaryStrings(List<Words> to)
    {
        if (Records(PathOf("sharedStrings")) is not { } records) return;
        while (records.Next())
        {
            if (records.Type != SharedText) continue;
            var words = Rich(records);
            _context.Held(64 + words.Text.Length * 2L + words.Spans.Count * 40L);
            to.Add(words);
        }
    }

    /// <summary>A text whose fonts change at the places that are written after it.</summary>
    private Words Rich(XlsbRecords records, int? sheet = null)
    {
        var flags = records.U8();
        var text = records.Text();
        var changes = new List<(int Place, Look Look)>();
        if ((flags & 1) != 0)
            for (var count = records.U32(); count > 0; count--)
            {
                int place = records.U16(), font = records.U16();
                if (records.Ended) break;
                _context.Held(64);
                changes.Add((place, _styles.FontAt(font)));
            }
        if (records.Ended) _context.Warn(WarningKind.Damaged, "A text is broken off.", sheet);
        if (changes.Count == 0) return new(text.Trim(), [], null);
        var (all, spans, parts) = TextRuns.Make(new(text), changes, _context);
        return new(all, spans, parts);
    }

    /// <summary>The names of all tables and of their columns, which formulas of any sheet may point to.</summary>
    private Dictionary<uint, (string, List<string>)> BinaryTables()
    {
        var tables = new Dictionary<uint, (string, List<string>)>();
        foreach (var sheet in _relations.Values)
        {
            if (sheet.External || sheet.Type != "worksheet" || !_package.Has(sheet.Target)) continue;
            foreach (var relation in _package.Relations(sheet.Target).Values)
            {
                if (relation is not { Type: "table", External: false } || Records(relation.Target) is not { } records) continue;
                List<string>? columns = null;
                while (records.Next())
                    if (records.Type == ListBegin)
                    {
                        records.Skip(20);
                        var number = records.U32();
                        records.Skip(40);
                        string own = records.Text(), shown = records.Text();
                        _context.Held(200 + 2L * shown.Length);
                        tables[number] = (shown.Length > 0 ? shown : own, columns = []);
                    }
                    else if (records.Type == ListColumn && columns is not null)
                    {
                        records.Skip(24);
                        string own = records.Text(), shown = records.Text();
                        if (shown.Length == 0) shown = own;
                        _context.Held(50 + 2L * shown.Length);
                        columns.Add(shown);
                    }
            }
        }
        return tables;
    }

    /// <summary>Reads the old comments of a sheet.</summary>
    private void ReadBinaryComments(string path, Func<string, bool> isSeen, Action<string, string?, Words> add)
    {
        if (Records(path) is not { } records) return;
        var authors = new List<string>();
        var (address, author) = ("", (string?)null);
        while (records.Next())
            switch (records.Type)
            {
                case CommentAuthor:
                    authors.Add(records.Text());
                    _context.Held(50 + 2L * authors[^1].Length);
                    break;
                case CommentBegin:
                    var who = records.U32();
                    author = who < (uint)authors.Count ? authors[(int)who] : null;
                    var area = records.Area();
                    address = area.Left <= SheetCells.LastColumn && area.Top <= SheetCells.LastRow ? SheetCells.Letters(area.Left) + ListNumbers.Plain(area.Top) : "";
                    break;
                case CommentWords when !isSeen(address):
                    var words = Rich(records);
                    _context.Characters(words.Text.Length);
                    add(address, author, words);
                    break;
            }
    }

    private sealed partial class Grid
    {
        private readonly Dictionary<(int Row, int Column), byte[]> _steps = [];
        private int _column;

        private static bool IsOnSheet(SheetTables.Area area) => area.Bottom <= SheetCells.LastRow && area.Right <= SheetCells.LastColumn;

        // A formula waits for the record after it, which may bring the steps that it shares with others.
        private (int Row, int Column, int Style, CellValue Value, byte[] Steps, byte[] After)? _waiting;

        private void ReadBinary(string path, List<Block> around)
        {
            if (book.Records(path) is not { } records) return;
            int row = 0, frozen = 0;
            _column = 0;
            var isOwnView = false; // somebody's own view of the sheet, with a pane and a header that others do not see
            while (records.Next())
            {
                if (_waiting is not null && records.Type is not (SharedFormula or ArrayFormula)) Settle();
                switch (records.Type)
                {
                    case RowInfo:
                        row = (int)Math.Min(records.U32(), int.MaxValue - 1) + 1;
                        _column = 0;
                        if (records.Ended)
                        {
                            _context.Warn(WarningKind.Damaged, "A row is broken off.", number);
                            row = 0; // its cells cannot be placed
                        }
                        records.Skip(4);
                        var height = records.U16();
                        records.Skip(1);
                        // The height counts only when somebody has set it.
                        if (row <= SheetCells.LastRow && records.U8() is var how && ((how & 0x10) != 0 || height == 0 && (how & 0x20) != 0)) _cells.HideRow(row);
                        break;
                    case (>= CellBlank and <= FormulaError) or CellRich or (>= NextBlank and <= NextShared): ReadCell(records, row); break;
                    case SharedFormula or ArrayFormula:
                        records.Skip(records.Type == ArrayFormula ? 17 : 16);
                        if (_waiting is not { } cell) break;
                        byte[] steps = records.Counted().ToArray(), after = records.Counted().ToArray();
                        _context.Held(64 + steps.Length);
                        if (records.Type == SharedFormula) _steps[(cell.Row, cell.Column)] = steps;
                        else if (cell.Steps is [1, ..]) _waiting = cell with { Steps = steps, After = after }; // an array belongs to the first of its cells
                        break;
                    case ColumnInfo:
                        uint first = records.U32(), last = records.U32(), width = records.U32();
                        records.Skip(4);
                        if (((records.U16() & 1) != 0 || width == 0) && !records.Ended) _cells.HideColumns((int)Math.Min(first, SheetCells.LastColumn) + 1, (int)Math.Min(last, SheetCells.LastColumn) + 1);
                        break;
                    case Merged: if (records.Area() is var merged && !records.Ended && IsOnSheet(merged)) _cells.Merge(merged); break;
                    case OwnViewBegin or OwnViewEnd: isOwnView = records.Type == OwnViewBegin; break;
                    case Pane when !isOwnView:
                        records.Skip(8);
                        var rows = records.F64();
                        records.Skip(12);
                        if ((records.U8() & 1) != 0 && rows is > 0 and <= SheetCells.LastRow) frozen = (int)rows;
                        break;
                    case Rules or ListParts: _cells.PaintedByRules = true; break;
                    case CellLink:
                        var area = records.Area();
                        if (IsOnSheet(area) && relations.TryGetValue(records.Text(), out var target) && target.External && Links.Safe(target.Target) is { } link) _cells.Link(area, link);
                        break;
                    case PrintedAround when !isOwnView:
                        var flags = records.U16();
                        for (var i = 0; i < 6; i++)
                        {
                            // Those of even pages, and then those of the first one, count only when the sheet says so.
                            var code = records.Text();
                            if (i >= 2 && (flags & (i < 4 ? 1 : 2)) == 0) continue;
                            _context.Characters(code.Length);
                            Around(around, code, i % 2 == 0);
                        }
                        break;
                }
            }
            Settle();
            _cells.Frozen = frozen;
        }

        private void ReadCell(XlsbRecords records, int row)
        {
            // Some programs write a cell that stands right behind another without its column.
            var isNext = records.Type is >= NextBlank and <= NextShared;
            var type = isNext ? records.Type - NextBlank + CellBlank : records.Type;
            var column = isNext ? _column + 1 : (int)Math.Min(records.U32(), int.MaxValue - 1) + 1;
            _column = Math.Min(column, SheetCells.LastColumn + 1);
            if (type == CellBlank) return;
            var style = (int)(records.U32() & 0xFFFFFF);
            if (column > SheetCells.LastColumn || row > SheetCells.LastRow || row == 0)
            {
                _context.Warn(WarningKind.LeftOut, Outside, number);
                return;
            }
            var cell = new CellValue();
            switch (type)
            {
                case CellRk: cell.Number = XlsReader.Short(records.U32()); break;
                case CellReal or FormulaNumber: cell.Number = records.F64(); break;
                case CellError or FormulaError: (cell.Text, cell.IsShown) = (XlsFormula.ErrorOfCell(records.U8()), true); break;
                case CellBool or FormulaBool: (cell.Text, cell.IsShown) = (records.U8() != 0 ? "TRUE" : "FALSE", true); break;
                case CellText or FormulaText:
                    var text = records.Text().Trim();
                    (cell.Text, cell.IsEmptyText) = (text.Length > 0 ? text : null, type == FormulaText);
                    break;
                case CellRich: (cell.Text, cell.Spans, cell.Parts) = book.Rich(records, number); break;
                default:
                    var strings = book.Strings();
                    if (records.U32() is var shared && !records.Ended && shared < (uint)strings.Count) (cell.Text, cell.Spans, cell.Parts) = strings[(int)shared];
                    else _context.Warn(WarningKind.Damaged, "A cell points to a text that is not in the file.", number);
                    break;
            }
            if (records.Ended)
            {
                _context.Warn(WarningKind.Damaged, "A cell is broken off.", number);
                return;
            }
            // Bytes that are no number are what some programs write for an error.
            if (cell.Number is { } value && !double.IsFinite(value)) (cell.Number, cell.Text, cell.IsShown) = (null, "#NUM!", true);
            if (type is < FormulaText or CellRich)
            {
                _cells.Add(row, column, cell, book._styles[style], book._since1904);
                return;
            }
            records.Skip(2);
            byte[] steps = records.Counted().ToArray(), after = records.Counted().ToArray();
            if (records.Ended) _context.Warn(WarningKind.Damaged, "A formula is broken off.", number);
            _waiting = (row, column, style, cell, steps, after);
        }

        /// <summary>Puts the formula that waited into the sheet.</summary>
        private void Settle()
        {
            if (_waiting is not { } cell) return;
            _waiting = null;
            var steps = cell.Steps;
            if (steps is [1, _, _, _, _])
                steps = cell.After.Length >= 4 && XlsRecords.U32At(steps, 1) is < SheetCells.LastRow and var row && XlsRecords.U32At(cell.After, 0) is < SheetCells.LastColumn and var column
                    ? _steps.GetValueOrDefault(((int)row + 1, (int)column + 1)) ?? [] : [];
            if (book._formulas.Text(steps, cell.After, cell.Row - 1, cell.Column - 1, number) is { } formula)
            {
                _context.Characters(formula.Length);
                cell.Value.Formula = formula;
            }
            _cells.Add(cell.Row, cell.Column, cell.Value, book._styles[cell.Style], book._since1904);
        }

        private SheetTables.Area? BinaryListHeader(string path)
        {
            if (book.Records(path) is not { } records) return null;
            while (records.Next())
            {
                if (records.Type != ListBegin) continue;
                var area = records.Area();
                if (!IsOnSheet(area)) return null;
                records.Skip(8);
                return records.U32() is > 0 and <= SheetCells.LastRow and var rows && !records.Ended ? area with { Bottom = Math.Min(area.Bottom, area.Top + (int)rows - 1) } : null;
            }
            return null;
        }
    }
}
