using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>A map from the codes in a string to characters or to numbers of glyphs (9.7.5, 9.10.3).</summary>
internal sealed class CMap
{
    private const int MostSpaces = 256;

    private readonly List<(int Bytes, uint Low, uint High)> _spaces = [];
    private readonly Dictionary<uint, string> _text = [];
    private readonly Dictionary<uint, int> _cids = [];
    // Ranges stay ranges: many a font says "0 to 65535" and a page uses ten of them.
    private readonly List<(uint Low, uint High, int Cid)> _ranges = [];
    private readonly List<(uint Low, uint High, byte[] First)> _textRanges = [];

    public bool HasText => _text.Count + _textRanges.Count > 0;
    public int Spaces => _spaces.Count;
    public bool IsVertical { get; private set; }

    public string? Text(uint code)
    {
        if (_text.TryGetValue(code, out var text)) return text;
        if (Holding(_textRanges, code, r => (r.Low, r.High)) is not (var low, _, var first)) return null;
        var bytes = (byte[])first.Clone();
        var add = code - low;
        for (var k = bytes.Length - 1; k >= 0 && add > 0; k--, add >>= 8)
        {
            add += bytes[k];
            bytes[k] = (byte)add;
        }
        return Characters(bytes);
    }

    public int Cid(uint code)
    {
        if (_cids.TryGetValue(code, out var cid)) return cid;
        if (Holding(_ranges, code, r => (r.Low, r.High)) is { } range) return range.Cid + (int)(code - range.Low);
        return _cids.Count + _ranges.Count == 0 ? (int)code : 0;
    }

    /// <summary>The narrowest of the sorted ranges around the code: one may lie in another, as an exception in a rule.</summary>
    private static T? Holding<T>(List<T> ranges, uint code, Func<T, (uint Low, uint High)> ends) where T : struct
    {
        int low = 0, high = ranges.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (ends(ranges[middle]).Low <= code) low = middle + 1; else high = middle;
        }
        for (var back = 0; back < 16 && low - 1 - back >= 0; back++) if (ends(ranges[low - 1 - back]).High >= code) return ranges[low - 1 - back];
        return null;
    }

    /// <summary>How many bytes the next code takes: every byte must lie between those of one of the ranges.</summary>
    public int LengthOfNext(ReadOnlySpan<byte> s)
    {
        uint code = 0;
        var least = 4;
        for (var n = 1; n <= 4 && n <= s.Length; n++)
        {
            code = code << 8 | s[n - 1];
            foreach (var (bytes, low, high) in _spaces)
            {
                least = Math.Min(least, bytes);
                if (bytes != n) continue;
                var fits = true;
                for (var shift = 0; shift < n * 8; shift += 8) fits &= (code >> shift & 255) >= (low >> shift & 255) && (code >> shift & 255) <= (high >> shift & 255);
                if (fits) return n;
            }
        }
        return Math.Min(least, s.Length);
    }

    public static CMap Read(ReadOnlyMemory<byte> file, ReadContext context)
    {
        var map = new CMap();
        var data = PdfFile.Segment(file);
        var lexer = new PdfLexer(data.Array!, 0, data.Count, false, context);
        var operands = new List<object?>();
        while (lexer.Next() is var next && next != PdfLexer.End)
        {
            if (next is not Keyword word)
            {
                if (operands.Count < 4096) operands.Add(next); // a section has at most 100 entries
                continue;
            }
            context.Held(24 * operands.Count);
            switch (word.Value)
            {
                case "endcodespacerange":
                    for (var i = 0; i + 1 < operands.Count && map._spaces.Count < MostSpaces; i += 2)
                        if (operands[i] is byte[] { Length: > 0 and <= 4 } low && operands[i + 1] is byte[] high && (low.Length, Code(low), Code(high)) is var space && !map._spaces.Contains(space)) map._spaces.Add(space);
                    break;
                case "endbfchar":
                    for (var i = 0; i + 1 < operands.Count; i += 2)
                        if (operands[i] is byte[] code && (operands[i + 1] is byte[] to ? Characters(to) : operands[i + 1] is Name name ? GlyphNames.Text(name.Value) : null) is { } text) map._text[Code(code)] = text;
                    break;
                case "endbfrange":
                    for (var i = 0; i + 2 < operands.Count; i += 3)
                        if (operands[i] is byte[] low && operands[i + 1] is byte[] high) map.AddRange(Code(low), Code(high), operands[i + 2]);
                    break;
                case "endcidchar":
                    for (var i = 0; i + 1 < operands.Count; i += 2)
                        if (operands[i] is byte[] code && operands[i + 1] is double cid) map._cids[Code(code)] = (int)Math.Min(cid, 65535);
                    break;
                case "endcidrange":
                    for (var i = 0; i + 2 < operands.Count; i += 3)
                        if (operands[i] is byte[] low && operands[i + 1] is byte[] high && operands[i + 2] is double cid) map._ranges.Add((Code(low), Code(high), (int)Math.Min(cid, 65535)));
                    break;
                case "def" when operands is [.., Name { Value: "WMode" }, 1.0]:
                    map.IsVertical = true;
                    break;
            }
            operands.Clear();
        }
        map._ranges.Sort((a, b) => (a.Low, b.High).CompareTo((b.Low, a.High)));
        map._textRanges.Sort((a, b) => (a.Low, b.High).CompareTo((b.Low, a.High)));
        return map;
    }

    private void AddRange(uint low, uint high, object? to)
    {
        if (high < low) return;
        if (to is List<object?> list)
        {
            for (var i = 0; i < list.Count && i <= high - low; i++) if (list[i] is byte[] one) _text[low + (uint)i] = Characters(one);
        }
        else if (to is byte[] { Length: > 0 } first)
        {
            if (low == high) _text[low] = Characters(first); else _textRanges.Add((low, high, first));
        }
    }

    private static uint Code(byte[] bytes)
    {
        uint code = 0;
        foreach (var b in bytes.AsSpan(0, Math.Min(4, bytes.Length))) code = code << 8 | b;
        return code;
    }

    private static string Characters(byte[] bytes) => bytes.Length == 1 ? ((char)bytes[0]).ToString() : Encoding.BigEndianUnicode.GetString(bytes, 0, Math.Min(bytes.Length & ~1, 128));
}
