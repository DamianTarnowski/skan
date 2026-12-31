using System.Text;
using Skan.Reading;
using Skan.Web;

namespace Skan.Mail;

/// <summary>
/// The plain text of a mail as paragraphs. What is quoted from earlier mails keeps its <c>&gt;</c> marks and never shares a paragraph with what is new.
/// </summary>
internal static class MailText
{
    /// <param name="text">The text.</param>
    /// <param name="flowed">Whether a space at the end of a line means that the paragraph goes on (RFC 3676).</param>
    /// <param name="deleteSpace">Whether that space is not a part of the text.</param>
    /// <param name="facts">What the headers of the mail say.</param>
    /// <param name="context">Limits.</param>
    public static List<Block> Read(string text, bool flowed, bool deleteSpace, MailFacts facts, ReadContext context)
    {
        var to = new List<Block>();
        var signatures = new HashSet<int>();
        var paragraph = new StringBuilder();
        var rest = text.AsSpan();
        int depth = 0, numbers = 0;
        bool joined = false, own = false, wasQuoted = false, said = false;
        ReadOnlySpan<char> before = default, pending = default;
        while (!rest.IsEmpty || !pending.IsEmpty)
        {
            context.Work();
            var line = pending.IsEmpty ? Line(ref rest) : pending;
            pending = default;
            var quoted = Depth(line, out var from);
            // Mailboxes put the sign in front of "From" at the start of a line.
            if (quoted == 1 && from == 1 && !wasQuoted && line.StartsWith(">From ") && !Peek(rest).StartsWith('>')) (quoted, from) = (0, 0);
            if (quoted == 1 && !wasQuoted && MailWords.EndsAddress(before[^Math.Min(before.Length, MailWords.LongestLine)..], line)) (quoted, from) = (0, 0);
            // ">100 pieces": numbers behind the sign, in lines that nothing says are quoted.
            if (quoted == 1 && numbers == 0 && !wasQuoted && !said) numbers = Numbers(line, rest, context);
            if (numbers > 0) (numbers, quoted, from) = (numbers - 1, 0, 0);
            before = line;
            wasQuoted = quoted > 0;
            var body = line[from..];
            // Yahoo writes its line about the older mail behind the last words of the sender.
            if (quoted == 0 && !flowed && line.Length <= 2_000 && line.TrimEnd() is { Length: > 0 } whole && whole[^1] is ':' or '：' && whole.LastIndexOf("    ") is > 0 and var gap && IsAttribution(whole[(gap + 4)..]) && Opening(whole[(gap + 4)..]))
            {
                pending = whole[(gap + 4)..];
                body = whole[..gap];
            }
            if (flowed && body.StartsWith(' ')) body = body[1..];
            var signature = body is "-- ";
            var goesOn = flowed && !signature && body.EndsWith(' ');
            var shown = goesOn ? deleteSpace ? body[..^1] : body : body.TrimEnd();
            var attribution = IsAttribution(shown);
            var starts = attribution || signature || shown.StartsWith("-----") && shown.EndsWith("-----") || Opening(shown) && IsAttribution(Peek(rest));
            if (shown.IsWhiteSpace() || quoted != depth || own || starts && !(attribution && !Opening(shown) && Opening(paragraph)))
            {
                Flush();
                joined = false;
                if (signature && quoted == 0) signatures.Add(to.Count);
            }
            depth = quoted;
            own = attribution;
            said |= attribution;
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
        MailParts.Tell(to, facts, context, null, signatures);
        return to;

        void Flush()
        {
            if (paragraph.Length == 0) return;
            to.Add(new Paragraph(paragraph.ToString().TrimEnd()));
            paragraph.Clear();
        }
    }

    /// <summary>The page of a mail.</summary>
    public static List<Block> ReadPage(string html, MailFacts facts, ReadContext context, Func<string, (string?, ReadOnlyMemory<byte>)>? attached)
    {
        var page = new HtmlPage(context, mail: true, attached);
        var blocks = page.Read(html);
        MailParts.Tell(blocks, facts, context, page.Parts);
        return blocks;
    }

    private static ReadOnlySpan<char> Line(scoped ref ReadOnlySpan<char> rest)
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

    /// <summary>How many lines from this one on have a number right behind the sign; 0 when one among them has something else there.</summary>
    private static int Numbers(ReadOnlySpan<char> line, ReadOnlySpan<char> rest, ReadContext context)
    {
        for (var count = 0; ; line = Line(ref rest))
        {
            context.Work();
            if (!line.StartsWith('>')) return count;
            if (line is not ['>', >= '0' and <= '9', ..]) return 0;
            count++;
            if (rest.IsEmpty) return count;
        }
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
        if (line.Length is < 10 or > 300 || line[^1] is not (':' or '：')) return false;
        return MailWords.EndsWithWrote(line);
    }

    private static bool Opening(ReadOnlySpan<char> line) => MailWords.Opening(line);

    private static bool Opening(StringBuilder paragraph)
    {
        if (paragraph.Length is 0 or > 300) return false;
        var text = paragraph.ToString();
        return Opening(text) && text.AsSpan().Count('\n') < 2;
    }
}
