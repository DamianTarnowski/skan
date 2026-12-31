using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

// Fonts inside a PDF, read only for one thing: which character each glyph draws, when the PDF does not say. Reading past the end gives zeros, so a cut font is a font with
// less in it and never an exception.

internal readonly struct FontBytes(ReadOnlyMemory<byte> data)
{
    public int Length => data.Length;
    public int U8(long at) => at >= 0 && at < data.Length ? data.Span[(int)at] : 0;
    public int U16(long at) => U8(at) << 8 | U8(at + 1);
    public uint U32(long at) => (uint)(U16(at) << 16 | U16(at + 2));

    public string Latin(long at, long length) => at >= 0 && length is > 0 and <= 128 && at + length <= data.Length ? Encoding.Latin1.GetString(data.Span.Slice((int)at, (int)length)) : "";
}

/// <summary>Type 1: the encoding stands in the part that is not encrypted.</summary>
internal static class Type1Font
{
    /// <summary>The name of the glyph of each code, or null when the font does not say.</summary>
    public static string?[]? Encoding(ReadOnlyMemory<byte> font, ReadContext context)
    {
        var span = font.Span;
        var at = span.IndexOf("/Encoding"u8);
        if (at < 0) return null;
        var end = span.IndexOf("eexec"u8);
        var data = PdfFile.Segment(font);
        var lexer = new PdfLexer(data.Array!, at + 9, end < 0 ? data.Count : end, false, context);
        if (lexer.Next() is Keyword { Value: "StandardEncoding" }) return null; // which is what is used when there is none
        var names = new string?[256];
        while (true)
        {
            var next = lexer.Next();
            if (next == PdfLexer.End || next is Keyword { Value: "def" or "readonly" }) return names;
            if (next is Keyword { Value: "dup" } && lexer.Next() is double and >= 0 and < 256 and var code && lexer.Next() is Name name) names[(int)code] = name.Value;
        }
    }
}

/// <summary>CFF, the compact form of Type 1 (Adobe Technical Note 5176).</summary>
internal sealed class CffFont
{
    private readonly FontBytes _d;
    private readonly List<(long Start, long End)> _strings;
    private readonly int[] _ids = []; // of the names, by glyph
    private readonly long _encoding;

    /// <summary>Whether its glyphs have numbers instead of names, as in fonts for Chinese, Japanese and Korean.</summary>
    public bool IsCid { get; }

    public CffFont(ReadOnlyMemory<byte> font, ReadContext context)
    {
        _d = new(font);
        long at = _d.U8(2);
        Index(ref at, context);
        var tops = Index(ref at, context);
        _strings = Index(ref at, context);
        if (tops.Count == 0) return;
        long charset = 0, glyphs = 0;
        var operands = new List<int>();
        for (var p = tops[0].Start; p < tops[0].End;)
        {
            context.Work();
            var b = _d.U8(p++);
            switch (b)
            {
                case <= 21:
                    if (b == 12) IsCid |= _d.U8(p++) == 30;
                    else if (operands.Count > 0)
                    {
                        if (b == 15) charset = operands[^1];
                        else if (b == 16) _encoding = operands[^1];
                        else if (b == 17) glyphs = operands[^1];
                    }
                    operands.Clear();
                    break;
                case 28:
                    operands.Add((short)_d.U16(p));
                    p += 2;
                    break;
                case 29:
                    operands.Add((int)_d.U32(p));
                    p += 4;
                    break;
                case 30: // a real number, which none of the three is
                    while (p < tops[0].End && (_d.U8(p) & 15) != 15 && _d.U8(p) >> 4 != 15) p++;
                    p++;
                    operands.Add(0);
                    break;
                case <= 246:
                    operands.Add(b - 139);
                    break;
                case <= 250:
                    operands.Add((b - 247) * 256 + _d.U8(p++) + 108);
                    break;
                default:
                    operands.Add(-(b - 251) * 256 - _d.U8(p++) - 108);
                    break;
            }
        }
        if (glyphs <= 0) return;
        _ids = new int[_d.U16(glyphs)];
        context.Work(_ids.Length);
        if (charset <= 2)
        {
            if (charset == 0) for (var i = 0; i < _ids.Length; i++) _ids[i] = i;
            return;
        }
        var format = _d.U8(charset++);
        for (var glyph = 1; glyph < _ids.Length && charset < _d.Length;)
        {
            var id = _d.U16(charset);
            charset += 2;
            var more = 0;
            if (format == 1) more = _d.U8(charset++);
            else if (format == 2)
            {
                more = _d.U16(charset);
                charset += 2;
            }
            for (var i = 0; i <= more && glyph < _ids.Length; i++) _ids[glyph++] = id + i;
        }
    }

    public string? NameOf(int glyph) => IsCid || (uint)glyph >= (uint)_ids.Length ? null : Name(_ids[glyph]);

    /// <summary>The number a glyph has in the collection of the font.</summary>
    public int CidOf(int glyph) => (uint)glyph < (uint)_ids.Length ? _ids[glyph] : glyph;

    private string? Name(int id)
    {
        var standard = GlyphNames.Cff;
        if (id < standard.Length) return standard[id];
        id -= standard.Length;
        return id < _strings.Count ? _d.Latin(_strings[id].Start, _strings[id].End - _strings[id].Start) : null;
    }

    /// <summary>The name of the glyph of each code, or null when it is the standard encoding.</summary>
    public string?[]? Encoding()
    {
        if (IsCid || _encoding <= 1) return null;
        var names = new string?[256];
        var at = _encoding;
        int format = _d.U8(at++), count = _d.U8(at++);
        if ((format & 127) == 0)
        {
            for (var i = 1; i <= count; i++) names[_d.U8(at++)] = NameOf(i);
        }
        else
        {
            for (int i = 0, glyph = 1; i < count; i++)
            {
                int first = _d.U8(at++), more = _d.U8(at++);
                for (var k = 0; k <= more; k++, glyph++) if (first + k < 256) names[first + k] = NameOf(glyph);
            }
        }
        if ((format & 128) != 0)
            for (count = _d.U8(at++); count > 0; count--, at += 3) names[_d.U8(at)] = Name(_d.U16(at + 1));
        return names;
    }

    private List<(long Start, long End)> Index(ref long at, ReadContext context)
    {
        var list = new List<(long, long)>();
        var count = _d.U16(at);
        at += 2;
        if (count == 0) return list;
        context.Work(count);
        var size = Math.Clamp(_d.U8(at++), 1, 4);
        long table = at, from = at + (count + 1L) * size - 1;
        long Offset(int i)
        {
            long value = 0;
            for (var k = 0; k < size; k++) value = value << 8 | (uint)_d.U8(table + (long)i * size + k);
            return value;
        }
        var end = from + Offset(0);
        for (var i = 1; i <= count; i++)
        {
            var start = end;
            end = from + Offset(i);
            if (end < start || end > _d.Length) break;
            list.Add((start, end));
        }
        at = from + Offset(count);
        return list;
    }
}

/// <summary>TrueType: the table from characters to glyphs, read backwards, and the names of the glyphs.</summary>
internal sealed class TrueTypeFont
{
    private const int MostTables = 64;
    // The glyph names of a Macintosh font: 3 to 97 are ASCII, 98 to 225 the upper half of MacRoman, and these are the rest.
    private const string MacNamesFrom226 = "ŁłŠšŽž¦ÐðÝýÞþ−×¹²³½¼¾₣ĞğİŞşĆćČčđ";

    private readonly FontBytes _d;
    private readonly Dictionary<int, int> _characters = []; // by glyph; numbers instead of strings, because a font may have 60 thousand and a page use ten
    private readonly Dictionary<int, string> _names = [];
    private readonly Dictionary<int, int> _symbols = []; // glyphs of codes, for a font of signs

    public TrueTypeFont(ReadOnlyMemory<byte> font, ReadContext context)
    {
        _d = new(font);
        long cmap = 0, post = 0;
        for (var i = 0; i < Math.Min(MostTables, _d.U16(4)); i++)
        {
            var tag = _d.U32(12 + i * 16);
            if (tag == 0x636D6170) cmap = _d.U32(12 + i * 16 + 8);
            else if (tag == 0x706F7374) post = _d.U32(12 + i * 16 + 8);
        }
        if (cmap > 0) ReadCharacters(cmap, context);
        if (post > 0 && _d.U32(post) == 0x00020000) ReadNames(post, context);
    }

    /// <summary>What a glyph draws.</summary>
    public string? Text(int glyph) => _characters.TryGetValue(glyph, out var code) ? char.ConvertFromUtf32(code) : _names.GetValueOrDefault(glyph);

    /// <summary>What the glyph of a code draws in a font whose codes are its own.</summary>
    public string? TextOfCode(int code) => _symbols.TryGetValue(code, out var glyph) || _symbols.TryGetValue(code + 0xF000, out glyph) ? Text(glyph) : null;

    private void ReadCharacters(long cmap, ReadContext context)
    {
        long best = 0, symbols = 0;
        var rank = 0;
        for (var i = 0; i < Math.Min(MostTables, _d.U16(cmap + 2)); i++)
        {
            int platform = _d.U16(cmap + 4 + i * 8), encoding = _d.U16(cmap + 6 + i * 8);
            var at = cmap + _d.U32(cmap + 8 + i * 8);
            var r = (platform, encoding) switch { (3, 10) => 4, (3, 1) => 3, (0, _) => 2, _ => 0 };
            if (r > rank) (rank, best) = (r, at);
            if (platform == 3 && encoding == 0 || platform == 1 && symbols == 0) symbols = at;
        }
        if (best > 0)
            foreach (var (code, glyph) in Pairs(best, context))
                if (code is > 32 and < 0x110000 and not (>= 0xD800 and < 0xF900) && _characters.TryAdd(glyph, code)) context.Held(24);
        if (symbols > 0)
            foreach (var (code, glyph) in Pairs(symbols, context)) if (_symbols.TryAdd(code, glyph)) context.Held(24);
    }

    private IEnumerable<(int Code, int Glyph)> Pairs(long at, ReadContext context)
    {
        switch (_d.U16(at))
        {
            case 0:
                for (var code = 0; code < 256; code++) if (_d.U8(at + 6 + code) is > 0 and var glyph) yield return (code, glyph);
                break;
            case 4:
                var segments = _d.U16(at + 6) / 2;
                long ends = at + 14, starts = ends + segments * 2 + 2, deltas = starts + segments * 2, offsets = deltas + segments * 2;
                for (var i = 0; i < segments; i++)
                {
                    int first = _d.U16(starts + i * 2), last = _d.U16(ends + i * 2), delta = _d.U16(deltas + i * 2), offset = _d.U16(offsets + i * 2);
                    context.Work(1 + Math.Max(0, last - first));
                    for (var code = first; code <= last && code < 0xFFFF; code++)
                    {
                        var glyph = offset == 0 ? code + delta & 0xFFFF : _d.U16(offsets + i * 2 + offset + (code - first) * 2);
                        if (offset != 0 && glyph != 0) glyph = glyph + delta & 0xFFFF;
                        if (glyph != 0) yield return (code, glyph);
                    }
                }
                break;
            case 6:
                context.Work(_d.U16(at + 8));
                for (int code = _d.U16(at + 6), i = 0; i < _d.U16(at + 8); i++) if (_d.U16(at + 10 + i * 2) is > 0 and var glyph) yield return (code + i, glyph);
                break;
            case 12:
                var groups = Math.Min(_d.U32(at + 12), (uint)_d.Length / 12);
                for (uint i = 0; i < groups; i++)
                {
                    long first = _d.U32(at + 16 + i * 12), last = _d.U32(at + 20 + i * 12), glyph = _d.U32(at + 24 + i * 12);
                    if (last < first || last > 0x10FFFF || glyph > 0xFFFF) continue;
                    context.Work(1 + last - first);
                    for (var code = first; code <= last; code++) yield return ((int)code, (int)(glyph + code - first));
                }
                break;
        }
    }

    private void ReadNames(long post, ReadContext context)
    {
        var count = _d.U16(post + 32);
        context.Work(count);
        var own = new List<string>();
        for (var at = post + 34 + count * 2L; at < _d.Length && own.Count < count; at += 1 + _d.U8(at)) own.Add(_d.Latin(at + 1, _d.U8(at)));
        for (var glyph = 1; glyph < count; glyph++)
        {
            var index = _d.U16(post + 34 + glyph * 2L);
            var text = index switch
            {
                < 4 => null,
                < 98 => ((char)(index + 29)).ToString(),
                < 226 => GlyphNames.Mac[index + 30],
                < 258 => MacNamesFrom226[index - 226].ToString(),
                _ => index - 258 < own.Count ? GlyphNames.Text(own[index - 258]) : null,
            };
            if (text is not null) _names.TryAdd(glyph, text);
        }
    }
}
