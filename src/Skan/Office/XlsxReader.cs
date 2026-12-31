using System.Globalization;
using System.Text;
using Skan.Output;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Reads Excel workbooks (ECMA-376, SpreadsheetML): a sheet is a page, and its cells come as tables with the texts, numbers and formulas behind them.</summary>
internal sealed class XlsxReader
{
    private const int LastColumn = 16_384, LastRow = 1_048_576, MostMerged = 100_000;

    /// <summary>What a cell costs of the work a document may take: many times what its XML does, because it stays in memory.</summary>
    private const int CellWork = 40;

    private readonly Package _package;
    private readonly ReadContext _context;
    private readonly Embedded _embedded;
    private readonly Dictionary<string, Relation> _relations;
    private readonly string _main;
    private readonly List<Block> _blocks = [];
    private readonly List<DocumentPage> _pages = [];
    private XlsxStyles _styles = null!;
    private List<Words>? _strings;
    private bool _since1904;

    /// <summary>A part of a text with letters of its own.</summary>
    private readonly record struct Part(int Start, int Length, Look Look);

    /// <summary>The text of a cell. Its parts are only given when one of them says a colour or is too small to read, because then some may be seen and some not.</summary>
    private readonly record struct Words(string Text, IReadOnlyList<TextSpan> Spans, List<Part>? Parts);

    private sealed record SheetName(string Name, bool Hidden, string? Relation);

    private XlsxReader(Package package, string main, ReadContext context)
    {
        _context = context;
        _package = package;
        _embedded = new(_package, context);
        _main = main;
        _relations = _package.Relations(_main);
    }

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => OfficeFile.Read(data, context, DocumentFormat.Xlsx);

    public static Document Read(Package package, string main, ReadContext context) => new XlsxReader(package, main, context).Read();

    private Document Read()
    {
        var sheets = new List<SheetName>();
        using (var xml = _package.Xml(_main) ?? throw ReadStopped.Damaged("The part with the list of sheets is missing."))
        {
            if (!xml.Root()) throw ReadStopped.Damaged("The list of sheets is not valid XML.");
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name == "workbookPr") _since1904 = xml.Is("date1904");
                else if (xml.Name == "sheets")
                    for (var inner = xml.Enter(); xml.Next(inner);)
                        if (xml.Name == "sheet") sheets.Add(new((xml["name"] ?? "").Trim(), xml["state"] is "hidden" or "veryHidden", xml.Prefixed("id")));
        }
        _context.Pages(sheets.Count);
        using (var xml = _package.Xml(PathOf("styles"))) _styles = XlsxStyles.Read(xml, _context);
        for (var number = _context.Options.FirstPage; number <= sheets.Count && _context.Options.Wants(number); number++) Sheet(sheets[number - 1], number);
        if (_blocks.Count == 0 && _context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The sheets are damaged.");
        return new() { Format = DocumentFormat.Xlsx, Blocks = _blocks, Pages = _pages, PageCount = sheets.Count, Info = _package.Info() };
    }

    private string PathOf(string type) => _relations.Values.FirstOrDefault(r => r.Type == type && !r.External).Target ?? "xl/" + type + ".xml";

    private void Sheet(SheetName sheet, int number)
    {
        var blocks = new List<Block>();
        if (sheet.Relation is null || !_relations.TryGetValue(sheet.Relation, out var part) || part.External || !_package.Has(part.Target)) _context.Warn(WarningKind.Damaged, "A sheet is missing from the file.", number);
        else
        {
            var relations = _package.Relations(part.Target);
            if (part.Type != "chartsheet") blocks.AddRange(new Grid(this, sheet, number, relations).Read(part.Target));
            foreach (var relation in relations.Values.Where(r => !r.External))
                if (relation.Type == "drawing") Drawing(relation.Target, number, blocks);
            Comments(relations, number, blocks);
        }
        if (sheet.Hidden)
        {
            _context.Hide(MarkdownWriter.Plain(blocks, true).Trim(), HiddenReason.Marked, number);
            if (!_context.KeepHidden) blocks.Clear();
        }
        _blocks.AddRange(blocks);
        _pages.Add(new(number) { Name = sheet.Name, Content = blocks.Count == 0 ? PageContent.Empty : PageContent.Text });
    }

    private void Drawing(string path, int number, List<Block> to)
    {
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return;
        var shapes = new Shapes(_package, _embedded, _context);
        var sheet = shapes.Open(path, number);
        shapes.Read(xml, sheet);
        foreach (var block in sheet.Blocks) to.Add(block with { Bounds = null }); // places on a sheet are counted from cells and not from a page
    }

    private void Comments(Dictionary<string, Relation> relations, int number, List<Block> to)
    {
        // Threads of comments are also kept as old comments, which only say that the program is too old to show them.
        var threads = relations.Values.FirstOrDefault(r => r is { Type: "threadedComment", External: false }).Target;
        var seen = new HashSet<string>();
        if (threads is not null)
        {
            using var xml = _package.Xml(threads);
            if (xml is not null && xml.Root())
                for (var at = xml.Enter(); xml.Next(at);)
                    if (xml.Name == "threadedComment")
                    {
                        var address = xml["ref"] ?? "";
                        for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "text" && xml.Value() is { } text) Add(address, text);
                        seen.Add(address);
                    }
        }
        if (relations.Values.FirstOrDefault(r => r is { Type: "comments", External: false }).Target is not { } path) return;
        using var old = _package.Xml(path);
        if (old is null || !old.Root()) return;
        for (var at = old.Enter(); old.Next(at);)
            if (old.Name == "commentList")
                for (var list = old.Enter(); old.Next(list);)
                    if (old.Name == "comment" && old["ref"] is var address && !seen.Contains(address ?? ""))
                        for (var inner = old.Enter(); old.Next(inner);) if (old.Name == "text") Add(address ?? "", Rich(old, true).Text);

        // The model has no place for the cell a comment belongs to, so it is said in the text.
        void Add(string address, string text)
        {
            if (text.Length > 0) to.Add(new Paragraph(address.Length is > 0 and <= 10 ? address + ": " + text : text) { Role = BlockRole.Comment, Page = number });
        }
    }

    private List<Words> Strings()
    {
        if (_strings is not null) return _strings;
        _strings = [];
        using var xml = _package.Xml(PathOf("sharedStrings"));
        if (xml is null || !xml.Root()) return _strings;
        var length = 0L;
        for (var at = xml.Enter(); xml.Next(at);)
        {
            if (xml.Name != "si") continue;
            _context.Work(8); // it stays in memory
            var words = Rich(xml, false);
            // Which of them the sheets use, and how often, is not known yet, so they are not counted as text of the document; but they may not fill the memory.
            if ((length += words.Text.Length) > _context.LargestPart) throw new ReadStopped(ReadRejection.TooLarge, $"The texts of the sheets have more than {_context.LargestPart} characters.");
            _strings.Add(words);
        }
        return _strings;
    }

    /// <summary>A text that may be made of parts that look different. The reading written above Japanese words is left out, as Excel does unless told to show it.</summary>
    private static Words Rich(XmlPart xml, bool count)
    {
        var text = new TextBuilder();
        List<Part>? parts = null;
        var judged = false;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "t") Copy();
            else if (xml.Name == "r")
            {
                var look = default(Look);
                for (var inner = xml.Enter(); xml.Next(inner);)
                    if (xml.Name == "rPr") look = XlsxStyles.Font(xml);
                    else if (xml.Name == "t")
                    {
                        var from = text.Length;
                        Copy();
                        if (text.Length == from) continue;
                        text.Mark(from, look.Style);
                        (parts ??= []).Add(new(from, text.Length - from, look));
                        judged |= look.Colour is not null || look.Size is <= 2;
                    }
            }
        var (all, spans) = text.Take(out var start);
        if (!judged || all.Length == 0) return new(all, spans, null);
        for (var i = 0; i < parts!.Count; i++)
        {
            // The spaces at both ends are gone.
            int from = Math.Clamp(parts[i].Start - start, 0, all.Length), to = Math.Clamp(parts[i].Start + parts[i].Length - start, from, all.Length);
            parts[i] = parts[i] with { Start = from, Length = to - from };
        }
        return new(all, spans, parts);

        void Copy()
        {
            var from = text.Length;
            xml.CopyText(text.Text, count);
            if (text.Length - from < 7) return;
            var written = text.Text.ToString(from, text.Length - from);
            if (!written.Contains("_x", StringComparison.Ordinal)) return;
            text.Text.Length = from;
            text.Text.Append(Unescaped(written));
        }
    }

    /// <summary>A sign that XML cannot hold is written as _x000D_, its number between two lines.</summary>
    private static string Unescaped(string text)
    {
        var to = new StringBuilder(text.Length);
        var rest = text.AsSpan();
        for (int at; (at = rest.IndexOf("_x")) >= 0 && at + 7 <= rest.Length;)
        {
            to.Append(rest[..at]);
            rest = rest[at..];
            if (rest[6] == '_' && int.TryParse(rest.Slice(2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                to.Append(code is < 32 and not ('\t' or '\n') or >= 0xD800 and < 0xE000 ? ' ' : (char)code);
                rest = rest[7..];
            }
            else
            {
                to.Append('_');
                rest = rest[1..];
            }
        }
        return to.Append(rest).ToString();
    }

    /// <summary>Whether a size or a tint is nothing, which some programs write as 0.0.</summary>
    public static bool IsZero(string? text) => text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value == 0;

    /// <summary>The letters of a column, counted from 1.</summary>
    public static string Letters(int column)
    {
        Span<char> letters = stackalloc char[8];
        var at = letters.Length;
        for (; column > 0 && at > 0; column = (column - 1) / 26) letters[--at] = (char)('A' + (column - 1) % 26);
        return letters[at..].ToString();
    }

    /// <summary>Row and column of an address such as B7, counted from 1; 0 where it says none.</summary>
    private static (int Row, int Column) Address(ReadOnlySpan<char> text)
    {
        int row = 0, column = 0, i = 0;
        for (; i < text.Length && (char.IsAsciiLetter(text[i]) || text[i] == '$') && column <= LastColumn; i++) if (text[i] != '$') column = column * 26 + (text[i] | 32) - 'a' + 1;
        for (; i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '$') && row <= LastRow; i++) if (text[i] != '$') row = row * 10 + text[i] - '0';
        return (row <= LastRow ? row : 0, column <= LastColumn ? column : 0);
    }

    private static SheetTables.Area? Area(string? text)
    {
        if (text is null) return null;
        var colon = text.IndexOf(':');
        var (top, left) = Address(colon < 0 ? text : text.AsSpan(0, colon));
        var (bottom, right) = colon < 0 ? (top, left) : Address(text.AsSpan(colon + 1));
        return top > 0 && left > 0 && bottom >= top && right >= left ? new(top, left, bottom, right) : null;
    }

    /// <summary>One sheet of cells while it is being read.</summary>
    private sealed class Grid(XlsxReader book, SheetName sheet, int number, Dictionary<string, Relation> relations)
    {
        private readonly ReadContext _context = book._context;
        private readonly List<SheetTables.Cell> _cells = [];
        private readonly List<SheetTables.Area> _merged = [];
        private readonly List<(SheetTables.Area Area, string Link)> _links = [];
        private readonly Dictionary<string, (string Formula, int Row, int Column)> _shared = [];
        private readonly bool[] _hiddenColumns = new bool[LastColumn + 2];
        private readonly Dictionary<(int Row, int Column), (List<Part> Parts, Look Cell)> _parts = [];
        private readonly StringBuilder _unseen = new();
        private bool _sorted = true, _paintedByRules;
        private int _frozen;

        public List<Block> Read(string path)
        {
            var around = new List<Block>();
            using (var xml = book._package.Xml(path)!)
            {
                if (!xml.Root()) return around;
                for (var at = xml.Enter(); xml.Next(at);)
                    switch (xml.Name)
                    {
                        case "sheetViews":
                            for (var views = xml.Enter(); xml.Next(views);)
                                for (var view = xml.Enter(); xml.Next(view);)
                                    if (xml.Name == "pane" && xml["state"] is "frozen" or "frozenSplit") _frozen = xml.Int("ySplit") ?? 0;
                            break;
                        case "cols": Columns(xml); break;
                        case "sheetData": Rows(xml); break;
                        case "mergeCells":
                            for (var inner = xml.Enter(); xml.Next(inner);)
                                if (Area(xml["ref"]) is { } area && (area.Bottom > area.Top || area.Right > area.Left))
                                {
                                    if (_merged.Count >= MostMerged) throw new ReadStopped(ReadRejection.TooLarge, $"A sheet has more than {MostMerged} merged cells.");
                                    _merged.Add(area);
                                }
                            break;
                        case "conditionalFormatting" or "tableParts": _paintedByRules = true; break;
                        case "hyperlinks":
                            for (var inner = xml.Enter(); xml.Next(inner);)
                                if (Area(xml["ref"]) is { } area && xml.Prefixed("id") is { } id && relations.TryGetValue(id, out var target) && target.External && Links.Safe(target.Target) is { } link) _links.Add((area, link));
                            break;
                        case "headerFooter":
                            for (var inner = xml.Enter(); xml.Next(inner);)
                                if (xml.Name is "oddHeader" or "oddFooter" && xml.Value() is { } code && Printed(code) is { Length: > 0 } text)
                                    around.Add(new Paragraph(text) { Page = number, Role = xml.Name == "oddHeader" ? BlockRole.PageHeader : BlockRole.PageFooter });
                            break;
                    }
            }
            Judge();
            var blocks = new List<Block>();
            blocks.AddRange(around.Where(b => b.Role == BlockRole.PageHeader));
            var headers = relations.Values.Where(r => r is { Type: "table", External: false }).Select(r => ListHeader(r.Target)).OfType<SheetTables.Area>().ToList();
            blocks.AddRange(SheetTables.Make(_cells, _merged, headers, _frozen, sheet.Name, number, _context));
            blocks.AddRange(around.Where(b => b.Role == BlockRole.PageFooter));
            return blocks;
        }

        /// <summary>The rows at the top of a table that was made as such in Excel.</summary>
        private SheetTables.Area? ListHeader(string path)
        {
            using var xml = book._package.Xml(path);
            if (xml is null || !xml.Root() || Area(xml["ref"]) is not { } area || (xml.Int("headerRowCount") ?? 1) is not (> 0 and var rows)) return null;
            return area with { Bottom = Math.Min(area.Bottom, area.Top + rows - 1) };
        }

        private void Columns(XmlPart xml)
        {
            for (var at = xml.Enter(); xml.Next(at);)
            {
                if (!xml.Is("hidden") && !IsZero(xml["width"])) continue;
                int from = Math.Max(1, xml.Int("min") ?? 0), to = Math.Min(LastColumn, xml.Int("max") ?? 0);
                for (var column = from; column <= to; column++) _hiddenColumns[column] = true;
                _context.Work(Math.Max(0, to - from) / 64 + 1);
            }
        }

        private void Rows(XmlPart xml)
        {
            var row = 0;
            for (var at = xml.Enter(); xml.Next(at);)
            {
                if (xml.Name != "row") continue;
                var (index, hidden, height) = xml.Three("r", "hidden", "ht");
                row = int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var said) && said is > 0 and <= LastRow ? said : row + 1;
                if (row > LastRow) throw ReadStopped.Damaged("A sheet has more rows than a workbook can hold.");
                var unseen = hidden is "1" or "true" || IsZero(height);
                var column = 0;
                for (var inner = xml.Enter(); xml.Next(inner);)
                {
                    if (xml.Name != "c") continue;
                    var (reference, style, type) = xml.Three("r", "s", "t");
                    var (ownRow, ownColumn) = reference is null ? default : Address(reference);
                    column = ownColumn > 0 ? ownColumn : column + 1;
                    if (column > LastColumn) continue;
                    if (xml.Enter() < 0) continue; // a cell with nothing but a style
                    Cell(xml, ownRow > 0 ? ownRow : row, column, reference, style, type, unseen);
                }
            }
        }

        private void Cell(XmlPart xml, int row, int column, string? address, string? styleIndex, string? type, bool hiddenRow)
        {
            _context.Work(CellWork);
            var style = book._styles[int.TryParse(styleIndex, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0];
            string? text = null, formula = null;
            double? value = null;
            bool counted = false, iso = false;
            List<Part>? parts = null;
            IReadOnlyList<TextSpan> spans = [];
            for (var at = xml.Enter(); xml.Next(at);)
                switch (xml.Name)
                {
                    case "f": formula = Formula(xml, row, column); break;
                    case "is": (text, spans, parts) = Rich(xml, true); counted = true; break;
                    case "v":
                        var written = xml.Short();
                        if (written.IsEmpty) break;
                        switch (type)
                        {
                            case "s":
                                var strings = book.Strings();
                                if (int.TryParse(written, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var shared) && shared >= 0 && shared < strings.Count) (text, spans, parts) = strings[shared];
                                else _context.Warn(WarningKind.Damaged, "A cell points to a text that is not in the file.", number);
                                break;
                            case "str" or "inlineStr" or "e":
                                text = written.ToString();
                                if (text.Contains("_x", StringComparison.Ordinal)) text = Unescaped(text);
                                break;
                            case "b": text = written is "1" or "true" ? "TRUE" : "FALSE"; break;
                            case "d" when NumberFormat.OfIso(written.ToString()) is { } date: (value, iso) = (date, true); break;
                            default:
                                if (double.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)) value = parsed;
                                else text = written.ToString();
                                break;
                        }
                        break;
                }
            var shown = value is { } v ? style.Format.Text(v, book._since1904 && !iso) : text is null || style.Format.IsPlain ? text : type is "b" or "e" ? text : style.Format.Text(text);
            if (value is not null && iso && style.Format.IsPlain && NumberFormat.Moment(value.Value, false) is { } moment)
                shown = moment.ToString(moment.TimeOfDay == default ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(shown))
            {
                // A format may show nothing, as ;;; does. A zero left out this way is a habit of accountants and not worth a word.
                if (value is not (null or 0) || !string.IsNullOrWhiteSpace(text))
                {
                    var hidden = value is { } unseenValue ? NumberFormat.General(unseenValue) : text!;
                    if (!counted) _context.Characters(hidden.Length); // a million cells may hide one long text
                    _context.Hide(hidden, HiddenReason.Invisible, number);
                }
                if (value is not null || text is { Length: > 0 }) { if (!_context.KeepHidden) return; shown = value is { } kept ? NumberFormat.General(kept) : text; }
                else if (formula is null || type is "str") return;
                else
                {
                    shown = formula;
                    _context.Warn(WarningKind.LeftOut, "Some formulas have no result in the file, because the program that wrote it did not calculate; the formula stands in its place.", number);
                }
            }
            if (!counted) _context.Characters(shown!.Length);
            if (!ReferenceEquals(shown, text)) (spans, parts) = ([], null);
            if (style.Look.Strike == true && shown!.Length > 0) spans = [new(0, shown.Length, TextStyle.Strikethrough)];
            if (_cells.Count > 0 && _cells[^1] is var last && (last.Row > row || last.Row == row && last.Column >= column)) _sorted = false;
            var unseen = hiddenRow || _hiddenColumns[column] ? HiddenReason.Marked : style.Look.Unseen(0xFFFFFF);
            if (parts is not null) _parts[(row, column)] = (parts, style.Look); else if (_parts.Count > 0) _parts.Remove((row, column));
            _cells.Add(new(row, column, shown!, spans, value, formula, address ?? Letters(column) + row.ToString(CultureInfo.InvariantCulture), unseen));
        }

        private string? Formula(XmlPart xml, int row, int column)
        {
            var (type, group, _) = xml.Three("t", "si", "ref");
            var written = xml.Short();
            string? formula = null;
            if (!written.IsEmpty)
            {
                formula = "=" + written.ToString();
                // Functions newer than the format are written with a mark that Excel does not show.
                if (formula.Contains("_xl", StringComparison.Ordinal)) formula = formula.Replace("_xlfn.", "").Replace("_xlws.", "").Replace("_xlpm.", "");
                _context.Characters(formula.Length);
                if (type == "shared" && group is not null) _shared.TryAdd(group, (formula, row, column));
            }
            else if (type == "shared" && group is not null && _shared.TryGetValue(group, out var first))
            {
                _context.Characters(first.Formula.Length);
                formula = XlsxFormula.Move(first.Formula, row - first.Row, column - first.Column);
            }
            return formula;
        }

        /// <summary>Puts the cells in order and takes out those people would not see.</summary>
        private void Judge()
        {
            if (!_sorted)
            {
                // A cell written twice counts as it was written last.
                var order = _cells.Index().OrderBy(c => c.Item.Row).ThenBy(c => c.Item.Column).ThenBy(c => c.Index).Select(c => c.Item).ToList();
                _cells.Clear();
                foreach (var cell in order)
                    if (_cells.Count > 0 && _cells[^1].Row == cell.Row && _cells[^1].Column == cell.Column) _cells[^1] = cell; else _cells.Add(cell);
            }
            foreach (var (area, link) in _links) // most lead from one cell
                for (var i = First(area.Top, area.Left); i < _cells.Count && _cells[i].Row <= area.Bottom; i++)
                {
                    _context.Work();
                    if (_cells[i] is var cell && cell.Column >= area.Left && cell.Column <= area.Right) _cells[i] = cell with { Spans = [new(0, cell.Text.Length, TextStyle.None) { Link = link }] };
                }
            var covered = Covered();
            if (covered is null && _parts.Count == 0 && !_cells.Exists(c => c.Unseen is not null)) return;
            HiddenReason? reason = null;
            int row = 0, kept = 0;
            for (var i = 0; i < _cells.Count; i++)
            {
                var cell = _cells[i];
                var why = covered is not null && covered[i] ? HiddenReason.Marked : cell.Unseen;
                if (why != HiddenReason.Marked && _parts.Count > 0 && _parts.TryGetValue((cell.Row, cell.Column), out var mixed)) (cell, why) = Apart(cell, mixed.Parts, mixed.Cell);
                if (why == HiddenReason.SameColour && _paintedByRules) why = null; // a rule may give the cell another colour
                if (why is not null)
                {
                    if (_unseen.Length > 0 && (why != reason || cell.Row > row + 1)) Flush();
                    if (_unseen.Length > 0) _unseen.Append(cell.Row == row ? '\t' : '\n');
                    _unseen.Append(cell.Text);
                    (reason, row) = (why, cell.Row);
                    if (!_context.KeepHidden) continue;
                }
                _cells[kept++] = cell;
            }
            _cells.RemoveRange(kept, _cells.Count - kept);
            Flush();

            void Flush()
            {
                if (_unseen.Length > 0) _context.Hide(_unseen.ToString(), reason!.Value, number);
                _unseen.Clear();
            }
        }

        /// <summary>A cell whose text has parts of different colours or sizes, without those people would not see; when there are no others, why the whole cell is not seen.</summary>
        private (SheetTables.Cell, HiddenReason?) Apart(SheetTables.Cell cell, List<Part> parts, Look letters)
        {
            _context.Work(parts.Count);
            HiddenReason? first = null;
            bool seen = false, unseen = false;
            foreach (var part in parts)
                if (cell.Text.AsSpan(part.Start, part.Length).IsWhiteSpace()) continue;
                else if (Why(part) is { } why) (first, unseen) = (first ?? why, true);
                else seen = true;
            if (!seen || !unseen) return (cell, seen ? null : first);
            var text = new TextBuilder();
            foreach (var part in parts)
            {
                var piece = cell.Text.Substring(part.Start, part.Length);
                // White space is never seen, and without it two words would become one.
                if (!string.IsNullOrWhiteSpace(piece) && Why(part) is { } why) _context.Hide(piece.Trim(), why, number);
                else text.Append(piece, part.Look.Style | (letters.Strike == true ? TextStyle.Strikethrough : 0));
            }
            if (_context.KeepHidden) return (cell, null);
            var link = cell.Spans is [{ Link: { } target }] ? target : null;
            var (rest, spans) = text.Take();
            return (cell with { Text = rest, Spans = link is null ? spans : [new(0, rest.Length, TextStyle.None) { Link = link }] }, null);

            HiddenReason? Why(in Part part) => part.Look.Over(letters).Unseen(0xFFFFFF) is var why && why == HiddenReason.SameColour && _paintedByRules ? null : why;
        }

        private int First(int row, int column)
        {
            int low = 0, high = _cells.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_cells[middle].Row < row || _cells[middle].Row == row && _cells[middle].Column < column) low = middle + 1; else high = middle;
            }
            return low;
        }

        /// <summary>Which cells lie under a merged one; null when none does.</summary>
        private bool[]? Covered()
        {
            bool[]? covered = null;
            foreach (var area in _merged)
                for (var i = First(area.Top, area.Left); i < _cells.Count && _cells[i].Row <= area.Bottom; i++)
                {
                    _context.Work();
                    var cell = _cells[i];
                    if (cell.Column > area.Right || cell.Column < area.Left)
                    {
                        // On to the next place the area reaches.
                        i = First(cell.Column > area.Right ? cell.Row + 1 : cell.Row, area.Left) - 1;
                        continue;
                    }
                    if (cell.Row != area.Top || cell.Column != area.Left) (covered ??= new bool[_cells.Count])[i] = true;
                }
            return covered;
        }

        /// <summary>The words of a header or a footer, without the codes for its three parts, letters, pages and dates.</summary>
        private static string Printed(string code)
        {
            var text = new StringBuilder();
            for (var i = 0; i < code.Length; i++)
            {
                if (code[i] != '&' || i + 1 >= code.Length) { text.Append(code[i]); continue; }
                switch (code[++i])
                {
                    case '&': text.Append('&'); break;
                    case 'L' or 'C' or 'R': if (text.Length > 0) text.Append('\t'); break;
                    case '"': i = code.IndexOf('"', i + 1) is >= 0 and var end ? end : code.Length; break;
                    case 'K': i += 6; break;
                    case >= '0' and <= '9': while (i + 1 < code.Length && char.IsAsciiDigit(code[i + 1])) i++; break;
                }
            }
            var words = text.ToString().Trim();
            return words.Any(char.IsLetterOrDigit) ? words : "";
        }
    }
}
