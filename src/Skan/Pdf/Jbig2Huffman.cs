using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Reads bits, the highest of each byte first. After the end come zeros and <see cref="Overrun"/> says so.</summary>
internal ref struct Jbig2Bits(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private long _at;

    public readonly bool Overrun => _at > _data.Length * 8L;

    /// <summary>The data from the next whole byte on.</summary>
    public readonly ReadOnlySpan<byte> Rest => _data[(int)Math.Min(_data.Length, _at + 7 >> 3)..];

    public int Bit()
    {
        var bit = _at >> 3 < _data.Length ? _data[(int)(_at >> 3)] >> (int)(7 - (_at & 7)) & 1 : 0;
        _at++;
        return bit;
    }

    public long Take(int count)
    {
        long value = 0;
        for (; count > 0; count--) value = value << 1 | (uint)Bit();
        return value;
    }

    /// <summary>Goes to the next whole byte and then past so many.</summary>
    public void Align(long bytes = 0) => _at = (_at + 7 >> 3) + bytes << 3;
}

/// <summary>A table of Huffman codes for numbers (T.88, annex B): a code says the range, and the bits after it the place in the range.</summary>
internal sealed class Jbig2Table
{
    /// <summary>The number is out of band, which ends a list.</summary>
    private const int EndLine = -1;

    /// <summary>The longest code that is understood. The format of tables could say more, but no encoder has a use for them.</summary>
    private const int LongestCode = 32;

    /// <summary>A range of numbers: the first, how many bits of code, how many bits after it, and whether it goes down from the first instead of up.</summary>
    internal readonly record struct Line(long Low, int Code, int Range, bool Down = false);

    // Codes of one length follow each other in the order of their lines, so for each length it is enough to know the first code and how many there are.
    private readonly long[] _first = new long[LongestCode + 1];
    private readonly int[] _count = new int[LongestCode + 1], _start = new int[LongestCode + 1];
    private readonly Line[] _sorted;

    public Jbig2Table(ReadOnlySpan<Line> lines)
    {
        foreach (var line in lines) _count[line.Code]++;
        _count[0] = 0;
        for (var length = 1; length <= LongestCode; length++)
        {
            _first[length] = _first[length - 1] + _count[length - 1] << 1;
            _start[length] = _start[length - 1] + _count[length - 1];
        }
        _sorted = new Line[_start[LongestCode] + _count[LongestCode]];
        var next = (int[])_start.Clone();
        foreach (var line in lines)
            if (line.Code > 0) _sorted[next[line.Code]++] = line;
    }

    /// <summary>A number or <see cref="Jbig2Number.End"/>. False when the bits are no code of this table.</summary>
    public bool Read(ref Jbig2Bits bits, out long value)
    {
        long code = 0;
        for (var length = 1; length <= LongestCode; length++)
        {
            code = code << 1 | (uint)bits.Bit();
            var index = code - _first[length];
            if (index < 0 || index >= _count[length]) continue;
            var line = _sorted[_start[length] + (int)index];
            value = line.Range == EndLine ? Jbig2Number.End : line.Down ? line.Low - bits.Take(line.Range) : line.Low + bits.Take(line.Range);
            return !bits.Overrun;
        }
        value = 0;
        return false;
    }

    /// <summary>A table sent in the file (B.2). Null when it is damaged.</summary>
    public static Jbig2Table? Parse(ReadOnlySpan<byte> data, ReadContext context)
    {
        if (data.Length < 9) return null;
        int flags = data[0], codeBits = (flags >> 1 & 7) + 1, rangeBits = (flags >> 4 & 7) + 1;
        long low = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data[1..]), high = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data[5..]);
        var bits = new Jbig2Bits(data[9..]);
        var lines = new List<Line>();
        for (var from = low; from < high;) // each line takes at least two bits, so there are no more than the data have
        {
            context.Work();
            var line = new Line(from, (int)bits.Take(codeBits), (int)bits.Take(rangeBits));
            if (bits.Overrun || line.Code > LongestCode || line.Range > 32) return null;
            lines.Add(line);
            from += 1L << line.Range;
        }
        lines.Add(new(low - 1, (int)bits.Take(codeBits), 32, Down: true));
        lines.Add(new(high, (int)bits.Take(codeBits), 32));
        if ((flags & 1) != 0) lines.Add(new(0, (int)bits.Take(codeBits), EndLine));
        if (bits.Overrun || lines.Exists(l => l.Code > LongestCode)) return null;
        context.Unpacked(lines.Count * 48L);
        return new(lines.ToArray());
    }

    /// <summary>The codes of the symbols a text may use (7.4.3.1.7): their lengths, packed like those in deflate. Null when they are damaged.</summary>
    public static Jbig2Table? ParseSymbols(ref Jbig2Bits bits, int symbols, ReadContext context)
    {
        var runs = new Line[35];
        for (var i = 0; i < runs.Length; i++) runs[i] = new(i, (int)bits.Take(4), 0);
        var lengths = new Jbig2Table(runs);
        context.Unpacked(symbols * 48L);
        var lines = new Line[symbols];
        for (var i = 0; i < symbols;)
        {
            context.Work();
            if (!lengths.Read(ref bits, out var code)) return null;
            var (length, count) = code switch
            {
                < 32 => ((int)code, 1),
                32 => (i > 0 ? lines[i - 1].Code : 0, (int)bits.Take(2) + 3),
                33 => (0, (int)bits.Take(3) + 3),
                _ => (0, (int)bits.Take(7) + 11),
            };
            if (count > symbols - i) return null;
            for (; count > 0; count--, i++) lines[i] = new(i, length, 0);
        }
        bits.Align();
        return bits.Overrun ? null : new(lines);
    }

    private static readonly Jbig2Table?[] Made = new Jbig2Table?[16];

    /// <summary>One of the tables everybody has (B.5), by its number from 1 to 15.</summary>
    public static Jbig2Table Standard(int number) => Made[number] ??= new(number switch
    {
        1 => [new(0, 1, 4), new(16, 2, 8), new(272, 3, 16), new(65808, 3, 32)],
        2 => [new(0, 1, 0), new(1, 2, 0), new(2, 3, 0), new(3, 4, 3), new(11, 5, 6), new(75, 6, 32), new(0, 6, EndLine)],
        3 =>
        [
            new(-256, 8, 8), new(0, 1, 0), new(1, 2, 0), new(2, 3, 0), new(3, 4, 3), new(11, 5, 6), new(-257, 8, 32, true), new(75, 7, 32),
            new(0, 6, EndLine),
        ],
        4 => [new(1, 1, 0), new(2, 2, 0), new(3, 3, 0), new(4, 4, 3), new(12, 5, 6), new(76, 5, 32)],
        5 => [new(-255, 7, 8), new(1, 1, 0), new(2, 2, 0), new(3, 3, 0), new(4, 4, 3), new(12, 5, 6), new(-256, 7, 32, true), new(76, 6, 32)],
        6 =>
        [
            new(-2048, 5, 10), new(-1024, 4, 9), new(-512, 4, 8), new(-256, 4, 7), new(-128, 5, 6), new(-64, 5, 5), new(-32, 4, 5),
            new(0, 2, 7), new(128, 3, 7), new(256, 3, 8), new(512, 4, 9), new(1024, 4, 10), new(-2049, 6, 32, true), new(2048, 6, 32),
        ],
        7 =>
        [
            new(-1024, 4, 9), new(-512, 3, 8), new(-256, 4, 7), new(-128, 5, 6), new(-64, 5, 5), new(-32, 4, 5), new(0, 4, 5), new(32, 5, 5),
            new(64, 5, 6), new(128, 4, 7), new(256, 3, 8), new(512, 3, 9), new(1024, 3, 10), new(-1025, 5, 32, true), new(2048, 5, 32),
        ],
        8 =>
        [
            new(-15, 8, 3), new(-7, 9, 1), new(-5, 8, 1), new(-3, 9, 0), new(-2, 7, 0), new(-1, 4, 0), new(0, 2, 1), new(2, 5, 0), new(3, 6, 0),
            new(4, 3, 4), new(20, 6, 1), new(22, 4, 4), new(38, 4, 5), new(70, 5, 6), new(134, 5, 7), new(262, 6, 7), new(390, 7, 8),
            new(646, 6, 10), new(-16, 9, 32, true), new(1670, 9, 32), new(0, 2, EndLine),
        ],
        9 =>
        [
            new(-31, 8, 4), new(-15, 9, 2), new(-11, 8, 2), new(-7, 9, 1), new(-5, 7, 1), new(-3, 4, 1), new(-1, 3, 1), new(1, 3, 1), new(3, 5, 1),
            new(5, 6, 1), new(7, 3, 5), new(39, 6, 2), new(43, 4, 5), new(75, 4, 6), new(139, 5, 7), new(267, 5, 8), new(523, 6, 8), new(779, 7, 9),
            new(1291, 6, 11), new(-32, 9, 32, true), new(3339, 9, 32), new(0, 2, EndLine),
        ],
        10 =>
        [
            new(-21, 7, 4), new(-5, 8, 0), new(-4, 7, 0), new(-3, 5, 0), new(-2, 2, 2), new(2, 5, 0), new(3, 6, 0), new(4, 7, 0), new(5, 8, 0),
            new(6, 2, 6), new(70, 5, 5), new(102, 6, 5), new(134, 6, 6), new(198, 6, 7), new(326, 6, 8), new(582, 6, 9), new(1094, 6, 10),
            new(2118, 7, 11), new(-22, 8, 32, true), new(4166, 8, 32), new(0, 2, EndLine),
        ],
        11 =>
        [
            new(1, 1, 0), new(2, 2, 1), new(4, 4, 0), new(5, 4, 1), new(7, 5, 1), new(9, 5, 2), new(13, 6, 2), new(17, 7, 2), new(21, 7, 3),
            new(29, 7, 4), new(45, 7, 5), new(77, 7, 6), new(141, 7, 32),
        ],
        12 =>
        [
            new(1, 1, 0), new(2, 2, 0), new(3, 3, 1), new(5, 5, 0), new(6, 5, 1), new(8, 6, 1), new(10, 7, 0), new(11, 7, 1), new(13, 7, 2),
            new(17, 7, 3), new(25, 7, 4), new(41, 8, 5), new(73, 8, 32),
        ],
        13 =>
        [
            new(1, 1, 0), new(2, 3, 0), new(3, 4, 0), new(4, 5, 0), new(5, 4, 1), new(7, 3, 3), new(15, 6, 1), new(17, 6, 2), new(21, 6, 3),
            new(29, 6, 4), new(45, 6, 5), new(77, 7, 6), new(141, 7, 32),
        ],
        14 => [new(-2, 3, 0), new(-1, 3, 0), new(0, 1, 0), new(1, 3, 0), new(2, 3, 0)],
        _ =>
        [
            new(-24, 7, 4), new(-8, 6, 2), new(-4, 5, 1), new(-2, 4, 0), new(-1, 3, 0), new(0, 1, 0), new(1, 3, 0), new(2, 4, 0), new(3, 5, 1),
            new(5, 6, 2), new(9, 7, 4), new(-25, 7, 32, true), new(25, 7, 32),
        ],
    });
}
