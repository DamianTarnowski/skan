using Skan.Reading;

namespace Skan.Office;

/// <summary>Reads PowerPoint presentations (ECMA-376, PresentationML): a slide is a page, its title comes first, then its shapes, comments and the notes of the speaker.</summary>
internal sealed class PptxReader
{
    private const double UnitsPerPoint = 12_700;

    private readonly Package _package;
    private readonly string _main;
    private readonly ReadContext _context;
    private readonly Shapes _shapes;
    private readonly Dictionary<string, Shapes.Sheet?> _layouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Block> _blocks = [];
    private readonly List<DocumentPage> _pages = [];
    private double _width, _height;
    private Dictionary<string, string?>? _people; // who writes comments

    private PptxReader(Package package, string main, ReadContext context)
    {
        _context = context;
        (_package, _main) = (package, main);
        _shapes = new(_package, new(_package, context), context);
    }

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => OfficeFile.Read(data, context, DocumentFormat.Pptx);

    public static Document Read(Package package, string main, ReadContext context) => new PptxReader(package, main, context).Read();

    private Document Read()
    {
        var slides = new List<string>();
        using (var xml = _package.Xml(_main) ?? throw ReadStopped.Damaged("The part with the list of slides is missing."))
        {
            if (!xml.Root()) throw ReadStopped.Damaged("The list of slides is not valid XML.");
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name == "sldSz") (_width, _height) = ((xml.Int("cx") ?? 0) / UnitsPerPoint, (xml.Int("cy") ?? 0) / UnitsPerPoint);
                else if (xml.Name == "sldIdLst")
                    for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "sldId" && xml.Prefixed("id") is { } id) slides.Add(id);
        }
        _context.Pages(slides.Count);
        var relations = _package.Relations(_main);
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var number = _context.Options.FirstPage; number <= slides.Count && _context.Options.Wants(number); number++)
            if (relations.TryGetValue(slides[number - 1], out var slide) && !slide.External && _package.Has(slide.Target))
                // Each place in the list has a slide of its own (ECMA-376 13.3.8), so a file cannot make a long document out of one slide.
                if (read.Add(slide.Target)) Slide(slide.Target, number);
                else _context.Warn(WarningKind.LeftOut, "The file lists a slide more than once; it is given only the first time.");
            else _context.Warn(WarningKind.Damaged, "A slide is missing from the file.", number);
        if (_blocks.Count == 0 && _context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The slides are damaged.");
        return MarkCollector.Collect(new() { Format = DocumentFormat.Pptx, Blocks = _blocks, Pages = _pages, PageCount = slides.Count, Info = _package.Info() }, _context);
    }

    private void Slide(string path, int number)
    {
        var relations = _package.Relations(path);
        var sheet = _shapes.Open(path, number, Layout(relations, "slideLayout"), _width, _height);
        var hidden = false;
        Dress(path, sheet);
        using (var xml = _package.Xml(path)!)
            if (xml.Root())
            {
                hidden = xml["show"] is "0" or "false";
                Common(xml, sheet);
            }
        List<Block> blocks = [.. sheet.TitleBlocks, .. sheet.Blocks];
        foreach (var relation in relations.Values.Where(r => r is { Type: "comments", External: false })) Comments(relation.Target, number, blocks);
        if (relations.Values.FirstOrDefault(r => r is { Type: "notesSlide", External: false }).Target is { } notes) Notes(notes, number, blocks);
        if (hidden)
        {
            _context.Hide(Skan.Output.MarkdownWriter.Plain(blocks, new() { PageHeadersAndFooters = true }).Trim(), HiddenReason.Marked, number);
            if (!_context.KeepHidden) blocks.Clear();
        }
        _blocks.AddRange(blocks);
        _pages.Add(new(number) { Name = hidden && !_context.KeepHidden ? null : sheet.Title, Width = _width, Height = _height, Content = blocks.Count == 0 ? PageContent.Empty : PageContent.Text });
    }

    /// <summary>Reads what slides, layouts, masters and notes have in common: a background and a tree of shapes.</summary>
    private void Common(XmlPart xml, Shapes.Sheet sheet)
    {
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "cSld")
                for (var inner = xml.Enter(); xml.Next(inner);)
                    if (xml.Name == "bg") _shapes.Background(xml, sheet);
                    else if (xml.Name == "spTree") _shapes.Read(xml, sheet);
    }

    /// <summary>The layout of a slide or the master of a layout: where its places for text are and which of them have bullets.</summary>
    private Shapes.Sheet? Layout(Dictionary<string, Relation> relations, string type)
    {
        if (relations.Values.FirstOrDefault(r => r.Type == type && !r.External).Target is not { } path) return null;
        if (_layouts.TryGetValue(path, out var known)) return known;
        _layouts[path] = null; // a layout cannot be its own master
        var below = type == "slideLayout" ? Layout(_package.Relations(path), "slideMaster") : null;
        var sheet = _shapes.Open(path, null, below, _width, _height);
        if (type == "slideMaster") Theme(sheet);
        Dress(path, sheet);
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return null;
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "cSld":
                    for (var inner = xml.Enter(); xml.Next(inner);)
                        if (xml.Name == "bg") _shapes.Background(xml, sheet);
                        else if (xml.Name == "spTree") _shapes.Places(xml, sheet);
                    break;
            }
        return _layouts[path] = sheet;
    }

    /// <summary>Reads what stands after the shapes of a part but says how they look: which colours of the theme are meant, and which levels of text have bullets.</summary>
    private void Dress(string path, Shapes.Sheet sheet)
    {
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return;
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "clrMap": Map(); break;
                case "clrMapOvr":
                    for (var inner = xml.Enter(); xml.Next(inner);)
                        if (xml.Name == "overrideClrMapping") Map();
                        else if (xml.Name == "masterClrMapping" && sheet.Below is { } below) (sheet.Paper, sheet.Ink) = ((below.Below ?? below).Paper, (below.Below ?? below).Ink); // whatever the layout does
                    break;
                case "txStyles":
                    for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "bodyStyle") sheet.Body = Shapes.ListStyle(xml);
                    break;
            }

        void Map() => (sheet.Paper, sheet.Ink) = (Of(xml["bg1"]), Of(xml["tx1"]));
        int Of(string? name) => name switch { "lt1" => sheet.Light, "dk1" => sheet.Dark, _ => Look.Unknown };
    }

    private void Theme(Shapes.Sheet sheet)
    {
        if (sheet.Relations.Values.FirstOrDefault(r => r is { Type: "theme", External: false }).Target is not { } path) return;
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "themeElements")
                for (var elements = xml.Enter(); xml.Next(elements);)
                    if (xml.Name == "clrScheme")
                        for (var colours = xml.Enter(); xml.Next(colours);)
                            if (xml.Name is "lt1" or "dk1")
                            {
                                var light = xml.Name == "lt1";
                                for (var inner = xml.Enter(); xml.Next(inner);)
                                    if (Look.Rgb(xml["lastClr"] ?? xml.Val) is { } rgb) { if (light) sheet.Light = sheet.Paper = rgb; else sheet.Dark = sheet.Ink = rgb; }
                            }
    }

    private void Notes(string path, int number, List<Block> to)
    {
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return;
        var sheet = _shapes.Open(path, number);
        Common(xml, sheet);
        // The picture of the slide is not a note; the header, the date and the number of the page are printed on every one.
        foreach (var block in sheet.TitleBlocks.Concat(sheet.Blocks)) if (block is not Picture { Description: null }) to.Add(block.Role == BlockRole.Body ? block with { Role = BlockRole.SpeakerNotes, Bounds = null } : block with { Bounds = null });
    }

    private void Comments(string path, int number, List<Block> to)
    {
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return;
        Search(null);

        void Search(Remark? remark)
        {
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name is "text" or "txBody")
                {
                    if (xml.Value() is not { } text) continue;
                    _context.Held(300);
                    to.Add(new Trace([]) { Role = BlockRole.Comment, Page = number, Remark = remark ?? new() });
                    to.Add(new Paragraph(text) { Role = BlockRole.Comment, Page = number });
                }
                else if (xml.Name is "cm" or "reply")
                {
                    string?[] values = new string?[6];
                    xml.Many(["authorId", "id", "idx", "dt", "created", "status"], values);
                    var author = values[0] is { } name ? People().GetValueOrDefault(name) : null;
                    // Comments of old are named by their author and a number, and answers say so in what newer programs added.
                    Search(new() { Author = author, Date = Revision.When(values[3] ?? values[4]), Thread = values[1] ?? values[0] + "/" + values[2], Parent = xml.Name == "reply" ? remark?.Thread : null, Resolved = values[5] is "resolved" or "closed" });
                }
                else if (xml.Name is not "extLst") Search(remark);
                else if (remark is not null) Answered(remark);
        }

        void Answered(Remark remark)
        {
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name == "parentCm") remark.Parent = xml["authorId"] + "/" + xml["idx"];
                else Answered(remark);
        }
    }

    private Dictionary<string, string?> People()
    {
        if (_people is not null) return _people;
        _people = new(StringComparer.OrdinalIgnoreCase);
        foreach (var relation in _package.Relations(_main).Values)
        {
            if (relation is not { Type: "commentAuthors" or "authors", External: false }) continue;
            using var xml = _package.Xml(relation.Target);
            if (xml is null || !xml.Root()) continue;
            for (var at = xml.Enter(); xml.Next(at);)
            {
                if (xml.Name is not ("cmAuthor" or "author") || xml["id"] is not { } id) continue;
                _context.Held(200);
                _people.TryAdd(id, Revision.Who(xml["name"]));
            }
        }
        return _people;
    }
}
