using System.Buffers;
using System.Buffers.Text;
using System.Text;
using Skan.Reading;

namespace Skan.Mail;

/// <summary>The ways mail writes bytes as letters (RFC 2045, 2047, 2231).</summary>
internal static class MimeText
{
    /// <summary>Bytes from base64. Anything that is not of its alphabet is stepped over, and a missing end is no reason to lose the rest.</summary>
    public static byte[] FromBase64(ReadOnlySpan<byte> text)
    {
        var bytes = new byte[Base64.GetMaxDecodedFromUtf8Length(text.Length) + 3];
        if (Base64.DecodeFromUtf8(text, bytes, out var used, out var length) == OperationStatus.Done && used == text.Length) return Cut(bytes, length);
        int group = 0, count = 0;
        length = 0;
        foreach (var b in text)
        {
            int value;
            if (b is >= (byte)'A' and <= (byte)'Z') value = b - 'A';
            else if (b is >= (byte)'a' and <= (byte)'z') value = b - 'a' + 26;
            else if (b is >= (byte)'0' and <= (byte)'9') value = b - '0' + 52;
            else if (b is (byte)'+' or (byte)'-') value = 62;
            else if (b is (byte)'/' or (byte)'_') value = 63;
            else if (b == '=') { End(); continue; } // some programs join texts that were each brought to an end
            else continue;
            group = group << 6 | value;
            if (++count < 4) continue;
            (bytes[length], bytes[length + 1], bytes[length + 2]) = ((byte)(group >> 16), (byte)(group >> 8), (byte)group);
            length += 3;
            count = 0;
        }
        End();
        return Cut(bytes, length);

        void End()
        {
            if (count >= 2) bytes[length++] = (byte)(count == 2 ? group >> 4 : group >> 10);
            if (count == 3) bytes[length++] = (byte)(group >> 2);
            count = 0;
        }
    }

    /// <summary>Bytes from quoted-printable; with <paramref name="word"/> the variant for headers, where an underscore is a space.</summary>
    public static byte[] FromQuoted(ReadOnlySpan<byte> text, bool word = false)
    {
        var bytes = new byte[text.Length];
        int length = 0, meant = 0; // bytes up to here are meant, also their spaces: they were written as =XX or an = came after them
        while (!text.IsEmpty)
        {
            var next = text.IndexOfAny("=_\n"u8);
            var plain = next < 0 ? text : text[..next];
            plain.CopyTo(bytes.AsSpan(length));
            length += plain.Length;
            if (next < 0) break;
            var mark = text[next];
            text = text[(next + 1)..];
            if (mark == '_') bytes[length++] = word ? (byte)' ' : mark;
            else if (mark == '\n')
            {
                // Spaces before the end of a line were added on the way.
                var end = length > meant && bytes[length - 1] == '\r' ? length - 1 : length;
                var kept = end;
                while (kept > meant && bytes[kept - 1] is (byte)' ' or (byte)'\t') kept--;
                if (kept < end)
                {
                    if (end < length) bytes[kept++] = (byte)'\r';
                    length = kept;
                }
                bytes[length++] = mark;
            }
            else if (text.Length >= 2 && char.IsAsciiHexDigit((char)text[0]) && char.IsAsciiHexDigit((char)text[1]))
            {
                bytes[length++] = (byte)(Digit(text[0]) << 4 | Digit(text[1]));
                meant = length;
                text = text[2..];
            }
            else
            {
                // An equals sign at the end of a line joins it with the next one.
                var rest = text.TrimStart(" \t"u8);
                if (rest.IsEmpty) break;
                if (rest[0] == '\r' && rest.Length > 1 && rest[1] == '\n') text = rest[2..];
                else if (rest[0] is (byte)'\n' or (byte)'\r') text = rest[1..];
                else bytes[length++] = mark;
                meant = length;
            }
        }
        return Cut(bytes, length);
    }

    /// <summary>Bytes from uuencode, between the lines "begin" and "end" or without them.</summary>
    public static byte[] FromUu(ReadOnlySpan<byte> text)
    {
        var bytes = new byte[text.Length + 3]; // the last line may promise more than it holds
        var length = 0;
        while (!text.IsEmpty)
        {
            var end = text.IndexOf((byte)'\n');
            var line = (end < 0 ? text : text[..end]).TrimEnd("\r "u8);
            text = end < 0 ? default : text[(end + 1)..];
            if (line.IsEmpty || line.StartsWith("begin "u8)) continue;
            if (line.SequenceEqual("end"u8)) break;
            var count = line[0] - 32 & 63;
            for (var i = 1; count > 0 && i < line.Length; i += 4)
            {
                var group = 0;
                for (var j = 0; j < 4; j++) group = group << 6 | (i + j < line.Length ? line[i + j] - 32 & 63 : 0);
                for (var j = 16; j >= 0 && count > 0; j -= 8, count--) bytes[length++] = (byte)(group >> j);
            }
        }
        return Cut(bytes, length);
    }

    /// <summary>A header with its encoded words, such as <c>=?iso-8859-2?Q?Zam=F3wienie?=</c>, turned into text.</summary>
    public static string Words(string header)
    {
        if (!header.Contains("=?", StringComparison.Ordinal)) return header;
        var to = new StringBuilder(header.Length);
        var bytes = new List<byte>(); // of words in a row: a letter may be cut in two between them
        var charset = "";
        var text = header.AsSpan();
        while (!text.IsEmpty)
        {
            var start = text.IndexOf("=?");
            if (start < 0) start = text.Length;
            var between = text[..start];
            var length = 0;
            string name = "";
            byte[] body = [];
            if (start == text.Length || !Word(text[start..], out name, out body, out length))
            {
                Flush();
                if (start == text.Length || length < 0)
                {
                    to.Append(text); // nothing in it is a whole word
                    break;
                }
                to.Append(text[..Math.Min(text.Length, start + 2)]);
                text = text[Math.Min(text.Length, start + 2)..];
                continue;
            }
            if (!between.IsWhiteSpace() || bytes.Count == 0) { Flush(); to.Append(between); }
            else if (!name.Equals(charset, StringComparison.OrdinalIgnoreCase)) Flush();
            charset = name;
            bytes.AddRange(body);
            text = text[(start + length)..];
        }
        Flush();
        return to.ToString();

        void Flush()
        {
            if (bytes.Count > 0) to.Append(Charsets.Decode(bytes.ToArray(), charset));
            bytes.Clear();
        }
    }

    /// <summary>Reads one encoded word. A length below zero says that no word is closed from here on, so that nobody looks for the end again and again.</summary>
    private static bool Word(ReadOnlySpan<char> text, out string charset, out byte[] body, out int length)
    {
        (charset, body, length) = ("", [], 0);
        var first = text[2..].IndexOf('?');
        if (first is <= 0 or > 60 || text.Length < first + 5 || text[first + 4] != '?') return false;
        var kind = text[first + 3];
        if (kind is not ('B' or 'b' or 'Q' or 'q')) return false;
        var from = first + 5;
        var end = text[from..].IndexOf("?=");
        if (end < 0)
        {
            length = -1;
            return false;
        }
        // "=?utf-8?Q?=41?=" begins with the marks of its end.
        if (end == 0 && text[(from + 1)..].IndexOf("?=") is > 0 and var second && text.Length > from + 2 && char.IsAsciiHexDigit(text[from + 1])) end = second + 1;
        var name = text.Slice(2, first);
        if (name.IndexOf('*') is > 0 and var language) name = name[..language];
        charset = name.ToString();
        var letters = Encoding.UTF8.GetBytes(text.Slice(from, end).ToString());
        body = kind is 'B' or 'b' ? FromBase64(letters) : FromQuoted(letters, word: true);
        length = from + end + 2;
        return true;
    }

    /// <summary>Bytes from the percent signs of RFC 2231.</summary>
    public static byte[] FromPercent(ReadOnlySpan<char> text)
    {
        var from = Encoding.UTF8.GetBytes(text.ToString());
        var length = 0;
        for (var i = 0; i < from.Length; i++)
        {
            var percent = from[i] == '%' && i + 2 < from.Length && char.IsAsciiHexDigit((char)from[i + 1]) && char.IsAsciiHexDigit((char)from[i + 2]);
            from[length++] = percent ? (byte)(Digit(from[i + 1]) << 4 | Digit(from[i + 2])) : from[i];
            if (percent) i += 2;
        }
        return Cut(from, length);
    }

    private static int Digit(byte b) => b <= '9' ? b - '0' : (b | 0x20) - 'a' + 10;

    private static byte[] Cut(byte[] bytes, int length) => length == bytes.Length ? bytes : bytes[..length];
}
