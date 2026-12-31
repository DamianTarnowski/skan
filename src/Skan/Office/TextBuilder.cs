using System.Text;

namespace Skan.Office;

/// <summary>Collects the text of a paragraph together with the parts of it that look different.</summary>
internal sealed class TextBuilder
{
    private readonly List<TextSpan> _spans = [];

    public StringBuilder Text { get; } = new();

    public int Length => Text.Length;

    /// <summary>Says how the text from <paramref name="from"/> to the end looks and where it leads.</summary>
    public void Mark(int from, TextStyle style, string? link = null)
    {
        var length = Text.Length - from;
        if (length <= 0 || style == TextStyle.None && link is null) return;
        if (_spans.Count > 0 && _spans[^1] is var last && last.Start + last.Length == from && last.Style == style && last.Link == link) _spans[^1] = last with { Length = last.Length + length };
        else _spans.Add(new(from, length, style) { Link = link });
    }

    public void Append(string text, TextStyle style = TextStyle.None, string? link = null)
    {
        var from = Text.Length;
        Text.Append(text);
        Mark(from, style, link);
    }

    /// <summary>Appends another text with its spans.</summary>
    public void Append(string text, IReadOnlyList<TextSpan> spans)
    {
        var from = Text.Length;
        Text.Append(text);
        foreach (var span in spans) _spans.Add(span with { Start = span.Start + from });
    }

    /// <summary>Gives the text without spaces at its ends, and starts anew.</summary>
    public (string Text, IReadOnlyList<TextSpan> Spans) Take()
    {
        int start = 0, end = Text.Length;
        while (end > start && char.IsWhiteSpace(Text[end - 1])) end--;
        while (start < end && char.IsWhiteSpace(Text[start])) start++;
        var text = end == start ? "" : Text.ToString(start, end - start);
        IReadOnlyList<TextSpan> spans = [];
        if (_spans.Count > 0 && text.Length > 0)
        {
            var kept = new List<TextSpan>(_spans.Count);
            foreach (var span in _spans)
            {
                int from = Math.Max(0, span.Start - start), to = Math.Min(text.Length, span.Start + span.Length - start);
                if (to > from) kept.Add(span with { Start = from, Length = to - from });
            }
            spans = kept;
        }
        Text.Clear();
        _spans.Clear();
        return (text, spans);
    }
}
