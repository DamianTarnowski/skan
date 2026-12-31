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

    private Revision? _revision; // the last one that was read, which often says the same as the next
    private int _gone; // how many texts that are gone were taken so far
    private Revision? _whole; // who took out the row that is being read, or the cell
    private readonly List<(Revision Revision, StringBuilder Text)> _apart = []; // what somebody else had taken out of it before
    private readonly List<string> _lostComments = []; // tied to a text that is gone
    private bool _again; // what is read now says the same as something before it, so what is gone was taken already
    private string? _paragraph; // the name of the last paragraph of a comment, by which the file knows its thread
    private bool _inComment;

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
    /// <param name="Change">Who put in all of it while changes were tracked.</param>
    private readonly record struct Place(BlockRole Role, int? Behind, bool Hidden = false, Revision? Change = null);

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
        /// <summary>Who put in the text that is being read.</summary>
        public Revision? Change { get; set; }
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
        if (!blocks.Exists(static b => b is not Trace) && _context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The text of the document is damaged.");
        var info = _package.Info();
        return MarkCollector.Collect(new() { Format = DocumentFormat.Docx, Blocks = blocks, Info = info with { Language = info.Language ?? _styles.Language } }, _context);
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
            case "del" or "moveFrom":
                var revision = Revised();
                Vanished(to, place, revision, Lost());
                break;
            case "ins" or "moveTo": Children(to, place with { Change = Revised() }); break;
            case "commentRangeStart" or "commentRangeEnd" when _xml["id"] is { } comment:
                _context.Held(200);
                if (_xml.Name == "commentRangeStart") _comments.Add(comment);
                to.Add(new Trace([new(_xml.Name == "commentRangeStart" ? MarkKind.From : MarkKind.To, 0) { Comment = comment }]) { Role = place.Role });
                break;
            case "sectPr": Section(); break;
            case "altChunk": _context.Warn(WarningKind.LeftOut, "A file of another format put into the document was left out."); break;
            case "AlternateContent": Alternative(() => { var (count, hidden) = (to.Count, _context.TimesHidden); Children(to, place); return _context.TimesHidden > hidden || HasMore(to, count); }); break;
            case "sdtPr" or "sdtEndPr" or "tblPr" or "tblGrid" or "tcPr" or "trPr" or "customXmlPr" or "smartTagPr": break;
            default: Children(to, place); break;
        }
    }

    private void Children(List<Block> to, Place place)
    {
        for (var at = _xml.Enter(); _xml.Next(at);) Flow(to, place);
    }

    /// <summary>Who made the change that the reader stands at.</summary>
    private Revision Revised()
    {
        var kind = _xml.Name switch { "ins" => ChangeKind.Inserted, "moveTo" => ChangeKind.MovedTo, "moveFrom" => ChangeKind.MovedFrom, _ => ChangeKind.Deleted };
        string?[] values = new string?[2];
        _xml.Many(["author", "date"], values);
        var revision = new Revision(kind, Revision.Who(values[0]), Revision.When(values[1]));
        return revision == _revision ? _revision : _revision = revision;
    }

    /// <summary>Whether blocks were added since there were <paramref name="count"/> of them.</summary>
    private bool HasMore(List<Block> blocks, int count)
    {
        for (; count < blocks.Count; count++)
        {
            _context.Work();
            if (blocks[count] is not Trace) return true;
        }
        return false;
    }

    /// <summary>Leaves a trace of a text between paragraphs that is gone.</summary>
    private void Vanished(List<Block> to, Place place, Revision revision, StringBuilder text)
    {
        if (text.Length > 0)
        {
            _context.Held(300);
            to.Add(new Trace([new(MarkKind.Change, 0) { Revision = revision, Gone = text }]) { Role = place.Role });
        }
        foreach (var comment in Orphans()) to.Add(new Trace([new(MarkKind.Here, 0) { Comment = comment }]) { Role = place.Role });
    }

    /// <summary>The comments that were tied to the text that <see cref="Lost()"/> took last. Their text is not gone, and Word goes on showing them.</summary>
    private string[] Orphans()
    {
        if (_lostComments.Count == 0) return [];
        string[] comments = [.. _lostComments];
        _lostComments.Clear();
        return comments;
    }

    /// <summary>The text of an element that was taken out while changes were tracked, in one piece.</summary>
    private StringBuilder Lost()
    {
        var text = new StringBuilder();
        Lost(text);
        if (_again) text.Clear();
        if (text.Length > 0) _gone++;
        return text;
    }

    private void Lost(StringBuilder to)
    {
        var from = to.Length;
        switch (_xml.Name)
        {
            case "t" or "delText":
                _xml.CopyText(to);
                to.Replace('\n', ' ', from, to.Length - from);
                break;
            case "tab" or "ptab": Add("\t"); break;
            case "br" or "cr": Add(_xml["type"] is "page" or "column" ? " " : "\n"); break;
            case "noBreakHyphen": Add("-"); break;
            case "sym": Add(Symbols.Text(Convert.ToInt32(Hex(_xml["char"]), 16)) ?? ""); break;
            case "oMath": Equations.Write(_xml, to, to); break;
            case "commentReference" or "commentRangeStart" when _xml["id"] is { } comment:
                if (_comments.Add(comment)) _context.Held(100);
                if (_xml.Name == "commentReference") _lostComments.Add(comment);
                break;
            case "del" or "moveFrom" when _whole is { } whole && Revised() is var inner && !inner.Joins(whole):
                // Somebody had taken this out before the whole row went.
                _whole = null;
                var own = new StringBuilder();
                for (var at = _xml.Enter(); _xml.Next(at);) Lost(own);
                if (own.Length > 0) { _context.Held(200); _apart.Add((inner, own)); }
                _whole = whole;
                break;
            case "p":
                if (from > 0 && to[^1] is not ('\n' or '\t')) Add("\n");
                var start = to.Length;
                Inside();
                if (to.Length == start) to.Length = from;
                break;
            case "tr":
                if (from > 0 && to[^1] != '\n') Add("\n");
                var cells = 0;
                var isBlank = true;
                for (var at = _xml.Enter(); _xml.Next(at);)
                {
                    if (_xml.Name == "tc" && cells++ > 0) Add("\t");
                    var before = to.Length;
                    Lost(to);
                    isBlank &= to.Length == before;
                }
                if (isBlank) to.Length = from; // a row of empty cells says nothing
                break;
            case "AlternateContent": Alternative(() => { Inside(); return to.Length > from; }); break;
            case "blip" or "imagedata" or "chart" or "relIds": _context.Warn(WarningKind.LeftOut, "A picture that was deleted while changes were tracked was left out."); break;
            case "rPr" or "pPr" or "tblPr" or "tblGrid" or "trPr" or "tcPr" or "sdtPr" or "sdtEndPr" or "smartTagPr" or "customXmlPr" or "instrText" or "delInstrText" or "rt" or "extLst": break;
            default: Inside(); break;
        }

        void Inside()
        {
            for (var at = _xml.Enter(); _xml.Next(at);) Lost(to);
        }

        void Add(string sign)
        {
            _context.Characters(sign.Length);
            to.Append(sign);
        }
    }

    /// <summary>Takes the first of the alternatives that gives anything; they all say the same for programs of different age.</summary>
    private void Alternative(Func<bool> read)
    {
        var (found, before, gone) = (false, _again, _gone);
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (!found && _xml.Name is "Choice" or "Fallback" && !found)
            {
                found = read();
                _again |= _gone > gone;
            }
        _again = before;
    }

    private Line Start(string? style, Place place)
    {
        var line = _spare.TryPop(out var spare) ? spare : new Line();
        line.Style = _styles.OfParagraph(style);
        line.Look = _styles.OfRun(default, null, line.Style);
        line.Behind = line.Style.Behind ?? place.Behind;
        (line.Link, line.Description, line.Drawn, line.Concealed, line.Change) = (null, null, false, false, place.Change);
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
        if (_inComment) _paragraph = _xml["paraId"] ?? _paragraph;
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
        var (text, spans) = line.Text.Take(out _, out var marks);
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
            to.Add(heading is { } depth ? Heading(text, spans, Math.Clamp(depth, 1, 6), mark, place.Role, marks)
                : item ? new ListItem(text) { Spans = spans, Level = Math.Clamp(look.Level ?? 0, 0, 8), Marker = mark, Role = place.Role, Marks = marks }
                : new Paragraph(text) { Spans = spans, Role = place.Role, Marks = marks });
        }
        else if (marks.Count > 0) to.Add(new Trace(marks) { Role = place.Role });
        if (line.After.Count > 0)
        {
            to.AddRange(line.After);
            line.After.Clear();
        }
        _spare.Push(line);
    }

    /// <summary>A heading has no place for its number, so it goes into the text, as people see it.</summary>
    private static Heading Heading(string text, IReadOnlyList<TextSpan> spans, int level, string? mark, BlockRole role, IReadOnlyList<TextMark> marks)
    {
        text = text.Replace('\n', ' ');
        if (mark is null) return new(text, level) { Spans = spans, Role = role, Marks = marks };
        return new(mark + " " + text, level)
        {
            Spans = [.. spans.Select(s => s with { Start = s.Start + mark.Length + 1 })], Role = role, Marks = TextBuilder.Moved(marks, mark.Length + 1),
        };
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
            case "commentReference" or "commentRangeStart" when _xml["id"] is { } comment:
                _comments.Add(comment);
                line.Text.Comment(_context, _xml.Name == "commentReference" ? MarkKind.Here : MarkKind.From, comment);
                break;
            case "commentRangeEnd" when _xml["id"] is { } ended: line.Text.Comment(_context, MarkKind.To, ended); break;
            case "del" or "moveFrom":
                var revision = Revised();
                var gone = Lost();
                if (gone.Length > 0) line.Text.Gone(_context, revision, gone.ToString());
                foreach (var orphan in Orphans()) line.Text.Comment(_context, MarkKind.Here, orphan);
                break;
            case "ins" or "moveTo":
                var change = line.Change;
                line.Change = Revised();
                Pieces(line, place);
                line.Change = change;
                break;
            case "oMath":
                var from = line.Text.Length;
                var unseen = new StringBuilder();
                Equations.Write(_xml, line.Text.Text, unseen);
                _context.Hide(unseen.ToString(), HiddenReason.Marked);
                Judge(line, place, from);
                break;
            case "ruby": Ruby(line, place); break;
            case "p" or "tbl" or "txbxContent": Hanging(line, place with { Hidden = hidden, Change = line.Change }); break;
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
                    var (before, count) = ((line.Text.Length, line.Unseen.Length, _context.TimesHidden), line.After.Count);
                    Pieces(line, place);
                    return before != (line.Text.Length, line.Unseen.Length, _context.TimesHidden) || HasMore(line.After, count); // what is hidden was found too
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
        if (line.Change is { } change) line.Text.Changed(_context, from, change);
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
        var from = line.Text.Length;
        line.Text.Append(number, TextStyle.Superscript);
        if (line.Change is { } change) line.Text.Changed(_context, from, change);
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
        if (table.Count == 1 && only is not null) // a frame around text and not a table
        {
            if (table.Left(place.Role, false) is { } above) to.Add(above);
            to.AddRange(only);
            if (table.Left(place.Role, true) is { } below) to.Add(below);
        }
        else
        {
            if (table.Build(caption, headers, role: place.Role) is { } built) to.Add(built);
            else if (table.Left(place.Role) is { } left) to.Add(left);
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
                    case "ins" or "moveTo": Rows(place with { Change = Revised() }); break;
                    case "sdt" or "sdtContent" or "customXml" or "smartTag": Rows(place); break;
                    case "del" or "moveFrom":
                        var revision = Revised();
                        table.Gone(revision, Lost());
                        table.Here(Orphans());
                        break;
                    case "commentRangeStart" or "commentRangeEnd" when _xml["id"] is { } comment: Ranged(comment, false); break;
                }
        }

        void Ranged(string comment, bool isInRow)
        {
            if (_xml.Name == "commentRangeStart")
            {
                _comments.Add(comment);
                table.From(comment, isInRow);
            }
            else table.To(comment);
        }

        void Row(Place place)
        {
            var started = false;
            Revision? gone = null;
            StringBuilder? lost = null;
            Cells(place);
            if (gone is not null && lost is not null && !_again && lost.ToString().AsSpan().ContainsAnyExcept('\t', '\n'))
            {
                table.Gone(gone, lost);
                _gone++;
            }
            if (gone is not null) Apart((revision, text) => table.Gone(revision, text));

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
                            var (gap, isHeader) = (0, false);
                            for (var inner = _xml.Enter(); _xml.Next(inner);)
                                switch (_xml.Name)
                                {
                                    case "gridBefore": gap = _xml.Int("val") ?? 0; break;
                                    case "tblHeader": isHeader = _xml.On; break;
                                    case "hidden" when _xml.On: place = place with { Hidden = true }; break;
                                    case "ins": place = place with { Change = Revised() }; break;
                                    case "del": gone = Revised(); break;
                                }
                            // That a row is gone stands behind the rest, and then the rest says nothing of the table.
                            if (gone is not null) break;
                            if (isHeader && headers == table.Rows - (started ? 1 : 0)) headers++;
                            if (gap > 0) { Start(); table.Skip(gap); }
                            break;
                        case not "tblPrEx" when gone is not null:
                            if (lost is null) lost = new();
                            else if (_xml.Name == "tc")
                            {
                                _context.Characters(1);
                                lost.Append('\t');
                            }
                            _whole = gone;
                            Lost(lost);
                            _whole = null;
                            break;
                        case "tc":
                            Start();
                            Cell(place);
                            break;
                        case "ins" or "moveTo": Cells(place with { Change = Revised() }); break;
                        case "sdt" or "sdtContent" or "customXml" or "smartTag": Cells(place); break;
                        case "del" or "moveFrom":
                            Start();
                            Removed(Revised(), Lost());
                            break;
                        case "commentRangeStart" or "commentRangeEnd" when _xml["id"] is { } comment: Ranged(comment, true); break;
                    }
            }
        }

        // What was taken out of a row before the row went, or a cell before the cell did.
        void Apart(Action<Revision, StringBuilder> give)
        {
            if (!_again) foreach (var (revision, text) in _apart) give(revision, text);
            _apart.Clear();
            table.Here(Orphans());
        }

        // Cells that are gone leave the others to move up.
        void Removed(Revision revision, StringBuilder text)
        {
            if (text.Length > 0) table.Mark([new(MarkKind.Change, 0) { Revision = revision, Gone = text }]);
            Apart((other, before) => table.Mark([new(MarkKind.Change, 0) { Revision = other, Gone = before }]));
        }

        void Cell(Place place)
        {
            var columns = 1;
            Revision? gone = null;
            StringBuilder? lost = null;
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
                            case "cellIns": place = place with { Change = Revised() with { Kind = ChangeKind.Inserted } }; break;
                            case "cellDel": gone = Revised(); break;
                        }
                else if (gone is not null)
                {
                    _whole = gone;
                    Lost(lost ??= new());
                    _whole = null;
                }
                else Flow(blocks, place);
            if (gone is not null)
            {
                if (_again) lost = null; else if (lost?.Length > 0) _gone++;
                Removed(gone, lost ?? new());
                return;
            }
            // Text in a cell that goes on with the one above is not shown, and Word leaves none there.
            if ((below || beside) && !blocks.Exists(static b => b is not Trace))
            {
                TableBuilder.Flat(blocks, _context, after, out var few);
                table.Mark(few);
                if (beside) table.Beside(columns); else table.Below(columns);
                return;
            }
            only = blocks;
            var (text, spans) = TableBuilder.Flat(blocks, _context, after, out var marks);
            table.Mark(marks);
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
            if (blocks.Count > 0 && texts.Add(header + string.Join('\n', blocks.Where(static b => b is not Trace).Select(b => b is TextBlock t ? t.Text : b is Table table ? string.Join('\t', table.Cells.Select(c => c.Text)) : "")) + Noted(blocks)))
                (header ? before : after).AddRange(blocks);
        }
    }

    /// <summary>What was changed in some blocks, so that two headers with the same text but other changes are not taken for one.</summary>
    private static string Noted(List<Block> blocks)
    {
        var to = new StringBuilder();
        foreach (var block in blocks)
            foreach (var mark in block switch { Trace trace => trace.Marks, TextBlock text => text.Marks, Table table => table.Marks.Select(m => m.Mark), _ => [] })
                if (mark.Revision is { } revision) to.Append('\u0001').Append(revision.Kind).Append(revision.Author).Append('\u0002').Append(mark.At).Append(' ').Append(mark.Length).Append(mark.Gone);
        return to.ToString();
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
                    var from = unseen.Count;
                    Children(unseen, new(BlockRole.Footnote, 0xFFFFFF, true));
                    Unplaced(unseen, from);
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

    /// <summary>What is gone from a note or a comment that is not shown itself stands nowhere.</summary>
    private static void Unplaced(List<Block> blocks, int from)
    {
        for (; from < blocks.Count; from++) if (blocks[from] is Trace { Remark: null } trace) blocks[from] = trace with { Nowhere = true };
    }

    private void Comments(List<Block> to)
    {
        if (PathOf("comments") is not { } path) return;
        var threads = Threads();
        _inComment = true;
        Other(path, () =>
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
            {
                if (_xml.Name != "comment") continue;
                string?[] values = new string?[3];
                _xml.Many(["id", "author", "date"], values);
                var hidden = !_comments.Contains(values[0] ?? ""); // Word shows only those the text refers to
                var remark = new Remark { Id = values[0], Author = Revision.Who(values[1]), Date = Revision.When(values[2]) };
                _context.Held(200);
                if (!hidden || _context.KeepHidden) to.Add(new Trace([]) { Role = BlockRole.Comment, Remark = remark });
                var from = to.Count;
                _paragraph = null;
                Children(to, new(BlockRole.Comment, 0xFFFFFF, hidden));
                if (hidden) Unplaced(to, from);
                if (_paragraph is not null && threads.TryGetValue(_paragraph, out var thread)) (remark.Thread, remark.Parent, remark.Resolved) = (_paragraph, thread.Parent, thread.Done);
            }
        });
        _inComment = false;
    }

    /// <summary>Which comment answers which and which are settled. The file names each by its last paragraph.</summary>
    private Dictionary<string, (string? Parent, bool Done)> Threads()
    {
        var threads = new Dictionary<string, (string?, bool)>(StringComparer.Ordinal);
        Other(PathOf("commentsExtended"), () =>
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
            {
                if (_xml.Name != "commentEx" || _xml["paraId"] is not { } id) continue;
                _context.Held(150);
                threads.TryAdd(id, (_xml["paraIdParent"], _xml.Is("done")));
            }
        });
        return threads;
    }
}
