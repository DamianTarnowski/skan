using System.Collections.Frozen;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Skan.Pdf;

/// <summary>What the names and numbers of glyphs stand for. The tables come from Adobe; <c>eng/make_tables.py</c> packs them.</summary>
internal static class GlyphNames
{
    // The characters 32 to 255 of the encodings of ISO 32000-1, annex D.
    private const string StandardFrom32 = " !\"#$%&’()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_‘abcdefghijklmnopqrstuvwxyz{|}~\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0¡¢£⁄¥ƒ§¤'“«‹›ﬁﬂ\0–†‡·\0¶•‚„”»…‰\0¿\0`´ˆ˜¯˘˙¨\0˚¸\0˝˛ˇ—\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0Æ\0ª\0\0\0\0ŁØŒº\0\0\0\0\0æ\0\0\0ı\0\0łøœß\0\0\0\0";
    private const string MacFrom32 = " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~\0ÄÅÇÉÑÖÜáàâäãåçéèêëíìîïñóòôöõúùûü†°¢£§•¶ß®©™´¨≠ÆØ∞±≤≥¥µ∂∑∏π∫ªºΩæø¿¡¬√ƒ≈∆«»…\u00A0ÀÃÕŒœ–—“”‘’÷◊ÿŸ⁄¤‹›ﬁﬂ‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔ\uF8FFÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ";
    private const string Win128To159 = "\u20AC\0\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\0\u017D\0\0\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\0\u017E\u0178";
    private const string SymbolFrom32 = " !\u2200#\u2203%&\u220B()\u2217+,\u2212./0123456789:;<=>?\u2245\u0391\u0392\u03A7\u0394\u0395\u03A6\u0393\u0397\u0399\u03D1\u039A\u039B\u039C\u039D\u039F\u03A0\u0398\u03A1\u03A3\u03A4\u03A5\u03C2\u03A9\u039E\u03A8\u0396[\u2234]\u22A5_\0"
        + "\u03B1\u03B2\u03C7\u03B4\u03B5\u03C6\u03B3\u03B7\u03B9\u03D5\u03BA\u03BB\u03BC\u03BD\u03BF\u03C0\u03B8\u03C1\u03C3\u03C4\u03C5\u03D6\u03C9\u03BE\u03C8\u03B6{|}\u223C\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0"
        + "\u20AC\u03D2\u2032\u2264\u2044\u221E\u0192\u2663\u2666\u2665\u2660\u2194\u2190\u2191\u2192\u2193\u00B0\u00B1\u2033\u2265\u00D7\u221D\u2202\u2022\u00F7\u2260\u2261\u2248\u2026\0\0\u21B5"
        + "\u2135\u2111\u211C\u2118\u2297\u2295\u2205\u2229\u222A\u2283\u2287\u2284\u2282\u2286\u2208\u2209\u2220\u2207\u00AE\u00A9\u2122\u220F\u221A\u22C5\u00AC\u2227\u2228\u21D4\u21D0\u21D1\u21D2\u21D3"
        + "\u25CA\u2329\u00AE\u00A9\u2122\u2211\0\0\0\0\0\0\0\0\0\0\0\u232A\u222B\u2320\0\u2321\0\0\0\0\0\0\0\0\0\0";

    /// <summary>What dvips calls a0 to a31: the ligatures and accents of the TeX fonts, which are where control characters are elsewhere.</summary>
    private static readonly string?[] Tex = ["\u0393", "\u0394", "\u0398", "\u039B", "\u039E", "\u03A0", "\u03A3", "\u03A5", "\u03A6", "\u03A8", "\u03A9", "ff", "fi", "fl", "ffi", "ffl", "\u0131", null, "`", "\u00B4", "\u02C7", "\u02D8", "\u00AF", "\u02DA", "\u00B8", "\u00DF", "\u00E6", "\u0153", "\u00F8", "\u00C6", "\u0152", "\u00D8"];

    private static readonly Lazy<FrozenDictionary<string, string>> Names = new(ReadNames);
    private static readonly Lazy<string[]> CffNames = new(() => Encoding.ASCII.GetString(Resource("cff")).Split(' '));

    public static readonly string?[] Standard = Table(StandardFrom32), Mac = Table(MacFrom32), Symbol = Table(SymbolFrom32), Win = Table(WinFrom32());

    /// <summary>The names every CFF font may use by number.</summary>
    public static string[] Cff => CffNames.Value;

    /// <summary>What programs mean by U+0080 to U+009F, which are no letters in Unicode: the characters that Windows has under the same numbers, or null.</summary>
    public static string? Windows(char c) => c is >= '\u0080' and <= '\u009F' && Win128To159[c - 128] is var w and not '\0' ? w.ToString() : null;

    private static string WinFrom32()
    {
        var text = new StringBuilder();
        for (var c = ' '; c < 256; c++) text.Append(c is >= (char)128 and < (char)160 ? Win128To159[c - 128] : c is (char)127 ? '\0' : c);
        return text.ToString();
    }

    private static string?[] Table(string from32)
    {
        var table = new string?[256];
        for (var i = 0; i < from32.Length && i < 224; i++) table[i + 32] = from32[i] == '\0' ? null : from32[i].ToString();
        return table;
    }

    public static byte[] Resource(string name)
    {
        using var stream = typeof(GlyphNames).Assembly.GetManifestResourceStream(name)!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static byte[] Unpacked(string name)
    {
        using var deflate = new DeflateStream(new MemoryStream(Resource(name)), CompressionMode.Decompress);
        using var output = new MemoryStream();
        deflate.CopyTo(output);
        return output.ToArray();
    }

    private static FrozenDictionary<string, string> ReadNames()
    {
        var names = new Dictionary<string, string>(5000);
        foreach (var line in Encoding.UTF8.GetString(Unpacked("glyphs")).Split('\n'))
        {
            var space = line.IndexOf(' ');
            if (space > 0) names[line[..space]] = line[(space + 1)..];
        }
        return names.ToFrozenDictionary();
    }

    /// <summary>What a glyph of this name draws (Adobe Glyph List specification): a name of the list, uni0041, u1F600, parts joined with underscores, anything after a full stop left out.</summary>
    public static string? Text(string name)
    {
        if (Names.Value.TryGetValue(name, out var known)) return known;
        if (name.IndexOf('.') is >= 0 and var dot) return dot == 0 ? null : Text(name[..dot]);
        if (name.Contains('_') && name.Length <= 64)
        {
            var text = "";
            foreach (var part in name.Split('_'))
            {
                if (Text(part) is not { } piece) return null;
                text += piece;
            }
            return text;
        }
        if (name.StartsWith("uni", StringComparison.Ordinal) && name.Length >= 7 && (name.Length - 3) % 4 == 0 && name.Length <= 35)
        {
            var text = "";
            for (var i = 3; i < name.Length; i += 4)
            {
                if (!ushort.TryParse(name.AsSpan(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) || code == 0 || char.IsSurrogate((char)code)) return null;
                text += (char)code;
            }
            return text;
        }
        if (name.Length is >= 5 and <= 7 && name[0] == 'u' && int.TryParse(name.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var point) && Rune.IsValid(point) && point > 0)
            return new Rune(point).ToString();
        return null;
    }

    /// <summary>Whether a name only numbers a glyph, such as a65, C65 or G41.</summary>
    public static bool IsNumbered(string name) => Number(name, false) >= 0 || name.Length == 3 && Number(name, true) >= 0;

    /// <summary>The number in such a name, or -1.</summary>
    public static int Number(string name, bool isHex)
    {
        var letters = 0;
        while (letters < name.Length && letters < 2 && char.IsAsciiLetter(name[letters]) && (letters == 0 || !isHex)) letters++;
        if (isHex && letters > 0 && !name.AsSpan(1).ContainsAnyInRange('0', '9') && name.AsSpan(1).ContainsAnyInRange('a', 'z')) return -1; // "tab" and "add" are words
        return letters > 0 && name.Length - letters is 1 or 2 or 3 && int.TryParse(name.AsSpan(letters), isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number < 256 ? number : -1;
    }

    /// <summary>What a glyph draws that only has a number: where all the names of a font are like that, the numbers are usually those of the characters.</summary>
    public static string? Numbered(int code) => code < 0 ? null : code < 32 ? Tex[code] : Win[code];

    /// <summary>
    /// The fonts that a typesetting system of the nineties made ("AdvTimes") number their letters like Windows, but keep ligatures and dashes where Windows has other signs. No document says so;
    /// a book of 343 pages set in them shows it: "e?ciency" 122 times, "speci?c", "re?ected", "1958?60".
    /// </summary>
    public static string? Advent(int code) => code switch { 128 => "ff", 129 => "ffi", 174 => "fi", 175 => "fl", 177 => "\u2013", 208 => "\u2014", _ => null };

    /// <summary>Fonts of signs keep them at private code points that mean nothing without the font. The common ones are given characters of their own.</summary>
    public static string? Private(char c, string font)
    {
        var code = c - 0xF000;
        if (code is < 0 or > 255) return null;
        if (font.Contains("Symbol", StringComparison.OrdinalIgnoreCase)) return Symbol[code];
        if (font.Contains("Wingdings", StringComparison.OrdinalIgnoreCase) || font.Contains("Webdings", StringComparison.OrdinalIgnoreCase))
            return code switch
            {
                0x6C or 0x9F or 0xB7 => "\u2022", 0x6E => "\u25A0", 0x6F or 0xA8 => "\u25A1", 0x71 or 0x72 => "\u2751", 0x76 => "\u2756", 0xA7 => "\u25AA", 0xD8 => "\u27A2", 0xE0 => "\u2192", 0xDF => "\u2190",
                0xFB => "\u2717", 0xFC => "\u2713", 0xFD => "\u2612", 0xFE => "\u2611", 0x4A => "\u263A", 0x20 => " ", _ => null,
            };
        return code switch { 0xB7 => "\u2022", 0xA7 => "\u25AA", 0xFC => "\u2713", 0xA8 => "\u25A1", _ => Win[code] };
    }

    private static readonly Lazy<Cids> Japan = new(() => new("japan1")), China = new(() => new("gb1")), Taiwan = new(() => new("cns1")), Korea = new(() => new("korea1")), Korea9 = new(() => new("kr"));

    /// <summary>The characters of one of Adobe's collections, by number; null for a collection that is not known, such as "Identity".</summary>
    public static Cids? Collection(string? ordering) => ordering switch
    {
        "Japan1" => Japan.Value,
        "GB1" => China.Value,
        "CNS1" => Taiwan.Value,
        "Korea1" => Korea.Value,
        "KR" => Korea9.Value,
        _ => null,
    };

    internal sealed class Cids
    {
        private readonly char[] _low;
        private readonly Dictionary<int, string> _high = [];

        public Cids(string resource)
        {
            var data = Unpacked(resource);
            int count = BitConverter.ToUInt16(data, 0), more = BitConverter.ToUInt16(data, 2);
            _low = new char[count];
            for (int i = 0, value = 0; i < count; i++) _low[i] = (char)(value = value + data[4 + i] + (data[4 + count + i] << 8) & 0xFFFF);
            for (var i = 0; i < more; i++) _high[BitConverter.ToUInt16(data, 4 + count * 2 + i * 6)] = char.ConvertFromUtf32(BitConverter.ToInt32(data, 6 + count * 2 + i * 6));
        }

        public string? Text(int cid) => (uint)cid >= (uint)_low.Length ? null : _low[cid] != 0 ? _low[cid].ToString() : _high.GetValueOrDefault(cid);
    }
}
