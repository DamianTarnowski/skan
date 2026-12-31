using System.Text;
using Skan.Reading;

namespace Skan.Web;

/// <summary>Reads web pages.</summary>
internal static class HtmlReader
{
    // Browsers look for the encoding in the first 1024 bytes; pages with long scripts in front have it later.
    private const int Head = 4_096;

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var page = new HtmlPage(context);
        var blocks = page.Read(Decode(data.Span, context.Options.Charset));
        return new Document { Format = DocumentFormat.Html, Blocks = blocks, Info = page.Info };
    }

    /// <summary>The text of a page: what the sender said about its encoding counts before what the page says itself.</summary>
    public static string Decode(ReadOnlySpan<byte> page, string? charset)
    {
        var declared = Charsets.Get(charset) is not null ? charset : Declared(page[..Math.Min(page.Length, Head)]);
        if (Charsets.Get(declared) is { CodePage: 1200 or 1201 } && page.IndexOf("<"u8) is >= 0 and < 3 && page.Length > 1 && page[0] != 0 && page[1] != 0 && !page.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) && !page.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) declared = "utf-8"; // it could not have said so in UTF-16
        return Charsets.Decode(page, declared);
    }

    private static string? Declared(ReadOnlySpan<byte> head)
    {
        for (var rest = head; At(rest) is >= 0 and var at;)
        {
            var tag = head[..(head.Length - rest.Length + at)].LastIndexOf((byte)'<');
            rest = rest[(at + 7)..];
            var value = rest.TrimStart(" \t\r\n"u8);
            if (value.IsEmpty || value[0] != '=' || tag < 0 || head.Length < tag + 5 || !Encoding.Latin1.GetString(head.Slice(tag, 5)).Equals("<meta", StringComparison.OrdinalIgnoreCase)) continue;
            value = value[1..].TrimStart(" \t\r\n\"'"u8);
            var end = value.IndexOfAny("\"' ;/>\t\r\n"u8);
            var name = Encoding.Latin1.GetString(end < 0 ? value : value[..end]);
            if (Charsets.Get(name) is not null) return name;
        }
        if (!head.StartsWith("<?xml"u8) || head.IndexOf("?>"u8) is not (> 0 and var close) || head[..close].IndexOf("encoding"u8) is not (> 0 and var encoding)) return null;
        var parts = Encoding.Latin1.GetString(head[encoding..close]).Split('"', '\'');
        return parts.Length > 1 ? parts[1] : null;

        // The first one, in whatever letters.
        static int At(ReadOnlySpan<byte> rest)
        {
            for (var from = 0; rest[from..].IndexOfAny((byte)'c', (byte)'C') is >= 0 and var next; from++)
                if ((from += next) + 7 <= rest.Length && Ascii.EqualsIgnoreCase(rest.Slice(from, 7), "charset"u8)) return from;
            return -1;
        }
    }
}
