using System.Text;

namespace Skan.Pdf;

// What a PDF is made of (ISO 32000-1, 7.3). Objects are plain .NET values: double for every number, bool, byte[] for a string, Name, Ref, List<object?> for an array,
// Dict and PdfStream; null is null.

internal sealed record Name(string Value);

/// <summary>A reference to an object written elsewhere in the file.</summary>
internal sealed record Ref(int Number, int Generation);

/// <summary>A word that is none of the above: an operator, or "obj", "stream" and the like.</summary>
internal sealed record Keyword(string Value);

/// <summary>A dictionary. Most have a few entries, so they are kept in a plain array, and only the larger ones get an index.</summary>
internal sealed class Dict
{
    private const int Indexed = 12;
    private KeyValuePair<string, object?>[] _items = [];
    private Dictionary<string, int>? _index;

    public int Count { get; private set; }

    public ReadOnlySpan<KeyValuePair<string, object?>> Items => _items.AsSpan(0, Count);

    public object? this[string key]
    {
        get => Find(key) is >= 0 and var at ? _items[at].Value : null;
        set
        {
            if (Find(key) is >= 0 and var at) { _items[at] = new(key, value); return; }
            if (Count == _items.Length) Array.Resize(ref _items, Math.Max(4, Count * 2));
            _items[Count] = new(key, value);
            _index?.Add(key, Count);
            if (++Count == Indexed)
            {
                _index = new(Indexed * 2);
                for (var i = 0; i < Count; i++) _index.Add(_items[i].Key, i);
            }
        }
    }

    public bool Has(string key) => Find(key) >= 0;

    private int Find(string key)
    {
        if (_index is not null) return _index.TryGetValue(key, out var found) ? found : -1;
        for (var i = 0; i < Count; i++) if (_items[i].Key == key) return i;
        return -1;
    }
}

/// <summary>A stream: its dictionary and where its raw bytes are. The number is -1 when it is not encrypted, as inside an object stream.</summary>
internal sealed class PdfStream(Dict dict, int start, int length, int number, int generation)
{
    public Dict Dict { get; } = dict;
    public int Start { get; } = start;
    public int Length { get; } = length;
    public int Number { get; } = number;
    public int Generation { get; } = generation;
}

/// <summary>Text strings outside of the pages (7.9.2.2): UTF-16 or UTF-8 when they say so, otherwise PDFDocEncoding.</summary>
internal static class PdfText
{
    // 0x18 to 0x1F and 0x80 to 0x9F; the rest of PDFDocEncoding is Latin-1, but for the euro at 0xA0.
    private const string Low = "\u02D8\u02C7\u02C6\u02D9\u02DD\u02DB\u02DA\u02DC";
    private const string High = "\u2022\u2020\u2021\u2026\u2014\u2013\u0192\u2044\u2039\u203A\u2212\u2030\u201E\u201C\u201D\u2018\u2019\u201A\u2122\uFB01\uFB02\u0141\u0152\u0160\u0178\u017D\u0131\u0142\u0153\u0161\u017E\uFFFD";

    public static string Decode(ReadOnlySpan<byte> b)
    {
        if (b.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return WithoutLanguage(Encoding.BigEndianUnicode.GetString(b[2..]));
        if (b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return WithoutLanguage(Encoding.Unicode.GetString(b[2..]));
        if (b.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(b[3..]);
        var text = new StringBuilder(b.Length);
        foreach (var c in b) text.Append(c is >= 0x18 and < 0x20 ? Low[c - 0x18] : c is >= 0x80 and < 0xA0 ? High[c - 0x80] : c == 0xA0 ? '\u20AC' : (char)c);
        return text.ToString();
    }

    /// <summary>Takes out the mark of a language, which stands between two escape characters.</summary>
    private static string WithoutLanguage(string text)
    {
        if (!text.Contains('\u001B')) return text;
        var kept = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length; at++)
        {
            if (text[at] != '\u001B') kept.Append(text[at]);
            else if (text.AsSpan(at + 1, Math.Min(8, text.Length - at - 1)).IndexOf('\u001B') is >= 0 and var length) at += length + 1;
        }
        return kept.ToString();
    }
}
