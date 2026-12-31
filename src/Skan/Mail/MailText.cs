using System.Text;
using Skan.Reading;

namespace Skan.Mail;

/// <summary>
/// The plain text of a mail as paragraphs. What is quoted from earlier mails keeps its <c>&gt;</c> marks and never shares a paragraph with what is new.
/// </summary>
internal static class MailText
{
    private static readonly string[] Wrote = ["wrote:", "writes:", "pisze:", "napisał:", "napisała:", "napisał(a):", "napisał/a:", "schrieb:", "a écrit :", "a écrit:", "escribió:", "ha scritto:"];
    private static readonly string[] Opens = ["On ", "W dniu ", "Dnia ", "Am ", "Le ", "El ", "Il ", "At "];

    /// <param name="text">The text.</param>
    /// <param name="flowed">Whether a space at the end of a line means that the paragraph goes on (RFC 3676).</param>
    /// <param name="deleteSpace">Whether that space is not a part of the text.</param>
    /// <param name="to">Where the paragraphs go.</param>
    /// <param name="context">Limits.</param>
    public static void Read(string text, bool flowed, bool deleteSpace, List<Block> to, ReadContext context)
    {
        var paragraph = new StringBuilder();
        var rest = text.AsSpan();
        int depth = 0;
        bool joined = false, own = false;
        while (!rest.IsEmpty)
        {
            context.Work();
            var line = Line(ref rest);
            var quoted = Depth(line, out var from);
            var body = line[from..];
            if (flowed && body.StartsWith(' ')) body = body[1..];
            var signature = body is "-- ";
            var goesOn = flowed && !signature && body.EndsWith(' ');
            var shown = goesOn ? deleteSpace ? body[..^1] : body : body.TrimEnd();
            var attribution = IsAttribution(shown);
            var starts = attribution || signature || shown.StartsWith("-----") && shown.EndsWith("-----") || Opening(shown) && IsAttribution(Peek(rest));
            if (shown.IsWhiteSpace() || quoted != depth || own || starts && !(attribution && Opening(paragraph)))
            {
                Flush();
                joined = false;
            }
            depth = quoted;
            own = attribution;
            if (shown.IsWhiteSpace()) continue;
            context.Characters(shown.Length + (joined ? 0 : 1 + 2 * quoted));
            if (!joined)
            {
                if (paragraph.Length > 0) paragraph.Append('\n');
                for (var i = 0; i < quoted; i++) paragraph.Append("> ");
            }
            paragraph.Append(shown);
            joined = goesOn;
        }
        Flush();

        void Flush()
        {
            if (paragraph.Length == 0) return;
            to.Add(new Paragraph(paragraph.ToString().TrimEnd()));
            paragraph.Clear();
        }
    }

    private static ReadOnlySpan<char> Line(ref ReadOnlySpan<char> rest)
    {
        var end = rest.IndexOfAny('\n', '\r');
        var line = end < 0 ? rest : rest[..end];
        if (end < 0) { rest = default; return line; }
        // "=0D" in front of a real end of line gives two of them.
        while (end + 1 < rest.Length && rest[end] == '\r' && rest[end + 1] == '\r') end++;
        rest = rest[(end + (rest[end] == '\r' && end + 1 < rest.Length && rest[end + 1] == '\n' ? 2 : 1))..];
        return line;
    }

    private static ReadOnlySpan<char> Peek(ReadOnlySpan<char> rest)
    {
        var line = rest[..Math.Min(rest.Length, 400)];
        return line.IndexOfAny('\r', '\n') is >= 0 and var end ? line[..end].TrimEnd() : line.TrimEnd();
    }

    /// <summary>How many times the line was quoted, and where its text begins.</summary>
    private static int Depth(ReadOnlySpan<char> line, out int from)
    {
        var depth = 0;
        from = 0;
        for (var i = 0; i < line.Length && depth < 50; i++)
        {
            if (line[i] == '>') (depth, from) = (depth + 1, i + 1);
            else if (line[i] != ' ' || i > from) break;
        }
        if (depth > 0 && from < line.Length && line[from] == ' ') from++;
        return depth;
    }

    /// <summary>"On … Anna wrote:", which stands before a quotation.</summary>
    private static bool IsAttribution(ReadOnlySpan<char> line)
    {
        if (line.Length is < 10 or > 300 || line[^1] != ':') return false;
        foreach (var end in Wrote)
            if (line.EndsWith(end, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool Opening(ReadOnlySpan<char> line)
    {
        foreach (var start in Opens)
            if (line.StartsWith(start)) return true;
        return false;
    }

    private static bool Opening(StringBuilder paragraph)
    {
        if (paragraph.Length is 0 or > 300) return false;
        var text = paragraph.ToString();
        return Opening(text) && !text.Contains('\n');
    }
}
