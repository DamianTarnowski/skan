using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Collects the text of a paragraph and sends what people would not see to <see cref="ReadContext.Hide"/>.</summary>
internal sealed class SeenText(ReadContext context)
{
    private readonly StringBuilder _unseen = new();
    private HiddenReason _reason;

    public TextBuilder Text { get; } = new();

    /// <summary>Decides about the text appended since <paramref name="from"/>: it stays with its style, or goes to what people do not see.</summary>
    public void Judge(int from, in Look look, int? behind, bool hidden, string? link)
    {
        var text = Text.Text;
        if (text.Length == from) return;
        var blank = true;
        for (var i = from; i < text.Length && blank; i++) blank = char.IsWhiteSpace(text[i]);
        if ((hidden ? HiddenReason.Marked : look.Unseen(behind)) is { } why && (why == HiddenReason.Marked || !blank))
        {
            if (_unseen.Length > 0 && _reason != why) Reveal();
            _reason = why;
            _unseen.Append(text, from, text.Length - from);
            if (!context.KeepHidden)
            {
                text.Length = from;
                return;
            }
        }
        else if (!blank) Reveal();
        Text.Mark(from, look.Style, link);
    }

    /// <summary>Ends a stretch of text that people do not see.</summary>
    public void Reveal()
    {
        if (_unseen.Length > 0) context.Hide(_unseen.ToString().Trim(), _reason);
        _unseen.Clear();
    }
}
