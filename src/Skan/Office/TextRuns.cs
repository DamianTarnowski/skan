using System.Text;
using Skan.Output;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Makes a text out of letters and the places where their font changes.</summary>
internal static class TextRuns
{
    /// <summary>Up to the first change the letters are those of the cell. The parts are only given when one of them says a colour or is too small to read.</summary>
    public static (string Text, IReadOnlyList<TextSpan> Spans, List<TextPart>? Parts) Make(StringBuilder letters, List<(int Place, Look Look)> changes, ReadContext context)
    {
        var text = new TextBuilder();
        var from = 0;
        var look = default(Look);
        List<TextPart>? parts = null;
        var judged = false;
        foreach (var (place, next) in changes)
        {
            context.Work();
            Upto(place);
            look = next;
        }
        Upto(letters.Length);
        var (all, spans) = text.Take(out var begin);
        if (!judged || all.Length == 0) return (all, spans, null);
        return (all, spans, TextPart.Moved(parts!, begin, all.Length));

        void Upto(int place)
        {
            place = Math.Min(place, letters.Length);
            if (place <= from) return;
            var start = text.Length;
            text.Text.Append(letters, from, place - from);
            text.Mark(start, look.Style);
            context.Held(TextPart.SizeWhileRead); // a change of the font has four bytes
            (parts ??= []).Add(new(start, text.Length - start, look));
            judged |= look.Colour is not null || look.Size is <= 2;
            from = place;
        }
    }
}
