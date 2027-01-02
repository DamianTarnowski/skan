using System.Globalization;
using System.Text;
using Skan.Output;
using Skan.Reading;
using Skan.Values;

namespace Skan.Office;

/// <summary>Reads Excel workbooks (ECMA-376, SpreadsheetML): a sheet is a page, and its cells come as tables with the texts, numbers and formulas behind them.</summary>
internal sealed partial class XlsxReader
{
    private readonly Package _package;
    private readonly ReadContext _context;
    private readonly Embedded _embedded;
    private readonly Dictionary<string, Relation> _relations;
    private readonly string _main;
    private readonly List<Block> _blocks = [];
    private readonly List<DocumentPage> _pages = [];
    private readonly TextBuilder _text = new(); // one for all, because there may be millions of texts
    private XlsxStyles _styles = null!;
    private List<Words>? _strings;
    private bool _since1904;
    private Dictionary<string, string?>? _people; // who writes in threads of comments

    /// <summary>The text of a cell. Its parts are only given when one of them says a colour or is too small to read, because then some may be seen and some not.</summary>
    private readonly record struct Words(string Text, IReadOnlyList<TextSpan> Spans, List<TextPart>? Parts);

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
        if (IsBinaryBook(_package.Start(_main))) ReadBinaryBook(sheets);
        else using (var xml = _package.Xml(_main) ?? throw ReadStopped.Damaged("The part with the list of sheets is missing."))
        {
            if (!xml.Root()) throw ReadStopped.Damaged("The list of sheets is not valid XML.");
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name == "workbookPr") _since1904 = xml.Is("date1904");
                else if (xml.Name == "sheets")
                    for (var inner = xml.Enter(); xml.Next(inner);)
                        if (xml.Name == "sheet")
                        {
                            var sheet = new SheetName((xml["name"] ?? "").Trim(), xml["state"] is "hidden" or "veryHidden", xml.Prefixed("id"));
                            _context.Held(200 + 2L * (sheet.Name.Length + (sheet.Relation?.Length ?? 0)));
                            sheets.Add(sheet);
                        }
        }
        _context.Pages(sheets.Count);
        if (IsBinary) _styles = XlsxStyles.Read(Records(PathOf("styles")), _context);
        else using (var xml = _package.Xml(PathOf("styles"))) _styles = XlsxStyles.Read(xml, _context);
        for (var number = _context.Options.FirstPage; number <= sheets.Count && _context.Options.Wants(number); number++) Sheet(sheets[number - 1], number);
        if (_blocks.Count == 0 && _context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The sheets are damaged.");
        return MarkCollector.Collect(new() { Format = IsBinary ? DocumentFormat.Xlsb : DocumentFormat.Xlsx, Blocks = _blocks, Pages = _pages, PageCount = sheets.Count, Info = _package.Info() }, _context);
    }

    private string PathOf(string type) => _relations.Values.FirstOrDefault(r => r.Type == type && !r.External).Target ?? "xl/" + type + (IsBinary ? ".bin" : ".xml");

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
            _context.Hide(MarkdownWriter.Plain(blocks, new() { PageHeadersAndFooters = true }).Trim(), HiddenReason.Marked, number);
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
                        string?[] values = new string?[6];
                        xml.Many(["ref", "personId", "dT", "id", "parentId", "done"], values);
                        var address = values[0] ?? "";
                        var remark = new Remark
                        {
                            Author = values[1] is { } person ? People().GetValueOrDefault(person) : null, Date = Revision.When(values[2]), Address = Cell(address), Thread = values[3], Parent = values[4],
                            Resolved = values[5] is "1" or "true",
                        };
                        for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "text" && xml.Value() is { } text) Add(address, text, remark);
                        seen.Add(address);
                    }
        }
        if (relations.Values.FirstOrDefault(r => r is { Type: "comments", External: false }).Target is not { } path) return;
        if (IsBinary)
        {
            ReadBinaryComments(path, seen.Contains, (address, author, words) => Add(address, Seen(words), new() { Author = author, Address = Cell(address) }));
            return;
        }
        using var old = _package.Xml(path);
        if (old is null || !old.Root()) return;
        var authors = new List<string?>();
        for (var at = old.Enter(); old.Next(at);)
            if (old.Name == "authors")
                for (var list = old.Enter(); old.Next(list);)
                {
                    _context.Held(50);
                    authors.Add(old.Name == "author" ? old.Value() : null);
                }
            else if (old.Name == "commentList")
                for (var list = old.Enter(); old.Next(list);)
                    if (old.Name == "comment" && old["ref"] is var address && !seen.Contains(address ?? ""))
                    {
                        var remark = new Remark { Author = old.Int("authorId") is >= 0 and var author && author < authors.Count ? authors[author] : null, Address = Cell(address) };
                        for (var inner = old.Enter(); old.Next(inner);) if (old.Name == "text") Add(address ?? "", Seen(Rich(old, true)), remark);
                    }

        static string? Cell(string? address) => address is { Length: > 0 and <= 10 } ? address : null;

        string Seen(Words words)
        {
            if (words.Parts is null || !words.Parts.Exists(p => p.Look.Size is <= 2)) return words.Text;
            var text = new StringBuilder();
            foreach (var part in words.Parts)
            {
                // Without the white space two words would become one.
                var isTiny = part.Look.Size is <= 2 && !words.Text.AsSpan(part.Start, part.Length).IsWhiteSpace();
                if (isTiny) _context.Hide(words.Text.Substring(part.Start, part.Length).Trim(), HiddenReason.TooSmall, number);
                if (!isTiny || _context.KeepHidden) text.Append(words.Text, part.Start, part.Length);
            }
            return text.ToString().Trim();
        }

        // A block has no place for the cell a comment belongs to, so it is said in the text.
        void Add(string address, string text, Remark remark)
        {
            if (text.Length == 0) return;
            _context.Held(300);
            to.Add(new Trace([]) { Role = BlockRole.Comment, Page = number, Remark = remark.With(text) });
            to.Add(new Paragraph(address.Length is > 0 and <= 10 ? address + ": " + text : text) { Role = BlockRole.Comment, Page = number });
        }
    }

    private Dictionary<string, string?> People()
    {
        if (_people is not null) return _people;
        _people = new(StringComparer.OrdinalIgnoreCase);
        foreach (var relation in _relations.Values)
        {
            if (relation is not { Type: "person", External: false }) continue;
            using var xml = _package.Xml(relation.Target);
            if (xml is null || !xml.Root()) continue;
            for (var at = xml.Enter(); xml.Next(at);)
            {
                if (xml.Name != "person" || xml["id"] is not { } id) continue;
                _context.Held(200);
                _people.TryAdd(id, Revision.Who(xml["displayName"]));
            }
        }
        return _people;
    }

    private List<Words> Strings()
    {
        if (_strings is not null) return _strings;
        _strings = [];
        if (IsBinary)
        {
            ReadBinaryStrings(_strings);
            return _strings;
        }
        using var xml = _package.Xml(PathOf("sharedStrings"));
        if (xml is null || !xml.Root()) return _strings;
        for (var at = xml.Enter(); xml.Next(at);)
        {
            if (xml.Name != "si") continue;
            var words = Rich(xml, false);
            // Which of them the sheets use, and how often, is not known yet, so they are not counted as text of the document; but they may not fill the memory.
            _context.Held(64 + words.Text.Length * 2L + words.Spans.Count * 40L);
            _strings.Add(words);
        }
        return _strings;
    }

    /// <summary>A text that may be made of parts that look different. The reading written above Japanese words is left out, as Excel does unless told to show it.</summary>
    private Words Rich(XmlPart xml, bool count)
    {
        var text = _text;
        List<TextPart>? parts = null;
        var judged = false;
        var parted = 0; // up to where the text belongs to some part
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "t") Copy();
            else if (xml.Name == "r")
            {
                var look = default(Look);
                for (var inner = xml.Enter(); xml.Next(inner);)
                    if (xml.Name == "rPr")
                    {
                        look = XlsxStyles.Font(xml);
                        look.Colour ??= Look.Unknown; // letters of their own have the usual colour, and not that of the cell
                    }
                    else if (xml.Name == "t")
                    {
                        var from = text.Length;
                        Copy();
                        if (text.Length == from) continue;
                        text.Mark(from, look.Style);
                        Beside(from);
                        Part(from, look);
                        judged |= look.Colour is not null || look.Size is not null;
                    }
            }
        if (parts is not null) Beside(text.Length);
        var (all, spans) = text.Take(out var start);
        if (!judged || all.Length == 0) return new(all, spans, null);
        // The spaces at both ends are gone.
        return new(all, spans, TextPart.Moved(parts!, start, all.Length));

        // Text that stands beside the parts looks as the cell does.
        void Beside(int end)
        {
            if (end > parted) Part(parted, default, end);
        }

        void Part(int from, in Look look, int? end = null)
        {
            _context.Held(TextPart.SizeWhileRead);
            parted = end ?? text.Length;
            (parts ??= []).Add(new(from, parted - from, look));
        }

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

    /// <summary>One sheet of cells while it is being read.</summary>
    private sealed partial class Grid(XlsxReader book, SheetName sheet, int number, Dictionary<string, Relation> relations)
    {
        private readonly ReadContext _context = book._context;
        private readonly SheetCells _cells = new(book._context, number);
        private readonly Dictionary<string, (string Formula, int Row, int Column)> _shared = [];

        public List<Block> Read(string path)
        {
            var around = new List<Block>();
            if (book.IsBinary) ReadBinary(path, around);
            else using (var xml = book._package.Xml(path)!)
            {
                if (!xml.Root()) return around;
                for (var at = xml.Enter(); xml.Next(at);)
                    switch (xml.Name)
                    {
                        case "sheetViews":
                            for (var views = xml.Enter(); xml.Next(views);)
                                for (var view = xml.Enter(); xml.Next(view);)
                                    if (xml.Name == "pane" && xml["state"] is "frozen" or "frozenSplit") _cells.Frozen = xml.Int("ySplit") ?? 0;
                            break;
                        case "cols": Columns(xml); break;
                        case "sheetData": Rows(xml); break;
                        case "mergeCells":
                            for (var inner = xml.Enter(); xml.Next(inner);) if (SheetCells.Area(xml["ref"]) is { } area) _cells.Merge(area);
                            break;
                        case "conditionalFormatting" or "tableParts": _cells.PaintedByRules = true; break;
                        case "hyperlinks":
                            for (var inner = xml.Enter(); xml.Next(inner);)
                                if (SheetCells.Area(xml["ref"]) is { } area && xml.Prefixed("id") is { } id && relations.TryGetValue(id, out var target) && target.External && Links.Safe(target.Target) is { } link) _cells.Link(area, link);
                            break;
                        case "headerFooter":
                            // Those of the first page and of even ones are only printed when the sheet says so, and often say the same.
                            bool first = xml.Is("differentFirst"), even = xml.Is("differentOddEven");
                            for (var inner = xml.Enter(); xml.Next(inner);)
                            {
                                var name = xml.Name;
                                if (!(name is "oddHeader" or "oddFooter" || first && name is "firstHeader" or "firstFooter" || even && name is "evenHeader" or "evenFooter")) continue;
                                Around(around, xml.Value(), name.EndsWith("Header", StringComparison.Ordinal));
                            }
                            break;
                    }
            }
            var blocks = new List<Block>();
            blocks.AddRange(around.Where(b => b.Role == BlockRole.PageHeader));
            foreach (var relation in relations.Values) if (relation is { Type: "table", External: false } && ListHeader(relation.Target) is { } header) _cells.Header(header);
            blocks.AddRange(_cells.Tables(sheet.Name));
            blocks.AddRange(around.Where(b => b.Role == BlockRole.PageFooter));
            return blocks;
        }

        /// <summary>Keeps what is printed above or below the sheet, once.</summary>
        private void Around(List<Block> around, string? code, bool isHeader)
        {
            if (code is null || SheetCells.Printed(code) is not { Length: > 0 } text) return;
            var role = isHeader ? BlockRole.PageHeader : BlockRole.PageFooter;
            if (around.Count < 6 && !around.Exists(b => b.Role == role && ((Paragraph)b).Text == text)) around.Add(new Paragraph(text) { Page = number, Role = role });
        }

        /// <summary>The rows at the top of a table that was made as such in Excel.</summary>
        private SheetTables.Area? ListHeader(string path)
        {
            if (book.IsBinary) return BinaryListHeader(path);
            using var xml = book._package.Xml(path);
            if (xml is null || !xml.Root() || SheetCells.Area(xml["ref"]) is not { } area || (xml.Int("headerRowCount") ?? 1) is not (> 0 and var rows)) return null;
            return area with { Bottom = Math.Min(area.Bottom, area.Top + rows - 1) };
        }

        private void Columns(XmlPart xml)
        {
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Is("hidden") || IsZero(xml["width"])) _cells.HideColumns(xml.Int("min") ?? 0, xml.Int("max") ?? 0);
        }

        private const string Outside = "Cells beyond the last row or column that a sheet can have were left out.";

        private void Rows(XmlPart xml)
        {
            var row = 0;
            for (var at = xml.Enter(); xml.Next(at);)
            {
                if (xml.Name != "row") continue;
                var (index, hidden, height) = xml.Three("r", "hidden", "ht");
                if (!int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var said)) said = index is { Length: > 9 } && !index.AsSpan().ContainsAnyExceptInRange('0', '9') ? int.MaxValue : 0;
                var isBeyond = said > SheetCells.LastRow || said == 0 && row == SheetCells.LastRow; // then only cells that say themselves where they stand have a place
                if (!isBeyond) row = said > 0 ? said : row + 1;
                if (!isBeyond && (hidden is "1" or "true" || IsZero(height))) _cells.HideRow(row);
                var column = 0;
                for (var inner = xml.Enter(); xml.Next(inner);)
                {
                    if (xml.Name != "c") continue;
                    var (reference, style, type) = xml.Three("r", "s", "t");
                    var (ownRow, ownColumn) = reference is null ? default : SheetCells.Place(reference);
                    // An address outside of every sheet must not put its text into the cell beside the last one.
                    var isOutside = reference is not null && (ownColumn == 0 && reference.AsSpan().TrimStart('$') is [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ..] || ownRow == 0 && reference.AsSpan().ContainsAnyInRange('1', '9'));
                    if (!isOutside) column = ownColumn > 0 ? ownColumn : column + 1;
                    if (isOutside || isBeyond && ownRow == 0 || column > SheetCells.LastColumn)
                    {
                        _context.Warn(WarningKind.LeftOut, Outside, number);
                        continue;
                    }
                    if (xml.Enter() < 0) continue; // a cell with nothing but a style
                    Cell(xml, ownRow > 0 ? ownRow : row, column, style, type);
                }
            }
        }

        private void Cell(XmlPart xml, int row, int column, string? styleIndex, string? type)
        {
            var style = book._styles[int.TryParse(styleIndex, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0];
            var cell = new CellValue { IsShown = type is "b" or "e", IsEmptyText = type is "str" };
            string? text = null;
            double? value = null;
            bool iso = false, isTime = false;
            for (var at = xml.Enter(); xml.Next(at);)
                switch (xml.Name)
                {
                    case "f": cell.Formula = Formula(xml, row, column); break;
                    case "is": (text, cell.Spans, cell.Parts) = book.Rich(xml, true); (value, cell.IsCounted) = (null, true); break;
                    case "v":
                        var written = xml.Short();
                        if (written.IsEmpty) break;
                        (text, value, cell.Exact, cell.Spans, cell.Parts, cell.IsCounted) = (null, null, null, [], null, false); // whatever stood before it
                        switch (type)
                        {
                            case "s":
                                var strings = book.Strings();
                                if (int.TryParse(written, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var shared) && shared >= 0 && shared < strings.Count) (text, cell.Spans, cell.Parts) = strings[shared];
                                else _context.Warn(WarningKind.Damaged, "A cell points to a text that is not in the file.", number);
                                break;
                            case "str" or "inlineStr" or "e":
                                text = written.Trim().ToString(); // as those that are shared
                                if (text.Contains("_x", StringComparison.Ordinal)) text = Unescaped(text);
                                break;
                            case "b": text = written is "1" or "true" ? "TRUE" : "FALSE"; break;
                            case "d" when NumberFormat.OfIso(written.ToString(), book._since1904, out isTime) is { } date: (value, iso) = (date, true); break;
                            default:
                                if (double.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)) (value, cell.Exact) = (parsed, ExactNumber.Beyond(written, parsed));
                                else text = written.ToString();
                                break;
                        }
                        break;
                }
            if (value is not null && iso && style.Format.IsPlain && NumberFormat.Moment(value.Value, book._since1904) is { } moment)
                (text, cell.IsShown) = (moment.ToString(isTime ? "HH:mm:ss" : moment.TimeOfDay == default ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), true);
            (cell.Text, cell.Number) = (text, value);
            _cells.Add(row, column, cell, style, book._since1904);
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
                if (type == "shared" && group is not null) _shared[group] = (formula, row, column); // some programs use a number again further down
            }
            else if (type == "shared" && group is not null && _shared.TryGetValue(group, out var first))
            {
                _context.Characters(first.Formula.Length);
                formula = XlsxFormula.Move(first.Formula, row - first.Row, column - first.Column);
                _context.Characters(Math.Max(0, formula.Length - first.Formula.Length)); // A1 may have become XFD1048576
            }
            return formula;
        }
    }
}
