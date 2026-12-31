using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Collects the text of a paragraph together with the parts of it that look different.</summary>
internal sealed class TextBuilder
{
    private const int SizeOfMark = 200; // with the text that it may keep

    private readonly List<TextSpan> _spans = [];
    private List<TextMark>? _marks;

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

    /// <summary>Says that the text from <paramref name="from"/> to the end was put in while changes were tracked.</summary>
    public void Changed(ReadContext context, int from, Revision revision)
    {
        if (Text.Length > from) Add(context, new(MarkKind.Change, from, Text.Length - from) { Revision = revision });
    }

    /// <summary>Notes a text that was taken out here while changes were tracked.</summary>
    public void Gone(ReadContext context, Revision revision, ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return;
        // With the end of a paragraph gone, the next one goes on in the same text after a space.
        if (_marks is [.., { Gone: { } before } last] && last.Revision!.Joins(revision) && (last.At == Text.Length || before[^1] == '\n' && IsBlank(last.At)))
        {
            before.Append(text);
            _marks[^1] = last with { At = Text.Length, Revision = revision };
        }
        else Add(context, new(MarkKind.Change, Text.Length) { Revision = revision, Gone = new StringBuilder().Append(text) });
    }

    /// <summary>Notes that the text a comment is about begins or ends here.</summary>
    public void Comment(ReadContext context, MarkKind kind, string id) => Add(context, new(kind, Text.Length) { Comment = id });

    private void Add(ReadContext context, in TextMark mark)
    {
        if (mark.Length > 0 && _marks is [.., { Length: > 0 } last] && last.At + last.Length == mark.At && last.Revision!.Joins(mark.Revision!))
        {
            _marks[^1] = last with { Length = last.Length + mark.Length, Revision = mark.Revision };
            return;
        }
        context.Held(SizeOfMark);
        (_marks ??= []).Add(mark);
    }

    /// <summary>Appends the marks of a text that was appended at <paramref name="from"/>, or of a paragraph of which nothing else is left.</summary>
    public void Append(ReadContext context, int from, IReadOnlyList<TextMark> marks, char between = '\0')
    {
        foreach (var mark in marks)
        {
            var at = from + mark.At;
            if (mark.Gone is { } gone && _marks is [.., { Gone: { } before } last] && last.At == at && last.Revision!.Joins(mark.Revision!))
            {
                if (between != '\0') before.Append(between);
                before.Append(gone);
                _marks[^1] = last with { Revision = mark.Revision };
            }
            else Add(context, mark with { At = at });
            between = '\0';
        }
    }

    /// <summary>Marks for a text that is only a part of another now, or has something in front of it.</summary>
    public static IReadOnlyList<TextMark> Moved(IReadOnlyList<TextMark> marks, int by) => marks.Count == 0 ? marks : [.. marks.Select(m => m with { At = m.At + by })];

    /// <summary>Whether nothing but white space stands from a place on. The signs are copied out in pieces, because a StringBuilder asked for one after another goes through all it has each time.</summary>
    public bool IsBlank(int from)
    {
        if (from < Text.Length && !char.IsWhiteSpace(Text[from])) return false;
        Span<char> piece = stackalloc char[1024];
        for (; from < Text.Length; from += piece.Length)
        {
            piece = piece[..Math.Min(piece.Length, Text.Length - from)];
            Text.CopyTo(from, piece, piece.Length);
            if (!piece.IsWhiteSpace()) return false;
        }
        return true;
    }

    /// <summary>Appends another text with its spans.</summary>
    public void Append(string text, IReadOnlyList<TextSpan> spans)
    {
        var from = Text.Length;
        Text.Append(text);
        foreach (var span in spans) _spans.Add(span with { Start = span.Start + from });
    }

    /// <summary>Appends another text with its spans and its marks.</summary>
    public void Append(string text, IReadOnlyList<TextSpan> spans, IReadOnlyList<TextMark> marks, ReadContext context, char between = '\0')
    {
        Append(context, Text.Length, marks, between);
        Append(text, spans);
    }

    /// <summary>Gives the text without spaces at its ends, and starts anew.</summary>
    public (string Text, IReadOnlyList<TextSpan> Spans) Take() => Take(out _);

    /// <param name="start">How many spaces were taken off the front.</param>
    public (string Text, IReadOnlyList<TextSpan> Spans) Take(out int start) => Take(out start, out _);

    /// <param name="start">How many spaces were taken off the front.</param>
    /// <param name="marks">What was noted about places in the text.</param>
    public (string Text, IReadOnlyList<TextSpan> Spans) Take(out int start, out IReadOnlyList<TextMark> marks)
    {
        var text = Text.ToString();
        int end = text.Length;
        for (start = 0; end > start && char.IsWhiteSpace(text[end - 1]);) end--;
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        text = text[start..end];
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
        marks = [];
        if (_marks is { Count: > 0 })
        {
            var kept = new List<TextMark>(_marks.Count);
            foreach (var mark in _marks)
            {
                int from = Math.Clamp(mark.At - start, 0, text.Length), to = Math.Clamp(mark.At + mark.Length - start, 0, text.Length);
                if (mark.Length == 0 || to > from) kept.Add(mark with { At = from, Length = to - from });
            }
            marks = kept;
            _marks = null;
        }
        Text.Clear();
        _spans.Clear();
        return (text, spans);
    }
}
