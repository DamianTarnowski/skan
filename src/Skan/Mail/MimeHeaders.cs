using System.Text;
using Skan.Reading;

namespace Skan.Mail;

/// <summary>The headers of a mail or of one of its parts, as far as they matter here.</summary>
internal sealed class MimeHeaders
{
    private static readonly string[] Wanted =
    [
        "subject", "from", "to", "cc", "date", "sender", "content-type", "content-disposition", "content-transfer-encoding", "content-id", "content-location", "content-description", "x-mailer", "user-agent", "content-class", "in-reply-to", "references",
    ];

    private const int MostParameters = 200, LongestValue = 1 << 20;

    private readonly StringBuilder?[] _values = new StringBuilder?[Wanted.Length];

    /// <summary>Reads headers and says where the body begins.</summary>
    public static MimeHeaders Read(ReadOnlySpan<byte> part, ReadContext context, out int body)
    {
        var headers = new MimeHeaders();
        body = 0;
        var index = -1;
        var value = new List<byte>();
        while (body < part.Length)
        {
            context.Work();
            var line = part[body..];
            var end = line.IndexOf((byte)'\n');
            if (end < 0) end = line.Length;
            var next = body + Math.Min(end + 1, line.Length);
            line = line[..end].TrimEnd((byte)'\r');
            if (line.IsEmpty)
            {
                body = next;
                break;
            }
            if (line[0] is (byte)' ' or (byte)'\t')
            {
                if (index >= 0 && value.Count < LongestValue) value.AddRange(line[..Math.Min(line.Length, LongestValue - value.Count)]);
                body = next;
                continue;
            }
            headers.Set(index, value);
            index = -1;
            var colon = line.IndexOf((byte)':');
            if (colon <= 0 || line[..colon].TrimEnd((byte)' ').ContainsAnyExceptInRange((byte)'!', (byte)'~'))
            {
                // The line a mailbox puts before a mail is no header, and neither is the start of a text whose empty line was lost.
                if (!line.StartsWith("From "u8) && !line.StartsWith(">From "u8)) break;
                body = next;
                continue;
            }
            index = Find(line[..colon].TrimEnd((byte)' '));
            if (index >= 0 && colon + 1 < line.Length) value.AddRange(line[(colon + 1)..Math.Min(line.Length, colon + LongestValue)]);
            body = next;
        }
        headers.Set(index, value);
        return headers;
    }

    private static int Find(ReadOnlySpan<byte> name)
    {
        if (name.Length is < 2 or > 25) return -1;
        Span<char> letters = stackalloc char[25];
        var length = Encoding.ASCII.GetChars(name, letters);
        for (var i = 0; i < Wanted.Length; i++)
            if (letters[..length].Equals(Wanted[i], StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private void Set(int index, List<byte> value)
    {
        if (index >= 0)
        {
            // Letters outside ASCII are not allowed here and come all the same, in UTF-8 or in the code page of the sender.
            var text = Charsets.Decode(value.ToArray()).Trim();
            if (_values[index] is not { } known) _values[index] = new(text);
            else if (index is 2 or 3 && known.Length < LongestValue) known.Append(", ").Append(text); // two lists of recipients are one
        }
        value.Clear();
    }

    /// <summary>A header as it is written, or null.</summary>
    public string? this[string name] => _values[Array.IndexOf(Wanted, name)]?.ToString();

    /// <summary>A header for people: encoded words read, white space folded.</summary>
    public string? Text(string name) => this[name] is { } raw && Fold(MimeText.Words(raw)) is { Length: > 0 } text ? text : null;

    public static string Fold(string text)
    {
        var to = new Web.InlineText();
        to.Append(text);
        return to.Take().Text;
    }

    /// <summary>The first word of a header in small letters, and what follows it as names and values.</summary>
    public (string Value, Dictionary<string, string> Parameters) Structured(string name)
    {
        var raw = this[name] ?? "";
        var semicolon = raw.IndexOf(';');
        var value = (semicolon < 0 ? raw : raw[..semicolon]).Trim();
        if (value.IndexOf(' ') is > 0 and var space) value = value[..space];
        return (value.Trim('"').ToLowerInvariant(), semicolon < 0 ? new(StringComparer.Ordinal) : Parameters(raw.AsSpan(semicolon + 1)));
    }

    /// <summary>Names and values, with those cut into pieces or written with percent signs (RFC 2231) put together.</summary>
    private static Dictionary<string, string> Parameters(ReadOnlySpan<char> text)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        List<(string Name, int Piece, bool Encoded, string Value)>? pieces = null;
        for (var count = 0; !text.IsEmpty && count < MostParameters; count++)
        {
            text = text.TrimStart("; \t");
            var equals = text.IndexOfAny('=', ';');
            if (equals < 0) break;
            if (text[equals] == ';') { text = text[equals..]; continue; }
            var name = text[..equals].Trim().ToString().ToLowerInvariant();
            text = text[(equals + 1)..].TrimStart();
            var value = Value(ref text);
            var star = name.IndexOf('*');
            if (star < 0) { found.TryAdd(name, value); continue; }
            var rest = name.AsSpan(star + 1);
            var encoded = rest.IsEmpty || rest[^1] == '*';
            var number = rest.TrimEnd('*');
            var piece = 0;
            if (!number.IsEmpty && (number.Length > 4 || !int.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out piece))) continue;
            (pieces ??= []).Add((name[..star], piece, encoded, value));
        }
        if (pieces is null) return found;
        foreach (var whole in pieces.GroupBy(p => p.Name, StringComparer.Ordinal))
        {
            string? charset = null;
            var bytes = new List<byte>();
            foreach (var (_, _, encoded, piece) in whole.OrderBy(p => p.Piece))
            {
                var value = piece.AsSpan();
                if (encoded && charset is null && value.IndexOf('\'') is >= 0 and var first && value[(first + 1)..].IndexOf('\'') is >= 0 and var second)
                {
                    charset = value[..first].ToString();
                    value = value[(first + second + 2)..];
                }
                bytes.AddRange(encoded ? MimeText.FromPercent(value) : Encoding.UTF8.GetBytes(value.ToString()));
            }
            found[whole.Key] = Charsets.Decode(bytes.ToArray(), charset);
        }
        return found;
    }

    private static string Value(ref ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text[0] != '"')
        {
            var end = text.IndexOf(';');
            var bare = (end < 0 ? text : text[..end]).Trim().ToString();
            text = end < 0 ? default : text[end..];
            return bare;
        }
        var value = new StringBuilder();
        var at = 1;
        for (; at < text.Length && text[at] != '"'; at++)
        {
            // A backslash guards a quotation mark; in a path from Windows it is just a backslash.
            if (text[at] == '\\' && at + 1 < text.Length && text[at + 1] is '"' or '\\') at++;
            value.Append(text[at]);
        }
        text = text[Math.Min(text.Length, at + 1)..];
        return value.ToString();
    }
}
