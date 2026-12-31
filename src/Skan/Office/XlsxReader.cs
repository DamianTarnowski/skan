using System.Globalization;
using System.Text;
using Skan.Output;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Reads Excel workbooks (ECMA-376, SpreadsheetML): a sheet is a page, and its cells come as tables with the texts, numbers and formulas behind them.</summary>
internal sealed class XlsxReader
{
    private readonly Package _package;
    private readonly ReadContext _context;
    private readonly Embedded _embedded;
    private readonly Dictionary<string, Relation> _relations;
    private readonly string _main;
    private readonly List<Block> _blocks = [];
    private readonly List<DocumentPage> _pages = [];
    private XlsxStyles _styles = null!;
    private List<(string Text, IReadOnlyList<TextSpan> Spans)>? _strings;
    private bool _since1904;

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

    private List<(string Text, IReadOnlyList<TextSpan> Spans)> Strings()
    {
        if (_strings is not null) return _strings;
        _strings = [];
        using var xml = _package.Xml(PathOf("sharedStrings"));
        if (xml is null || !xml.Root()) return _strings;
        for (var at = xml.Enter(); xml.Next(at);) if (xml.Name == "si") _strings.Add(Rich(xml, false));
        return _strings;
    }

    /// <summary>A text that may be made of parts that look different. The reading written above Japanese words is left out, as Excel does unless told to show it.</summary>
    private static (string Text, IReadOnlyList<TextSpan> Spans) Rich(XmlPart xml, bool count)
    {
        var text = new TextBuilder();
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "t") Copy();
            else if (xml.Name == "r")
            {
                var style = TextStyle.None;
                for (var inner = xml.Enter(); xml.Next(inner);)
                    if (xml.Name == "rPr") style = XlsxStyles.Font(xml).Style;
                    else if (xml.Name == "t")
                    {
                        var from = text.Length;
                        Copy();
                        text.Mark(from, style);
                    }
            }
        return text.Take();

        void Copy()
        {
            var from = text.Length;
            xml.CopyText(text.Text, count);
            for (var i = from; i + 7 <= text.Length; i++) if (text.Text[i] == '_' && text.Text[i + 1] == 'x') Escaped(text.Text, i);
        }
    }

    /// <summary>A sign that XML cannot hold is written as _x000D_, its number between two lines.</summary>
    private static void Escaped(StringBuilder text, int at)
    {
        if (text[at + 6] != '_' || !int.TryParse(text.ToString(at + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code)) return;
        if (code is < 32 and not ('\t' or '\n') or >= 0xD800 and < 0xE000) code = ' ';
        text[at] = (char)code;
        text.Remove(at + 1, 6);
    }

    private static string Unescaped(string text)
    {
        var signs = new StringBuilder(text);
        for (var i = 0; i + 7 <= signs.Length; i++) if (signs[i] == '_' && signs[i + 1] == 'x') Escaped(signs, i);
        return signs.ToString();
    }

    /// <summary>One sheet of cells while it is being read.</summary>
    private sealed class Grid(XlsxReader book, SheetName sheet, int number, Dictionary<string, Relation> relations)
    {
        private readonly ReadContext _context = book._context;
        private readonly SheetCells _cells = new(book._context, number);
        private readonly Dictionary<string, (string Formula, int Row, int Column)> _shared = [];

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
                            for (var inner = xml.Enter(); xml.Next(inner);)
                                if (xml.Name is "oddHeader" or "oddFooter" && xml.Value() is { } code && SheetCells.Printed(code) is { Length: > 0 } text)
                                    around.Add(new Paragraph(text) { Page = number, Role = xml.Name == "oddHeader" ? BlockRole.PageHeader : BlockRole.PageFooter });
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

        /// <summary>The rows at the top of a table that was made as such in Excel.</summary>
        private SheetTables.Area? ListHeader(string path)
        {
            using var xml = book._package.Xml(path);
            if (xml is null || !xml.Root() || SheetCells.Area(xml["ref"]) is not { } area || (xml.Int("headerRowCount") ?? 1) is not (> 0 and var rows)) return null;
            return area with { Bottom = Math.Min(area.Bottom, area.Top + rows - 1) };
        }

        private void Columns(XmlPart xml)
        {
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Is("hidden") || xml["width"] is "0") _cells.HideColumns(xml.Int("min") ?? 0, xml.Int("max") ?? 0);
        }

        private void Rows(XmlPart xml)
        {
            var row = 0;
            for (var at = xml.Enter(); xml.Next(at);)
            {
                if (xml.Name != "row") continue;
                var (index, hidden, height) = xml.Three("r", "hidden", "ht");
                row = int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var said) && said is > 0 and <= SheetCells.LastRow ? said : row + 1;
                if (row > SheetCells.LastRow) throw ReadStopped.Damaged("A sheet has more rows than a workbook can hold.");
                if (hidden is "1" or "true" || height is "0") _cells.HideRow(row);
                var column = 0;
                for (var inner = xml.Enter(); xml.Next(inner);)
                {
                    if (xml.Name != "c") continue;
                    var (reference, style, type) = xml.Three("r", "s", "t");
                    var (ownRow, ownColumn) = reference is null ? default : SheetCells.Place(reference);
                    column = ownColumn > 0 ? ownColumn : column + 1;
                    if (column > SheetCells.LastColumn) continue;
                    if (xml.Enter() < 0) continue; // a cell with nothing but a style
                    Cell(xml, ownRow > 0 ? ownRow : row, column, reference, style, type);
                }
            }
        }

        private void Cell(XmlPart xml, int row, int column, string? address, string? styleIndex, string? type)
        {
            var style = book._styles[int.TryParse(styleIndex, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0];
            var cell = new CellValue { Address = address, IsShown = type is "b" or "e", IsEmptyText = type is "str" };
            string? text = null;
            double? value = null;
            for (var at = xml.Enter(); xml.Next(at);)
                switch (xml.Name)
                {
                    case "f": cell.Formula = Formula(xml, row, column); break;
                    case "is": (text, cell.Spans) = Rich(xml, true); cell.IsCounted = true; break;
                    case "v":
                        var written = xml.Short();
                        if (written.IsEmpty) break;
                        switch (type)
                        {
                            case "s":
                                var strings = book.Strings();
                                if (int.TryParse(written, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var shared) && shared >= 0 && shared < strings.Count) (text, cell.Spans) = strings[shared];
                                else _context.Warn(WarningKind.Damaged, "A cell points to a text that is not in the file.", number);
                                break;
                            case "str" or "inlineStr" or "e":
                                text = written.ToString();
                                if (text.Contains("_x", StringComparison.Ordinal)) text = Unescaped(text);
                                break;
                            case "b": text = written is "1" or "true" ? "TRUE" : "FALSE"; break;
                            case "d" when NumberFormat.OfIso(written.ToString()) is { } date: value = date; break;
                            default:
                                if (double.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)) value = parsed;
                                else text = written.ToString();
                                break;
                        }
                        break;
                }
            if (value is not null && type == "d" && style.Format.IsPlain && NumberFormat.Moment(value.Value, false) is { } moment)
                (text, cell.IsShown) = (moment.ToString(moment.TimeOfDay == default ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), true);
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
                if (type == "shared" && group is not null) _shared.TryAdd(group, (formula, row, column));
            }
            else if (type == "shared" && group is not null && _shared.TryGetValue(group, out var first))
            {
                _context.Characters(first.Formula.Length);
                formula = XlsxFormula.Move(first.Formula, row - first.Row, column - first.Column);
            }
            return formula;
        }
    }
}
