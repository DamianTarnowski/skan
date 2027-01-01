using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Skan.Reading;

/// <summary>
/// Turns bytes into text. The code pages come from the framework, asked for directly, because registering them would change the whole program Skan runs in.
/// </summary>
internal static class Charsets
{
    private static readonly Encoding BigEndianUtf32 = new UTF32Encoding(bigEndian: true, byteOrderMark: true);

    /// <summary>The encoding of a label, read the way browsers do ("iso-8859-1" means windows-1252); null when it is unknown.</summary>
    public static Encoding? Get(string? label)
    {
        if (label is null) return null;
        var name = label.Trim(' ', '\t', '\r', '\n', '"', '\'').ToLowerInvariant();
        if (name.Length is 0 or > 40) return null;
        switch (name)
        {
            case "utf-8" or "utf8" or "unicode-1-1-utf-8" or "x-unicode20utf8": return Encoding.UTF8;
            case "utf-16" or "utf-16le" or "unicode" or "ucs-2" or "iso-10646-ucs-2": return Encoding.Unicode;
            case "utf-16be": return Encoding.BigEndianUnicode;
            case "utf-32" or "utf-32le": return Encoding.UTF32;
            case "us-ascii" or "ascii" or "ansi_x3.4-1968" or "iso-8859-1" or "iso8859-1" or "iso_8859-1" or "latin1" or "l1" or "x-ansi" or "8bit" or "iso-8859-1-windows-3.1-latin-1": return Page(1252);
            case "iso-8859-9" or "iso8859-9" or "latin5": return Page(1254);
            case "iso-8859-11" or "tis-620": return Page(874);
            case "iso-8859-8-i" or "iso-8859-8-e": return Page(28598);
            case "gb2312" or "gbk" or "x-gbk" or "gb_2312-80" or "euc-cn" or "x-euc-cn": return Page(936);
            case "ks_c_5601-1987" or "ks_c_5601" or "euc-kr" or "ksc5601": return Page(949);
            case "shift_jis" or "shift-jis" or "sjis" or "x-sjis" or "ms_kanji": return Page(932);
            case "big5" or "big5-hkscs" or "x-x-big5": return Page(950);
            case "koi8-r" or "koi8": return Page(20866);
            case "macintosh" or "x-mac-roman": return Page(10000);
        }
        if (CodePagesEncodingProvider.Instance.GetEncoding(name) is { } known) return known;
        // "cp1250", "win-1250", "windows1250", "iso8859-2", "iso 8859-2": the number is what counts.
        var digits = name.AsSpan().IndexOfAnyInRange('0', '9');
        if (digits < 0) return null;
        var number = name.AsSpan(digits);
        if (number.StartsWith("8859") && int.TryParse(number[4..].TrimStart("-_"), NumberStyles.None, CultureInfo.InvariantCulture, out var part) && part is > 0 and < 16) return Page(part == 1 ? 1252 : 28590 + part);
        return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var page) ? Page(page) : null;
    }

    /// <summary>The encoding of a Windows code page; null when it is unknown.</summary>
    public static Encoding? Page(int page) => page switch
    {
        65001 => Encoding.UTF8,
        1200 => Encoding.Unicode,
        1201 => Encoding.BigEndianUnicode,
        20127 or 28591 => CodePagesEncodingProvider.Instance.GetEncoding(1252),
        > 0 and < 65536 => CodePagesEncodingProvider.Instance.GetEncoding(page),
        _ => null,
    };

    /// <summary>
    /// The encoding of a text and how many bytes of it are its mark: a byte order mark, then what is declared, then UTF-8, and when the bytes are no UTF-8, the likeliest code page.
    /// </summary>
    public static (Encoding Encoding, int Mark) Recognise(ReadOnlySpan<byte> bytes, string? declared)
    {
        if (Marked(bytes) is { Mark: > 0 } marked) return marked;
        var encoding = Get(declared);
        // ASCII and UTF-8 are often declared out of habit; when the bytes say otherwise, the bytes are right.
        var habit = encoding is null || encoding.CodePage == 65001 || declared!.Contains("ascii", StringComparison.OrdinalIgnoreCase);
        if (!habit) return (encoding!, 0);
        if (Utf8.IsValid(bytes)) return (bytes.IndexOf("\x1B$"u8) >= 0 && Page(50220) is { } japanese ? japanese : Encoding.UTF8, 0);
        return (Guess(bytes[..Math.Min(bytes.Length, 1 << 20)]), 0);
    }

    /// <summary>The encoding that a byte order mark names, and how long the mark is: 0 when there is none.</summary>
    public static (Encoding Encoding, int Mark) Marked(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) return (Encoding.UTF8, 3);
        // The mark of UTF-32 begins with that of UTF-16, so it is looked for first. No text begins with a zero.
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0, 0])) return (Encoding.UTF32, 4);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0, 0, 0xFE, 0xFF])) return (BigEndianUtf32, 4);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return (Encoding.Unicode, 2);
        return bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) ? (Encoding.BigEndianUnicode, 2) : (Encoding.UTF8, 0);
    }

    /// <summary>The text of the bytes.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, string? declared = null)
    {
        var (encoding, mark) = Recognise(bytes, declared);
        return encoding.GetString(bytes[mark..]);
    }

    /// <summary>UTF-8 that is damaged here and there, or the code page in which the letters make sense.</summary>
    private static Encoding Guess(ReadOnlySpan<byte> bytes)
    {
        Span<int> seen = stackalloc int[256];
        seen.Clear();
        int whole = 0, broken = 0, high = 0, runs = 0;
        for (var at = 0; at < bytes.Length;)
        {
            var next = bytes[at..].IndexOfAnyInRange((byte)0x80, (byte)0xFF);
            if (next < 0) break;
            at += next;
            var status = Rune.DecodeFromUtf8(bytes[at..], out _, out var length);
            if (status == OperationStatus.Done) whole++; else broken++;
            for (var i = 0; i < length; i++, high++)
            {
                seen[bytes[at + i]]++;
                if (at + i + 1 < bytes.Length && bytes[at + i] >= 0xC0 && bytes[at + i + 1] >= 0xC0) runs++;
            }
            at += length;
        }
        if (whole > broken) return Encoding.UTF8;
        // Whole words of letters above 0xC0: Cyrillic. Elsewhere such letters mostly stand alone.
        if (high >= 8 && runs * 2 > high) return Page(1251)!;
        // ł, ą, ż, ś, ź stand in windows-1250 where windows-1252 has signs such as ³ and ¹; ISO-8859-2 differs in ą, ś, ź.
        var iso = seen[0xB1] + seen[0xB6] + seen[0xBC] + seen[0xA1] + seen[0xA6] + seen[0xAC];
        var windows = seen[0xB9] + seen[0x9C] + seen[0x9F] + seen[0xA5] + seen[0x8C] + seen[0x8F];
        if (iso > windows) return Page(28592)!;
        if (windows + seen[0xB3] + seen[0xBF] + seen[0xA3] > 0) return Page(1250)!;
        // Nothing that is only Polish: Polish still, when every letter could be (ć, ę, ń, ó), or another language of the region with š and ž.
        var polish = seen[0xE6] + seen[0xEA] + seen[0xF1] + seen[0xF3] + seen[0xC6] + seen[0xCA] + seen[0xD1] + seen[0xD3];
        return Page(polish == high || seen[0x9A] + seen[0x9E] + seen[0x8A] + seen[0x8E] > 0 ? 1250 : 1252)!;
    }
}
