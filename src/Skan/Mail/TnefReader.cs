using System.Buffers.Binary;
using System.Text;
using Skan.Reading;
using Skan.Web;

namespace Skan.Mail;

/// <summary>Opens winmail.dat, into which Outlook sometimes packs the text and the files of a mail ([MS-OXTNEF]).</summary>
internal static class TnefReader
{
    private const int MostDepth = 8;
    private const uint NewAttachment = 0x00069002, FileTitle = 0x00018010, FileData = 0x0006800F, FileProperties = 0x00069005, PlainText = 0x0002800C, Properties = 0x00069003, CodePage = 0x00069007;

    public static bool IsTnef(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0x78, 0x9F, 0x3E, 0x22]);

    public static (IReadOnlyList<Block> Blocks, List<Attachment> Attachments) Read(ReadOnlyMemory<byte> data, MailFacts facts, ReadContext context) => Read(data, facts, context, 0);

    /// <summary>What is known of a file until the next one begins.</summary>
    private sealed class File
    {
        public string? Title, Name, Type;
        public ReadOnlyMemory<byte> Data;
        public bool IsMail;
    }

    private static (IReadOnlyList<Block>, List<Attachment>) Read(ReadOnlyMemory<byte> data, MailFacts facts, ReadContext context, int depth)
    {
        var old = Charsets.Page(1252)!;
        var attachments = new List<Attachment>();
        File? file = null;
        string? plain = null, page = null;
        byte[]? rtf = null;
        // Level, name, length, contents and a sum over them.
        for (var at = 6; at + 9 <= data.Length;)
        {
            context.Work();
            var name = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(at + 1)..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(at + 5)..]);
            if (data.Span[at] is not (1 or 2) || length > data.Length - at - 9)
            {
                // Zeros or leftovers after the end do no harm.
                if (data.Span[at] is 1 or 2) context.Warn(WarningKind.Damaged, "The winmail.dat of the mail is broken off.");
                break;
            }
            var value = data.Slice(at + 9, (int)length);
            at += 9 + (int)length + 2;
            switch (name)
            {
                case CodePage when length >= 4: old = Charsets.Page(BinaryPrimitives.ReadInt32LittleEndian(value.Span)) ?? old; break;
                case PlainText: plain ??= Old(value.Span); break;
                case NewAttachment: Finish(); file = new(); break;
                case FileTitle: (file ??= new()).Title = Old(value.Span); break;
                case FileData: (file ??= new()).Data = value; break;
                case FileProperties:
                    file ??= new();
                    foreach (var (id, type, body) in Each(value, context))
                        switch (id)
                        {
                            case 0x3707: file.Name = Text(type, body.Span) ?? file.Name; break;
                            case 0x3704 or 0x3001: file.Name ??= Text(type, body.Span); break;
                            case 0x370E: file.Type = Text(type, body.Span); break;
                            // An object begins with the number of its interface.
                            case 0x3701 when type == 0x0D && body.Length > 16: (file.Data, file.IsMail) = (body[16..], IsTnef(body.Span[16..])); break;
                            case 0x3701 when type == 0x0102: file.Data = body; break;
                        }
                    break;
                case Properties:
                    ReadOnlyMemory<byte> html = default;
                    int? charset = null;
                    foreach (var (id, type, body) in Each(value, context))
                        switch (id)
                        {
                            case 0x1000: plain = Text(type, body.Span) ?? plain; break;
                            case 0x1009: rtf = body.ToArray(); break;
                            case 0x1013: html = body; break;
                            case 0x3FDE when type == 3: charset = BinaryPrimitives.ReadInt32LittleEndian(body.Span); break;
                        }
                    if (!html.IsEmpty) page = HtmlReader.Decode(html.Span, MsgReader.PageCharset(charset));
                    break;
            }
        }
        Finish();
        return (MsgReader.Body(page, rtf, plain, facts, context, null), attachments);

        void Finish()
        {
            if (file is not { } found) return;
            file = null;
            var name = FileNames.Clean(found.Name ?? found.Title);
            if (found.Data.IsEmpty && name is null) return;
            context.Unpacked(found.Data.Length);
            if (!found.IsMail)
            {
                attachments.Add(new(name ?? FileNames.For(found.Type, attachments.Count + 1), found.Data.ToArray()) { ContentType = found.Type });
                return;
            }
            if (depth == MostDepth)
            {
                context.Warn(WarningKind.LeftOut, "Mails that lie too deep in other mails were left out.");
                return;
            }
            var (blocks, inner) = Read(found.Data, new(name, false), context, depth + 1);
            attachments.Add(new(name ?? FileNames.For("application/ms-tnef", attachments.Count + 1), found.Data.ToArray()) { ContentType = "application/ms-tnef", Inner = new Document { Format = DocumentFormat.Eml, Blocks = blocks, Attachments = inner, Mail = new() { Subject = name } } });
        }

        string? Old(ReadOnlySpan<byte> text) => Said(old.GetString(text));
        string? Text(int type, ReadOnlySpan<byte> text) => type == 0x1F ? Said(Encoding.Unicode.GetString(text[..(text.Length & ~1)])) : type == 0x1E ? Old(text) : null;
        static string? Said(string text) => text.TrimEnd('\0') is var said && string.IsNullOrWhiteSpace(said) ? null : said;
    }

    /// <summary>The properties in a list, those with several values with the first of them. The list ends where it stops making sense.</summary>
    private static List<(int Id, int Type, ReadOnlyMemory<byte> Value)> Each(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var found = new List<(int, int, ReadOnlyMemory<byte>)>();
        var at = 4L;
        for (var left = data.Length < 4 ? 0 : U32(0); left > 0; left--)
        {
            context.Work();
            if (at + 4 > data.Length) break;
            int type = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(int)at..]), id = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[(int)(at + 2)..]);
            at += 4;
            if (id >= 0x8000)
            {
                // A property that some program named: the set, then a number or a word.
                if (at + 24 > data.Length) break;
                at += U32(at + 16) == 0 ? 24 : 24 + Padded(U32(at + 20));
            }
            var single = type & 0x0FFF;
            var size = single switch { 1 => 0, 2 or 3 or 4 or 0x0A or 0x0B => 4, 5 or 6 or 7 or 0x14 or 0x40 => 8, 0x48 => 16, _ => -1 };
            var count = 1u;
            if (size < 0 || (type & 0x1000) != 0)
            {
                if (at + 4 > data.Length) break;
                count = U32(at);
                at += 4;
            }
            for (var i = 0u; i < count; i++)
            {
                context.Work();
                long length = size;
                if (size < 0)
                {
                    if (at + 4 > data.Length) return found;
                    length = U32(at);
                    at += 4;
                }
                if (at + length > data.Length) return found;
                if (i == 0) found.Add((id, single, data.Slice((int)at, (int)length)));
                at += Padded(length);
            }
        }
        return found;

        uint U32(long place) => BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(int)place..]);
        static long Padded(long length) => (length + 3) & ~3L;
    }
}
