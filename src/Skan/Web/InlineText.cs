using System.Buffers;

namespace Skan.Web;

/// <summary>Collects the text of one block as a browser shows it: white space folded into single spaces, with the parts that look different or lead somewhere.</summary>
internal sealed class InlineText
{
    // What needs a look while copying: white space, and characters that only say where a line may break.
    private static readonly SearchValues<char> Special = SearchValues.Create(" \t\n\r\f\u00A0\u00AD\u200B\u2060\uFEFF\0");

    private char[] _text = new char[256];
    private List<TextSpan> _spans = [];
    private int _length;
    private bool _space;

    public int Length => _length;
    public bool IsEmpty => _length == 0;

    /// <summary>How many times the text was taken: places in it are good until the next time.</summary>
    public int Taken { get; private set; }

    /// <summary>A space, unless there is one already or the text has not begun.</summary>
    public void Space() => _space = true;

    public bool EndsWithLetter => _length > 0 && char.IsLetter(_text[_length - 1]);

    /// <summary>What comes next stands right behind the text.</summary>
    public void NoSpace() => _space = false;

    /// <summary>Takes back what came after a place.</summary>
    public void Cut(int length)
    {
        if (length >= _length) return;
        (_length, _space) = (length, false);
        while (_spans.Count > 0 && _spans[^1].Start >= length) _spans.RemoveAt(_spans.Count - 1);
        if (_spans.Count > 0 && _spans[^1] is var last && last.Start + last.Length > length) _spans[^1] = last with { Length = length - last.Start };
    }

    /// <summary>Puts brackets around the text from a place on, unless it is one word or has them. Gives back how much text there was.</summary>
    public int Bracket(int from)
    {
        var all = _length - from;
        while (from < _length && _text[from] == ' ') from++;
        var length = _length - from;
        int depth = 0, inside = 0;
        var isWord = true;
        for (var i = from; i < _length; i++)
        {
            var c = _text[i];
            isWord &= char.IsLetterOrDigit(c) || c is '.' or ',' or '\'' or '∞';
            if (c == '(') depth++; else if (c == ')') depth--;
            if (depth > 0) inside++;
        }
        if (isWord || depth == 0 && _text[from] == '(' && inside == length - 1) return all;
        Room(2);
        _text.AsSpan(from, length).CopyTo(_text.AsSpan(from + 1));
        _text[from] = '(';
        _text[from + length + 1] = ')';
        _length += 2;
        for (var i = _spans.Count - 1; i >= 0 && _spans[i].Start + _spans[i].Length > from; i--)
        {
            var span = _spans[i];
            var isLast = span.Start + span.Length == from + length;
            _spans[i] = span.Start > from ? span with { Start = span.Start + 1, Length = span.Length + (isLast ? 1 : 0) } : span with { Length = span.Length + (isLast ? 2 : 1) };
        }
        return all;
    }

    /// <summary>Ends the line. Two ends in a row are given back as true: people part paragraphs this way.</summary>
    public bool Line()
    {
        _space = false;
        if (_length == 0) return false;
        if (_text[_length - 1] == '\n') return true;
        Room(1)[0] = '\n';
        _length++;
        return false;
    }

    /// <summary>Adds text with its white space folded.</summary>
    public void Append(ReadOnlySpan<char> text, TextStyle style = TextStyle.None, string? link = null)
    {
        while (!text.IsEmpty)
        {
            var next = text.IndexOfAny(Special);
            if (next < 0) next = text.Length;
            if (next > 0) Add(text[..next], style, link);
            if (next == text.Length) return;
            if (text[next] is not ('\u00AD' or '\u200B' or '\u2060' or '\uFEFF' or '\0')) _space = true;
            text = text[(next + 1)..];
        }
    }

    /// <summary>Adds text whose spaces and line breaks matter.</summary>
    public void Verbatim(ReadOnlySpan<char> text, TextStyle style = TextStyle.None, string? link = null)
    {
        _space = false;
        while (!text.IsEmpty)
        {
            var end = text.IndexOf('\r');
            if (end < 0) end = text.Length;
            if (end > 0) Add(text[..end], style, link);
            if (end == text.Length) return;
            if (end + 1 == text.Length || text[end + 1] != '\n') Add("\n", style, link);
            text = text[(end + 1)..];
        }
    }

    private void Add(ReadOnlySpan<char> word, TextStyle style, string? link)
    {
        var plain = style == TextStyle.None && link is null;
        var last = _spans.Count == 0 ? default : _spans[^1];
        var same = !plain && last.Length > 0 && last.Start + last.Length == _length && last.Style == style && last.Link == link;
        var from = _length;
        var room = Room(word.Length + 1);
        if (_space)
        {
            _space = false;
            if (_length > 0 && _text[_length - 1] != '\n')
            {
                room[0] = ' ';
                room = room[1..];
                _length++;
            }
        }
        word.CopyTo(room);
        if (same) _spans[^1] = last with { Length = _length + word.Length - last.Start };
        else if (!plain) _spans.Add(new(_length, word.Length, style) { Link = link });
        _length += word.Length;
    }

    private Span<char> Room(int count)
    {
        if (_text.Length - _length < count) Array.Resize(ref _text, (int)Math.Min(Array.MaxLength, Math.Max(_text.Length * 2L, _length + (long)count)));
        return _text.AsSpan(_length);
    }

    /// <summary>The text so far, with nothing at its ends, and a fresh start.</summary>
    public (string Text, IReadOnlyList<TextSpan> Spans) Take(bool verbatim = false)
    {
        var text = _text.AsSpan(0, _length);
        text = verbatim ? text.TrimEnd() : text.TrimEnd("\n ");
        IReadOnlyList<TextSpan> spans = [];
        if (_spans.Count > 0)
        {
            while (_spans.Count > 0 && _spans[^1].Start >= text.Length) _spans.RemoveAt(_spans.Count - 1);
            if (_spans.Count > 0 && _spans[^1] is var last && last.Start + last.Length > text.Length) _spans[^1] = last with { Length = text.Length - last.Start };
            if (_spans.Count > 0) (spans, _spans) = (_spans.ToArray(), []);
        }
        var result = text.IsEmpty ? "" : text.ToString();
        (_length, _space) = (0, false);
        Taken++;
        if (_text.Length > 1 << 16) _text = new char[256]; // one long text must not make the next million short ones expensive
        return (result, spans);
    }
}
