using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>What an old Office file says about itself ([MS-OLEPS]).</summary>
internal static class PropertySet
{
    private const int Longest = 10_000;

    public static DocumentInfo Info(ReadOnlySpan<byte> data, ReadContext context)
    {
        var info = new DocumentInfo();
        var start = DocFile.U32(data, 44);
        if (start >= data.Length) return info;
        var section = data[(int)start..];
        var count = Math.Min(DocFile.U32(section, 4), (uint)section.Length / 8);
        var page = 1252;
        // The code page may come after the texts written in it.
        for (var i = 0; i < count; i++) if (DocFile.U32(section, 8 + i * 8) == 1 && At(section, i) is { Length: >= 6 } value) page = DocFile.U16(value, 4);
        context.Work(count);
        for (var i = 0; i < count; i++)
        {
            var value = At(section, i);
            info = DocFile.U32(section, 8 + i * 8) switch
            {
                2 => info with { Title = Text(value, page) },
                3 => info with { Subject = Text(value, page) },
                4 => info with { Author = Text(value, page) },
                5 => info with { Keywords = Text(value, page) },
                12 => info with { Created = Time(value) },
                13 => info with { Modified = Time(value) },
                18 => info with { Producer = Text(value, page) },
                _ => info,
            };
        }
        return info;
    }

    private static ReadOnlySpan<byte> At(ReadOnlySpan<byte> section, int index) => DocFile.U32(section, 12 + index * 8) is var at && at < section.Length ? section[(int)at..] : default;

    private static string? Text(ReadOnlySpan<byte> value, int page)
    {
        int type = DocFile.U16(value, 0), length = (int)Math.Min(DocFile.U32(value, 4), Longest);
        if (type is not (30 or 31) || value.Length < 8) return null;
        var bytes = value[8..];
        var encoding = type == 31 || page == 1200 ? Encoding.Unicode : page == 65001 ? Encoding.UTF8 : CodePagesEncodingProvider.Instance.GetEncoding(page) ?? Encoding.Latin1;
        var text = encoding.GetString(bytes[..Math.Min(bytes.Length, type == 31 ? length * 2 : length)]);
        var end = text.IndexOf('\0');
        return (end < 0 ? text : text[..end]).Trim() is { Length: > 0 } said ? said : null;
    }

    private static DateTimeOffset? Time(ReadOnlySpan<byte> value)
    {
        if (DocFile.U16(value, 0) != 64) return null;
        var ticks = (long)DocFile.U32(value, 8) << 32 | DocFile.U32(value, 4);
        // Counted from 1601; some programs write how long the work took, or nothing.
        return ticks is > 0x0100000000000000 and < 0x0300000000000000 ? new DateTimeOffset(DateTime.FromFileTimeUtc(ticks)) : null;
    }
}
