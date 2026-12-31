using Skan.Reading;

namespace Skan.Pdf;

internal enum TagKind : byte { Other, Heading, Figure, Note, Code, Caption }

/// <summary>What the author's program says a part of a page is. Level is that of a heading, 0 when it does not say.</summary>
internal sealed record Tag(TagKind Kind, int Level, string? Alternative);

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

    public PdfTags(PdfFile file, ReadContext context)
    {
        if (file.DictOf(file.Root?["StructTreeRoot"]) is not { } root) return;
        var roles = file.DictOf(root["RoleMap"]);
        var seen = new HashSet<Dict>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(object? Node, int Next, int Page, Tag Tag, int Depth)>([(root["K"], 0, -1, Other, 0)]); // Next: the place reached in a list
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
                stack.Push((list[top.Next], 0, top.Page, top.Tag, top.Depth + 1));
                continue;
            }
            if (node is not Dict element) continue;
            var page = element["Pg"] is Ref r ? r.Number : top.Page;
            if (element["MCID"] is { } mark)
            {
                if (element["Stm"] is null) stack.Push((file.Get(mark), 0, page, top.Tag, top.Depth + 1)); // marks in a form of its own are numbered from the start again
                continue;
            }
            if (!seen.Add(element)) continue;
            var tag = TagOf(file, element, roles, top.Tag);
            HasHeadings |= tag.Kind == TagKind.Heading;
            stack.Push((element["K"], 0, page, tag, top.Depth + 1));
        }
    }

    public Tag? Find(int page, int mark) => _tags.GetValueOrDefault((page, mark));

    private static Tag TagOf(PdfFile file, Dict element, Dict? roles, Tag above)
    {
        var name = file.NameOf(element["S"]) ?? "";
        // A name of the standard means what it means there, whatever the file maps it to.
        for (var i = 0; i < 8 && !Standard.Contains(name) && roles?[name] is { } other && file.NameOf(other) is { } next && next != name; i++) name = next;
        switch (name)
        {
            case ['H', >= '1' and <= '9' and var digit]:
                return new(TagKind.Heading, Math.Min(digit - '0', 6), null);
            case "Title":
                return new(TagKind.Heading, 1, null);
            case "H":
                return new(TagKind.Heading, 0, null);
            case "Figure" or "Formula":
                return new(TagKind.Figure, 0, file.TextOf(element["Alt"]) is { Length: < 10_000 } text ? text : null);
            case "Note" or "FENote":
                return new(TagKind.Note, 0, null);
            case "Code":
                return new(TagKind.Code, 0, null);
            case "Caption":
                return new(TagKind.Caption, 0, null);
            case "Table" or "L" or "TOC":
                return Other;
            default:
                return above;
        }
    }
}
