using System.Globalization;
using System.Text;
using Skan.Output;
using Skan.Reading;
using Skan.Values;

namespace Skan.Office;

/// <summary>Spreadsheets (.ods): a sheet is a page, and its cells come as tables, as they do from Excel. The file keeps the text that was shown beside each value.</summary>
internal sealed partial class OdtReader
{
    private static readonly string[] CellParts = ["value-type", "value", "date-value", "time-value", "boolean-value", "string-value", "formula", "style-name", "number-columns-repeated", "number-columns-spanned", "number-rows-spanned"];
    private static readonly NumberFormat Duration = new("[h]:mm:ss");

    private readonly Dictionary<string, XlsxStyles.Style> _cellStyles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _frozen = new(StringComparer.Ordinal); // how many rows of a sheet stay in view
    private readonly List<DocumentPage> _pages = [];
    private readonly Dictionary<string, (double Width, double Height)> _sizes = new(StringComparer.Ordinal); // of the pages, by the names of their masters
    private int _pageCount;
    private List<TextPart>? _parts; // of the text of a cell, when its own letters could not be seen
    private int _partsEnd;

    /// <summary>A cell of a row, before it is known in how many rows it stands.</summary>
    private readonly record struct Found(int Column, int Again, int Columns, int Rows, CellValue Value, XlsxStyles.Style Style);

    private void Workbook(List<Block> to)
    {
        ReadFrozen();
        for (var at = _xml.Enter(); _xml.Next(at);)
        {
            if (_xml.Name != "table") continue;
            _context.Pages(++_pageCount);
            if (_pageCount >= _context.Options.FirstPage && _context.Options.Wants(_pageCount)) Sheet(to, _pageCount);
        }
    }

    /// <summary>Which rows stay in view is a setting of the program and not of the sheet.</summary>
    private void ReadFrozen()
    {
        using var xml = _package.Xml("settings.xml");
        if (xml is not null && xml.Root()) Search();

        void Search()
        {
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name != "config-item-map-named" || xml["name"] != "Tables") Search();
                else
                    for (var tables = xml.Enter(); xml.Next(tables);)
                    {
                        var name = xml["name"];
                        int mode = 0, rows = 0;
                        for (var items = xml.Enter(); xml.Next(items);)
                            if (xml["name"] is "VerticalSplitMode") _ = int.TryParse(xml.Short(), CultureInfo.InvariantCulture, out mode);
                            else if (xml["name"] is "VerticalSplitPosition") _ = int.TryParse(xml.Short(), CultureInfo.InvariantCulture, out rows);
                        if (name is not null && mode == 2) _frozen[name] = rows;
                    }
        }
    }

    private void Sheet(List<Block> to, int number)
    {
        var name = _xml["name"] ?? "";
        _context.Characters(name.Length);
        var hidden = _styles.IsHidden(_xml["style-name"]) || _xml["display"] is "false";
        var cells = new SheetCells(_context, number) { Frozen = _frozen.GetValueOrDefault(name) };
        var drawn = new List<Block>();
        int row = 1, column = 1;
        var isCopy = false;
        Rows(false);
        var blocks = new List<Block>();
        if (isCopy) _context.Warn(WarningKind.LeftOut, "Copies of cells of other files were left out.", number);
        else
        {
            blocks.AddRange(cells.Tables(name));
            blocks.AddRange(drawn);
            blocks.AddRange(_comments);
        }
        _comments.Clear();
        for (var i = 0; i < blocks.Count; i++) blocks[i] = blocks[i] with { Page = number };
        if (hidden)
        {
            _context.Hide(MarkdownWriter.Plain(blocks, new() { PageHeadersAndFooters = true }).Trim(), HiddenReason.Marked, number);
            if (!_context.KeepHidden) blocks.Clear();
        }
        to.AddRange(blocks);
        _pages.Add(new(number) { Name = name, Content = blocks.Count == 0 ? PageContent.Empty : PageContent.Text });

        void Rows(bool isHeader)
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
                switch (_xml.Name)
                {
                    case "table-row": Row(cells, drawn, ref row); break;
                    case "table-header-rows":
                        var from = row;
                        Rows(true);
                        if (row > from) cells.Header(new(from, 1, row - 1, SheetCells.LastColumn));
                        break;
                    case "table-rows" or "table-row-group" or "table-columns" or "table-column-group" or "table-header-columns": Rows(isHeader); break;
                    case "table-column":
                        var again = Math.Clamp(_xml.Int("number-columns-repeated") ?? 1, 1, SheetCells.LastColumn);
                        if (_xml["visibility"] is "collapse" or "filter") cells.HideColumns(column, column + again - 1);
                        column = Math.Min(column + again, SheetCells.LastColumn + 1);
                        break;
                    case "table-source": isCopy = true; break;
                    case "conditional-formats": cells.PaintedByRules = true; break;
                    case "shapes": Children(drawn, new(BlockRole.Body, null)); break;
                }
        }
    }

    private void Row(SheetCells cells, List<Block> drawn, ref int row)
    {
        var again = Math.Clamp(_xml.Int("number-rows-repeated") ?? 1, 1, SheetCells.LastRow);
        var isHidden = _xml["visibility"] is "collapse" or "filter";
        var found = new List<Found>();
        var column = 1;
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name is "table-cell" or "covered-table-cell") column = Cell(found, drawn, row, column);
        // A row that says nothing may stand for a million others, and costs nothing. Cells merged in this row alone say nothing either.
        if (!found.Exists(f => f.Rows > 1 || f.Value is not { Text: null or "", Number: null, Formula: null })) { row = Math.Min(row + again, SheetCells.LastRow + 1); return; }
        Count(row);
        for (; again > 0 && row <= SheetCells.LastRow; again--, row++)
        {
            if (isHidden) cells.HideRow(row);
            for (var i = 0; i < found.Count; i++)
            {
                var (first, times, columns, rows, value, style) = found[i];
                if (columns > 1 || rows > 1) cells.Merge(new(row, first, (int)Math.Min((long)row + rows - 1, SheetCells.LastRow), (int)Math.Min((long)first + columns - 1, SheetCells.LastColumn)));
                for (var j = 0; j < times; j++) cells.Add(row, first + j, value, style, false);
            }
        }
        if (again > 0) _context.Warn(WarningKind.LeftOut, "Rows below the last one that a sheet can have were left out.");

        // What stands in more than one place is counted for each, before any of it is made.
        void Count(int row)
        {
            long rows = Math.Clamp(SheetCells.LastRow + 1 - row, 0, again), cells = 0, characters = 0;
            for (var i = 0; i < found.Count; i++)
            {
                var (_, times, _, _, value, _) = found[i];
                var places = times * rows;
                cells += Math.Max(0, places - 1);
                if (value is { IsShown: true, Text: { } text }) characters += Math.Max(0, value.IsCounted ? places - 1 : places) * text.Length;
                if (value.Formula is not null) characters += places * value.Formula.Length;
                found[i] = found[i] with { Value = value with { IsCounted = value.IsShown } };
            }
            _context.Copies(cells, characters);
        }
    }

    /// <summary>Reads a cell and gives the column after it.</summary>
    private int Cell(List<Found> to, List<Block> drawn, int row, int column)
    {
        var said = new string?[CellParts.Length];
        _xml.Many(CellParts, said);
        var again = Whole(said[8]);
        var next = (int)Math.Min((long)column + again, SheetCells.LastColumn + 1);
        if (column > SheetCells.LastColumn) return next;
        if (said[7] is not { } styleName) styleName = "";
        if (!_cellStyles.TryGetValue(styleName, out var style)) _cellStyles[styleName] = style = new(NumberFormat.Plain, _styles.OfCell(styleName));

        var cell = new CellValue();
        List<Block>? texts = null;
        // Some of the letters may have another colour than those of the cell. When all text is kept, there is nothing to part.
        var isMixed = !_context.KeepHidden && style.Look.Unseen(0xFFFFFF) is HiddenReason.SameColour or HiddenReason.TooSmall;
        List<TextPart>? parts = isMixed ? [] : null;
        _partsEnd = 0;
        for (var at = _xml.Enter(); _xml.Next(at);)
            switch (_xml.Name)
            {
                case "p" or "h" or "list":
                    _parts = parts;
                    Flow(texts ??= [], new(BlockRole.Body, style.Look.Behind ?? 0xFFFFFF));
                    _parts = null;
                    cell.IsCounted = cell.IsShown = true;
                    break;
                case "annotation":
                    var from = _comments.Count;
                    Comment(new(BlockRole.Comment, 0xFFFFFF));
                    // A block has no place for the cell a comment belongs to, so it is said in the text.
                    if (_comments.Count > from && TableBuilder.Flat(_comments[from..], _context).Text is { Length: > 0 } words)
                    {
                        var address = SheetCells.Letters(column) + ListNumbers.Plain(row);
                        var remark = _comments[from] is Trace { Remark: { } kept } ? kept : new();
                        _comments.RemoveRange(from, _comments.Count - from);
                        _comments.Add(new Trace([]) { Role = BlockRole.Comment, Remark = remark.With(words, address) });
                        _comments.Add(new Paragraph($"{address}: {words}") { Role = BlockRole.Comment });
                    }
                    break;
                case "detective" or "cell-range-source" or "forms": break;
                default: Flow(drawn, new(BlockRole.Body, null)); break;
            }
        if (texts is not null) (cell.Text, cell.Spans) = TableBuilder.Flat(texts, _context, drawn);
        if (parts is { Count: > 0 } && cell.Text?.Length == _partsEnd) cell.Parts = parts;
        Value(ref cell, said);
        if (said[6] is { } formula) cell.Formula = Formula(formula);
        int columns = Whole(said[9]), rows = Whole(said[10]);
        if (cell.Text is { Length: > 0 } || cell.Number is not null || cell.Formula is not null || columns > 1 || rows > 1) to.Add(new(column, next - column, columns, rows, cell, style));
        return next;

        static int Whole(string? text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : text is null || text.Length < 9 ? 1 : int.MaxValue;
    }

    /// <summary>The number of a cell, and a text for it when the program that wrote the file left that to others.</summary>
    private void Value(ref CellValue cell, string?[] said)
    {
        string? shown = null;
        switch (said[0])
        {
            case "float" or "percentage" or "currency":
                if (double.TryParse(said[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)) (cell.Number, cell.Exact) = (number, ExactNumber.Beyond(said[1], number));
                if (said[0] == "percentage" && cell.Number is { } share) shown = NumberFormat.General(share * 100) + "%";
                break;
            case "date":
                if (said[2] is not { } date) break;
                cell.Number = NumberFormat.OfIso(date);
                shown = date.Length > 10 ? date.Replace('T', ' ') : date;
                break;
            case "time":
                cell.Number = Time(said[3]);
                if (cell.Number is { } time) shown = Duration.Text(time, false);
                break;
            case "boolean": shown = said[4] switch { "true" => "TRUE", "false" => "FALSE", _ => null }; break;
            case "string":
                shown = said[5];
                cell.IsEmptyText = true; // when there is none
                break;
        }
        if (cell.IsShown || shown is null) return;
        (cell.Text, cell.IsShown) = (shown.Trim(), true);
    }

    /// <summary>A length of time such as PT12H30M00.5S, in days.</summary>
    private static double? Time(string? text)
    {
        if (text is null) return null;
        var sign = text.StartsWith('-') ? -1 : 1;
        var rest = text.AsSpan(sign < 0 ? 1 : 0);
        if (rest.Length < 3 || rest[0] != 'P') return null;
        rest = rest[1..];
        var days = 0.0;
        var afterT = false;
        while (!rest.IsEmpty)
        {
            if (rest[0] == 'T') { afterT = true; rest = rest[1..]; continue; }
            var end = rest.IndexOfAnyExcept("0123456789.");
            if (end <= 0 || !double.TryParse(rest[..end], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)) return null;
            var part = (rest[end], afterT) switch { ('D', false) => 1, ('H', true) => 24, ('M', true) => 1_440, ('S', true) => 86_400, _ => 0 };
            if (part == 0) return null;
            days += amount / part;
            rest = rest[(end + 1)..];
        }
        return double.IsFinite(days) ? sign * days : null;
    }

    /// <summary>
    /// A formula of OpenDocument (part 4 of the standard) as Excel would write it: <c>of:=SUM([.A1:.B2];[$Data.C1])</c> is <c>=SUM(A1:B2,Data!C1)</c>. One that reaches into another file gives null.
    /// </summary>
    internal static string? Formula(string written)
    {
        var start = written.IndexOf('=');
        if (start < 0 || start + 1 >= written.Length) return null;
        if (written.StartsWith("msoxl:", StringComparison.Ordinal)) return written[start..];
        var to = new StringBuilder(written.Length).Append('=');
        var inArray = false;
        for (var i = start + 1; i < written.Length; i++)
        {
            var c = written[i];
            switch (c)
            {
                case '"' or '\'':
                    var end = written.IndexOf(c, i + 1);
                    if (end < 0) end = written.Length - 1;
                    to.Append(written, i, end - i + 1);
                    i = end;
                    break;
                case '[':
                    var close = Closing(written, i);
                    if (close < 0 || !Place(written.AsSpan(i + 1, close - i - 1), to)) return null;
                    i = close;
                    break;
                case '{' or '}':
                    inArray = c == '{';
                    to.Append(c);
                    break;
                case ';': to.Append(','); break;
                case '|' when inArray: to.Append(';'); break;
                case '~': to.Append(','); break;
                case '!': to.Append(' '); break;
                default: to.Append(c); break;
            }
        }
        return to.Replace("COM.MICROSOFT.", "").ToString();

        static int Closing(string text, int at)
        {
            for (var isQuoted = false; at < text.Length; at++)
                if (text[at] == '\'') isQuoted = !isQuoted;
                else if (text[at] == ']' && !isQuoted) return at;
            return -1;
        }

        // A cell or two, each with its sheet before a point; a point alone stands for the sheet of the formula, or for that of the first cell.
        static bool Place(ReadOnlySpan<char> text, StringBuilder to)
        {
            var colon = -1;
            var isQuoted = false;
            for (var i = 0; i < text.Length && colon < 0; i++) if (text[i] == '\'') isQuoted = !isQuoted; else if (text[i] == ':' && !isQuoted) colon = i;
            if (!Part(colon < 0 ? text : text[..colon], out var sheet, out var cell)) return false;
            if (colon < 0) { Sheet(sheet, default, to); to.Append(cell); return true; }
            if (!Part(text[(colon + 1)..], out var last, out var other)) return false;
            Sheet(sheet, last.SequenceEqual(sheet) ? default : last, to);
            to.Append(cell).Append(':').Append(other);
            return true;
        }

        static bool Part(ReadOnlySpan<char> text, out ReadOnlySpan<char> sheet, out ReadOnlySpan<char> cell)
        {
            var point = text.LastIndexOf('.');
            sheet = point > 0 ? text[..point].TrimStart('$') : default;
            cell = text[(point + 1)..];
            return point >= 0 && !(sheet.StartsWith('\'') ? sheet.Contains("'#", StringComparison.Ordinal) : sheet.Contains('#'));
        }

        static void Sheet(ReadOnlySpan<char> name, ReadOnlySpan<char> last, StringBuilder to)
        {
            if (name.IsEmpty) return;
            if (last.IsEmpty) to.Append(name);
            else if (name[0] != '\'' && last[0] != '\'') to.Append(name).Append(':').Append(last);
            else to.Append('\'').Append(name.Trim('\'')).Append(':').Append(last.Trim('\'')).Append('\'');
            to.Append('!');
        }
    }

    /// <summary>Reads presentations (.odp): a slide is a page, its title comes first, then its shapes, comments and the notes of the speaker.</summary>
    private void Presentation(List<Block> to)
    {
        for (var at = _xml.Enter(); _xml.Next(at);)
        {
            if (_xml.Name != "page") continue;
            _context.Pages(++_pageCount);
            if (_pageCount >= _context.Options.FirstPage && _context.Options.Wants(_pageCount)) Slide(to, _pageCount);
        }
    }

    private void Slide(List<Block> to, int number)
    {
        var hidden = _styles.IsHidden(_xml["style-name"]);
        var (width, height) = _sizes.GetValueOrDefault(_xml["master-page-name"] ?? "");
        List<Block> titles = [], blocks = [], notes = [];
        for (var at = _xml.Enter(); _xml.Next(at);)
            switch (_xml.Name)
            {
                case "notes":
                    for (var inner = _xml.Enter(); _xml.Next(inner);) if (_xml.Name != "page-thumbnail" && !_xml.Is("placeholder")) Flow(notes, new(BlockRole.SpeakerNotes, null));
                    break;
                case "page-thumbnail" or "forms" or "layer-set" or "par" or "seq": break;
                default:
                    if (_xml.Is("placeholder")) break; // a place where somebody might have written
                    var isTitle = _xml["class"] == "title";
                    var bounds = Edges();
                    var shape = new List<Block>();
                    Flow(shape, new(BlockRole.Body, null));
                    foreach (var block in shape)
                        if (isTitle && block is Paragraph line) titles.Add(new Heading(line.Text.Replace('\n', ' '), 1) { Spans = line.Spans, Bounds = bounds });
                        else blocks.Add(block with { Bounds = bounds });
                    break;
            }
        List<Block> all = [.. titles, .. blocks, .. _notes, .. _comments, .. notes];
        _notes.Clear();
        _comments.Clear();
        for (var i = 0; i < all.Count; i++) all[i] = all[i] with { Page = number };
        if (hidden)
        {
            _context.Hide(MarkdownWriter.Plain(all, new() { PageHeadersAndFooters = true }).Trim(), HiddenReason.Marked, number);
            if (!_context.KeepHidden) all.Clear();
        }
        to.AddRange(all);
        _pages.Add(new(number) { Name = titles.Count > 0 ? ((Heading)titles[0]).Text : null, Width = width, Height = height, Content = all.Count == 0 ? PageContent.Empty : PageContent.Text });
    }

    /// <summary>Where the shape is; null when it is turned, or moved by the group around it.</summary>
    private Bounds? Edges()
    {
        if (_xml["transform"] is not null || OdtStyles.Points(_xml["x"]) is not { } left || OdtStyles.Points(_xml["y"]) is not { } top || OdtStyles.Points(_xml["width"]) is not { } width) return null;
        return OdtStyles.Points(_xml["height"]) is { } height ? new(left, top, left + width, top + height) : null;
    }
}
