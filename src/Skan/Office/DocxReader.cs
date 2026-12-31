using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// Reads Word documents (ECMA-376, WordprocessingML). The main part is read as a stream, paragraph by paragraph; what is not known is looked into for text, so a new kind of
/// wrapper around a paragraph does not make it disappear.
/// </summary>
internal sealed class DocxReader
{
    private readonly Package _package;
    private readonly ReadContext _context;
    private readonly Embedded _embedded;
    private readonly DocxStyles _styles;
    private readonly DocxNumbering _numbering;
    private readonly string _main;
    private readonly Dictionary<string, Relation> _mainRelations;

    // The part that is being read now, and what it refers to.
    private XmlPart _xml = null!;
    private Dictionary<string, Relation> _relations;

    // Numbers of the notes, and the comments, in the order the text refers to them.
    private readonly Dictionary<string, string> _footnotes = [], _endnotes = [];
    private readonly HashSet<string> _comments = [];
    private readonly List<(string Id, bool Header)> _headers = [];
    private readonly Stack<Line> _spare = new();
    private string? _mark; // the number a note starts with
    private bool _floating;

    private DocxReader(Package package, string main, ReadContext context)
    {
        _context = context;
        _package = package;
        _embedded = new(_package, context);
        _main = main;
        _relations = _mainRelations = _package.Relations(_main);
        using (var styles = Part("styles")) _styles = DocxStyles.Read(styles);
        using (var numbering = Part("numbering")) _numbering = DocxNumbering.Read(numbering, _styles);
    }

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => OfficeFile.Read(data, context, DocumentFormat.Docx);

    public static Document Read(Package package, string main, ReadContext context) => new DocxReader(package, main, context).Read();

    private string? PathOf(string type) => _mainRelations.Values.FirstOrDefault(r => r.Type == type && !r.External).Target;

    private XmlPart? Part(string type) => _package.Xml(PathOf(type) ?? _main[..(_main.LastIndexOf('/') + 1)] + type + ".xml");

    /// <summary>Where in the document a paragraph lies.</summary>
    /// <param name="Role">What part of the document it is.</param>
    /// <param name="Behind">Colour of the paper; null when it cannot be told.</param>
    /// <param name="Hidden">Whether all of it is hidden, as a row of a table may be.</param>
    private readonly record struct Place(BlockRole Role, int? Behind, bool Hidden = false);

    /// <summary>A paragraph while it is being read.</summary>
    private sealed class Line
    {
        public TextBuilder Text { get; } = new();
        public StringBuilder Unseen { get; } = new();
        public HiddenReason Reason { get; set; }
        /// <summary>Boxes, tables and pictures that hang in the paragraph; they come after it.</summary>
        public List<Block> After { get; } = [];
        public DocxStyles.Style Style { get; set; } = null!;
        public Look Look { get; set; }
        public string? Link { get; set; }
        public int? Behind { get; set; }
        /// <summary>Fields that are open: the code being read, or null once their result has begun, and the link outside of them.</summary>
        public Stack<(StringBuilder? Code, string? Outer)> Fields { get; } = new();
        public string? Description { get; set; }
        public bool Drawn { get; set; }
        /// <summary>Whether the drawing that is being read is hidden as a whole.</summary>
        public bool Concealed { get; set; }
    }

    private Document Read()
    {
        var blocks = new List<Block>();
        using (var xml = _package.Xml(_main) ?? throw ReadStopped.Damaged("The part with the text is missing."))
        {
            if (!xml.Root()) throw ReadStopped.Damaged("The part with the text is not valid XML.");
            _xml = xml;
            int? paper = 0xFFFFFF;
            for (var at = xml.Enter(); xml.Next(at);)
                if (xml.Name == "background") paper = Look.Rgb(xml["color"]) ?? Look.Unknown;
                else Flow(blocks, new(BlockRole.Body, paper));
        }
        Notes(blocks, "footnotes", "footnote", _footnotes);
        Notes(blocks, "endnotes", "endnote", _endnotes);
        Comments(blocks);
        var before = new List<Block>();
        Headers(before, blocks);
        blocks.InsertRange(0, before);
        if (blocks.Count == 0 && _context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The text of the document is damaged.");
        var info = _package.Info();
        return new() { Format = DocumentFormat.Docx, Blocks = blocks, Info = info with { Language = info.Language ?? _styles.Language } };
    }

    /// <summary>Reads an element that may hold paragraphs and tables, or is one.</summary>
    private void Flow(List<Block> to, Place place)
    {
        switch (_xml.Name)
        {
            case "p": Paragraph(to, place); break;
            case "tbl": Table(to, place); break;
            case "r" or "hyperlink" or "oMath" or "t": // text that lies where only paragraphs may be
                Loose(to, place);
                break;
            case "del" or "moveFrom": Deleted(); break;
            case "sectPr": Section(); break;
            case "altChunk": _context.Warn(WarningKind.LeftOut, "A file of another format put into the document was left out."); break;
            case "AlternateContent": Alternative(() => { var count = to.Count + _context.TimesHidden; Children(to, place); return to.Count + _context.TimesHidden > count; }); break;
            case "sdtPr" or "sdtEndPr" or "tblPr" or "tblGrid" or "tcPr" or "trPr" or "customXmlPr" or "smartTagPr": break;
            default: Children(to, place); break;
        }
    }

    private void Children(List<Block> to, Place place)
    {
        for (var at = _xml.Enter(); _xml.Next(at);) Flow(to, place);
    }

    private void Deleted() => _context.Warn(WarningKind.LeftOut, "Text that was deleted while changes were tracked was left out.");

    /// <summary>Takes the first of the alternatives that gives anything; they all say the same for programs of different age.</summary>
    private void Alternative(Func<bool> read)
    {
        var found = false;
        for (var at = _xml.Enter(); _xml.Next(at);) if (!found && _xml.Name is "Choice" or "Fallback" && !found) found = read();
    }

    private Line Start(string? style, Place place)
    {
        var line = _spare.TryPop(out var spare) ? spare : new Line();
        line.Style = _styles.OfParagraph(style);
        line.Look = _styles.OfRun(default, null, line.Style);
        line.Behind = line.Style.Behind ?? place.Behind;
        (line.Link, line.Description, line.Drawn, line.Concealed) = (null, null, false, false);
        return line;
    }

    private void Loose(List<Block> to, Place place)
    {
        var line = Start(null, place);
        Inline(line, place);
        Finish(line, default, to, place);
    }

    private void Paragraph(List<Block> to, Place place)
    {
        var look = default(ParagraphLook);
        Line? line = null;
        for (var at = _xml.Enter(); _xml.Next(at);)
        {
            if (_xml.Name == "pPr")
            {
                if (line is not null) continue;
                look = DocxStyles.Paragraph(_xml, Section); // the end of a section hides among the properties
                if (look.PageBreak) _floating = false;
                line = Start(look.Style, place);
                line.Behind = look.Behind ?? line.Behind;
                continue;
            }
            line ??= Start(null, place);
            if (_mark is not null) Mark(line);
            Inline(line, place);
        }
        if (line is not null) Finish(line, look, to, place);
        else if (!look.Deleted) Finish(Start(null, place), look, to, place);
    }

    private void Finish(Line line, ParagraphLook look, List<Block> to, Place place)
    {
        Reveal(line);
        line.Fields.Clear();
        var (text, spans) = line.Text.Take();
        var heading = look.Outline is { } outline ? outline is >= 0 and < 9 ? outline + 1 : null : line.Style.Heading;
        string? mark = null;
        var item = false;
        // Word numbers empty paragraphs too, unless their end was deleted, so they are counted although nothing comes of them.
        if (!(text.Length == 0 && look.Deleted) && (look.List ?? line.Style.List) is { } list && list != "0")
        {
            var level = look.Level ?? _numbering.LevelOf(list, look.Style) ?? line.Style.Level ?? 0;
            item = _numbering.Next(list, level, out mark, text.Length > 0);
            look.Level = level;
        }
        if (text.Length > 0)
        {
            _context.Work(8);
            if (mark is not null) _context.Characters(mark.Length);
            to.Add(heading is { } depth ? Heading(text, spans, Math.Clamp(depth, 1, 6), mark, place.Role)
                : item ? new ListItem(text) { Spans = spans, Level = Math.Clamp(look.Level ?? 0, 0, 8), Marker = mark, Role = place.Role }
                : new Paragraph(text) { Spans = spans, Role = place.Role });
        }
        if (line.After.Count > 0)
        {
            to.AddRange(line.After);
            line.After.Clear();
        }
        _spare.Push(line);
    }

    /// <summary>A heading has no place for its number, so it goes into the text, as people see it.</summary>
    private static Heading Heading(string text, IReadOnlyList<TextSpan> spans, int level, string? mark, BlockRole role)
    {
        text = text.Replace('\n', ' ');
        if (mark is null) return new(text, level) { Spans = spans, Role = role };
        return new(mark + " " + text, level) { Spans = [.. spans.Select(s => s with { Start = s.Start + mark.Length + 1 })], Role = role };
    }

    /// <summary>Reads an element inside a paragraph.</summary>
    private void Inline(Line line, Place place)
    {
        // Text is judged piece by piece; everything else that hangs in a hidden run, or in the code of a field, is hidden with it.
        var hidden = place.Hidden || line.Concealed || line.Look.Hidden == true || line.Fields.TryPeek(out var open) && open.Code is not null;
        switch (_xml.Name)
        {
            case "r":
                var look = line.Look;
                Pieces(line, place);
                line.Look = look;
                break;
            case "rPr":
                var own = DocxStyles.Run(_xml, out var letters);
                line.Look = _styles.OfRun(own, letters, line.Style);
                break;
            case "t": Text(line, place); break;
            case "tab" or "ptab": Put(line, place, "\t"); break;
            case "br":
                var page = _xml["type"] is "page";
                if (page) _floating = false;
                Put(line, place, page || _xml["type"] is "column" ? " " : "\n");
                break;
            case "cr": Put(line, place, "\n"); break;
            case "noBreakHyphen": Put(line, place, "-"); break;
            case "lastRenderedPageBreak": _floating = false; break;
            case "sym" when Symbols.Text(Convert.ToInt32(Hex(_xml["char"]), 16)) is { } sign: Put(line, place, sign); break;
            case "hyperlink":
                var outer = line.Link;
                line.Link = _xml.Prefixed("id") is { } id && _relations.TryGetValue(id, out var target) && target.External ? Links.Safe(target.Target) ?? outer : outer;
                Pieces(line, place);
                line.Link = outer;
                break;
            case "fldSimple":
                var before = line.Link;
                line.Link = Links.OfField(_xml["instr"] ?? "") ?? before;
                Pieces(line, place);
                line.Link = before;
                break;
            case "fldChar": Field(line, place); break;
            case "instrText":
                if (line.Fields.TryPeek(out var field) && field.Code is { Length: < 4_096 } code) _xml.CopyText(code);
                break;
            case "footnoteReference": if (!hidden) Reference(line, _footnotes, static n => ListNumbers.Plain(n)); break;
            case "endnoteReference": if (!hidden) Reference(line, _endnotes, static n => ListNumbers.Roman(n)); break;
            case "commentReference" or "commentRangeStart":
                if (_xml["id"] is { } comment) _comments.Add(comment);
                break;
            case "del" or "moveFrom": Deleted(); break;
            case "oMath":
                var from = line.Text.Length;
                var unseen = new StringBuilder();
                Equations.Write(_xml, line.Text.Text, unseen);
                _context.Hide(unseen.ToString(), HiddenReason.Marked);
                Judge(line, place, from);
                break;
            case "ruby": Ruby(line, place); break;
            case "p" or "tbl" or "txbxContent": Hanging(line, place with { Hidden = hidden }); break;
            case "drawing" or "pict" or "object": Drawing(line, place); break;
            case "anchor": // a picture that floats may lie behind any text of its page
                _floating = true;
                Pieces(line, place);
                break;
            case "docPr" or "cNvPr" or "shape":
                Described(line, place);
                break;
            case "blip" or "imagedata":
                if (hidden) break;
                line.Drawn = true;
                line.After.Add(_embedded.Picture(Related(_xml.Prefixed("embed") ?? _xml.Prefixed("id")), line.Description, role: place.Role));
                break;
            case "textpath" when _xml["string"] is { Length: > 0 } art: // WordArt of old
                line.Drawn = true;
                _context.Characters(art.Length);
                if (hidden) _context.Hide(art, HiddenReason.Marked); else line.After.Add(new Paragraph(art) { Role = place.Role });
                break;
            case "chart" or "relIds":
                line.Drawn = true;
                var drawn = hidden ? [] : line.After;
                if (_xml.Name == "chart") _embedded.Chart(Related(_xml.Prefixed("id")), drawn, role: place.Role);
                else _embedded.Diagram(Related(_xml.Prefixed("dm")), drawn, role: place.Role);
                if (hidden) _embedded.Conceal(drawn, HiddenReason.Marked, line.After);
                break;
            case "AlternateContent":
                Alternative(() =>
                {
                    var before = (line.Text.Length, line.Unseen.Length, line.After.Count, _context.TimesHidden);
                    Pieces(line, place);
                    return before != (line.Text.Length, line.Unseen.Length, line.After.Count, _context.TimesHidden); // what is hidden was found too
                });
                break;
            case "sectPr": Section(); break;
            case "pPr" or "delText" or "delInstrText" or "sdtPr" or "sdtEndPr" or "smartTagPr" or "customXmlPr" or "rt" or "extLst" or "bookmarkStart" or "bookmarkEnd" or "proofErr": break;
            default: Pieces(line, place); break;
        }
    }

    private void Pieces(Line line, Place place)
    {
        // What names a shape also says whether it is hidden, and stands beside its text or, for pictures, one level deeper.
        var (concealed, names) = (line.Concealed, _xml.Name.StartsWith("nv", StringComparison.Ordinal));
        for (var at = _xml.Enter(); _xml.Next(at);) Inline(line, place);
        if (!names) line.Concealed = concealed;
    }

    private Relation? Related(string? id) => id is not null && _relations.TryGetValue(id, out var relation) ? relation : null;

    private static string Hex(string? text) => text is { Length: > 0 and <= 4 } && !text.AsSpan().ContainsAnyExcept("0123456789abcdefABCDEF") ? text : "0";

    private void Put(Line line, Place place, string text)
    {
        _context.Characters(text.Length);
        var from = line.Text.Length;
        line.Text.Text.Append(text);
        Judge(line, place, from);
    }

    private void Text(Line line, Place place)
    {
        var from = line.Text.Length;
        _xml.CopyText(line.Text.Text);
        var length = line.Text.Length - from;
        if (length == 0) return;
        line.Text.Text.Replace('\n', ' ', from, length);
        Judge(line, place, from);
    }

    /// <summary>Decides about text just appended: it stays with its style, or goes to what people do not see.</summary>
    private void Judge(Line line, Place place, int from)
    {
        var text = line.Text.Text;
        if (line.Fields.TryPeek(out var field) && field.Code is not null)
        {
            text.Length = from; // the code of a field, not what it shows
            return;
        }
        var behind = _floating && place.Role == BlockRole.Body ? Look.Unknown : line.Behind ?? Look.Unknown;
        var reason = place.Hidden || line.Concealed ? HiddenReason.Marked : line.Look.Unseen(behind);
        // Letters of Hebrew or Arabic have a size of their own.
        if (reason == HiddenReason.TooSmall && line.Look.ComplexSize > 2 && HasComplex(text, from)) reason = (line.Look with { Size = null }).Unseen(behind);
        if (reason is { } why && (why == HiddenReason.Marked || !line.Text.IsBlank(from)))
        {
            if (line.Unseen.Length > 0 && line.Reason != why) Reveal(line);
            line.Reason = why;
            line.Unseen.Append(text, from, text.Length - from);
            if (!_context.KeepHidden)
            {
                text.Length = from;
                return;
            }
        }
        else if (line.Unseen.Length > 0 && !line.Text.IsBlank(from)) Reveal(line);
        line.Text.Mark(from, line.Look.Style, line.Link);
    }

    /// <summary>Whether there are letters of the scripts that Word writes from right to left or puts together from parts.</summary>
    private static bool HasComplex(StringBuilder text, int from) =>
        text.ToString(from, text.Length - from).AsSpan().IndexOfAnyInRange('\u0590', '\u109F') >= 0 || text.ToString(from, text.Length - from).AsSpan().IndexOfAnyInRange('\uFB1D', '\uFEFC') >= 0;

    private void Reveal(Line line)
    {
        if (line.Unseen.Length == 0) return;
        _context.Hide(line.Unseen.ToString().Trim(), line.Reason);
        line.Unseen.Clear();
    }

    /// <summary>A field is written as its start, its code, a border, its last result and its end.</summary>
    private void Field(Line line, Place place)
    {
        switch (_xml["fldCharType"])
        {
            case "begin":
                string? box = null;
                for (var at = _xml.Enter(); _xml.Next(at);) // a box of a form that is ticked or not
                    if (_xml.Name == "ffData")
                        for (var data = _xml.Enter(); _xml.Next(data);)
                            if (_xml.Name == "checkBox")
                            {
                                bool usual = false, now = false, said = false;
                                for (var state = _xml.Enter(); _xml.Next(state);)
                                    if (_xml.Name == "default") usual = _xml.On;
                                    else if (_xml.Name == "checked") (now, said) = (_xml.On, true);
                                box = (said ? now : usual) ? "☒" : "☐";
                            }
                if (box is not null) Put(line, place, box);
                line.Fields.Push((new StringBuilder(), line.Link));
                break;
            case "separate" when line.Fields.TryPop(out var open):
                if (line.Fields.TryPeek(out var around) && around.Code is not null) // a field in the code of another shows nothing
                {
                    line.Fields.Push(open);
                    break;
                }
                line.Fields.Push((null, open.Outer));
                if (open.Code is not null) line.Link = Links.OfField(open.Code.ToString()) ?? line.Link;
                break;
            case "end" when line.Fields.TryPop(out var closed):
                line.Link = closed.Outer;
                break;
        }
    }

    private void Reference(Line line, Dictionary<string, string> notes, Func<int, string> format)
    {
        if (_xml["id"] is not { } id) return;
        // With a mark of its own the note has no number, and the mark follows as text.
        if (_xml.Is("customMarkFollows")) { notes.TryAdd(id, ""); return; }
        if (!notes.TryGetValue(id, out var number)) notes[id] = number = format(notes.Count + 1);
        _context.Characters(number.Length);
        line.Text.Append(number, TextStyle.Superscript);
    }

    /// <summary>Letters with their reading above them: the reading follows in brackets.</summary>
    private void Ruby(Line line, Place place)
    {
        var reading = Start(null, place);
        (reading.Style, reading.Look, reading.Behind, reading.Concealed) = (line.Style, line.Look, line.Behind, line.Concealed);
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name == "rubyBase") Pieces(line, place);
            else if (_xml.Name == "rt") Pieces(reading, place);
        Reveal(reading);
        reading.Fields.Clear();
        line.After.AddRange(reading.After);
        reading.After.Clear();
        if (reading.Text.Take().Text is { Length: > 0 } text) Put(line, place, "(" + text + ")");
        _spare.Push(reading);
    }

    /// <summary>Paragraphs and tables inside a paragraph: text boxes, mostly. What is behind their text cannot be told, unless they say so.</summary>
    private void Hanging(Line line, Place place)
    {
        line.Drawn = true;
        Flow(line.After, place with { Behind = null });
    }

    private void Drawing(Line line, Place place)
    {
        var (description, drawn) = (line.Description, line.Drawn);
        (line.Description, line.Drawn) = (null, false);
        Pieces(line, place);
        // A drawing that gave nothing else may still say what it shows.
        if (!line.Drawn && line.Description is not null && !place.Hidden && line.Look.Hidden != true) line.After.Add(_embedded.Picture(null, line.Description, role: place.Role));
        (line.Description, line.Drawn) = (description, drawn);
    }

    private void Described(Line line, Place place)
    {
        var (before, shape, style) = (line.Concealed, _xml.Name == "shape", _xml["style"]);
        line.Concealed |= _xml.Is("hidden") || style is not null && (style.Contains("visibility:hidden", StringComparison.Ordinal) || style.Contains("display:none", StringComparison.Ordinal));
        if ((_xml["descr"] ?? _xml["alt"]) is { } text && text.Trim() is { Length: > 0 } description)
            if (line.Concealed) _context.Hide(description, HiddenReason.Marked); else line.Description = description;
        if (style is not null && style.Contains("position:absolute", StringComparison.Ordinal)) _floating = true;
        Pieces(line, place);
        if (shape) line.Concealed = before; // a drawing in new files is named beside its content, an old one holds it
    }

    private void Table(List<Block> to, Place place)
    {
        var table = new TableBuilder(_context);
        var after = new List<Block>();
        List<Block>? only = null;
        string? caption = null;
        int headers = 0;
        Rows(place);
        if (table.Count == 1 && only is not null) to.AddRange(only); // a frame around text and not a table
        else
        {
            if (table.Build(caption, headers, role: place.Role) is { } built) to.Add(built);
            to.AddRange(after);
        }

        void Rows(Place place)
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
                switch (_xml.Name)
                {
                    case "tr": Row(place); break;
                    case "tblPr":
                        for (var inner = _xml.Enter(); _xml.Next(inner);)
                            if (_xml.Name == "tblCaption") caption = _xml.Val;
                            else if (_xml.Name == "tblStyle") place = place with { Behind = null }; // which may paint the rows
                            else if (_xml.Name == "shd") place = place with { Behind = DocxStyles.Shade(_xml) ?? place.Behind };
                        break;
                    case "sdt" or "sdtContent" or "customXml" or "ins" or "moveTo" or "smartTag": Rows(place); break;
                    case "del" or "moveFrom": Deleted(); break;
                }
        }

        void Row(Place place)
        {
            var started = false;
            Cells(place);

            void Start()
            {
                if (!started) table.Row();
                started = true;
            }

            void Cells(Place place)
            {
                for (var at = _xml.Enter(); _xml.Next(at);)
                    switch (_xml.Name)
                    {
                        case "trPr":
                            for (var inner = _xml.Enter(); _xml.Next(inner);)
                                switch (_xml.Name)
                                {
                                    case "gridBefore":
                                        Start();
                                        table.Skip(_xml.Int("val") ?? 0);
                                        break;
                                    case "tblHeader" when _xml.On && headers == table.Rows - (started ? 1 : 0): headers++; break;
                                    case "hidden" when _xml.On: place = place with { Hidden = true }; break;
                                    case "del":
                                        Deleted();
                                        return;
                                }
                            break;
                        case "tc":
                            Start();
                            Cell(place);
                            break;
                        case "sdt" or "sdtContent" or "customXml" or "ins" or "moveTo" or "smartTag": Cells(place); break;
                    }
            }
        }

        void Cell(Place place)
        {
            var columns = 1;
            bool below = false, beside = false;
            var blocks = new List<Block>();
            for (var at = _xml.Enter(); _xml.Next(at);)
                if (_xml.Name == "tcPr")
                    for (var inner = _xml.Enter(); _xml.Next(inner);)
                        switch (_xml.Name)
                        {
                            case "gridSpan": columns = _xml.Int("val") ?? 1; break;
                            case "vMerge": below = _xml.Val is not "restart"; break;
                            case "hMerge": beside = _xml.Val is not "restart"; break;
                            case "shd": place = place with { Behind = DocxStyles.Shade(_xml) ?? place.Behind }; break;
                        }
                else Flow(blocks, place);
            // Text in a cell that goes on with the one above is not shown, and Word leaves none there.
            if ((below || beside) && blocks.Count == 0)
            {
                if (beside) table.Beside(columns); else table.Below(columns);
                return;
            }
            only = blocks;
            var (text, spans) = TableBuilder.Flat(blocks, _context, after);
            table.Add(text, spans, columns);
        }
    }

    private void Section()
    {
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name is "headerReference" or "footerReference" && _xml.Prefixed("id") is { } id) _headers.Add((id, _xml.Name == "headerReference"));
    }

    /// <summary>What is printed at the top and bottom of the pages, each text once, however many sections use it.</summary>
    private void Headers(List<Block> before, List<Block> after)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var texts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, header) in _headers.ToArray()) // a header may hold the end of a section, which makes no sense
        {
            if (!_mainRelations.TryGetValue(id, out var relation) || relation.External || !seen.Add(relation.Target)) continue;
            var blocks = new List<Block>();
            Other(relation.Target, () => Children(blocks, new(header ? BlockRole.PageHeader : BlockRole.PageFooter, null)));
            if (blocks.Count > 0 && texts.Add(header + string.Join('\n', blocks.Select(b => b is TextBlock t ? t.Text : b is Table table ? string.Join('\t', table.Cells.Select(c => c.Text)) : ""))))
                (header ? before : after).AddRange(blocks);
        }
    }

    /// <summary>Reads another part of the document from its outermost element.</summary>
    private void Other(string? path, Action read)
    {
        if (path is null) return;
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return;
        (_xml, _relations, _floating) = (xml, _package.Relations(path), false);
        read();
    }

    private void Notes(List<Block> to, string part, string element, Dictionary<string, string> numbers)
    {
        var notes = new Dictionary<string, List<Block>>(StringComparer.Ordinal);
        var unseen = new List<Block>();
        Other(PathOf(part), () =>
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
            {
                if (_xml.Name != element || _xml["type"] is not (null or "normal") || _xml["id"] is not { } id || notes.ContainsKey(id)) continue; // the other types are lines between the text and the notes
                if (!numbers.TryGetValue(id, out var number))
                {
                    // Nothing that is seen refers to it, so Word does not show it.
                    Children(unseen, new(BlockRole.Footnote, 0xFFFFFF, true));
                    continue;
                }
                var blocks = notes[id] = [];
                _mark = number.Length > 0 ? number : null;
                Children(blocks, new(BlockRole.Footnote, 0xFFFFFF));
                _mark = null;
            }
        });
        foreach (var id in numbers.Keys) if (notes.TryGetValue(id, out var blocks)) to.AddRange(blocks);
        to.AddRange(unseen);
    }

    /// <summary>Puts the number in front of a note, as it is printed.</summary>
    private void Mark(Line line)
    {
        line.Text.Append(_mark!, TextStyle.Superscript);
        line.Text.Text.Append(' ');
        _mark = null;
    }

    private void Comments(List<Block> to)
    {
        if (PathOf("comments") is not { } path) return;
        Other(path, () =>
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
                if (_xml.Name == "comment") Children(to, new(BlockRole.Comment, 0xFFFFFF, !_comments.Contains(_xml["id"] ?? ""))); // Word shows only those the text refers to
        });
    }
}
