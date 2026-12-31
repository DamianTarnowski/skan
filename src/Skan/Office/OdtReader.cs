using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Reads OpenDocument texts, spreadsheets and presentations (ISO/IEC 26300, OASIS ODF 1.3). Text and elements mix as in HTML, and so does the white space.</summary>
internal sealed partial class OdtReader
{
    private const int DeepestObject = 8; // each may again nest as deep as XML may

    private readonly Package _package;
    private readonly ReadContext _context;
    private readonly Embedded _embedded;
    private readonly OdtStyles _styles = new();
    private readonly List<Block> _notes = [], _comments = [];
    private readonly Dictionary<string, int?[]> _counts = new(StringComparer.Ordinal); // how far the lists of each style have counted
    private readonly HashSet<string> _objects = new(StringComparer.Ordinal);
    private readonly StringBuilder _raw = new();
    private XmlPart _xml = null!;
    private bool _isSheet;
    private int _fields; // how many page numbers and the like a header has
    private string? _mark; // the number of a note, until its first paragraph takes it
    private readonly Dictionary<string, (Revision Revision, StringBuilder? Gone)> _changes = new(StringComparer.Ordinal); // by the names the text calls them
    private readonly HashSet<string> _begun = new(StringComparer.Ordinal); // those that put in what is being read
    private readonly Stack<string> _around = new(); // the same in their order, and some that have ended since
    private int _named; // comments that needed a name

    /// <summary>Where in the document something lies.</summary>
    /// <param name="Role">What part of the document it is.</param>
    /// <param name="Behind">Colour of the paper; null when it cannot be told.</param>
    /// <param name="Hidden">Whether something around it is hidden.</param>
    /// <param name="Item">The item of a list it belongs to.</param>
    private readonly record struct Place(BlockRole Role, int? Behind, bool Hidden = false, Item? Item = null);

    /// <summary>An item of a list, which counts when its first paragraph comes.</summary>
    private sealed class Item
    {
        public required int Level { get; init; }
        public required string? Style { get; init; }
        public int? Start { get; init; }
        public bool Fresh { get; set; }
    }

    /// <summary>A paragraph while it is being read.</summary>
    private sealed class Line(ReadContext context)
    {
        public SeenText Seen { get; } = new(context);
        public StringBuilder Text => Seen.Text.Text;
        public Look Look { get; set; }
        public int? Behind { get; set; }
        public string? Link { get; set; }
        public bool Space { get; set; } = true; // whether white space here adds nothing, because some stands before
        public List<Block> After { get; } = [];
        /// <summary>Whether a field in the paragraph hides all of it.</summary>
        public bool Concealed { get; set; }
    }

    private OdtReader(ReadOnlyMemory<byte> data, ReadContext context)
    {
        _context = context;
        _package = Package.Open(data, context);
        _embedded = new(_package, context);
    }

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => new OdtReader(data, context).Read();

    private Document Read()
    {
        using (var manifest = _package.Xml("META-INF/manifest.xml"))
            if (manifest is not null && manifest.Root())
                for (var at = manifest.Enter(); manifest.Next(at);)
                    for (var inner = manifest.Enter(); manifest.Next(inner);)
                        if (manifest.Name == "encryption-data") throw new ReadStopped(ReadRejection.Password, "The file is encrypted with a password; save it without one.");

        _isSheet = _package.Has("mimetype") && _package.Bytes("mimetype").AsSpan().IndexOf("spreadsheet"u8) >= 0;
        var before = new List<Block>();
        var after = new List<Block>();
        using (var xml = _package.Xml("styles.xml"))
            if (xml is not null && xml.Root())
            {
                _xml = xml;
                for (var at = xml.Enter(); xml.Next(at);)
                    if (xml.Name is "styles" or "automatic-styles") _styles.Read(xml, _context);
                    else if (xml.Name == "master-styles") Pages(before, after);
            }

        var blocks = new List<Block>();
        var format = DocumentFormat.Odt;
        using (var xml = _package.Xml("content.xml") ?? throw ReadStopped.Damaged("The part with the text is missing."))
        {
            if (!xml.Root()) throw ReadStopped.Damaged("The part with the text is not valid XML.");
            _xml = xml;
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name == "automatic-styles") _styles.Read(xml, _context);
                else if (xml.Name == "body")
                    for (var inner = xml.Enter(); xml.Next(inner);)
                    {
                        format = xml.Name switch { "spreadsheet" => DocumentFormat.Ods, "presentation" => DocumentFormat.Odp, _ => DocumentFormat.Odt };
                        if (format == DocumentFormat.Ods) Workbook(blocks);
                        else if (format == DocumentFormat.Odp) Presentation(blocks);
                        else Flow(blocks, new(BlockRole.Body, 0xFFFFFF));
                    }
        }
        if (!blocks.Exists(static b => b is not Trace) && _context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The text of the document is damaged.");
        blocks.InsertRange(0, before);
        blocks.AddRange(_notes);
        blocks.AddRange(_comments);
        blocks.AddRange(after);
        // Whatever the text did not name is gone from the document all the same.
        foreach (var (revision, gone) in _changes.Values) if (gone is { Length: > 0 }) blocks.Add(new Trace([new(MarkKind.Change, 0) { Revision = revision, Gone = gone }]) { Nowhere = true });
        var info = new DocumentInfo();
        using (var meta = _package.Xml("meta.xml"))
            if (meta is not null && meta.Root())
                for (var at = meta.Enter(); meta.Next(at);)
                    if (meta.Name == "meta") info = Package.Properties(meta, info);
        return MarkCollector.Collect(new() { Format = format, Blocks = blocks, Pages = _pages, PageCount = format == DocumentFormat.Odt ? null : _pageCount, Info = info }, _context);
    }

    /// <summary>Headers and footers, which most kinds of pages have alike.</summary>
    private void Pages(List<Block> before, List<Block> after)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var at = _xml.Enter(); _xml.Next(at);)
        {
            if (_xml.Name != "master-page") continue;
            if (_xml["name"] is { } name) _sizes[name] = _styles.Size(_xml["page-layout-name"]);
            for (var inner = _xml.Enter(); _xml.Next(inner);)
            {
                var header = _xml.Name.StartsWith("header", StringComparison.Ordinal);
                if (!header && !_xml.Name.StartsWith("footer", StringComparison.Ordinal) || _xml["display"] is "false") continue;
                var blocks = new List<Block>();
                _fields = 0;
                Children(blocks, new(header ? BlockRole.PageHeader : BlockRole.PageFooter, null));
                // Every spreadsheet has the name of the sheet and "Page 1" there, whether anybody wanted it or not.
                if (_isSheet && _fields > 0 && blocks.OfType<TextBlock>().Sum(b => b.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit))) <= 1) continue;
                foreach (var block in blocks)
                    if (block is not TextBlock text || seen.Add((header ? "h" : "f") + text.Text)) (header ? before : after).Add(block);
            }
        }
    }

    private void Children(List<Block> to, Place place)
    {
        for (var at = _xml.Enter(); _xml.Next(at);) Flow(to, place);
    }

    /// <summary>Reads an element that may hold paragraphs, lists and tables, or is one.</summary>
    private void Flow(List<Block> to, Place place)
    {
        switch (_xml.Name)
        {
            case "p" or "h": Paragraph(to, place); break;
            case "list": List(to, place); break;
            case "table": Table(to, place); break;
            case "section": Children(to, place with { Hidden = place.Hidden || _xml["display"] is "none" || _xml["display"] is "condition" && _xml.Is("is-hidden") }); break;
            case "tracked-changes": Changes(); break;
            case "change" or "change-start" or "change-end":
                if (Change() is var (revision, gone)) to.Add(new Trace([new(MarkKind.Change, 0) { Revision = revision, Gone = gone }]) { Role = place.Role });
                break;
            case "annotation":
                to.Add(new Trace([new(MarkKind.From, 0) { Comment = Comment(place) }]) { Role = place.Role });
                break;
            case "annotation-end" when _xml["name"] is { } name:
                _context.Held(200);
                to.Add(new Trace([new(MarkKind.To, 0) { Comment = name }]) { Role = place.Role });
                break;
            case "frame" or "image" or "object" or "g" or "custom-shape" or "rect" or "ellipse" or "circle" or "line" or "polyline" or "polygon" or "path" or "regular-polygon" or "connector" or "caption" or "measure":
                Drawing(to, place);
                break;
            case "forms" or "scripts" or "sequence-decls" or "variable-decls" or "user-field-decls" or "dde-connection-decls" or "alphabetical-index-auto-mark-file" or "table-of-content-source" or "alphabetical-index-source"
                or "illustration-index-source" or "table-index-source" or "object-index-source" or "user-index-source" or "bibliography-source" or "settings" or "calculation-settings": break;
            default: Children(to, place); break;
        }
    }

    /// <summary>What was changed is listed in front of the text, and the text only names it. Spreadsheets list what was in the cells, for which there is no place.</summary>
    private void Changes()
    {
        for (var at = _xml.Enter(); _xml.Next(at);)
        {
            var id = _xml["id"];
            for (var inner = _xml.Enter(); _xml.Next(inner);)
            {
                if (_isSheet || id is null)
                {
                    if (_xml.Name == "deletion") _context.Warn(WarningKind.LeftOut, "Text that was deleted while changes were tracked was left out.");
                    continue;
                }
                if (_xml.Name is not ("deletion" or "insertion")) continue;
                var gone = _xml.Name == "deletion" ? new StringBuilder() : null;
                string? author = null, date = null;
                for (var part = _xml.Enter(); _xml.Next(part);)
                {
                    if (_xml.Name != "change-info")
                    {
                        if (gone is not null) Lost(gone);
                        continue;
                    }
                    for (var info = _xml.Enter(); _xml.Next(info);)
                    {
                        if (_xml.Name == "creator") author = _xml.Value();
                        else if (_xml.Name == "date") date = _xml.Value();
                    }
                }
                _context.Held(300);
                _changes.TryAdd(id, (new(gone is null ? ChangeKind.Inserted : ChangeKind.Deleted, author, Revision.When(date)), gone));
            }
        }
    }

    /// <summary>The text of an element that is gone, with a line for every paragraph.</summary>
    private void Lost(StringBuilder to)
    {
        if (_xml.Name is "p" or "h" && to.Length > 0 && to[^1] is not ('\n' or '\t')) to.Append('\n');
        if (_xml.Name is "table-cell" && to.Length > 0 && to[^1] != '\n') to.Append('\t');
        if (_xml.Name is "table-row" && to.Length > 0 && to[^1] != '\n') to.Append('\n');
        for (var at = _xml.Enter(); _xml.NextNode(at);)
        {
            if (_xml.AtText)
            {
                _raw.Clear();
                _xml.CopyText(_raw);
                foreach (var piece in _raw.GetChunks())
                    foreach (var sign in piece.Span)
                        if (sign is not (' ' or '\t' or '\r' or '\n')) to.Append(sign);
                        else if (to.Length > 0 && !char.IsWhiteSpace(to[^1])) to.Append(' ');
                continue;
            }
            switch (_xml.Name)
            {
                case "s":
                    var count = Math.Clamp(_xml.Int("c") ?? 1, 1, 10_000);
                    _context.Characters(count);
                    to.Append(' ', count);
                    break;
                case "tab": to.Append('\t'); break;
                case "line-break": to.Append('\n'); break;
                case "note-citation" or "annotation" or "tracked-changes" or "script" or "ruby-text" or "title" or "desc": break;
                default: Lost(to); break;
            }
        }
    }

    /// <summary>Takes a change that the text names: what was put in goes from here on or ends here, what was taken out is given back, once.</summary>
    private (Revision Revision, StringBuilder Gone)? Change()
    {
        if (_xml["change-id"] is not { } id || !_changes.TryGetValue(id, out var change)) return null;
        if (_xml.Name == "change-start")
        {
            if (change.Gone is null && _begun.Add(id)) _around.Push(id);
        }
        else if (_xml.Name == "change-end")
        {
            _begun.Remove(id);
            while (_around.TryPeek(out var last) && !_begun.Contains(last)) _around.Pop();
        }
        else if (change.Gone is { Length: > 0 } gone)
        {
            _changes.Remove(id);
            return (change.Revision, gone);
        }
        return null;
    }

    /// <summary>Who put in the text that is being read. A comment is no part of it.</summary>
    private Revision? Putter(Place place) => _around.TryPeek(out var id) && place.Role != BlockRole.Comment ? _changes[id].Revision : null;

    private void Paragraph(List<Block> to, Place place)
    {
        var name = _xml["style-name"];
        var style = _styles.OfParagraph(name);
        var level = _xml.Name == "h" ? Math.Max(1, _xml.Int("outline-level") ?? 1) : (int?)null;
        var counted = !_xml.Is("is-list-header");
        var line = new Line(_context) { Look = style.Look, Behind = style.Behind is { } own and not Look.Clear ? own : place.Behind };
        if (_parts is not null) line.Seen.Parts = [];
        if (_mark is not null)
        {
            line.Seen.Text.Append(_mark, TextStyle.Superscript);
            line.Text.Append(' ');
            _mark = null;
        }
        Inline(line, place);
        line.Seen.Reveal();
        var (text, spans) = line.Seen.Text.Take(out var start, out var marks);
        if (text.Length > 0 && line.Seen.Parts is { } parts)
        {
            if (_partsEnd > 0) _parts!.Add(new(_partsEnd++, 1, default)); // the end of the line before
            foreach (var part in TextPart.Moved(parts, start, text.Length)) _parts!.Add(part with { Start = part.Start + _partsEnd });
            _partsEnd += text.Length;
        }

        string? mark = null;
        var item = false;
        if (place.Item is { Fresh: true } first)
        {
            first.Fresh = false;
            item = true;
            mark = Count(first.Style, first.Level, first.Start);
        }
        else if (level is { } depth && counted && place.Item is null && depth <= OdtStyles.Levels) mark = Count(OdtStyles.Outline, depth - 1, null);
        var outer = to;
        if (line.Concealed) to = [];
        if (text.Length > 0)
        {
            _context.Work(8);
            if (mark is not null) _context.Characters(mark.Length);
            if ((level ?? style.Heading) is { } heading)
            {
                text = text.Replace('\n', ' ');
                if (mark is { Length: > 0 }) (text, spans, marks) = (mark + " " + text, [.. spans.Select(s => s with { Start = s.Start + mark.Length + 1 })], TextBuilder.Moved(marks, mark.Length + 1));
                to.Add(new Heading(text, Math.Clamp(heading, 1, 6)) { Spans = spans, Role = place.Role, Marks = marks });
            }
            else if (item) to.Add(new ListItem(text) { Spans = spans, Level = place.Item!.Level, Marker = mark, Role = place.Role, Marks = marks });
            else to.Add(new Paragraph(text) { Spans = spans, Role = place.Role, Marks = marks });
        }
        else if (marks.Count > 0) to.Add(new Trace(marks) { Role = place.Role });
        to.AddRange(line.After);
        if (line.Concealed) _embedded.Conceal(to, HiddenReason.Marked, outer);
    }

    /// <summary>Counts one more item and gives its number.</summary>
    private string? Count(string? style, int level, int? start)
    {
        if (_styles.List(style) is not { } levels) return null;
        var counts = Counts(style!);
        counts[level] = start ?? counts[level] + 1 ?? levels[level]?.Start ?? 1;
        Array.Clear(counts, level + 1, counts.Length - level - 1);
        if (levels[level] is { } own) _context.Work((own.Before.Length + own.After.Length) / 8); // also for paragraphs without a text
        return OdtStyles.Mark(levels, level, counts);
    }

    private int?[] Counts(string style) => _counts.TryGetValue(style, out var counts) ? counts : _counts[style] = new int?[OdtStyles.Levels];

    private void List(List<Block> to, Place place)
    {
        // A list in a list that names no style goes on with the style around it.
        var style = _xml["style-name"] ?? place.Item?.Style;
        var level = Math.Min(place.Item?.Level + 1 ?? 0, OdtStyles.Levels - 1);
        if (style is not null && !_xml.Is("continue-numbering") && _xml["continue-list"] is null) Counts(style)[level] = null;
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name is "list-item" or "list-header")
                Children(to, place with { Item = new() { Level = level, Style = style, Start = _xml.Int("start-value"), Fresh = _xml.Name == "list-item" } });
    }

    /// <summary>Reads what is inside a paragraph.</summary>
    private void Inline(Line line, Place place)
    {
        // Text is judged by its look; notes and frames that hang in hidden text are hidden with it.
        var around = line.Look.Hidden == true ? place with { Hidden = true } : place;
        for (var at = _xml.Enter(); _xml.NextNode(at);)
        {
            if (_xml.AtText)
            {
                Text(line, place);
                continue;
            }
            switch (_xml.Name)
            {
                case "span":
                    var look = line.Look;
                    line.Look = _styles.OfText(_xml["style-name"]).Over(look);
                    Inline(line, place);
                    line.Look = look;
                    break;
                case "a":
                    var outer = line.Link;
                    var plain = line.Look;
                    line.Link = Links.Safe(_xml["href"]) ?? outer;
                    line.Look = _styles.OfText(_xml["style-name"]).Over(plain);
                    Inline(line, place);
                    (line.Link, line.Look) = (outer, plain);
                    break;
                case "s":
                    var count = Math.Clamp(_xml.Int("c") ?? 1, 1, 10_000);
                    Put(line, place, new string(' ', count));
                    line.Space = false;
                    break;
                case "tab": Put(line, place, "\t"); line.Space = false; break;
                case "line-break": Put(line, place, "\n"); break;
                case "note": Note(line, around); break;
                case "annotation":
                    var comment = Comment(around);
                    line.Seen.Text.Comment(_context, MarkKind.From, comment);
                    break;
                case "annotation-end" when _xml["name"] is { } name: line.Seen.Text.Comment(_context, MarkKind.To, name); break;
                case "change" or "change-start" or "change-end":
                    if (Change() is var (revision, gone)) line.Seen.Text.Gone(_context, revision, gone.ToString());
                    break;
                case "page-number" or "page-count" or "sheet-name" or "date" or "time" or "file-name" when _isSheet && place.Role is BlockRole.PageHeader or BlockRole.PageFooter: _fields++; break;
                case "ruby":
                    for (var ruby = _xml.Enter(); _xml.Next(ruby);)
                        if (_xml.Name == "ruby-base") Inline(line, place);
                        else if (_xml.Name == "ruby-text" && _xml.Value() is { } reading) { Put(line, place, "(" + reading + ")"); line.Space = false; }
                    break;
                case "hidden-paragraph": line.Concealed |= _xml.Is("is-hidden"); break;
                case "hidden-text" when !_xml.Is("is-hidden") && _xml["is-hidden"] is not null: Inline(line, place); break; // its condition does not hold, so it is shown
                case "hidden-text":
                    var space = line.Space;
                    if (_xml["string-value"] is { } unseen && !string.IsNullOrWhiteSpace(unseen)) Put(line, place with { Hidden = true }, unseen);
                    line.Space = space;
                    break;
                case "p" or "h" or "list" or "table" or "frame" or "g" or "custom-shape" or "rect" or "ellipse" or "circle" or "line" or "polyline" or "polygon" or "path" or "regular-polygon" or "connector" or "caption" or "measure":
                    Flow(line.After, around with { Item = null });
                    break;
                case "script" or "annotation-end" or "bookmark" or "bookmark-start" or "bookmark-end" or "event-listeners" or "soft-page-break" or "alphabetical-index-mark"
                    or "toc-mark" or "reference-mark": break;
                default: Inline(line, _xml["display"] is "none" ? place with { Hidden = true } : place); break; // a field may set a value and not show it
            }
        }
    }

    private void Put(Line line, Place place, string text)
    {
        _context.Characters(text.Length);
        var from = line.Text.Length;
        line.Text.Append(text);
        line.Seen.Change = Putter(place);
        line.Seen.Judge(from, line.Look, line.Behind, place.Hidden, line.Link);
        line.Space = true;
    }

    /// <summary>Takes the text the reader stands at. White space counts as one space, and as none after another.</summary>
    private void Text(Line line, Place place)
    {
        var from = line.Text.Length;
        _raw.Clear();
        _xml.CopyText(_raw);
        // Piece by piece: looking up single signs of a long text by their numbers takes ever longer.
        foreach (var piece in _raw.GetChunks())
            foreach (var sign in piece.Span)
            {
                var space = sign is ' ' or '\t' or '\r' or '\n';
                if (space && line.Space) continue;
                line.Text.Append(space ? ' ' : sign);
                line.Space = space;
            }
        line.Seen.Change = Putter(place);
        line.Seen.Judge(from, line.Look, line.Behind, place.Hidden, line.Link);
    }

    private void Note(Line line, Place place)
    {
        string? number = null;
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name == "note-citation" && _xml.Value() is { } citation)
            {
                var look = line.Look with { Raised = TextStyle.Superscript };
                number = place.Hidden || look.Unseen(line.Behind) is not null ? null : citation;
                var from = line.Text.Length;
                line.Text.Append(citation);
                line.Seen.Change = Putter(place);
                line.Seen.Judge(from, look, line.Behind, place.Hidden, null);
            }
            else if (_xml.Name == "note-body")
            {
                _mark = number;
                var blocks = new List<Block>(); // apart, since a note may hold another one
                Children(blocks, new(BlockRole.Footnote, 0xFFFFFF, place.Hidden));
                _notes.AddRange(blocks);
                _mark = null;
            }
        line.Space = false;
    }

    /// <summary>Reads a comment and gives its name, which the end of the text it is about repeats.</summary>
    private string Comment(Place place)
    {
        var (name, resolved, parent) = (_xml["name"] ?? "#" + ListNumbers.Plain(++_named), _xml.Is("resolved"), _xml["parent-name"]);
        string? author = null, date = null;
        var blocks = new List<Block>();
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name == "creator") author = _xml.Value();
            else if (_xml.Name == "date") date = _xml.Value();
            else if (_xml.Name is not ("date-string" or "creator-initials" or "sender-initials")) Flow(blocks, new(BlockRole.Comment, 0xFFFFFF, place.Hidden));
        _context.Held(300);
        if (!place.Hidden || _context.KeepHidden) _comments.Add(new Trace([]) { Role = BlockRole.Comment, Remark = new() { Id = name, Thread = name, Parent = parent, Author = author, Date = Revision.When(date), Resolved = resolved } });
        _comments.AddRange(blocks);
        return name;
    }

    /// <summary>Reads a shape or a frame: the text in it, or the picture with what is said about it.</summary>
    private void Drawing(List<Block> to, Place place)
    {
        Relation? picture = null;
        string? title = null, description = null;
        var count = to.Count;
        var pictures = 0;
        place = place with { Behind = null, Item = null }; // the shape may be filled
        One();
        void One()
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
                switch (_xml.Name)
                {
                    case "image":
                        pictures++;
                        picture ??= _xml["href"] is { Length: > 0 } source ? new("image", source.StartsWith("./", StringComparison.Ordinal) ? source[2..] : source, source.Contains(':')) : null;
                        One();
                        break;
                    case "title": title = _xml.Value(); break;
                    case "desc": description = _xml.Value(); break;
                    case "object" when _xml["href"] is { } part: Inner(part, to, place); break;
                    case "object" or "text-box": Children(to, place); break;
                    case "math": Formula(_xml, to, place); break;
                    case "object-ole" or "plugin" or "applet" or "floating-frame" or "enhanced-geometry" or "glue-point" or "event-listeners" or "image-map" or "contour-polygon" or "contour-path": break;
                    default: Flow(to, place); break;
                }
        }
        if (place.Hidden || to.Count > count || pictures == 0 && title is null && description is null) return;
        to.Add(_embedded.Picture(picture, description ?? title, role: place.Role));
    }

    /// <summary>A formula or a chart, which is a small document of its own in the same file.</summary>
    private void Inner(string path, List<Block> to, Place place)
    {
        path = path.TrimStart('.', '/').TrimEnd('/') + "/content.xml";
        if (path.Contains(':') || _objects.Count > 0 && _objects.Contains(path)) return;
        if (_objects.Count == DeepestObject)
        {
            _context.Warn(WarningKind.LeftOut, $"Objects that lie in one another more than {DeepestObject} deep were left out.");
            return;
        }
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return;
        _objects.Add(path);
        var outer = _xml;
        _xml = xml;
        if (xml.Name == "math") Formula(xml, to, place);
        else
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name == "body") Children(to, place);
        _xml = outer;
        _objects.Remove(path);
    }

    /// <summary>A formula as its author wrote it, when that is kept, and otherwise its signs one after another.</summary>
    private void Formula(XmlPart xml, List<Block> to, Place place)
    {
        var signs = new StringBuilder();
        string? written = null;
        Walk();
        if ((written ?? signs.ToString().Trim()) is not { Length: > 0 } text) return;
        if (place.Hidden) _context.Hide(text, HiddenReason.Marked); else to.Add(new Paragraph(text) { Role = place.Role });

        void Walk()
        {
            for (var at = xml.Enter(); xml.Next(at);)
                switch (xml.Name)
                {
                    case "annotation": written = xml.Value() ?? written; break;
                    case "mi" or "mn" or "mo" or "mtext" or "ms": xml.CopyText(signs); break;
                    default: Walk(); break;
                }
        }
    }

    private void Table(List<Block> to, Place place)
    {
        var table = new TableBuilder(_context);
        var pictures = new List<Block>();
        var headers = 0;
        var name = _xml["name"];
        place = place with { Behind = null, Item = null, Hidden = place.Hidden || _xml["display"] is "false" };
        Rows(false, place);
        if (table.Build(headers: headers, role: place.Role) is { } made)
        {
            // A table of one cell is a frame around text.
            if (made is { RowCount: 1, ColumnCount: 1 }) to.Add(made.Unframed());
            else to.Add(name == "local-table" ? made with { Name = null } : made);
        }
        else if (table.Left(place.Role) is { } left) to.Add(left);
        to.AddRange(pictures);

        void Rows(bool header, Place where)
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
                switch (_xml.Name)
                {
                    case "table-header-rows": Rows(true, where); break;
                    case "table-row": Row(header, where with { Hidden = where.Hidden || _xml["visibility"] is "collapse" or "filter" }); break;
                    case "table-rows" or "table-row-group": Rows(header, where); break;
                    case "title" or "desc" or "table-columns" or "table-column" or "table-header-columns" or "table-column-group" or "table-source" or "shapes" or "forms": break;
                }
        }

        void Row(bool header, Place where)
        {
            var again = Math.Clamp(_xml.Int("number-rows-repeated") ?? 1, 1, 1 << 20);
            var cells = new List<(string Text, IReadOnlyList<TextSpan> Spans, IReadOnlyList<TextMark> Marks, int Columns, int Rows, int Again)>();
            for (var at = _xml.Enter(); _xml.Next(at);)
            {
                if (_xml.Name is not ("table-cell" or "covered-table-cell")) continue;
                var covered = _xml.Name[0] == 'c';
                int columns = _xml.Int("number-columns-spanned") ?? 1, rows = _xml.Int("number-rows-spanned") ?? 1, repeated = Math.Clamp(_xml.Int("number-columns-repeated") ?? 1, 1, 1 << 14);
                var blocks = new List<Block>();
                Children(blocks, where with { Hidden = where.Hidden || covered });
                IReadOnlyList<TextMark> marks = [];
                var (text, spans) = covered ? ("", []) : TableBuilder.Flat(blocks, _context, pictures, out marks);
                cells.Add((text, spans, marks, columns, rows, covered ? -repeated : repeated));
            }
            if (cells.TrueForAll(c => c.Text.Length == 0)) again = Math.Min(again, 2); // nothing is said by a thousand empty rows
            for (var i = 0; i < again; i++)
            {
                table.Row();
                _context.Work(1 + cells.Count);
                if (header && headers == table.Rows - 1) headers++;
                foreach (var cell in cells)
                {
                    if (i == 0) table.Mark(cell.Marks); // copies say nothing new
                    if (cell.Again < 0 || cell.Text.Length == 0 && (cell.Columns == 1 || cell.Again > 1)) table.Skip(Math.Abs(cell.Again));
                    else
                        for (var j = 0; j < cell.Again; j++)
                        {
                            if (i + j > 0) _context.Characters(cell.Text.Length);
                            table.Add(cell.Text, cell.Spans, cell.Columns, cell.Rows, listed: true);
                        }
                }
            }
        }
    }
}
