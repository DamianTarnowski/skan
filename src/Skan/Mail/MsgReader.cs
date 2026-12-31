using System.Globalization;
using System.Text;
using Skan.Reading;
using Skan.Web;

namespace Skan.Mail;

/// <summary>Reads mails saved by Outlook ([MS-OXMSG], [MS-OXCMSG]), with the mails inside them.</summary>
internal static class MsgReader
{
    private const int MostDepth = 16;
    private static readonly Guid Appointment = new("00062002-0000-0000-c000-000000000046"), Contact = new("00062004-0000-0000-c000-000000000046");

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var file = new CompoundFile(data, context);
        var names = new MsgNames(file, file.Children(file.Root).Find(e => e.IsStorage && e.Name.StartsWith("__nameid", StringComparison.OrdinalIgnoreCase)) ?? file.Root with { Child = 0 }, context);
        return Message(new(file, names, []), file.Root, 32, null, 0, context);
    }

    // Each folder is read once, however many attachments point at it.
    private sealed record Whole(CompoundFile File, MsgNames Names, HashSet<int> Seen);

    private static Document Message(Whole whole, CompoundEntry folder, int header, Encoding? outer, int depth, ReadContext context)
    {
        whole.Seen.Add(folder.Id);
        var message = new MsgProperties(whole.File, folder, header, context);
        var old = message.Old = Old(message) ?? outer ?? message.Old;
        List<string> to = [], copies = [];
        foreach (var child in message.Folders("__recip_version1.0_"))
        {
            if (!whole.Seen.Add(child.Id)) continue;
            var recipient = new MsgProperties(whole.File, child, 8, context) { Old = old };
            if (MailEnvelope.Address(recipient.String(0x3001) ?? recipient.String(0x5FF6), recipient.String(0x39FE) ?? Internet(recipient.String(0x3003))) is not { } address) continue;
            // Those who got the mail without the others knowing it are in no header, so they are not given here either.
            if (recipient.Int(0x0C15) is { } kind && kind != 1) { if (kind == 2) copies.Add(address); } else to.Add(address);
        }

        var attachments = new List<Attachment>();
        var identified = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var child in message.Folders("__attach_version1.0_"))
        {
            if (!whole.Seen.Add(child.Id)) continue;
            var attachment = new MsgProperties(whole.File, child, 8, context) { Old = old };
            if (Read(whole, attachment, old, attachments.Count + 1, depth, context) is not { } read) continue;
            if (attachment.String(0x3712) is { } identifier) identified.TryAdd(identifier.Trim().Trim('<', '>'), attachments.Count);
            attachments.Add(read);
        }

        var blocks = Details(message, whole.Names, context);
        blocks.AddRange(Body(message, context, identifier =>
        {
            if (!identified.TryGetValue(identifier, out var index) || index >= attachments.Count) return default;
            attachments[index] = attachments[index] with { IsInline = true };
            return (attachments[index].ContentType, attachments[index].Data);
        }));
        var mail = new MailInfo
        {
            Subject = message.String(0x0037)?.Trim(),
            From = MailEnvelope.Address(message.String(0x0C1A) ?? message.String(0x0042), message.String(0x5D01) ?? message.String(0x5D02) ?? Internet(message.String(0x0C1F)) ?? Internet(message.String(0x0065))),
            To = to.Count > 0 ? string.Join(", ", to) : message.String(0x0E04)?.Trim(),
            Cc = copies.Count > 0 ? string.Join(", ", copies) : message.String(0x0E03)?.Trim(),
            Date = message.Time(0x0039) ?? message.Time(0x0E06) ?? message.Time(0x3007),
        };
        return new Document { Format = DocumentFormat.Msg, Blocks = blocks, Mail = mail, Attachments = attachments, Info = new() { Title = mail.Subject, Created = mail.Date } };
    }

    private static Attachment? Read(Whole whole, MsgProperties attachment, Encoding old, int number, int depth, ReadContext context)
    {
        var name = FileNames.Clean(attachment.String(0x3707) ?? attachment.String(0x3704) ?? attachment.String(0x3001));
        var type = attachment.String(0x370E)?.Trim();
        var inline = attachment.Is(0x7FFE) || ((attachment.Int(0x3714) ?? 0) & 4) != 0;
        if (attachment.Entry("__substg1.0_3701000D") is { IsStorage: true } inner)
        {
            if (attachment.Int(0x3705) == 6)
            {
                context.Warn(WarningKind.LeftOut, "An object that another program put into the mail was left out.");
                return null;
            }
            if (depth == MostDepth || whole.Seen.Contains(inner.Id))
            {
                context.Warn(WarningKind.LeftOut, "Mails that lie too deep in other mails were left out.");
                return null;
            }
            var document = context.Inside(() => Message(whole, inner, 24, old, depth + 1, context));
            return new(name ?? FileNames.Clean(document.Mail?.Subject) ?? FileNames.For("application/vnd.ms-outlook", number), default) { ContentType = "application/vnd.ms-outlook", Inner = document, IsInline = inline };
        }
        var data = attachment.Binary(0x3701);
        if (data is null && name is null) return null;
        if (data is null) context.Warn(WarningKind.LeftOut, "An attachment is only named in the mail and not kept in it.");
        return new(name ?? FileNames.For(type, number), data ?? []) { ContentType = type, IsInline = inline };
    }

    private static IReadOnlyList<Block> Body(MsgProperties message, ReadContext context, Func<string, (string?, ReadOnlyMemory<byte>)> attached)
    {
        var html = (message.Binary(0x1013) ?? message.OldBytes(0x1013)) is { Length: > 0 } bytes ? HtmlReader.Decode(bytes, PageCharset(message.Int(0x3FDE))) : message.String(0x1013);
        // The index of a conversation has 22 bytes, and five more for every answer.
        var facts = new MailFacts(message.String(0x0037), message.String(0x1042) is not null || message.Binary(0x0071) is { Length: > 22 }, message.String(0x0C1A) ?? message.String(0x0042));
        return Body(html, html is null ? message.Binary(0x1009) : null, message.String(0x1000), facts, context, attached);
    }

    /// <summary>The text of a mail of Outlook: the page, the page packed into RTF, the plain text, or the RTF, whichever comes first and says something.</summary>
    public static IReadOnlyList<Block> Body(string? html, byte[]? packed, string? plain, MailFacts facts, ReadContext context, Func<string, (string?, ReadOnlyMemory<byte>)>? attached)
    {
        var rtf = html is null && packed is { Length: > 0 } ? new RtfText(CompressedRtf.Unpack(packed, context), context) : null;
        var page = (html ?? rtf?.Html()) is { } text ? MailText.ReadPage(text, facts, context, attached) : [];
        if (page.Any(b => b is not Picture)) return page;
        if (rtf is { IsPlain: false, IsHtml: false } && rtf.Blocks() is { Count: > 0 } rich && (plain is null || rich.Exists(b => b is Table)))
        {
            MailParts.Tell(rich, facts, context, []);
            return [.. rich, .. page];
        }
        var blocks = new List<Block>();
        if (plain is not null) blocks.AddRange(MailText.Read(plain, false, false, facts, context));
        blocks.AddRange(page); // pictures without a word of text
        return blocks;
    }

    public static string? PageCharset(int? page) => Charsets.Page(page ?? 0)?.WebName;

    /// <summary>What meetings and contacts say in their properties and not in their text.</summary>
    private static List<Block> Details(MsgProperties message, MsgNames names, ReadContext context)
    {
        var kind = message.String(0x001A) ?? "";
        var lines = new List<string>();
        if (kind.StartsWith("IPM.Appointment", StringComparison.OrdinalIgnoreCase) || kind.StartsWith("IPM.Schedule.Meeting", StringComparison.OrdinalIgnoreCase))
        {
            Add("Start", Moment(message.Time(names[Appointment, 0x820D]) ?? message.Time(0x0060)));
            Add("End", Moment(message.Time(names[Appointment, 0x820E]) ?? message.Time(0x0061)));
            Add("Location", message.String(names[Appointment, 0x8208]));
        }
        else if (kind.StartsWith("IPM.Contact", StringComparison.OrdinalIgnoreCase))
        {
            Add("Name", message.String(0x3001));
            Add("Company", message.String(0x3A16));
            Add("Job title", message.String(0x3A17));
            foreach (var slot in (ReadOnlySpan<uint>)[0x8083, 0x8093, 0x80A3]) Add("E-mail", message.String(names[Contact, slot]));
            Add("Business phone", message.String(0x3A08));
            Add("Home phone", message.String(0x3A09));
            Add("Mobile phone", message.String(0x3A1C));
            Add("Business address", message.String(names[Contact, 0x801B]));
            Add("Home address", message.String(names[Contact, 0x801A]));
        }
        return lines.Count == 0 ? [] : [new Paragraph(string.Join('\n', lines))];

        void Add(string label, string? value)
        {
            if (value is null) return;
            lines.Add($"{label}: {value.Trim().ReplaceLineEndings(", ")}");
            context.Characters(lines[^1].Length);
        }

        static string? Moment(DateTimeOffset? time) => time?.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
    }

    /// <summary>An address people can write to; the inner addresses of Exchange ("/O=…/CN=…") are none.</summary>
    private static string? Internet(string? address) => address?.Contains('@') == true && !address.StartsWith('/') ? address : null;

    /// <summary>The code page of old texts: of the mail, then the one that belongs to its language.</summary>
    private static Encoding? Old(MsgProperties message) =>
        Charsets.Page(message.Int(0x3FFD) ?? 0) ?? Charsets.Page(Language(message.Int(0x3FF1) ?? 0)) ?? (message.Int(0x3FDE) is { } page and not 65001 ? Charsets.Page(page) : null);

    /// <summary>The Windows code page of a language, by its number in Windows.</summary>
    private static int Language(int id) => id <= 0 ? 0 : (id & 0x3FF) switch
    {
        0x15 or 0x05 or 0x1B or 0x0E or 0x18 or 0x24 or 0x1C => 1250,
        0x1A => id is 0x0C1A or 0x1C1A ? 1251 : 1250, // Serbian is written in two ways
        0x19 or 0x22 or 0x23 or 0x02 or 0x2F or 0x3F or 0x40 or 0x44 => 1251,
        0x08 => 1253,
        0x1F or 0x2C or 0x43 => 1254,
        0x0D => 1255,
        0x01 or 0x29 or 0x20 => 1256,
        0x25 or 0x26 or 0x27 => 1257,
        0x2A => 1258,
        0x1E => 874,
        0x11 => 932,
        0x04 => id is 0x0404 or 0x0C04 or 0x1404 ? 950 : 936,
        0x12 => 949,
        _ => 1252,
    };
}
