using Skan.Reading;

namespace Skan.Pdf;

internal enum TagKind : byte { Other, Heading, Figure, Note, Code, Caption }

/// <summary>What the author's program says a part of a page is. Level is that of a heading, 0 when it does not say.</summary>
internal sealed record Tag(TagKind Kind, int Level, string? Alternative)
{
    /// <summary>The cell of a table that it lies in.</summary>
    public TagCell? Cell { get; init; }
}

/// <summary>A table as the tags describe it.</summary>
internal sealed class TagTable
{
    private const int MostColumns = 1_000;

    private readonly List<int> _taken = []; // for each column the row from which on it is free again
    private int _row = -1, _column;

    private readonly List<TagCell> _cells = [];
    private readonly List<int> _starts = []; // the first cell of each row

    public ReadOnlySpan<TagCell> Row(int row)
    {
        if (row < 0 || row >= _starts.Count) return default;
        var end = row + 1 < _starts.Count ? _starts[row + 1] : _cells.Count;
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_cells)[_starts[row]..end];
    }

    public void AddRow()
    {
        (_row, _column) = (_row + 1, 0);
        _starts.Add(_cells.Count);
    }

    /// <summary>The next cell of the row, in the first column that no cell from above reaches into; null when there are too many.</summary>
    public TagCell? AddCell(int rowSpan, int columnSpan, bool isHeader, ReadContext context)
    {
        if (_row < 0) AddRow(); // a cell without a row
        while (_column < _taken.Count && _taken[_column] > _row) _column++;
        columnSpan = Math.Clamp(columnSpan, 1, MostColumns - Math.Min(MostColumns - 1, _column));
        if (_column >= MostColumns) return null;
        rowSpan = Math.Clamp(rowSpan, 1, 10_000);
        context.Work(columnSpan);
        context.Held(100 + 4 * columnSpan);
        while (_taken.Count < _column + columnSpan) _taken.Add(0);
        for (var i = 0; i < columnSpan; i++) _taken[_column + i] = Math.Max(_taken[_column + i], _row + rowSpan);
        var cell = new TagCell(this, _row, _column, rowSpan, columnSpan, isHeader);
        _cells.Add(cell);
        _column += columnSpan;
        return cell;
    }
}

internal sealed record TagCell(TagTable Table, int Row, int Column, int RowSpan, int ColumnSpan, bool IsHeader);

/// <summary>
/// The structure tree of a tagged PDF (14.7, 14.8), which Word and others write for people who cannot see. It is used as advice, because many files are tagged badly.
/// </summary>
internal sealed class PdfTags
{
    private const int MostElements = 2_000_000, Deepest = 200;
    private static readonly Tag Other = new(TagKind.Other, 0, null);
    private static readonly HashSet<string> Standard =
    [
        "P", "H", "H1", "H2", "H3", "H4", "H5", "H6", "L", "LI", "Lbl", "LBody", "Table", "TR", "TH", "TD", "THead", "TBody", "TFoot", "Span", "Quote", "Note", "Reference", "BibEntry", "Code", "Link", "Annot", "Figure", "Formula",
        "Form", "Document", "Part", "Art", "Sect", "Div", "BlockQuote", "Caption", "TOC", "TOCI", "Index", "NonStruct", "Private",
    ];

    private readonly Dictionary<(int Page, int Mark), Tag> _tags = [];

    public bool HasHeadings { get; }

    /// <summary>Whether they describe tables.</summary>
    public bool HasTables { get; }

    public PdfTags(PdfFile file, ReadContext context)
    {
        if (file.DictOf(file.Root?["StructTreeRoot"]) is not { } root) return;
        var roles = file.DictOf(root["RoleMap"]);
        var seen = new HashSet<Dict>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(object? Node, int Next, int Page, Tag Tag, TagTable? Table, int Depth)>([(root["K"], 0, -1, Other, null, 0)]); // Next: the place reached in a list
        while (stack.TryPop(out var top) && seen.Count < MostElements)
        {
            context.Work();
            var node = file.Get(top.Node);
            if (node is double number)
            {
                if (top.Page >= 0 && !ReferenceEquals(top.Tag, Other) && number is >= 0 and < int.MaxValue && _tags.TryAdd((top.Page, (int)number), top.Tag)) context.Held(48);
                continue;
            }
            if (top.Depth > Deepest) continue;
            if (node is List<object?> list)
            {
                if (top.Next >= list.Count) continue;
                stack.Push(top with { Next = top.Next + 1 });
                stack.Push((list[top.Next], 0, top.Page, top.Tag, top.Table, top.Depth + 1));
                continue;
            }
            if (node is not Dict element) continue;
            var page = element["Pg"] is Ref r ? r.Number : top.Page;
            if (element["MCID"] is { } mark)
            {
                if (element["Stm"] is null) stack.Push((file.Get(mark), 0, page, top.Tag, top.Table, top.Depth + 1)); // marks in a form of its own are numbered from the start again
                continue;
            }
            if (!seen.Add(element)) continue;
            var name = Standardised(file, element, roles);
            var (tag, table) = (TagOf(file, element, name, top.Tag), top.Table);
            HasHeadings |= tag.Kind == TagKind.Heading;
            // A table in a cell of another is part of the text of that cell.
            if (top.Tag.Cell is null)
            {
                if (name == "Table") table = new();
                else if (name == "TR")
                {
                    context.Held(8);
                    table?.AddRow();
                }
                else if (name is "TD" or "TH" && table?.AddCell(Span(file, element, "RowSpan"), Span(file, element, "ColSpan"), name == "TH", context) is { } cell)
                {
                    tag = new(TagKind.Other, 0, null) { Cell = cell };
                    HasTables = true;
                }
            }
            stack.Push((element["K"], 0, page, tag, table, top.Depth + 1));
        }
    }

    public Tag? Find(int page, int mark) => _tags.GetValueOrDefault((page, mark));

    /// <summary>The name of an element. One of the standard means what it means there, whatever the file maps it to.</summary>
    private static string Standardised(PdfFile file, Dict element, Dict? roles)
    {
        var name = file.NameOf(element["S"]) ?? "";
        for (var i = 0; i < 8 && !Standard.Contains(name) && roles?[name] is { } other && file.NameOf(other) is { } next && next != name; i++) name = next;
        return name;
    }

    /// <summary>How many rows or columns a cell takes (14.8.5.7).</summary>
    private static int Span(PdfFile file, Dict element, string which)
    {
        var attributes = file.Get(element["A"]);
        if (attributes is not List<object?> list) return file.DictOf(attributes)?[which] is { } one ? file.IntOf(one) : 1;
        for (var i = 0; i < list.Count && i < 16; i++) if (file.DictOf(list[i])?[which] is { } found) return file.IntOf(found);
        return 1;
    }

    private static Tag TagOf(PdfFile file, Dict element, string name, Tag above)
    {
        switch (name)
        {
            case ['H', >= '1' and <= '9' and var digit]:
                return new(TagKind.Heading, Math.Min(digit - '0', 6), null) { Cell = above.Cell };
            case "Title":
                return new(TagKind.Heading, 1, null) { Cell = above.Cell };
            case "H":
                return new(TagKind.Heading, 0, null) { Cell = above.Cell };
            case "Figure" or "Formula":
                return new(TagKind.Figure, 0, file.TextOf(element["Alt"]) is { Length: < 10_000 } text ? text : null) { Cell = above.Cell };
            case "Note" or "FENote":
                return new(TagKind.Note, 0, null) { Cell = above.Cell };
            case "Code":
                return new(TagKind.Code, 0, null) { Cell = above.Cell };
            case "Caption":
                return new(TagKind.Caption, 0, null) { Cell = above.Cell };
            case "Table" or "L" or "TOC":
                return above.Cell is null ? Other : above;
            default:
                return above;
        }
    }
}
