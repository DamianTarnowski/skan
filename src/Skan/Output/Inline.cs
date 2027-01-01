using System.Net;
using System.Text;
using Skan.Reading;

namespace Skan.Output;

/// <summary>Writes a text with its spans.</summary>
internal static class Inline
{
    private const string Raised = "⁰¹²³⁴⁵⁶⁷⁸⁹", Lowered = "₀₁₂₃₄₅₆₇₈₉";
    private const string RaisedLetters = "ᵃᵇᶜᵈᵉᶠᵍʰⁱʲᵏˡᵐⁿᵒᵖqʳˢᵗᵘᵛʷˣʸᶻ"; // there is no raised q

    /// <summary>The text as it stands, with digits that are raised or lowered written as such, and so are the letters after them: art. 479³⁰ᵃ is not art. 47930a.</summary>
    public static void Plain(StringBuilder to, string text, IReadOnlyList<TextSpan> spans)
    {
        var at = 0;
        foreach (var span in spans)
        {
            if (!Fits(span, at, text)) continue;
            to.Append(text, at, span.Start - at);
            var part = text.AsSpan(span.Start, span.Length);
            if (!Digits(to, part, span.Style))
            {
                if (span.Style.HasFlag(TextStyle.Superscript) && char.IsAsciiDigit(part[0])) foreach (var c in part) to.Append(char.IsAsciiDigit(c) ? Raised[c - '0'] : char.IsAsciiLetterLower(c) ? RaisedLetters[c - 'a'] : c);
                else to.Append(part);
            }
            at = span.Start + span.Length;
        }
        to.Append(text, at, text.Length - at);
    }

    /// <summary>A text without the space around it, and its spans moved with it.</summary>
    public static (string Text, IReadOnlyList<TextSpan> Spans) Trimmed(string text, IReadOnlyList<TextSpan> spans)
    {
        var body = text.Trim();
        if (body.Length == text.Length || spans.Count == 0) return (body, spans);
        var from = text.Length - text.AsSpan().TrimStart().Length;
        var moved = new List<TextSpan>();
        var at = 0;
        foreach (var span in spans)
        {
            if (!Fits(span, at, text)) continue;
            at = span.Start + span.Length;
            int start = Math.Max(0, span.Start - from), end = Math.Min(body.Length, at - from);
            if (end > start) moved.Add(span with { Start = start, Length = end - start });
        }
        return (body, moved);
    }

    public static void Markdown(StringBuilder to, string text, IReadOnlyList<TextSpan> spans, bool styles, bool cell = false)
    {
        var at = 0;
        foreach (var span in spans)
        {
            if (!Fits(span, at, text)) continue;
            Escaped(to, text.AsSpan(at, span.Start - at), cell);
            Span(to, text.AsSpan(span.Start, span.Length), span, styles, cell);
            at = span.Start + span.Length;
        }
        Escaped(to, text.AsSpan(at), cell);
    }

    /// <summary>The text as HTML, with the same marks that Markdown gets.</summary>
    public static void Html(StringBuilder to, string text, IReadOnlyList<TextSpan> spans, bool styles)
    {
        var at = 0;
        foreach (var span in spans)
        {
            if (!Fits(span, at, text)) continue;
            Encoded(to, text[at..span.Start]);
            var tags = new List<string>();
            var style = styles ? span.Style : span.Style & (TextStyle.Superscript | TextStyle.Subscript);
            if (styles && Address(span) is { } link)
            {
                to.Append("<a href=\"").Append(WebUtility.HtmlEncode(link)).Append("\">");
                tags.Add("a");
            }
            var part = text.Substring(span.Start, span.Length);
            var isDigits = (style & (TextStyle.Superscript | TextStyle.Subscript)) != 0 && !part.AsSpan().ContainsAnyExceptInRange('0', '9');
            foreach (var (one, tag) in Tags)
                if (style.HasFlag(one) && !(isDigits && one is TextStyle.Superscript or TextStyle.Subscript))
                {
                    to.Append('<').Append(tag).Append('>');
                    tags.Add(tag);
                }
            if (!isDigits || !Digits(to, part, style)) Encoded(to, part);
            for (var i = tags.Count - 1; i >= 0; i--) to.Append("</").Append(tags[i]).Append('>');
            at = span.Start + span.Length;
        }
        Encoded(to, text[at..]);

        static void Encoded(StringBuilder to, string part)
        {
            // Only what HTML needs: WebUtility would write every letter over U+00A0 as a number.
            for (var i = 0; i < part.Length; i++)
                switch (part[i])
                {
                    case '<': to.Append("&lt;"); break;
                    case '>': to.Append("&gt;"); break;
                    case '&': to.Append("&amp;"); break;
                    case '\n': to.Append("<br>"); break;
                    case '\r' when i + 1 < part.Length && part[i + 1] == '\n': break;
                    case '\r': to.Append("<br>"); break;
                    case var c: to.Append(c); break;
                }
        }
    }

    private static readonly (TextStyle Style, string Tag)[] Tags =
        [(TextStyle.Bold, "b"), (TextStyle.Italic, "i"), (TextStyle.Strikethrough, "s"), (TextStyle.Code, "code"), (TextStyle.Superscript, "sup"), (TextStyle.Subscript, "sub")];

    /// <summary>The address, when it leads to a place in the document or to where <see cref="Links.Safe"/> lets it. Readers look at it as well, but a document may also be put together by a program or come from JSON.</summary>
    private static string? Address(TextSpan span) => span.Link is ['#', ..] here ? here : Links.Safe(span.Link);

    private static bool Fits(TextSpan span, int at, string text) => span.Start >= at && span.Length > 0 && span.Length <= text.Length - span.Start;

    private static void Span(StringBuilder to, ReadOnlySpan<char> text, TextSpan span, bool styles, bool cell)
    {
        // Marks must touch the letters: "** x**" is not bold.
        var body = text.Trim();
        if (body.IsEmpty) { Escaped(to, text, cell); return; }
        var lead = text.IndexOf(body[0]);
        Escaped(to, text[..lead], cell);
        var style = styles ? span.Style : span.Style & (TextStyle.Superscript | TextStyle.Subscript);
        var link = styles ? Address(span) : null;
        if (link is not null) to.Append('[');
        if (style.HasFlag(TextStyle.Code)) Code(to, body, cell);
        else
        {
            var marks = (style.HasFlag(TextStyle.Bold) ? "**" : "") + (style.HasFlag(TextStyle.Italic) ? "*" : "") + (style.HasFlag(TextStyle.Strikethrough) ? "~~" : "");
            to.Append(marks);
            if (!Digits(to, body, style))
            {
                var tag = style.HasFlag(TextStyle.Superscript) ? "sup" : style.HasFlag(TextStyle.Subscript) ? "sub" : null;
                if (tag is not null) to.Append('<').Append(tag).Append('>');
                Escaped(to, body, cell);
                if (tag is not null) to.Append("</").Append(tag).Append('>');
            }
            for (var i = marks.Length - 1; i >= 0; i--) to.Append(marks[i]);
        }
        if (link is not null) to.Append("](").Append(link.Replace("(", "%28").Replace(")", "%29").Replace(" ", "%20").Replace("<", "%3C").Replace("|", "%7C")).Append(')');
        Escaped(to, text[(lead + body.Length)..], cell);
    }

    /// <summary>Code between more ticks than there are together in it, or it would end early and the rest would be read as tags.</summary>
    private static void Code(StringBuilder to, ReadOnlySpan<char> text, bool cell)
    {
        var ticks = LongestRun(text, '`') + 1;
        var apart = text[0] == '`' || text[^1] == '`';
        to.Append('`', ticks);
        if (apart) to.Append(' ');
        foreach (var c in text)
            if (cell && c == '|') to.Append("\\|");
            else to.Append(c is '\n' or '\r' ? ' ' : c);
        if (apart) to.Append(' ');
        to.Append('`', ticks);
    }

    /// <summary>How many of this character stand together, at most.</summary>
    public static int LongestRun(ReadOnlySpan<char> text, char of)
    {
        int longest = 0, run = 0;
        foreach (var c in text) longest = Math.Max(longest, run = c == of ? run + 1 : 0);
        return longest;
    }

    private static bool Digits(StringBuilder to, ReadOnlySpan<char> text, TextStyle style)
    {
        if ((style & (TextStyle.Superscript | TextStyle.Subscript)) == 0 || text.IsEmpty || text.ContainsAnyExceptInRange('0', '9')) return false;
        var digits = style.HasFlag(TextStyle.Superscript) ? Raised : Lowered;
        foreach (var c in text) to.Append(digits[c - '0']);
        return true;
    }

    /// <summary>Text that can neither start a tag of HTML, nor end a cell, nor be a link: where links lead is looked at, and a text must not get around it.</summary>
    private static void Escaped(StringBuilder to, ReadOnlySpan<char> text, bool cell)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            // Looked at from the letter back, because the sign may be the end of the span before, and a return between them is left out.
            if ((i == 0 || text[i - 1] is '<' or '\r') && (char.IsAsciiLetter(c) || c is '/' or '!' or '?') && to.Length > 0 && to[^1] == '<')
            {
                to.Length--;
                to.Append("&lt;").Append(c);
            }
            else if (cell && c == '|') to.Append("\\|");
            else if (c == '(' && to.Length > 0 && to[^1] == ']') to.Append("\\(");
            else if (c == '\n' && cell) to.Append("<br>");
            else if (c == '\n')
            {
                to.Append("  \n");
                if (i + 1 < text.Length && text[i + 1] == '#') to.Append('\\'); // a line of a text is no heading either
            }
            else if (c != '\r') to.Append(c);
        }
    }
}
