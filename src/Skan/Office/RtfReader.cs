using System.Globalization;
using System.Text;
using Skan.Mail;
using Skan.Pdf;
using Skan.Reading;
using Skan.Web;

namespace Skan.Office;

/// <summary>
/// Reads Rich Text Format (1.9.1). Groups in groups are kept on a stack of our own, so no depth of them can take the stack of the program. A group that begins with a word nobody knows and says that
/// it may be skipped is skipped; all other text stays.
/// </summary>
internal sealed partial class RtfReader
{
    private const int MostGroups = 10_000, LongestCode = 4_096, LongestValue = 100_000;

    /// <summary>What the text of a group is.</summary>
    private enum Kind : byte
    {
        Text,
        /// <summary>Nothing: only the groups inside mean something.</summary>
        Silent,
        /// <summary>A value that is taken when the group ends.</summary>
        Value,
        Fonts, Colours, Styles,
        /// <summary>Bytes of a picture or an object, in hexadecimal digits.</summary>
        Bytes,
    }

    /// <summary>What to do when a group ends.</summary>
    private enum Then : byte
    {
        Nothing, Font, Style, Mark, Code, Note, Header, Comment, Box, Shape, Name, Property, Picture, Object, LevelText, Level, List, Override,
        Authors, Writer, Written, Range, RangeStart, RangeEnd,
        Title, Author, Subject, Remark, Keywords, Producer, Created, Modified,
        Raised, Lowered, Under, Degree, Part, Bracketed, Open, Shut, Between, Sign, Sum,
    }

    private sealed class Field
    {
        public string? Link { get; set; }
        /// <summary>A box of a form: how it is, and how it was at first. 25 is for one nobody touched.</summary>
        public int Now { get; set; } = 25;
        public int First { get; set; }
        /// <summary>Whether the text came from the field itself, so that its result would only repeat it.</summary>
        public bool Said { get; set; }
        public Kind Kind { get; init; }
        public StringBuilder? Value { get; init; }
    }

    /// <summary>A picture, a shape or an object that is being read.</summary>
    private sealed class Drawn
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Type { get; set; }
        public string? Letters { get; set; }
        public MemoryStream? Data { get; set; }
        public int Half { get; set; } = -1;
        public bool Hidden { get; set; }
        public List<Picture> Pictures { get; } = [];
        public bool HasText { get; set; }
    }

    private sealed class Brackets
    {
        public string Open { get; set; } = "(";
        public string Close { get; set; } = ")";
        public string Between { get; set; } = "|";
        public int Parts { get; set; }
    }

    /// <summary>What is said about the changes a text went through.</summary>
    private struct Tracked
    {
        public bool PutIn, MovedIn, MovedOut;
        /// <summary>Who and when: the number of the author and the packed date, for what was put in, taken out and moved.</summary>
        public int PutBy, PutAt, GoneBy, GoneAt, MovedBy, MovedAt;
    }

    private struct Group
    {
        public Kind Kind;
        public Then Then;
        public bool Unknown, Inner, Deleted, Root, Rooted;
        public int Font, Skip;
        public Look Look;
        public Tracked Tracked;
        public RtfParagraph Paragraph;
        public string? Link;
        public RtfStory Story;
        public StringBuilder? Value;
        public Field? Field;
        public Drawn? Drawn;
        public Brackets? Brackets;
    }

    private readonly ReadContext _context;
    private readonly RtfTokens _tokens;
    private readonly RtfHead _head = new();
    private readonly Stack<Group> _groups = new();
    private readonly List<byte> _pending = []; // bytes of letters, decoded together because one letter may take two
    private readonly List<Block> _body = [], _footnotes = [], _endnotes = [], _comments = [], _headers = [], _footers = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly List<Attachment> _attachments = [];
    private readonly RtfStory _main;
    private char[] _letters = new char[256];
    private Group _group;
    private DocumentInfo _info = new();
    private int _left; // characters that only repeat the last Unicode one for old programs
    private int _footnote, _endnote, _usualFont;
    private string? _number; // of the note whose text comes next
    private char _high; // the first half of a letter that takes two
    private bool _drawnTwice;
    private bool _tracks = true; // whether somebody asks for the changes and the comments
    private string[] _authors = [];
    private Revision? _revision; // the last one, for the numbers beside it
    private (ChangeKind, int, int) _revised;
    private string? _writer; // of the comment that comes next
    private Remark? _remark; // the comment that is being read
    private int _remarks;

    // What the entries of the tables in front say, until they end.
    private int? _outline, _below;
    private int _style, _listStart, _listKind, _listId, _override, _year, _month, _day, _hour, _minute;
    private bool _restarts, _legal;
    private string _levelText = "";
    private List<(int Level, int Start)> _starts = [];

    private RtfReader(ReadOnlyMemory<byte> rtf, ReadContext context)
    {
        (_context, _tokens) = (context, new(rtf, context));
        _main = new(context, _head, _body, BlockRole.Body);
        _group = new() { Skip = 1, Story = _main };
    }

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var wrapped = new RtfText(data, context);
        if (wrapped.Html() is { } html)
        {
            // Outlook saves the page of a mail wrapped in RTF.
            var page = new HtmlPage(context, mail: true);
            return new() { Format = DocumentFormat.Rtf, Blocks = page.Read(html), Info = page.Info };
        }
        var reader = new RtfReader(data, context);
        reader.Walk();
        Block[] blocks = [.. reader._headers, .. reader._body, .. reader._footnotes, .. reader._endnotes, .. reader._comments, .. reader._footers];
        if (Array.TrueForAll(blocks, static b => b is Trace) && context.Warnings.Exists(w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The text of the document is damaged.");
        return MarkCollector.Collect(new() { Format = DocumentFormat.Rtf, Blocks = blocks, Info = reader._info, Attachments = reader._attachments }, context);
    }

    /// <summary>The text of a mail, which has no pages and so nothing printed on every one.</summary>
    public static List<Block> OfMail(ReadOnlyMemory<byte> rtf, ReadContext context)
    {
        var reader = new RtfReader(rtf, context) { _tracks = false };
        reader.Walk();
        return [.. reader._body, .. reader._footnotes, .. reader._endnotes];
    }

    private void Walk()
    {
        for (var ended = false; !ended;)
            switch (_tokens.Next())
            {
                case RtfToken.Open:
                    Flush();
                    if (_groups.Count == MostGroups) throw ReadStopped.Damaged("The groups of the formatted text lie too deep in each other.");
                    _groups.Push(_group);
                    (_group.Then, _group.Unknown, _group.Root, _left) = (Then.Nothing, false, _groups.Count == 1, 0);
                    if (_group.Kind == Kind.Fonts) _group.Then = Then.Font;
                    else if (_group.Kind == Kind.Styles)
                    {
                        Value(Then.Style); // its words say how text in it looks, its text is its name
                        (_group.Look, _style, _outline, _below) = (default, 0, null, null);
                    }
                    break;
                case RtfToken.Close:
                    ended = _group.Root;
                    Close();
                    if (ended && _tokens.Rest.IndexOfAnyExcept(" \t\r\n\0}"u8) >= 0) _context.Warn(WarningKind.Damaged, "There is something after the end of the document; it was left out.");
                    break;
                case RtfToken.Text: Text(_tokens.Bytes); break;
                case RtfToken.Byte:
                    if (_left > 0) _left--; else if (_group.Kind is Kind.Text or Kind.Value or Kind.Fonts) _pending.Add(_tokens.Bytes[0]);
                    break;
                case RtfToken.Sign: Sign(_tokens.Sign); break;
                case RtfToken.Word:
                    Word(_tokens.Name, _tokens.Number);
                    // A word that begins a picture or a note and has lost its braces must not take the whole document with it.
                    if (_group.Root && (_group.Kind != Kind.Text || _group.Then != Then.Nothing))
                    {
                        (_group.Kind, _group.Then, _group.Story, _group.Value, _group.Field, _group.Drawn) = (Kind.Text, Then.Nothing, _main, null, null, null);
                        _main.Floating = false;
                    }
                    _group.Unknown = false;
                    break;
                default:
                    if (_groups.Count > 0) _context.Warn(WarningKind.Damaged, "The file breaks off before its end.");
                    while (_groups.Count > 0) Close();
                    ended = true;
                    break;
            }
        Flush();
        _main.Finish(_group.Paragraph);
    }

    private void Close()
    {
        Flush();
        _left = 0;
        var closed = _group;
        if (_groups.Count > 0) _group = _groups.Pop();
        if (closed.Then != Then.Nothing) End(closed);
        else if (closed.Root) _main.Finish(closed.Paragraph); // while the looks of the last paragraph are still known
    }

    private void Text(ReadOnlySpan<byte> bytes)
    {
        if (_left > 0)
        {
            var skipped = Math.Min(_left, bytes.Length);
            _left -= skipped;
            bytes = bytes[skipped..];
        }
        switch (_group.Kind)
        {
            case Kind.Silent or Kind.Styles: return;
            case Kind.Bytes: Digits(bytes); return;
            case Kind.Colours:
                foreach (var b in bytes) if (b == ';') _head.EndColour();
                return;
        }
        if (_pending.Count == 0 && bytes.IndexOfAnyInRange((byte)0x80, (byte)0xFF) < 0 && _head.FontOf(_group.Font).Signs is null)
        {
            Room(bytes.Length);
            Encoding.ASCII.GetChars(bytes, _letters);
            Put(_letters.AsSpan(0, bytes.Length));
        }
        else foreach (var b in bytes) _pending.Add(b);
    }

    private void Room(int count)
    {
        if (_letters.Length < count) _letters = new char[Math.Max(count, _letters.Length * 2)];
    }

    /// <summary>Turns the bytes that wait into letters. It has to happen before anything changes that they depend on.</summary>
    private void Flush()
    {
        if (_pending.Count == 0) return;
        var bytes = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_pending);
        var font = _head.FontOf(_group.Font);
        if (font.Signs is { } name && _group.Kind != Kind.Fonts)
            foreach (var b in bytes) Put(b < ' ' ? ((char)b).ToString() : SignOf(b, name));
        else
        {
            var encoding = font.Encoding ?? _head.Standard;
            Room(encoding.GetMaxCharCount(bytes.Length));
            var length = encoding.GetChars(bytes, _letters);
            Put(_letters.AsSpan(0, length));
        }
        _pending.Clear();
    }

    /// <summary>What a font of signs draws for a number.</summary>
    private string? SignOf(int code, string font)
    {
        code &= 0xFF;
        if (code == ' ') return " ";
        var sign = font.Contains("Symbol", StringComparison.OrdinalIgnoreCase) ? GlyphNames.Symbol[code] : Symbols.Text(code) ?? GlyphNames.Private((char)(0xF000 + code), font);
        if (sign is null && _group.Kind == Kind.Value) return "•"; // in front of an item
        if (sign is null && _group is { Kind: Kind.Text, Deleted: false }) _context.Warn(WarningKind.UnreadableText, "Signs of a font that has no letters are missing from the text.");
        return sign;
    }

    /// <summary>Puts letters where the text of the group goes.</summary>
    private void Put(ReadOnlySpan<char> text)
    {
        if (_high != '\0' && !text.IsEmpty)
        {
            _high = '\0';
            Put("\uFFFD"); // the other half never came
        }
        if (text.IsEmpty) return;
        switch (_group.Kind)
        {
            case Kind.Value when _group.Value is { } value:
                text = text[..Math.Min(text.Length, Math.Max(0, LongestValue - value.Length))];
                _context.Characters(text.Length);
                value.Append(text);
                break;
            case Kind.Fonts: _head.FontName(text); break;
            case Kind.Text when _group.Deleted:
                if (Revised(true) is { } revision) _group.Story.Gone(text, revision);
                else _context.Warn(WarningKind.LeftOut, "Text that was deleted while changes were tracked was left out.");
                break;
            case Kind.Text:
                if (_number is not null) Numbered(ref text);
                _group.Story.Put(text, _group.Look, _group.Link, _group.Paragraph, Revised(false));
                break;
        }
    }

    /// <summary>Who took out the text of the group, or put it in; null when nobody did or nobody asks.</summary>
    private Revision? Revised(bool gone)
    {
        ref var tracked = ref _group.Tracked;
        if (!_tracks || !gone && !tracked.PutIn && !tracked.MovedIn) return null;
        var now = gone ? tracked.MovedOut ? (ChangeKind.MovedFrom, tracked.MovedBy, tracked.MovedAt) : (ChangeKind.Deleted, tracked.GoneBy, tracked.GoneAt)
            : tracked.MovedIn ? (ChangeKind.MovedTo, tracked.MovedBy, tracked.MovedAt) : (ChangeKind.Inserted, tracked.PutBy, tracked.PutAt);
        if (_revision is not null && now == _revised) return _revision;
        _revised = now;
        // The first name in the list stands for an author who is not known.
        return _revision = new(now.Item1, now.Item2 > 0 && now.Item2 < _authors.Length ? Revision.Who(_authors[now.Item2]) : null, Revision.When(now.Item3));
    }

    /// <summary>Puts the number in front of the text of a note, unless the note has said it itself.</summary>
    private void Numbered(ref ReadOnlySpan<char> text)
    {
        if (_group.Story.Role != BlockRole.Footnote) return;
        text = text.TrimStart(' ');
        if (text.IsEmpty) return;
        _group.Story.Number(_number!, true);
        _number = null;
    }

    private void Unicode(int number)
    {
        Flush();
        if (_left > 0) { _left--; return; }
        var letter = (char)(ushort)number;
        _left = _group.Skip;
        if (char.IsLowSurrogate(letter) && _high != '\0')
        {
            ReadOnlySpan<char> both = [_high, letter];
            _high = '\0';
            Put(both);
        }
        else if (char.IsHighSurrogate(letter))
        {
            if (_high != '\0') Put("\uFFFD");
            _high = letter;
        }
        else if (char.IsSurrogate(letter)) Put("\uFFFD");
        else if (letter is >= '\uF020' and <= '\uF0FF' && _group.Kind == Kind.Text | _group.Kind == Kind.Value) Put(_head.FontOf(_group.Font).Signs is { } font ? SignOf(letter, font) : Symbols.Text(letter) ?? letter.ToString());
        else if (letter != 0) Put(new ReadOnlySpan<char>(in letter));
    }

    /// <summary>A character that has a word or a sign of its own.</summary>
    private void Say(string text)
    {
        Flush();
        if (_left > 0) _left--; else Put(text);
    }

    private void Sign(char sign)
    {
        switch (sign)
        {
            case '*': _group.Unknown = true; return;
            case '{' or '}' or '\\':
                if (_left > 0) _left--; else if (_group.Kind is Kind.Text or Kind.Value or Kind.Fonts) _pending.Add((byte)sign);
                return;
            case '~': Say("\u00A0"); return;
            case '_': Say("-"); return;
            case '\r' or '\n': Paragraph(); return;
            case '\t': Say("\t"); return;
        }
    }

    private void Paragraph()
    {
        Flush();
        if (_group.Kind == Kind.Value) Put(" ");
        if (_group.Kind != Kind.Text) return;
        if (_group.Deleted)
        {
            if (Revised(true) is { } revision) _group.Story.Gone("\n", revision);
            _group.Story.Put(" ", _group.Look, null, _group.Paragraph); // with its end gone, the paragraph goes on in the next
        }
        else _group.Story.End(_group.Paragraph);
    }
}
