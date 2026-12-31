using System.Buffers.Binary;

namespace Skan.Pdf;

/// <summary>How wide the letters of the 14 standard fonts are, for files that leave that out, as they may (ISO 32000-1, 9.6.2.2), and as the nearest guess for other fonts without widths.</summary>
internal readonly struct StandardWidths
{
    private const int Fonts = 6, Entry = 2 + 2 * Fonts;

    private static readonly Lazy<byte[]> Table = new(() => GlyphNames.Resource("widths"));

    private readonly int _font; // of the six; -1 for one where all are as wide, -2 and -3 for those of signs

    public StandardWidths(string name, int flags)
    {
        bool Has(string part) => name.Contains(part, StringComparison.OrdinalIgnoreCase);
        if (Has("Symbol")) _font = -2;
        else if (Has("Dingbats")) _font = -3;
        else if (Has("Cour") || Has("Mono") || (flags & 1) != 0) _font = -1;
        else
        {
            var isBold = Has("Bold") || Has("Black") || Has("Heavy") || (flags & 1 << 18) != 0;
            _font = Has("Times") || Has("Serif") && !Has("Sans") || (flags & 2) != 0 && !Has("Helvetica") && !Has("Arial") ? 2 + (isBold ? 1 : 0) + (Has("Italic") || Has("Oblique") || (flags & 64) != 0 ? 2 : 0) : isBold ? 1 : 0;
        }
    }

    /// <param name="code">The code of the letter.</param>
    /// <param name="text">What it stands for.</param>
    /// <returns>In heights of the font.</returns>
    public double Of(int code, string? text)
    {
        if (_font == -1) return 0.6;
        var table = Table.Value.AsSpan();
        var count = BinaryPrimitives.ReadUInt16LittleEndian(table);
        if (_font < -1) return BinaryPrimitives.ReadUInt16LittleEndian(table[(2 + count * Entry + (_font == -3 ? 512 : 0) + 2 * (code & 255))..]) / 1000.0;
        if (text is null) return 0.556;
        var width = 0;
        foreach (var c in text) width += Width(table[2..], count, c);
        return width / 1000.0;
    }

    private int Width(ReadOnlySpan<byte> table, int count, char c)
    {
        int low = 0, high = count - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var at = BinaryPrimitives.ReadUInt16LittleEndian(table[(middle * Entry)..]);
            if (at == c) return BinaryPrimitives.ReadUInt16LittleEndian(table[(middle * Entry + 2 + 2 * _font)..]);
            if (at < c) low = middle + 1; else high = middle - 1;
        }
        return 556;
    }
}
