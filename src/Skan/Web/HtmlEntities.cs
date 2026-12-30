using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Skan.Web;

/// <summary>Character references of HTML, such as <c>&amp;amp;</c>, <c>&amp;lstrok;</c> and <c>&amp;#321;</c>.</summary>
internal static partial class HtmlEntities
{
    private const int LongestName = 32;

    // What the numbers 0x80–0x9F mean: pages written on Windows used them as in windows-1252, and the standard made that the rule.
    private const string Windows = "\u20AC\u0081\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\u008D\u017D\u008F\u0090\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\u009D\u017E\u0178";

    private static readonly Lazy<(FrozenDictionary<string, string> All, FrozenSet<string> Bare)> Table = new(Load);

    public static string Decode(ReadOnlySpan<char> text, bool attribute = false)
    {
        if (!text.Contains('&')) return text.ToString();
        var buffer = ArrayPool<char>.Shared.Rent(text.Length);
        var result = new string(buffer, 0, Decode(text, buffer, attribute));
        ArrayPool<char>.Shared.Return(buffer);
        return result;
    }

    /// <summary>Writes the text with its references replaced; it never gets longer.</summary>
    public static int Decode(ReadOnlySpan<char> text, Span<char> to, bool attribute = false)
    {
        var written = 0;
        while (true)
        {
            var next = text.IndexOf('&');
            var plain = next < 0 ? text : text[..next];
            plain.CopyTo(to[written..]);
            written += plain.Length;
            if (next < 0) return written;
            text = text[next..];
            var used = One(text, to[written..], attribute, out var count);
            if (used == 0) (to[written], used, count) = ('&', 1, 1);
            written += count;
            text = text[used..];
        }
    }

    /// <summary>Reads one reference at the start; 0 when there is none.</summary>
    private static int One(ReadOnlySpan<char> text, Span<char> to, bool attribute, out int written)
    {
        written = 0;
        if (text.Length < 3) return 0;
        if (text[1] == '#') return Number(text, to, out written);
        var end = 1;
        while (end < text.Length && end <= LongestName && char.IsAsciiLetterOrDigit(text[end])) end++;
        var name = text[1..end];
        if (name.IsEmpty) return 0;
        var closed = end < text.Length && text[end] == ';';
        if (closed)
        {
            char? common = name switch { "nbsp" => '\u00A0', "amp" => '&', "lt" => '<', "gt" => '>', "quot" => '"', "apos" => '\'', _ => null };
            if (common is { } c) { to[0] = c; written = 1; return end + 1; }
            if (Table.Value.All.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var value))
            {
                value.CopyTo(to);
                written = value.Length;
                return end + 1;
            }
        }
        // Without a semicolon only the old names count, and in an address "&copy=1" is a parameter and not ©.
        if (attribute && end < text.Length && text[end] == '=') return 0;
        var bare = Table.Value.Bare.GetAlternateLookup<ReadOnlySpan<char>>();
        for (var length = Math.Min(name.Length, 6); length >= 2; length--)
        {
            if (attribute && length < name.Length) return 0;
            if (!bare.TryGetValue(name[..length], out var known)) continue;
            var value = Table.Value.All[known];
            value.CopyTo(to);
            written = value.Length;
            return length + 1;
        }
        return 0;
    }

    private static int Number(ReadOnlySpan<char> text, Span<char> to, out int written)
    {
        written = 0;
        var hexadecimal = text[2] is 'x' or 'X';
        var start = hexadecimal ? 3 : 2;
        var end = start;
        var value = 0;
        for (; end < text.Length && (hexadecimal ? char.IsAsciiHexDigit(text[end]) : char.IsAsciiDigit(text[end])); end++)
            value = Math.Min(0x110000, value * (hexadecimal ? 16 : 10) + Digit(text[end]));
        if (end == start) return 0;
        if (value is >= 0x80 and <= 0x9F) value = Windows[value - 0x80];
        var rune = value != 0 && Rune.IsValid(value) ? new Rune(value) : Rune.ReplacementChar;
        written = rune.EncodeToUtf16(to);
        return end < text.Length && text[end] == ';' ? end + 1 : end;
    }

    private static int Digit(char c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    private static (FrozenDictionary<string, string>, FrozenSet<string>) Load()
    {
        var all = new Dictionary<string, string>(2200);
        var bare = new List<string>(110);
        var names = Names.AsSpan();
        foreach (var range in names.SplitAny(" \r\n"))
        {
            var item = names[range];
            if (item.IsEmpty) continue;
            var old = item[0] == '*';
            if (old) item = item[1..];
            var colon = item.IndexOf(':');
            var name = item[..colon].ToString();
            var points = item[(colon + 1)..];
            var value = "";
            foreach (var point in points.Split('_')) value += char.ConvertFromUtf32(int.Parse(points[point], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            all.Add(name, value);
            if (old) bare.Add(name);
        }
        return (all.ToFrozenDictionary(), bare.ToFrozenSet());
    }
}
