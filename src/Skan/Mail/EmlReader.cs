using System.Text;
using Skan.Envelopes;
using Skan.Reading;
using Skan.Web;

namespace Skan.Mail;

/// <summary>Reads a mail as it was sent: RFC 5322 with MIME (RFC 2045–2049).</summary>
internal static class EmlReader
{
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => new EmlParts(context).Read(data);
}

/// <summary>Goes through the parts of one mail and sorts them into its text and its attachments.</summary>
internal sealed class EmlParts(ReadContext context)
{
    private const int MostParts = 10_000, MostDepth = 32;

    /// <summary>The standard allows 70. Looking for one of a million letters could take a million steps at every place of the mail.</summary>
    private const int LongestBoundary = 200;

    /// <summary>A part that people read. A mail often carries its text twice; then the plainer one is in <see cref="Otherwise"/>.</summary>
    private sealed record Shown(string Text, bool Html)
    {
        public bool Flowed { get; init; }
        public bool DeleteSpace { get; init; }
        public List<Shown>? Otherwise { get; set; }
    }

    private readonly List<Attachment> _attachments = [];
    private readonly List<SignatureClaim> _signatures = [];
    private readonly List<Block> _packed = []; // the text in a winmail.dat, for mails that have no other
    private readonly Dictionary<string, int> _identified = new(StringComparer.Ordinal);
    private int _parts;
    private bool _hasText;
    private MailFacts _facts;

    public Document Read(ReadOnlyMemory<byte> data)
    {
        var start = 0;
        while (start < data.Length && data.Span[start] is (byte)'\r' or (byte)'\n' or (byte)' ' or 0xEF or 0xBB or 0xBF) start++;
        data = data[start..];
        var headers = MimeHeaders.Read(data.Span, context, out var body);
        _facts = new(headers.Text("subject"), headers["in-reply-to"] is not null || headers["references"] is not null, MailEnvelope.Addresses(headers["from"] ?? headers["sender"]));
        var shown = Part(headers, data[body..], 0, "text/plain", alternative: false);
        var blocks = new List<Block>();
        foreach (var part in shown) Add(part, blocks);
        if (blocks.Count == 0) blocks.AddRange(_packed);
        var mail = new MailInfo
        {
            Subject = headers.Text("subject"),
            From = MailEnvelope.Addresses(headers["from"] ?? headers["sender"]),
            To = MailEnvelope.Addresses(headers["to"]),
            Cc = MailEnvelope.Addresses(headers["cc"]),
            Date = MailEnvelope.Date(headers["date"]),
        };
        if (blocks.Count == 0 && _attachments.Count == 0 && mail == new MailInfo()) throw ReadStopped.Damaged("There is neither a header nor a text in the mail.");
        return new Document
        {
            Format = DocumentFormat.Eml, Blocks = blocks, Mail = mail, Attachments = _attachments, Signatures = _signatures,
            Info = new() { Title = mail.Subject, Created = mail.Date, Producer = headers.Text("x-mailer") ?? headers.Text("user-agent") },
        };
    }

    private void Add(Shown part, List<Block> blocks)
    {
        if (!part.Html)
        {
            blocks.AddRange(MailText.Read(part.Text, part.Flowed, part.DeleteSpace, _facts, context));
            return;
        }
        var read = MailText.ReadPage(part.Text, _facts, context, Attached);
        // Some programs send an empty page beside the real text.
        if (part.Otherwise is { } otherwise && !read.Any(b => b is not Picture)) foreach (var other in otherwise) Add(other, blocks);
        blocks.AddRange(read);
    }

    private (string? Type, ReadOnlyMemory<byte> Data) Attached(string identifier)
    {
        if (!_identified.TryGetValue(identifier, out var index)) return default;
        var found = _attachments[index];
        if (!found.IsInline) _attachments[index] = found with { IsInline = true };
        return (found.ContentType, found.Data);
    }

    private List<Shown> Part(MimeHeaders headers, ReadOnlyMemory<byte> body, int depth, string otherwise, bool alternative)
    {
        if (++_parts > MostParts) throw TooMany();
        context.Work(1 + body.Length / 256);
        var (type, parameters) = headers.Structured("content-type");
        if (!type.Contains('/')) type = type is "text" or "" ? otherwise : "application/octet-stream";
        if (type.StartsWith("multipart/", StringComparison.Ordinal))
        {
            var boundary = parameters.GetValueOrDefault("boundary") is { Length: > 0 and <= LongestBoundary } named ? Encoding.UTF8.GetBytes("--" + named) : Guess(body.Span);
            if (depth == MostDepth) context.Warn(WarningKind.LeftOut, "Parts of the mail that lie too deep in other parts were left out.");
            else if (boundary.Length > 0) return Multipart(type, body, boundary, depth);
            if (depth == MostDepth) return [];
            type = "text/plain";
        }

        var (disposition, more) = headers.Structured("content-disposition");
        var name = Name(more.GetValueOrDefault("filename") ?? parameters.GetValueOrDefault("name"));
        var readable = type is "text/plain" or "text/html" or "text/xhtml" or "application/xhtml+xml" or "text/enriched" or "text/richtext";
        if (readable && (disposition == "attachment" ? name is null && depth == 0 : name is null || !_hasText && disposition != "inline"))
        {
            _hasText = true;
            return Text(type, parameters, Decoded(headers, body), headers);
        }
        if (type == "text/x-amp-html" && alternative) return []; // the same text once more, for programs that run it
        if (type is "application/pkcs7-mime" or "application/x-pkcs7-mime" && Signed(headers, parameters, body, depth) is { } signed) return signed;
        Attach(headers, type, parameters, disposition, name, body);
        return [];
    }

    private static ReadStopped TooMany() => new(ReadRejection.TooLarge, $"The mail has more than {MostParts} parts.");

    private List<Shown> Multipart(string type, ReadOnlyMemory<byte> body, byte[] boundary, int depth)
    {
        if (type == "multipart/encrypted") context.Warn(WarningKind.LeftOut, "The text of the mail is encrypted.");
        var alternative = type == "multipart/alternative";
        var otherwise = type == "multipart/digest" ? "message/rfc822" : "text/plain";
        var all = new List<Shown>();
        List<Shown>? page = null, plain = null;
        if (Find(body.Span, boundary, 0, out _, out _) < 0) return body.Span.Trim(" \t\r\n"u8).IsEmpty ? [] : Text("text/plain", [], body, new()); // the parts are not there, but something is
        foreach (var part in Split(body, boundary))
        {
            var headers = MimeHeaders.Read(part.Span, context, out var start);
            if (type == "multipart/signed" && headers.Structured("content-type").Value is "application/pkcs7-signature" or "application/x-pkcs7-signature") Claim(Cms.Open(Cms.Plain(Decoded(headers, part[start..]), context), context));
            var before = _hasText;
            var shown = Part(headers, part[start..], depth + 1, otherwise, alternative);
            if (!alternative) { all.AddRange(shown); continue; }
            _hasText = before; // each choice may be the text
            if (shown.Exists(s => s.Html)) page = shown; else if (shown.Count > 0) plain = shown;
        }
        if (!alternative) return all;
        _hasText |= page is not null || plain is not null;
        // The page is what people see in their mail program, and it has the tables.
        if (page is not null) page.Find(s => s.Html)!.Otherwise ??= plain;
        return page ?? plain ?? [];
    }

    private List<Shown> Text(string type, Dictionary<string, string> parameters, ReadOnlyMemory<byte> bytes, MimeHeaders headers)
    {
        var charset = parameters.GetValueOrDefault("charset");
        if (Charsets.Get(charset) is null) charset = context.Options.Charset;
        if (type is "text/enriched" or "text/richtext") return [new(Enriched(Charsets.Decode(bytes.Span, charset)), false)];
        var html = type != "text/plain" || headers["content-type"] is null && bytes.Span.TrimStart(" \t\r\n"u8).StartsWith("<html"u8);
        if (html) return [new(HtmlReader.Decode(bytes.Span, charset), true)];
        var text = Charsets.Decode(bytes.Span, charset);
        if (text.Contains("begin ", StringComparison.Ordinal)) text = WithoutUu(text);
        return [new(text, false) { Flowed = Is("format", "flowed"), DeleteSpace = Is("delsp", "yes") }];

        bool Is(string name, string value) => parameters.TryGetValue(name, out var found) && found.Equals(value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The text of the formatted mails there were before HTML (RFC 1341 and 1896), without its marks.</summary>
    private string Enriched(string text)
    {
        var to = new StringBuilder(text.Length);
        var asWritten = 0;
        for (var rest = text.ReplaceLineEndings("\n").AsSpan(); !rest.IsEmpty;)
        {
            context.Work();
            var next = rest.IndexOfAny('<', '\n');
            to.Append(next < 0 ? rest : rest[..next]);
            if (next < 0) break;
            rest = rest[next..];
            if (rest[0] == '\n')
            {
                // One line break only folds a line; of several, all but one are meant.
                var count = rest.IndexOfAnyExcept('\n');
                if (count < 0) break;
                if (count == 1 && asWritten <= 0) to.Append(' '); else to.Append('\n', asWritten > 0 ? count : count - 1);
                rest = rest[count..];
                continue;
            }
            rest = rest[1..];
            var close = rest[..Math.Min(rest.Length, 61)].IndexOf('>');
            if (rest.StartsWith("<") || close < 0)
            {
                to.Append('<');
                if (rest.StartsWith("<")) rest = rest[1..];
                continue;
            }
            switch (rest[..close].ToString().ToLowerInvariant())
            {
                case "lt": to.Append('<'); break;
                case "nl": to.Append('\n'); break;
                case "paragraph" or "/paragraph" or "np": to.Append("\n\n"); break;
                case "nofill": asWritten++; break;
                case "/nofill": asWritten--; break;
            }
            rest = rest[(close + 1)..];
        }
        return to.ToString();
    }

    /// <summary>Takes out files that old programs wrote straight into the text, between "begin 644 name" and "end".</summary>
    private string WithoutUu(string text)
    {
        var to = new StringBuilder();
        var kept = 0;
        for (var at = 0; text.IndexOf("begin ", at, StringComparison.Ordinal) is >= 0 and var begin; at = begin + 6)
        {
            context.Work();
            if (begin > 0 && text[begin - 1] != '\n') continue;
            var line = text.IndexOf('\n', begin);
            if (line < 0) break;
            var head = text.AsSpan(begin + 6, line - begin - 6).TrimEnd();
            var space = head.IndexOf(' ');
            if (space is not (3 or 4) || head[..space].ContainsAnyExceptInRange('0', '7')) continue;
            var end = text.IndexOf("\nend", line, StringComparison.Ordinal);
            if (end < 0) break;
            if (++_parts > MostParts) throw TooMany();
            _attachments.Add(new(Name(head[(space + 1)..].ToString()) ?? Named("application/octet-stream"), MimeText.FromUu(Encoding.UTF8.GetBytes(text, line + 1, end - line))));
            to.Append(text, kept, begin - kept);
            kept = begin = end + 4;
            begin -= 6;
        }
        return kept == 0 ? text : to.Append(text, kept, text.Length - kept).ToString();
    }

    /// <summary>
    /// The text of a mail that is packed inside its signature (RFC 8551, 3.5.2); null when there is none in it, and it stays an attachment: a signed document that somebody attached, or a mail that is encrypted.
    /// </summary>
    private List<Shown>? Signed(MimeHeaders headers, Dictionary<string, string> parameters, ReadOnlyMemory<byte> body, int depth)
    {
        var data = Cms.Plain(Decoded(headers, body), context);
        if (Cms.KindOf(data.Span) == CmsKind.Signed && Cms.Open(data, context, withContent: true) is { } message)
        {
            if (message.Content is not { } content) return null;
            var inner = MimeHeaders.Read(content, context, out var start);
            if (inner["content-type"] is null) return null;
            if (depth < MostDepth)
            {
                Claim(message);
                return Part(inner, content.AsMemory(start), depth + 1, "text/plain", false);
            }
        }
        context.Warn(WarningKind.LeftOut, parameters.GetValueOrDefault("smime-type")?.StartsWith("signed", StringComparison.OrdinalIgnoreCase) == true ? "The text of the mail is packed inside its signature." : "The text of the mail is encrypted.");
        return null;
    }

    /// <summary>Notes the signatures of a mail. They are over its text and its attachments, and not over what stands above them: who, to whom, when and about what.</summary>
    private void Claim(Cms? message)
    {
        if (message is null) SignedReader.Unreadable(context);
        else _signatures.AddRange(message.Signatures.Select(s => s with { Coverage = SignatureCoverage.PartOfFile }));
    }

    private void Attach(MimeHeaders headers, string type, Dictionary<string, string> parameters, string disposition, string? name, ReadOnlyMemory<byte> body)
    {
        var data = Decoded(headers, body);
        if (data.IsEmpty && name is null) return;
        if (TnefReader.IsTnef(data.Span) && TnefReader.Read(data, _facts, context) is var (blocks, attachments) && (blocks.Count > 0 || attachments.Count > 0))
        {
            // Outlook packs files into winmail.dat, which nobody else can open.
            if ((_parts += attachments.Count) > MostParts) throw TooMany();
            _attachments.AddRange(attachments);
            if (_packed.Count == 0) _packed.AddRange(blocks);
            return;
        }
        if (type is "message/rfc822" or "message/global")
        {
            name ??= Name(MimeHeaders.Read(data.Span, context, out _).Text("subject")) ?? Named(type);
            if (!name.EndsWith(".eml", StringComparison.OrdinalIgnoreCase)) name += ".eml"; // the name decides how it is read later
        }
        if (type == "message/partial") context.Warn(WarningKind.LeftOut, "The mail is a piece of a longer one that was sent in several.");
        if (headers["content-id"] is { } identifier) _identified.TryAdd(identifier.Trim().Trim('<', '>'), _attachments.Count);
        _attachments.Add(new(name ?? Named(type), data) { ContentType = type, Description = headers.Text("content-description"), IsInline = disposition == "inline" });
    }

    private ReadOnlyMemory<byte> Decoded(MimeHeaders headers, ReadOnlyMemory<byte> body)
    {
        context.Unpacked(body.Length);
        return headers["content-transfer-encoding"]?.Trim().TrimEnd(';').ToLowerInvariant() switch
        {
            "base64" => MimeText.FromBase64(body.Span),
            "quoted-printable" => MimeText.FromQuoted(body.Span),
            "x-uuencode" or "uuencode" or "x-uue" => MimeText.FromUu(body.Span),
            _ => body.ToArray(), // a copy, because the memory of the file belongs to the caller
        };
    }

    /// <summary>The parts between the lines of the boundary, which is given with the two hyphens in front of it.</summary>
    private static IEnumerable<ReadOnlyMemory<byte>> Split(ReadOnlyMemory<byte> body, byte[] boundary)
    {
        var at = Find(body.Span, boundary, 0, out var after, out var last);
        while (at >= 0 && !last)
        {
            var from = after;
            at = Find(body.Span, boundary, from, out after, out last);
            var end = at < 0 ? body.Length : at;
            // The end of the line in front of the boundary belongs to the boundary.
            if (at >= 0 && end > from && body.Span[end - 1] == '\n') end--;
            if (at >= 0 && end > from && body.Span[end - 1] == '\r') end--;
            if (end > from) yield return body[from..end];
        }
    }

    private static int Find(ReadOnlySpan<byte> body, ReadOnlySpan<byte> boundary, int from, out int after, out bool last)
    {
        (after, last) = (body.Length, false);
        while (from < body.Length)
        {
            var next = body[from..].IndexOf(boundary);
            if (next < 0) return -1;
            var at = from + next;
            var rest = body[(at + boundary.Length)..];
            var end = rest.IndexOf((byte)'\n');
            from = end < 0 ? body.Length : at + boundary.Length + end + 1; // a boundary stands only at the start of a line
            if (at > 0 && body[at - 1] != '\n') continue;
            last = rest.StartsWith("--"u8);
            // Another boundary may begin with this one.
            if (!last && !(end < 0 ? rest : rest[..end]).Trim(" \t\r"u8).IsEmpty) continue;
            after = from;
            return at;
        }
        return -1;
    }

    /// <summary>The boundary of parts whose header forgot to name it: the first line that begins like one.</summary>
    private static byte[] Guess(ReadOnlySpan<byte> body)
    {
        for (var at = 0; at < body.Length;)
        {
            var rest = body[at..];
            var end = rest.IndexOf((byte)'\n');
            var line = (end < 0 ? rest : rest[..end]).TrimEnd(" \t\r"u8);
            if (line.Length is > 2 and < 200 && line.StartsWith("--"u8)) return line.ToArray();
            if (end < 0) break;
            at += end + 1;
        }
        return [];
    }

    private static string? Name(string? raw) => raw is null ? null : FileNames.Clean(MimeText.Words(raw));

    private string Named(string type) => FileNames.For(type, _attachments.Count + 1);
}
