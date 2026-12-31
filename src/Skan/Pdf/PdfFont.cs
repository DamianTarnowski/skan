using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>One code of a string that a page draws. The width is in units of the size of the font; the text is null when nothing says what the glyph means.</summary>
internal readonly record struct FontChar(string? Text, double Width, bool IsSpace);

/// <summary>Turns the codes of a string into characters and widths (9.6, 9.7, 9.10).</summary>
internal sealed class PdfFont
{
    private const int LastCid = 65535;

    // Helvetica and Times, characters 32 to 126, for files that leave the widths of the standard fonts out.
    private static ReadOnlySpan<short> Helvetica =>
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];
    private static ReadOnlySpan<short> Times =>
    [
        250, 333, 408, 500, 500, 833, 778, 180, 333, 333, 500, 564, 250, 333, 250, 278, 500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 278, 278, 564, 564, 564, 444,
        921, 722, 667, 667, 722, 611, 556, 722, 722, 333, 389, 722, 611, 889, 722, 722, 556, 722, 667, 556, 611, 722, 722, 944, 722, 722, 611, 333, 278, 333, 469, 500,
        333, 444, 500, 444, 500, 444, 333, 500, 500, 278, 278, 500, 278, 778, 500, 500, 500, 500, 333, 389, 278, 500, 500, 722, 500, 500, 444, 480, 200, 480, 541,
    ];

    private readonly PdfFile _file;
    private readonly ReadContext _context;
    private readonly FontChar[] _simple = [];
    private readonly Dictionary<uint, FontChar> _seen = [];
    private readonly Dictionary<int, double> _widths = [];
    private readonly List<(int First, int Last, double Width)> _widthRanges = [];
    private readonly double _defaultWidth = 1;
    private readonly CMap? _toUnicode, _encoding;
    private readonly bool _areUnicode; // the codes are the letters themselves
    private readonly Codes _codes;
    private readonly Encoding? _codePage;
    private readonly GlyphNames.Cids? _collection;
    private readonly ReadOnlyMemory<byte> _glyphOfCid;
    private readonly Dictionary<PdfStream, object?> _programs;
    private readonly Lazy<Func<int, string?>?> _program = new((Func<int, string?>?)null); // what a glyph of the embedded font draws, by its number

    /// <summary>How the codes of a composite font are cut out of a string.</summary>
    private enum Codes { Simple, TwoBytes, Unicode, CodePage, SevenBit, Map, Unknown }

    public string Name { get; }
    public bool IsBold { get; }
    public bool IsItalic { get; }
    public bool IsMono { get; }
    public bool IsType3 { get; }
    public bool IsVertical { get; }

    /// <summary>Height of the letters in the units of the font, 1 but for a Type 3 font, whose units mean nothing.</summary>
    public double Em { get; } = 1;

    /// <summary>How far letters go above and below the line, in units of the size.</summary>
    public double Ascent { get; } = 0.8;
    public double Descent { get; } = 0.2;

    /// <param name="file">The file.</param>
    /// <param name="font">The font.</param>
    /// <param name="programs">Embedded fonts that were read already: files often have a font of their own for each page around the same letters.</param>
    /// <param name="context">What is left to spend.</param>
    public PdfFont(PdfFile file, Dict font, Dictionary<PdfStream, object?> programs, ReadContext context)
    {
        (_file, _context, _programs) = (file, context, programs);
        context.Work(100);
        var type = file.NameOf(font["Subtype"]);
        Name = file.NameOf(font["BaseFont"]) ?? "";
        if (Name.IndexOf('+') == 6) Name = Name[7..]; // the mark of a font cut down to what is used
        if (file.Get(font["ToUnicode"]) is PdfStream map) _toUnicode = CMap.Read(file.Data(map), context);
        _areUnicode = file.NameOf(font["ToUnicode"])?.StartsWith("Identity", StringComparison.Ordinal) == true; // not in the standard, but there are programs that write it and viewers that take it
        var descriptor = file.DictOf(font["FontDescriptor"]);
        if (type == "Type0")
        {
            var inner = file.Get(font["DescendantFonts"]) is List<object?> { Count: > 0 } list ? file.DictOf(list[0]) : file.DictOf(font["DescendantFonts"]);
            descriptor = file.DictOf(inner?["FontDescriptor"]);
            _defaultWidth = file.NumberOf(inner?["DW"], 1000) / 1000;
            var system = file.DictOf(inner?["CIDSystemInfo"]);
            if (file.TextOf(system?["Registry"]) == "Adobe") _collection = GlyphNames.Collection(file.TextOf(system?["Ordering"]));
            _codes = Codes.TwoBytes;
            if (file.Get(font["Encoding"]) is PdfStream own)
            {
                _encoding = CMap.Read(file.Data(own), context);
                if (_encoding.Spaces > 0) _codes = Codes.Map;
                IsVertical = _encoding.IsVertical;
            }
            else if (file.NameOf(font["Encoding"]) is { } name)
            {
                (_codes, _codePage) = Predefined(name);
                IsVertical = name == "V" || name.EndsWith("-V", StringComparison.Ordinal);
            }
            ReadWidths(inner?["W"]);
            if (file.Get(inner?["CIDToGIDMap"]) is PdfStream glyphs) _glyphOfCid = file.Data(glyphs);
            _program = new(() => Program(descriptor), LazyThreadSafetyMode.None);
        }
        else
        {
            IsType3 = type == "Type3";
            _simple = Simple(font, type, descriptor);
            if (IsType3)
            {
                double sum = 0;
                var count = 0;
                foreach (var c in _simple) if (c.Width > 0) (sum, count) = (sum + c.Width, count + 1);
                if (count > 0 && sum > 0) Em = sum / count * 2; // letters are about half as wide as they are high
            }
        }
        var flags = file.IntOf(descriptor?["Flags"]);
        IsBold = Says("bold") || Says("black") || Says("heavy") || Says("demi") || Says("cmbx") || Says("sfbx") || Says("cmssbx") || Name.EndsWith("-Medi", StringComparison.Ordinal) || Name.EndsWith("-MediItal", StringComparison.Ordinal) // the last ones as TeX and URW call them
            || Name.EndsWith("-Bd", StringComparison.Ordinal) || (flags & 1 << 18) != 0 || file.NumberOf(descriptor?["FontWeight"]) >= 600;
        IsItalic = Says("ital") || Says("obli") || (flags & 64) != 0;
        IsMono = (flags & 1) != 0 || Says("cour") || Says("mono") || Says("consol");
        if (file.NumberOf(descriptor?["Ascent"]) / 1000 is >= 0.5 and <= 1.1 and var ascent) Ascent = ascent;
        if (Math.Abs(file.NumberOf(descriptor?["Descent"])) / 1000 is >= 0.1 and <= 0.4 and var descent) Descent = descent;

        bool Says(string word) => Name.Contains(word, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Takes the next code off the string and says how many bytes it had.</summary>
    public int Next(ReadOnlySpan<byte> s, out FontChar c)
    {
        if (_codes == Codes.Simple)
        {
            c = _simple[s[0]];
            return 1;
        }
        var length = _codes switch
        {
            Codes.Map => LengthInMap(s),
            Codes.CodePage => IsLead(s[0]) ? Math.Min(2, s.Length) : 1,
            Codes.Unicode => s.Length >= 4 && s[0] is >= 0xD8 and < 0xDC ? 4 : Math.Min(2, s.Length),
            _ => Math.Min(2, s.Length),
        };
        uint code = 0;
        for (var i = 0; i < length; i++) code = code << 8 | s[i];
        var key = code + (length == 1 ? 1u << 31 : 0);
        if (_seen.TryGetValue(key, out c)) return length;
        c = Composite(code, s[..length]);
        if (_seen.Count < 100_000)
        {
            _context.Held(64);
            _seen[key] = c;
        }
        return length;
    }

    private int LengthInMap(ReadOnlySpan<byte> s)
    {
        _context.Work(_encoding!.Spaces / 4);
        return Math.Max(1, _encoding.LengthOfNext(s));
    }

    private double WidthOf(int cid)
    {
        if (_widths.TryGetValue(cid, out var width)) return width;
        _context.Work(_widthRanges.Count / 4);
        for (var i = _widthRanges.Count - 1; i >= 0; i--) if (cid >= _widthRanges[i].First && cid <= _widthRanges[i].Last) return _widthRanges[i].Width;
        return _defaultWidth;
    }

    private bool IsLead(byte b) => _codePage!.CodePage == 932 ? b is >= 0x81 and < 0xA0 or >= 0xE0 : b >= 0x81;

    private FontChar Composite(uint code, ReadOnlySpan<byte> bytes)
    {
        var cid = _encoding is not null ? _encoding.Cid(code) : (int)Math.Min(code, int.MaxValue);
        var text = Known(_toUnicode?.Text(code));
        if (text is null && (_codes == Codes.Unicode || _areUnicode && bytes.Length == 2)) text = Known(Encoding.BigEndianUnicode.GetString(bytes));
        if (text is null && _codePage is not null) text = Known(_codePage.GetString(_codes == Codes.SevenBit ? [.. bytes.ToArray().Select(b => (byte)(b | 0x80))] : bytes));
        if (_codes == Codes.Unknown) return new(text, _defaultWidth, false); // the number of the glyph is not known either
        text ??= Known(_collection?.Text(cid));
        if (text is null && _program.Value is { } program)
        {
            var map = _glyphOfCid.Span;
            text = Known(program(map.IsEmpty ? cid : cid >= 0 && cid * 2L + 1 < map.Length ? map[cid * 2] << 8 | map[cid * 2 + 1] : 0));
        }
        var width = _codes is Codes.CodePage or Codes.Unicode && !_widths.ContainsKey(cid) && bytes.Length == 1 ? 0.5 : _codes == Codes.SevenBit ? _defaultWidth : WidthOf(cid);
        return new(text, width, bytes.Length == 1 && code == 32);
    }

    /// <summary>The encodings that a PDF names without having them inside (9.7.5.2). Those of old character sets are the code pages .NET knows.</summary>
    private static (Codes, Encoding?) Predefined(string name)
    {
        if (name.StartsWith("Identity", StringComparison.Ordinal)) return (Codes.TwoBytes, null);
        // Rows and cells of the character set itself, without the high bits that the code pages add.
        var seven = name switch { "H" or "V" or "Ext-H" or "Ext-V" or "Add-H" or "Add-V" or "78-H" or "78-V" => 20932, "GB-H" or "GB-V" => 936, "KSC-H" or "KSC-V" => 949, _ => 0 };
        if (seven > 0) return (Codes.SevenBit, CodePagesEncodingProvider.Instance.GetEncoding(seven));
        if (name.Contains("UCS2", StringComparison.Ordinal) || name.Contains("UTF16", StringComparison.Ordinal)) return (Codes.Unicode, null);
        var page = name switch
        {
            _ when name.Contains("RKSJ", StringComparison.Ordinal) => 932,
            _ when name.StartsWith("GBK2K", StringComparison.Ordinal) => 54936,
            "GBT-H" or "GBT-V" or "KSC-Johab-H" or "KSC-Johab-V" => 0,
            _ when name.StartsWith("GB", StringComparison.Ordinal) => 936,
            _ when name.Contains("B5", StringComparison.Ordinal) => 950,
            _ when name.StartsWith("KSC", StringComparison.Ordinal) => 949,
            "EUC-H" or "EUC-V" or "78-EUC-H" or "78-EUC-V" => 20932,
            _ => 0,
        };
        return page == 0 ? (Codes.Unknown, null) : (Codes.CodePage, CodePagesEncodingProvider.Instance.GetEncoding(page) ?? Encoding.GetEncoding(page));
    }

    private void ReadWidths(object? w)
    {
        if (_file.Get(w) is not List<object?> list) return;
        for (var i = 0; i + 1 < list.Count;)
        {
            var first = Math.Max(0, _file.IntOf(list[i]));
            _context.Work();
            if (_file.Get(list[i + 1]) is List<object?> each)
            {
                _context.Work(each.Count);
                for (var k = 0; k < each.Count && first + (long)k <= LastCid; k++) Keep(first + k, _file.NumberOf(each[k]) / 1000);
                i += 2;
            }
            else if (i + 2 < list.Count)
            {
                var last = Math.Min(_file.IntOf(list[i + 1]), LastCid);
                var width = _file.NumberOf(list[i + 2]) / 1000;
                if (last - first < 64) for (var cid = first; cid <= last; cid++) Keep(cid, width);
                else if (_widthRanges.Count < 1000) _widthRanges.Add((first, last, width));
                i += 3;
            }
            else break;
        }

        void Keep(int cid, double width)
        {
            _context.Work();
            if (_widths.TryAdd(cid, width)) _context.Held(40); else _widths[cid] = width;
        }
    }

    /// <summary>What the glyphs of the embedded font draw, by number.</summary>
    private Func<int, string?>? Program(Dict? descriptor) => (Read(descriptor?["FontFile2"], TrueType) ?? Read(descriptor?["FontFile3"], Compact)) switch
    {
        TrueTypeFont font => font.Text,
        CffFont { IsCid: false } font => glyph => font.NameOf(glyph) is { } name ? GlyphNames.Text(name) : null,
        _ => null,
    };

    /// <summary>What was made of an embedded font, which is read once however many fonts of the file share it.</summary>
    private object? Read(object? reference, Func<ReadOnlyMemory<byte>, object?> read)
    {
        if (_file.Get(reference) is not PdfStream file) return null;
        if (!_programs.TryGetValue(file, out var known)) _programs[file] = known = read(_file.Data(file));
        return known;
    }

    private object? TrueType(ReadOnlyMemory<byte> data) => new TrueTypeFont(data, _context);
    private object? Compact(ReadOnlyMemory<byte> data) => data.Span.StartsWith("OTTO"u8) ? new TrueTypeFont(data, _context) : new CffFont(data, _context);

    private FontChar[] Simple(Dict font, string? type, Dict? descriptor)
    {
        var flags = _file.IntOf(descriptor?["Flags"]);
        var isSymbolic = (flags & 4) != 0 && (flags & 32) == 0;
        var encoding = _file.Get(font["Encoding"]);
        var name = (encoding as Name)?.Value ?? _file.NameOf((encoding as Dict)?["BaseEncoding"]);
        var text = (string?[])(name switch
        {
            "WinAnsiEncoding" => GlyphNames.Win,
            "MacRomanEncoding" => GlyphNames.Mac,
            "StandardEncoding" => GlyphNames.Standard,
            _ when Name.StartsWith("Symbol", StringComparison.Ordinal) => GlyphNames.Symbol,
            _ when type is "TrueType" or "Type3" || isSymbolic => GlyphNames.Win,
            _ => GlyphNames.Standard,
        }).Clone();
        if (Name.Contains("Dingbats", StringComparison.OrdinalIgnoreCase)) for (var i = 0; i < 256; i++) text[i] = Dingbat(i);
        TrueTypeFont? glyphs = null;
        if (name is null && descriptor is not null)
        {
            var own = _file.Get(descriptor["FontFile"]) is PdfStream ? Read(descriptor["FontFile"], data => Type1Font.Encoding(data, _context)) as string?[] : (Read(descriptor["FontFile3"], Compact) as CffFont)?.Encoding();
            if (own is null && _toUnicode is not { HasText: true }) glyphs = Read(descriptor["FontFile2"], TrueType) as TrueTypeFont;
            if (own is not null) for (var i = 0; i < 256; i++) text[i] = own[i] is { } glyph ? GlyphNames.Text(glyph) : null;
            if (glyphs is not null) for (var i = 0; i < 256; i++) if (glyphs.TextOfCode(i) is { } drawn) text[i] = drawn;
        }
        if (_file.Get((encoding as Dict)?["Differences"]) is List<object?> differences) Differ(text, differences);
        var widths = new double[256];
        Array.Fill(widths, _file.NumberOf(descriptor?["MissingWidth"]) / 1000);
        var scale = 0.001;
        if (IsType3) scale = _file.NumbersOf(font["FontMatrix"], 6) is { } matrix && matrix[0] != 0 ? Math.Abs(matrix[0]) : 0.001;
        if (_file.Get(font["Widths"]) is List<object?> { Count: > 0 } given)
        {
            var first = _file.IntOf(font["FirstChar"]);
            for (var i = 0; i < given.Count && i < 256; i++) if (first + (long)i is >= 0 and < 256) widths[first + i] = _file.NumberOf(given[i]) * scale;
        }
        else if (!IsType3)
        {
            var table = Name.Contains("Times", StringComparison.OrdinalIgnoreCase) || Name.Contains("Serif", StringComparison.OrdinalIgnoreCase) ? Times : Helvetica;
            for (var i = 32; i < 256; i++) widths[i] = Name.Contains("Cour", StringComparison.OrdinalIgnoreCase) ? 0.6 : i < 127 ? table[i - 32] * 0.001 : 0.556;
        }
        var chars = new FontChar[256];
        for (var i = 0; i < 256; i++) chars[i] = new(Known(_toUnicode?.Text((uint)i)) ?? Known(text[i]), widths[i], i == 32);
        return chars;
    }

    private void Differ(string?[] text, List<object?> differences)
    {
        var strange = new List<(int Code, string Name)>();
        int code = 0, known = 0;
        var isDingbats = Name.Contains("Dingbats", StringComparison.OrdinalIgnoreCase);
        _context.Work(differences.Count);
        foreach (var item in differences)
        {
            var o = _file.Get(item);
            if (o is double number) code = (int)Math.Min(number, 256);
            else if (o is Name glyph)
            {
                if (code is >= 0 and < 256)
                {
                    // Dingbats are called a1 to a206, and so are the letters of many a font made by TeX, where the number is that of the character.
                    var isNumbered = !isDingbats && GlyphNames.IsNumbered(glyph.Value);
                    text[code] = isNumbered ? null : GlyphNames.Text(glyph.Value);
                    if (text[code] is not null) known++;
                    else if (glyph.Value != ".notdef") strange.Add((code, glyph.Value));
                }
                code++;
            }
        }
        if (strange.Count == 0 || known > strange.Count / 8 && !strange.Exists(s => GlyphNames.IsNumbered(s.Name))) return; // a few letters without a name do not make the rest numbers
        int tens = strange.Count(s => GlyphNames.Number(s.Name, false) == s.Code), sixteens = strange.Count(s => GlyphNames.Number(s.Name, true) == s.Code);
        var isHex = sixteens > tens || tens == 0 && strange.Exists(s => GlyphNames.Number(s.Name, false) < 0 && GlyphNames.Number(s.Name, true) >= 0);
        var areDingbats = !IsType3 && tens * 2 < strange.Count && sixteens * 2 < strange.Count;
        // Drawings called "square" or "one of mine" say nothing; the code that was given to them is then all there is to go by.
        var areCodes = IsType3 && !strange.Exists(s => GlyphNames.IsNumbered(s.Name) || GlyphNames.Number(s.Name, true) >= 0);
        foreach (var (at, name) in strange) text[at] = areCodes ? at is > 32 and < 127 ? ((char)at).ToString() : null : (areDingbats ? GlyphNames.Text(name) : null) ?? GlyphNames.Numbered(GlyphNames.Number(name, isHex));
    }

    /// <summary>ZapfDingbats: most of its codes follow the Dingbats block of Unicode, which was made from it.</summary>
    private static string? Dingbat(int code) => code switch
    {
        0x20 => " ",
        0x25 => "\u260E", 0x2A => "\u261B", 0x2B => "\u261E", 0x48 => "\u2605", 0x6C => "\u25CF", 0x6E => "\u25A0", 0x73 => "\u25B2", 0x74 => "\u25BC", 0x75 => "\u25C6", 0x77 => "\u25D7",
        > 0x20 and < 0x7F => ((char)(0x2700 + code - 0x20)).ToString(),
        0xA8 => "\u2663", 0xA9 => "\u2666", 0xAA => "\u2665", 0xAB => "\u2660",
        >= 0xAC and <= 0xB5 => ((char)(0x2460 + code - 0xAC)).ToString(),
        0xD5 => "\u2192", 0xD6 => "\u2194", 0xD7 => "\u2195",
        >= 0xA1 and < 0xFF and not 0xF0 => ((char)(0x2700 + code - 0x40)).ToString(),
        _ => null,
    };

    /// <summary>The text of a glyph, unless it is one of the ways in which programs say that they do not know.</summary>
    private string? Known(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var c = text[0];
        if (text.Length == 1)
        {
            if (c is >= ' ' and < '\u007F') return text;
            if (c is '\t' or '\n' or '\r' or '\u00A0' or >= '\u2000' and <= '\u200A' or '\u202F' or '\u3000') return " ";
            if (c is '\0' or '\uFFFD' or '\uFFFF' or '\uFFFE' || char.IsSurrogate(c) || c < ' ') return null;
            if (c is >= '\uE000' and <= '\uF8FF') return GlyphNames.Private(c, Name);
            if (c is >= '\uFB00' and <= '\uFB06') return c switch { '\uFB00' => "ff", '\uFB01' => "fi", '\uFB02' => "fl", '\uFB03' => "ffi", '\uFB04' => "ffl", _ => "st" };
            return text;
        }
        return c is '\0' or '\uFFFD' or '\uFFFF' ? null : text.Contains('\0') ? text.Replace("\0", "") : text;
    }
}
