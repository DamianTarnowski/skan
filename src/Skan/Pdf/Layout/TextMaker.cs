using System.Text;

namespace Skan.Pdf.Layout;

/// <summary>Writes lines into one text, with what is bold or a link kept as spans, and puts words that a line end broke back together.</summary>
internal sealed class TextMaker(IReadOnlySet<string>? words = null)
{
    private const int LongestWord = 64;

    private readonly StringBuilder _text = new();
    private readonly List<TextSpan> _spans = [];
    private (int Start, TextStyle Style, string? Link) _open;

    public bool IsEmpty => _text.Length == 0;

    /// <summary>How long the text is so far.</summary>
    public int Length => _text.Length;

    /// <summary>Where the first word of the last line went.</summary>
    public int LineStart { get; private set; }

    public TextMaker Add(LayoutLine line, TextStyle ignored = 0) => Add(line.Words, ignored);

    public TextMaker Add(IReadOnlyList<LayoutWord> line, TextStyle ignored = 0)
    {
        var isFirst = true;
        for (var i = 0; i < line.Count; i++)
        {
            var word = line[i];
            if (word.Text.Length == 0) continue;
            var style = ((word.IsBold ? TextStyle.Bold : 0) | (word.IsItalic ? TextStyle.Italic : 0) | word.Script) & ~ignored;
            var needsSpace = _text.Length > 0 && !word.IsJoined && (i > 0 ? !AreChinese(_text[^1], word.Text[0]) : !Continue(word.Text));
            if (style != _open.Style || word.Link != _open.Link)
            {
                Close();
                if (needsSpace) _text.Append(' ');
                _open = (_text.Length, style, word.Link);
            }
            else if (needsSpace) _text.Append(' ');
            if (isFirst) (LineStart, isFirst) = (_text.Length, false);
            _text.Append(word.Text);
        }
        return this;
    }

    /// <summary>Decides how a new line goes on; true when no space is needed. A hyphen that only marks the end of the line is taken away.</summary>
    private bool Continue(string next)
    {
        var last = _text[^1];
        if (AreChinese(last, next[0])) return true;
        if (last == '\u00AD')
        {
            Shorten();
            return true;
        }
        if (last is '-' && _text.Length > 1 && char.IsAsciiDigit(_text[^2]) && char.IsAsciiDigit(next[0])) return true; // "2026-04-" and "05", a date in a narrow column
        if (last is not ('-' or '\u2010') || _text.Length < 2 || !char.IsLetter(_text[^2])) return last is '\u2013' or '/' && _text.Length > 1 && !char.IsWhiteSpace(_text[^2]);
        if (!char.IsLower(next[0])) return true; // "Bielsko-" and "Biała"
        // "well-" and "known" keep the hyphen when the document writes the word with it elsewhere.
        if (words is not null)
        {
            var from = _text.Length - 1;
            while (from > 0 && _text.Length - from < LongestWord && !char.IsWhiteSpace(_text[from - 1])) from--;
            var first = _text.ToString(from, _text.Length - from);
            var end = next.Length;
            while (end > 0 && !char.IsLetterOrDigit(next[end - 1])) end--;
            var whole = first + next[..end];
            if (words.Contains(whole) && !words.Contains(whole.Remove(first.Length - 1, 1))) return true;
        }
        Shorten();
        return true;

        void Shorten()
        {
            _text.Length--;
            if (_open.Start > _text.Length) _open.Start = _text.Length;
        }
    }

    /// <summary>Chinese and Japanese are written without spaces.</summary>
    private static bool AreChinese(char a, char b) => IsChinese(a) && IsChinese(b);
    private static bool IsChinese(char c) => c is >= '\u3000' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF' or >= '\uD840' and <= '\uDBFF';

    private void Close()
    {
        if ((_open.Style != 0 || _open.Link is not null) && _text.Length > _open.Start) _spans.Add(new(_open.Start, _text.Length - _open.Start, _open.Style) { Link = _open.Link });
        _open = (_text.Length, 0, null);
    }

    public (string Text, IReadOnlyList<TextSpan> Spans) Done()
    {
        Close();
        return (_text.ToString(), _spans.Count == 0 ? [] : [.. _spans]);
    }
}
