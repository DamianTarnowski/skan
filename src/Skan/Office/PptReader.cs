using System.Text;
using Skan.Output;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Reads PowerPoint 97–2003 presentations ([MS-PPT]). What comes out is the same as for .pptx: a slide is a page, its title comes first, then its shapes, comments and the notes of the speaker.</summary>
internal sealed partial class PptReader
{
    // Kinds of records ([MS-PPT], 2.13.24).
    private const int DocumentAtom = 0x03E9, SlideAtom = 0x03EF, NotesAtom = 0x03F1, Environment = 0x03F2, SlidePlace = 0x03F3, SlideShow = 0x03F9, ExternalObjects = 0x0409, DrawingGroup = 0x040B, Drawing = 0x040C,
        HeaderPlace = 0x0420, MoreInfo = 0x07D0, ColourScheme = 0x07F0, LevelStyles = 0x0FA3, OutlineNumbers = 0x0FAE, OutlineNumbersOf = 0x0FAF, CString = 0x0FBA, LinkAtom = 0x0FD3, Link = 0x0FD7, HeadersFooters = 0x0FD9,
        HeadersFootersAtom = 0x0FDA, SlideList = 0x0FF0, Tags = 0x1388, BinaryTag = 0x138A, TagData = 0x138B, Comment = 0x2EE0, CommentAtom = 0x2EE1;

    private const double UnitsPerPoint = 8;

    /// <summary>A slide in the list of slides, with the texts that stand there instead of in its shapes.</summary>
    private sealed record Listed(uint Place, uint Id, List<PptText> Texts);

    /// <summary>What is printed on every slide.</summary>
    private sealed record Around(int Flags, string? Date, string? Header, string? Footer);

    /// <summary>What a level of a text is like when the text itself does not say: whether it has a bullet, and how its letters look.</summary>
    private readonly record struct Usual(bool? HasBullet, bool? Bold, bool? Italic)
    {
        public Usual Over(Usual below) => new(HasBullet ?? below.HasBullet, Bold ?? below.Bold, Italic ?? below.Italic);
    }

    /// <summary>A slide, or what lies under it.</summary>
    private sealed class Sheet
    {
        public Sheet? Below { get; init; }
        public int? Page { get; init; }
        /// <summary>The eight colours that shapes name by number.</summary>
        public int[]? Scheme { get; set; }
        public int? Background { get; set; }
        /// <summary>Where something is painted that may lie behind text.</summary>
        public List<Bounds?> Painted { get; } = [];
        /// <summary>What it says about the levels of each kind of text.</summary>
        public Dictionary<int, Usual[]> Levels { get; } = [];
        /// <summary>The kinds of places for a date, a number and a footer that it has.</summary>
        public HashSet<int> Places { get; } = [];
        public List<PptText> Texts { get; init; } = [];
        public int Number { get; init; }
        public Around? Around { get; set; }
        public string? Title { get; set; }
        public List<Block> TitleBlocks { get; } = [];
        public List<Block> Blocks { get; } = [];
        public bool IsNotes { get; init; }

        public int Colour(uint colour) => (colour >> 24) switch
        {
            0xFE => (int)((colour & 255) << 16 | colour & 0xFF00 | colour >> 16 & 255),
            < 8 and var number => Scheme?[number] ?? Look.Unknown,
            _ => Look.Unknown,
        };
    }

    private readonly ReadContext _context;
    private readonly PptFile _file;
    private readonly Dictionary<uint, string?> _links = [];
    private readonly Dictionary<int, Sheet?> _masters = []; // by where they stand, since many numbers may lead to one
    private readonly HashSet<int> _notesRead = [];
    private readonly Dictionary<uint, uint> _masterPlaces = [];
    private readonly Dictionary<uint, uint> _notes = [];
    private readonly Dictionary<int, Usual[]> _usual = [];
    private readonly List<uint?> _store = [];
    private readonly Dictionary<int, byte[]?> _pictures = [];
    private readonly List<Block> _blocks = [];
    private readonly List<DocumentPage> _pages = [];
    private double _width, _height;
    private int _first = 1;
    private bool _isTitleBare;
    private Around? _around, _aroundNotes;

    private PptReader(ReadOnlyMemory<byte> data, ReadContext context) => (_context, _file) = (context, new(data, context));

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => new PptReader(data, context).Read();

    private Document Read()
    {
        if (_file.Document is not { Type: 0x03E8 } document) throw ReadStopped.Damaged("The part with the list of slides is missing.");
        var slides = new List<Listed>();
        foreach (var record in _file.In(document))
            switch (record.Type)
            {
                case DocumentAtom:
                    var atom = _file.Bytes(record);
                    (_width, _height) = (DocFile.U32(atom, 0) / UnitsPerPoint, DocFile.U32(atom, 4) / UnitsPerPoint);
                    if (atom.Length >= 38) (_first, _isTitleBare) = (DocFile.U16(atom, 32), atom[37] != 0);
                    break;
                case Environment: Levels(record, _usual); break;
                case ExternalObjects: Links(record); break;
                case DrawingGroup: Store(record); break;
                case SlideList when record.Instance == 0: Slides(record, slides); break;
                case SlideList: Places(record, record.Instance == 1 ? _masterPlaces : _notes); break;
                case HeadersFooters when record.Instance == 3: _around = Printed(record); break;
                case HeadersFooters when record.Instance == 4: _aroundNotes = Printed(record); break;
            }
        if (_file.Find(document, MoreInfo) is { } more) Numbers(more, slides);
        _context.Pages(slides.Count);
        var read = new HashSet<int>();
        for (var number = _context.Options.FirstPage; number <= slides.Count && _context.Options.Wants(number); number++)
            if (_file.Object(slides[number - 1].Place) is not { Type: 0x03EE } slide) _context.Warn(WarningKind.Damaged, "A slide is missing from the file.", number);
            // So a file cannot make a long document out of one slide.
            else if (read.Add(slide.At)) Slide(slide, slides[number - 1], number);
            else _context.Warn(WarningKind.LeftOut, "The file lists a slide more than once; it is given only the first time.");
        if (_blocks.Count == 0 && _context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The slides are damaged.");
        return MarkCollector.Collect(new() { Format = DocumentFormat.Ppt, Blocks = _blocks, Pages = _pages, PageCount = slides.Count, Info = _file.Info }, _context);
    }

    private void Slide(in PptFile.Record record, Listed listed, int number)
    {
        uint master = 0, notes = 0;
        int flags = 7, kind = -1;
        var hidden = false;
        if (_file.Find(record, SlideAtom) is { } atom && _file.Bytes(atom) is { Length: >= 22 } about) (kind, master, notes, flags) = (DocFile.I32(about, 0), DocFile.U32(about, 12), DocFile.U32(about, 16), DocFile.U16(about, 20));
        if (_file.Find(record, SlideShow) is { } show) hidden = (DocFile.U16(_file.Bytes(show), 10) & 4) != 0;
        var below = Master(master, 0);
        var sheet = new Sheet { Below = below, Page = number, Number = _first + number - 1, Texts = listed.Texts, Around = _file.Find(record, HeadersFooters) is { } own ? Printed(own) : _around };
        Dress(record, sheet, flags);
        if (_file.Find(record, Drawing) is { } drawing) Draw(drawing, sheet, false);
        // Texts in the list of slides that no shape shows are seen by nobody.
        foreach (var text in sheet.Texts)
            if (!text.IsUsed && !string.IsNullOrWhiteSpace(text.Text))
            {
                _context.Hide(text.Text.ReplaceLineEndings("\n").Replace('\v', '\n'), HiddenReason.Marked, number);
                if (_context.KeepHidden) Body(text, sheet.Blocks, sheet, Look.Unknown, null, BlockRole.Body, null, false, Frame.Place);
            }
        if ((flags & 1) != 0 && !(_isTitleBare && kind == 0)) Foot(sheet);
        List<Block> blocks = [.. sheet.TitleBlocks, .. sheet.Blocks];
        Comments(record, number, blocks);
        if (notes != 0)
            if (!_notes.TryGetValue(notes, out var place) || _file.Object(place) is not { Type: 0x03F0 } page) _context.Warn(WarningKind.Damaged, "The notes of a slide are missing from the file.", number);
            else if (_notesRead.Add(page.At)) Notes(page, number, below, blocks);
            else _context.Warn(WarningKind.LeftOut, "Several slides have the same notes; they are given only the first time.");
        if (hidden)
        {
            _context.Hide(MarkdownWriter.Plain(blocks, new() { PageHeadersAndFooters = true }).Trim(), HiddenReason.Marked, number);
            if (!_context.KeepHidden) blocks.Clear();
        }
        _blocks.AddRange(blocks);
        _pages.Add(new(number) { Name = hidden && !_context.KeepHidden ? null : sheet.Title, Width = _width, Height = _height, Content = blocks.Count == 0 ? PageContent.Empty : PageContent.Text });
    }

    /// <summary>The master of a slide, and under a master for title slides the one of the others.</summary>
    private Sheet? Master(uint id, int depth)
    {
        if (id == 0 || depth > 2) return null;
        if (!_masterPlaces.TryGetValue(id, out var place) || _file.Object(place) is not { Type: 0x03F8 or 0x03EE } record) return null;
        if (_masters.TryGetValue(record.At, out var known)) return known;
        _masters[record.At] = null;
        uint below = 0;
        var flags = 7;
        if (_file.Find(record, SlideAtom) is { } atom && _file.Bytes(atom) is { Length: >= 22 } about) (below, flags) = (DocFile.U32(about, 12), DocFile.U16(about, 20));
        var sheet = new Sheet { Below = record.Type == 0x03EE ? Master(below, depth + 1) : null };
        Dress(record, sheet, flags);
        Levels(record, sheet.Levels);
        if (_file.Find(record, Drawing) is { } drawing) Draw(drawing, sheet, true);
        return _masters[record.At] = sheet;
    }

    /// <summary>Finds the colours of a slide.</summary>
    private void Dress(in PptFile.Record record, Sheet sheet, int flags)
    {
        if ((flags & 2) != 0 && sheet.Below?.Scheme is { } given) sheet.Scheme = given;
        else if (_file.Find(record, ColourScheme, 1) is { Length: >= 32 } scheme)
        {
            sheet.Scheme = new int[8];
            for (var i = 0; i < 8; i++) sheet.Scheme[i] = sheet.Colour(DocFile.U32(_file.Bytes(scheme), i * 4) & 0xFFFFFF | 0xFE000000);
        }
        if ((flags & 4) != 0) sheet.Background = sheet.Below?.Background;
    }

    private void Notes(in PptFile.Record record, int number, Sheet? master, List<Block> to)
    {
        var sheet = new Sheet { Below = master, Page = number, Number = _first + number - 1, IsNotes = true, Background = Look.Unknown, Around = _file.Find(record, HeadersFooters) is { } own ? Printed(own) : _aroundNotes };
        if (_file.Find(record, Drawing) is not { } drawing) return;
        Draw(drawing, sheet, false);
        if (sheet.Around is { } around)
        {
            Print(sheet, 10, (around.Flags & 16) != 0 ? around.Header : null);
            Print(sheet, 7, (around.Flags & 5) == 5 ? around.Date : null);
            Print(sheet, 9, (around.Flags & 32) != 0 ? around.Footer : null);
        }
        // The header, the date and the number of the page are printed on every one.
        foreach (var block in sheet.TitleBlocks.Concat(sheet.Blocks))
            if (block is not Picture { Description: null }) to.Add(block with { Role = block.Role == BlockRole.Body ? BlockRole.SpeakerNotes : block.Role, Bounds = null });
    }

    private void Comments(in PptFile.Record slide, int number, List<Block> to)
    {
        if (_file.Find(slide, Tags) is not { } tags) return;
        foreach (var tag in _file.In(tags))
        {
            if (tag.Type != BinaryTag || _file.Find(tag, CString) is not { Length: 16 } name || Encoding.Unicode.GetString(_file.Bytes(name)) != "___PPT10" || _file.Find(tag, TagData) is not { } data) continue;
            foreach (var comment in _file.In(data))
            {
                if (comment.Type != Comment) continue;
                string? author = null, text = null;
                DateTimeOffset? date = null;
                foreach (var part in _file.In(comment))
                    if (part is { Type: CString, Instance: 0 }) author = _file.Said(part);
                    else if (part is { Type: CString, Instance: 1 }) text = _file.Said(part);
                    else if (part.Type == CommentAtom) date = When(_file.Bytes(part));
                if (string.IsNullOrWhiteSpace(text)) continue;
                _context.Held(300);
                to.Add(new Trace([]) { Role = BlockRole.Comment, Page = number, Remark = new() { Author = Revision.Who(author), Date = date } });
                to.Add(new Paragraph(text) { Role = BlockRole.Comment, Page = number });
            }
        }

        static DateTimeOffset? When(ReadOnlySpan<byte> atom)
        {
            int year = DocFile.U16(atom, 4), month = DocFile.U16(atom, 6), day = DocFile.U16(atom, 10), hour = DocFile.U16(atom, 12), minute = DocFile.U16(atom, 14), second = DocFile.U16(atom, 16);
            return year is >= 1900 and < 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) && hour < 24 && minute < 60 && second < 60
                ? new(year, month, day, hour, minute, second, DocFile.U16(atom, 18) % 1_000, TimeSpan.Zero) : null;
        }
    }

    private void Slides(in PptFile.Record list, List<Listed> to)
    {
        PptText? text = null;
        foreach (var record in _file.In(list))
            if (record.Type == SlidePlace)
            {
                _context.Held(200);
                var body = _file.Bytes(record);
                to.Add(new(DocFile.U32(body, 0), DocFile.U32(body, 12), []));
                text = null;
            }
            else if (record.Type == PptText.Header && to.Count > 0)
            {
                _context.Held(400);
                to[^1].Texts.Add(text = new() { Type = DocFile.I32(_file.Bytes(record), 0) });
            }
            else text?.Take(_file, record, _context);
    }

    private void Places(in PptFile.Record list, Dictionary<uint, uint> to)
    {
        foreach (var record in _file.In(list))
        {
            if (record.Type != SlidePlace) continue;
            _context.Held(40);
            to.TryAdd(DocFile.U32(_file.Bytes(record), 12), DocFile.U32(_file.Bytes(record), 0));
        }
    }

    /// <summary>Reads how the paragraphs of the texts in the list of slides are numbered, which newer versions keep somewhere else (2.4.23.5).</summary>
    private void Numbers(in PptFile.Record info, List<Listed> slides)
    {
        Dictionary<uint, Listed>? byId = null;
        foreach (var tags in _file.In(info))
        {
            if (tags.Type != Tags) continue;
            foreach (var tag in _file.In(tags))
            {
                if (tag.Type != BinaryTag || _file.Find(tag, TagData) is not { } data || _file.Find(data, OutlineNumbers) is not { } all) continue;
                PptText? text = null;
                foreach (var record in _file.In(all))
                    if (record.Type == OutlineNumbersOf)
                    {
                        if (byId is null)
                        {
                            byId = [];
                            foreach (var slide in slides) byId.TryAdd(slide.Id, slide);
                        }
                        text = byId.TryGetValue(DocFile.U32(_file.Bytes(record), 0), out var listed) && record.Instance < listed.Texts.Count ? listed.Texts[record.Instance] : null;
                    }
                    else if (record.Type == PptText.MoreStyles) text?.Number(_file.Bytes(record), _context);
            }
        }
    }

    /// <summary>Reads what the levels of each kind of text are like (2.9.35).</summary>
    private void Levels(in PptFile.Record from, Dictionary<int, Usual[]> to)
    {
        foreach (var record in _file.In(from))
        {
            if (record.Type != LevelStyles) continue;
            _context.Held(100);
            var body = _file.Bytes(record);
            var levels = new Usual[9];
            var at = 2;
            for (var i = 0; i < Math.Min(DocFile.U16(body, 0), 5) && at < body.Length; i++)
            {
                if (record.Instance >= 5) at += 2;
                var hasBullet = PptText.ParagraphLook(body, ref at);
                var look = PptText.LetterLook(body, ref at).Look;
                levels[i] = new(hasBullet, look.Bold, look.Italic);
            }
            to.TryAdd(record.Instance, levels);
        }
    }

    private void Links(in PptFile.Record list)
    {
        foreach (var record in _file.In(list))
        {
            if (record.Type != Link || _file.Find(record, LinkAtom) is not { } atom) continue;
            var target = _file.Find(record, CString, 1) is { } path ? _file.Text(path).Trim('\0') : null;
            var place = _file.Find(record, CString, 3) is { } inside ? _file.Text(inside).Trim('\0') : null;
            _context.Held(64 + 2L * ((target?.Length ?? 0) + (place?.Length ?? 0)));
            if (string.IsNullOrEmpty(target)) continue; // to another slide
            _links.TryAdd(DocFile.U32(_file.Bytes(atom), 0), Skan.Reading.Links.Safe(string.IsNullOrEmpty(place) || target.Contains('#') ? target : target + "#" + place));
        }
    }

    /// <summary>Notes where the pictures of the file lie.</summary>
    private void Store(in PptFile.Record group)
    {
        if (_file.Find(group, 0xF000) is not { } all || _file.Find(all, 0xF001) is not { } store) return;
        foreach (var record in _file.In(store))
        {
            _context.Held(8);
            var body = _file.Bytes(record);
            // An entry for a picture that was taken out has no kind.
            _store.Add(record.Type == 0xF007 && record.Instance != 0 ? DocFile.U32(body, 28) : null);
        }
    }

    private Around Printed(in PptFile.Record record)
    {
        var flags = _file.Find(record, HeadersFootersAtom) is { } atom ? DocFile.U16(_file.Bytes(atom), 2) : 0;
        return new(flags, Said(record, 0), Said(record, 1), Said(record, 2));

        string? Said(in PptFile.Record from, int instance) => _file.Find(from, CString, instance) is { } text && _file.Said(text) is { Length: > 0 } said ? said : null;
    }

    /// <summary>Adds the date, the footer and the number, which old versions do not write on the slide but only say that they are there.</summary>
    private void Foot(Sheet sheet)
    {
        if (sheet.Around is not { } around) return;
        if (sheet.Below?.Places is not { } places) return;
        if (places.Contains(7)) Print(sheet, 7, (around.Flags & 5) == 5 ? around.Date : null);
        if (places.Contains(9)) Print(sheet, 9, (around.Flags & 32) != 0 ? around.Footer : null);
        if (places.Contains(8)) Print(sheet, 8, (around.Flags & 8) != 0 ? ListNumbers.Plain(sheet.Number) : null);
    }

    /// <summary>Adds a text that is printed on every page, unless the page has a shape with it.</summary>
    private void Print(Sheet sheet, int place, string? text)
    {
        if (text is null || !sheet.Places.Add(place)) return;
        _context.Held(200);
        _context.Characters(text.Length);
        sheet.Blocks.Add(new Paragraph(text) { Page = sheet.Page, Role = place == 10 ? BlockRole.PageHeader : BlockRole.PageFooter });
    }
}
