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

    /// <summary>A space, unless there is one already or the text has not begun.</summary>
    public void Space() => _space = true;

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
        if (_text.Length > 1 << 16) _text = new char[256]; // one long text must not make the next million short ones expensive
        return (result, spans);
    }
}
