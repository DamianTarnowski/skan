using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Web;

/// <summary>
/// Turns a page into blocks in one pass, with only the open elements kept: missing and stray end tags are treated as a browser treats them, tables that only lay out the page are taken apart,
/// and text that a browser would not show is set aside.
/// </summary>
internal sealed partial class HtmlPage
{
    // Browsers stop nesting at the same depth.
    private const int MostOpen = 512;
    private const int LongestItem = 2_000, LongestMenuEntry = 80, LongestBase = 2_048;

    private readonly ReadContext _context;
    private readonly bool _mail, _keep;
    private readonly Func<string, (string? Type, ReadOnlyMemory<byte> Data)>? _attached;
    private HtmlStyleSheet _sheet = new();
    private readonly Element[] _open = new Element[MostOpen + 1];
    private readonly int[] _counts = new int[(int)HtmlTag.Xmp + 1];
    private readonly Stack<List> _lists = new();
    private readonly Stack<Grid> _grids = new();
    private readonly List<Block> _blocks = [];
    private readonly List<Picture> _pictures = [];
    private readonly InlineText _text = new(), _hidden = new();
    private char[] _decoded = new char[256];
    private HiddenReason _hiddenReason;
    private readonly Dictionary<(HtmlTag Tag, uint Name), int> _beyond = []; // elements too deep to be kept, whose ends are still to come
    private int _count;
    private State _state;
    private string? _mark;
    private Uri? _base;

    private struct Element
    {
        public HtmlTag Tag;
        public uint Name;
        public HtmlLook Look;
        public TextStyle Own;
        public HiddenReason? Muted;
        public string? Link;
        public bool Menu, Block, Dead, Leads;
        public int Note, Part; // the number of the first block of a note, and of a part of a mail, plus one
        public MailMark Mark;
        public MathPart Math;
        public bool Stands, Over, Closes; // a part of a formula that needs brackets unless it is one word; one that is drawn over a letter; one that a bracket was opened for
        public string? Between, After; // what stands between the parts of this one, and what closes it
        public int Parts, From, Inner, Last, Taken;
        public State Before;
    }

    /// <summary>What the next text will be: a heading, or the first text of an item of a list.</summary>
    private struct State
    {
        public int Heading, Level, Lists;
        public bool Item;
        public string? Marker;
    }

    private sealed class List
    {
        public bool Ordered;
        public int Next = 1;
        public char Kind = '1';
    }

    /// <param name="context">Limits and findings.</param>
    /// <param name="mail">Whether the page is the text of a mail: mail programs run no scripts.</param>
    /// <param name="attached">Finds a picture that came with the mail by its identifier.</param>
    public HtmlPage(ReadContext context, bool mail = false, Func<string, (string?, ReadOnlyMemory<byte>)>? attached = null) =>
        (_context, _mail, _attached, _keep) = (context, mail, attached, context.KeepHidden);

    public DocumentInfo Info { get; private set; } = new();

    /// <summary>The book the page is a part of.</summary>
    public HtmlBook? Book { get; init; }

    public List<Block> Read(string html)
    {
        if (Book is not null) ReadLinkedStyles(html);
        ReadStyles(html);
        _open[_count++] = new() { Look = HtmlLook.Start(!_sheet.Incomplete), Block = true };
        var tokens = new HtmlTokens(html, _context, Book is not null);
        while (true)
        {
            switch (tokens.Next())
            {
                case HtmlToken.Text: Text(tokens.Span, tokens.IsVerbatim); break;
                case HtmlToken.Open: Start(tokens); break;
                case HtmlToken.Close: End(tokens); break;
                default:
                    while (_count > 1) Pop();
                    Flush();
                    FlushMark();
                    FlushHidden();
                    if (tokens.BrokenOff) _context.Warn(WarningKind.Damaged, "The page breaks off inside a tag or a comment; what follows it is missing.");
                    return _blocks;
            }
        }
    }

    // Rules may stand after the elements they are about, so they are read first.
    private void ReadStyles(string html)
    {
        if (!html.Contains("<style", StringComparison.OrdinalIgnoreCase)) return;
        // By the same rules as the page itself: what stands in a comment, in an attribute, or is written by a script, is no style.
        var tokens = new HtmlTokens(html, _context, Book is not null);
        var scriptless = false; // styles for browsers without scripts
        while (tokens.Next() is not HtmlToken.End and var token)
        {
            if (token == HtmlToken.Text) continue;
            if (tokens.Tag == HtmlTag.Noscript) scriptless = token == HtmlToken.Open;
            if (token != HtmlToken.Open || Book is not null && tokens.SelfClosing) continue; // an element that ends itself holds nothing, least of all the styles after it
            if (tokens.Tag == HtmlTag.Style)
            {
                var elsewhere = IsElsewhere(tokens);
                var css = tokens.RawText();
                if (!elsewhere && !(scriptless && !_mail)) _sheet.Read(css, _context);
            }
            else if (HtmlTags.Traits(tokens.Tag).HasFlag(HtmlTraits.Raw)) tokens.RawText();
        }
    }

    /// <summary>Whether styles are said to be for paper, small screens and the like only.</summary>
    private static bool IsElsewhere(HtmlTokens token) =>
        token.Raw(HtmlAttribute.Media) is { IsEmpty: false } media && !media.Contains("screen", StringComparison.OrdinalIgnoreCase) && !media.Contains("all", StringComparison.OrdinalIgnoreCase);

    private void Text(ReadOnlySpan<char> text, bool isVerbatim)
    {
        if (!isVerbatim && text.Contains('&'))
        {
            if (_decoded.Length < text.Length) _decoded = new char[Math.Max(text.Length, _decoded.Length * 2)];
            text = _decoded.AsSpan(0, HtmlEntities.Decode(text, _decoded));
        }
        ref var top = ref _open[_count - 1];
        if (top.Math != MathPart.None)
        {
            // White space in formulas is for those who write them, and some signs are only heard.
            if (top.Math != MathPart.Words) text = text.Trim(" \t\r\n\f\u2062\u2063\u2064");
            if (text is "\u2061") text = " ";
            if (text.IsEmpty) return;
        }
        var reason = top.Muted ?? top.Look.Hidden;
        if (top.Menu && reason is null && !((_counts[(int)HtmlTag.A] > 0 || _counts[(int)HtmlTag.Button] > 0) && text.Length <= LongestMenuEntry)) reason = HiddenReason.Marked;
        if (reason is { } why)
        {
            Hide(text, why);
            if (!_keep) return;
        }
        else if (!_hidden.IsEmpty && !text.IsWhiteSpace()) FlushHidden();

        var isName = false;
        if (top.Math != MathPart.None)
        {
            if (top.Over) text = Over(text, ref top);
            isName = top.Math == MathPart.Leaf && text.Length > 1 && !text.ContainsAnyExceptInRange('a', 'z');
            if ((_index == _text.Length || isName && _text.EndsWithLetter) && char.IsLetterOrDigit(text[0])) _text.Space(); // x^2 y, not x^2y, and i sin x, not isinx
        }
        var style = _state.Heading > 0 ? top.Look.Text & ~TextStyle.Bold : top.Look.Text;
        if (_counts[(int)HtmlTag.Pre] > 0) _text.Verbatim(_text.IsEmpty ? text.TrimStart("\r\n") : text); // empty lines at the start are not the author's
        else if (top.Look.KeepsLines) Lines(text, style, top.Link, top.Look.KeepsSpaces);
        else _text.Append(text, style, top.Link);
        if (isName) _index = _text.Length;
    }

    /// <summary>Text whose line breaks are shown although it is no <c>pre</c>.</summary>
    private void Lines(ReadOnlySpan<char> text, TextStyle style, string? link, bool spaces)
    {
        while (true)
        {
            var end = text.IndexOf('\n');
            var line = end < 0 ? text : text[..end].TrimEnd('\r');
            if (spaces) _text.Verbatim(line, style, link); else _text.Append(line, style, link);
            if (end < 0) return;
            NewLine();
            text = text[(end + 1)..];
        }
    }

    private void Hide(ReadOnlySpan<char> text, HiddenReason reason)
    {
        if (reason != _hiddenReason) FlushHidden();
        _hiddenReason = reason;
        _hidden.Append(text);
    }

    private void FlushHidden()
    {
        if (_hidden.IsEmpty) return;
        var (text, _) = _hidden.Take();
        _context.Characters(text.Length);
        // Mails fill the space after a preview line with characters that have no shape; they are not a text.
        foreach (var c in text)
            if (char.IsLetterOrDigit(c)) { _context.Hide(text, _hiddenReason, Book?.Page); return; }
    }

    private void NewLine()
    {
        if (_state.Heading > 0) _text.Space();
        else if (_text.Line() && !_state.Item) Flush();
    }

    /// <summary>The edge of a block: what comes next stands on a line of its own.</summary>
    private void Break()
    {
        if (!_hidden.IsEmpty) _hidden.Line();
        if (_text.IsEmpty && _pictures.Count == 0) return;
        if (_state.Heading > 0) _text.Space();
        else if (_state.Item && _text.Length < LongestItem) _text.Line();
        else Flush();
    }

    private void Flush(bool code = false)
    {
        if (!_text.IsEmpty)
        {
            var (text, spans) = _text.Take(code);
            if (code ? !string.IsNullOrWhiteSpace(text) : text.Length > 0) Add(text, spans, code);
        }
        if (_pictures.Count == 0) return;
        _blocks.AddRange(_pictures);
        _pictures.Clear();
    }

    private void Add(string text, IReadOnlyList<TextSpan> spans, bool code)
    {
        _context.Characters(text.Length);
        if (code)
        {
            FlushMark();
            _blocks.Add(new Code(text));
        }
        else if (_state.Heading > 0 && IsMark(text))
        {
            // "§ 2." is a heading, but a bare "2." or "a)" set as one, as on pages with acts of law, is the mark of the text after it.
            if (_mark?.Length > 40) FlushMark();
            _mark = _mark is null ? text : _mark + " " + text;
        }
        else if (_state.Heading > 0)
        {
            FlushMark();
            if (_state is { Item: true, Marker: { } number })
            {
                text = number + " " + text;
                if (spans.Count > 0) spans = [.. spans.Select(s => s with { Start = s.Start + number.Length + 1 })];
            }
            _state.Item = false;
            _blocks.Add(new Heading(text, _state.Heading) { Spans = spans });
        }
        else if (_state.Item || _mark is not null)
        {
            _blocks.Add(new ListItem(text) { Spans = spans, Level = _state.Level, Marker = _state is { Item: true, Marker: { } number } ? number : _mark });
            _state.Item = false;
            _mark = null;
        }
        else _blocks.Add(new Paragraph(text) { Spans = spans });
    }

    /// <summary>A mark after which no text came.</summary>
    private void FlushMark()
    {
        if (_mark is null) return;
        _blocks.Add(new Paragraph(_mark));
        _mark = null;
    }

    private static bool IsMark(string text)
    {
        if (text.Length is < 2 or > 7 || text[^1] is not ('.' or ')')) return false;
        var body = text.AsSpan(text[0] == '(' ? 1 : 0)[..^1];
        var digits = body.IndexOfAnyExceptInRange('0', '9') is >= 0 and var n ? n : body.Length;
        if (digits > 3 || body.Length - digits > 3 || body[digits..].ContainsAnyExceptInRange('a', 'z')) return false;
        return digits > 0 || body.Length > 0 && text[^1] == ')';
    }

    private void End(HtmlTokens token)
    {
        var tag = token.Tag;
        if (tag == HtmlTag.Br) { if (Book is null) NewLine(); return; }
        if (tag is HtmlTag.Html or HtmlTag.Body or HtmlTag.Head) return; // what comes after them still belongs to the page
        var name = tag == HtmlTag.Other ? Hash(token.Span) : 0;
        if (_beyond.TryGetValue((tag, name), out var more))
        {
            // The end of an element that was left out when it began, or made room for another. Without this, too many ends would bring what follows out of an element that hides it.
            if (more > 1) _beyond[(tag, name)] = more - 1; else _beyond.Remove((tag, name));
            return;
        }
        var heading = tag is >= HtmlTag.H1 and <= HtmlTag.H6;
        if (!heading && _counts[(int)tag] == 0)
        {
            if (tag == HtmlTag.P) Break();
            return;
        }
        var traits = HtmlTags.Traits(tag);
        var tabular = tag == HtmlTag.Table || traits.HasFlag(HtmlTraits.Tabular);
        var blocks = false;
        for (var i = _count - 1; i > 0; i--)
        {
            ref var element = ref _open[i];
            if (element.Dead) continue;
            if (element.Tag == tag && element.Name == name || heading && element.Tag is >= HtmlTag.H1 and <= HtmlTag.H6)
            {
                if (blocks && traits.HasFlag(HtmlTraits.Formatting)) Kill(i);
                else while (_count > i) Pop();
                return;
            }
            if (element.Tag == HtmlTag.Table || !tabular && element.Tag is HtmlTag.Td or HtmlTag.Th or HtmlTag.Caption) return;
            blocks |= element.Block;
        }
        _context.Work(_count / 8);
    }

    /// <summary>Ends an element of the look, such as <c>b</c>, although blocks opened inside it go on.</summary>
    private void Kill(int index)
    {
        ref var dead = ref _open[index];
        dead.Dead = true;
        _counts[(int)dead.Tag]--;
        _context.Work((_count - index) / 8);
        for (var i = index; i < _count; i++)
        {
            _open[i].Look.Text &= ~dead.Own;
            if (dead.Link is not null && ReferenceEquals(_open[i].Link, dead.Link)) _open[i].Link = null;
        }
        if (dead.Part == 0) return;
        var (mark, part) = (dead.Mark, dead.Part);
        dead.Part = 0;
        EndMarked(mark, part - 1);
    }

    private void Pop()
    {
        var (note, part, mark) = (_open[_count - 1].Note, _open[_count - 1].Part, _open[_count - 1].Mark);
        PopElement();
        if (part > 0) EndMarked(mark, part - 1);
        if (note == 0) return;
        Flush();
        _context.Work(_blocks.Count - note + 1);
        for (var i = note - 1; i < _blocks.Count; i++) if (_blocks[i].Role != BlockRole.Footnote) _blocks[i] = _blocks[i] with { Role = BlockRole.Footnote };
    }

    private void PopElement()
    {
        ref var element = ref _open[--_count];
        if (element.Dead) return;
        _counts[(int)element.Tag]--;
        if (element.Muted is not null && !_keep) return;
        if (element.Math != MathPart.None) EndPart(element);
        switch (element.Tag)
        {
            case HtmlTag.Pre:
                Flush(code: true);
                break;
            case >= HtmlTag.H1 and <= HtmlTag.H6:
                Flush();
                _state.Heading = element.Before.Heading;
                break;
            case HtmlTag.Li:
                Flush();
                _state = element.Before;
                break;
            case HtmlTag.Ul or HtmlTag.Ol:
                Flush();
                _lists.Pop();
                break;
            case HtmlTag.Td or HtmlTag.Th:
                Flush();
                FlushMark();
                _grids.Peek().EndCell(_blocks.Count);
                _state = element.Before;
                break;
            case HtmlTag.Thead or HtmlTag.Tbody or HtmlTag.Tfoot:
                _grids.Peek().EndGroup(element.Tag == HtmlTag.Thead, _context);
                break;
            case HtmlTag.Caption:
                Flush();
                _grids.Peek().EndCaption(_blocks, _context);
                Forget(_blocks.Count);
                break;
            case HtmlTag.Table:
                Flush();
                FlushMark();
                Finish(_grids.Pop());
                break;
            default:
                if (element.Block) Break();
                break;
        }
    }

    private static uint Hash(ReadOnlySpan<char> name)
    {
        var hash = 2166136261;
        foreach (var c in name) hash = (hash ^ char.ToLowerInvariant(c)) * 16777619;
        return hash | 1;
    }
}
