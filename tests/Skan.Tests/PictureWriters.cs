using Skan.Pdf;

namespace Skan.Tests;

/// <summary>A black and white picture for the tests, white outside.</summary>
internal sealed class Drawing(int width, int height)
{
    private readonly bool[,] _black = new bool[width, height];

    public int Width { get; } = width;
    public int Height { get; } = height;

    public bool this[int x, int y]
    {
        get => x >= 0 && y >= 0 && x < Width && y < Height && _black[x, y];
        set => _black[x, y] = value;
    }

    /// <summary>Boxes with some dust, always the same for the same seed.</summary>
    public static Drawing Make(int width, int height, int seed)
    {
        var random = new Random(seed);
        var d = new Drawing(width, height);
        for (var i = 0; i < 1 + width * height / 400; i++)
        {
            int x = random.Next(width), y = random.Next(height), w = random.Next(1, 30), h = random.Next(1, 12);
            for (var a = x; a < Math.Min(width, x + w); a++)
                for (var b = y; b < Math.Min(height, y + h); b++) d[a, b] = true;
        }
        for (var i = 0; i < width * height / 50; i++) d[random.Next(width), random.Next(height)] ^= true;
        return d;
    }

    /// <summary>Lays another over this one; both black is white again when <paramref name="xor"/>.</summary>
    public Drawing With(Drawing other, int x, int y, bool xor = false)
    {
        for (var a = 0; a < other.Width; a++)
            for (var b = 0; b < other.Height; b++)
                if (other[a, b] && x + a >= 0 && x + a < Width && y + b >= 0 && y + b < Height) this[x + a, y + b] = !xor || !this[x + a, y + b];
        return this;
    }

    /// <summary>The rows as a PDF filter gives them back: black is 0, and here the bits after the last pixel are 1.</summary>
    public byte[] Rows()
    {
        var stride = (Width + 7) / 8;
        var rows = new byte[stride * Height];
        Array.Fill(rows, (byte)0xFF);
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                if (this[x, y]) rows[y * stride + x / 8] &= (byte)~(0x80 >> x % 8);
        return rows;
    }
}

internal sealed class BitWriter
{
    private readonly List<byte> _bytes = [];
    private int _free;

    public byte[] ToArray() => [.. _bytes];

    public BitWriter Put(string bits)
    {
        foreach (var c in bits)
        {
            if (c == ' ') continue;
            if (_free == 0)
            {
                _bytes.Add(0);
                _free = 8;
            }
            _free--;
            if (c == '1') _bytes[^1] |= (byte)(1 << _free);
        }
        return this;
    }

    public BitWriter Put(long value, int bits) => Put(bits == 0 ? "" : Convert.ToString(value, 2).PadLeft(bits, '0')[^bits..]);

    public BitWriter Align()
    {
        _free = 0;
        return this;
    }

    public BitWriter Put(byte[] bytes)
    {
        Align();
        _bytes.AddRange(bytes);
        return this;
    }
}

/// <summary>Packs a drawing as a fax machine would (ITU-T T.4 and T.6).</summary>
internal static class FaxWriter
{
    private const string Mark = "000000000001";

    public static byte[] Group4(Drawing d, bool align = false, bool end = true)
    {
        var bits = new BitWriter();
        for (var y = 0; y < d.Height; y++)
        {
            if (align) bits.Align();
            AfterAbove(bits, d, y);
        }
        if (end) bits.Put(Mark + Mark);
        return bits.ToArray();
    }

    /// <summary>Group 3: with <paramref name="k"/> above 0 only every k-th row stands alone.</summary>
    public static byte[] Group3(Drawing d, int k = 0, bool marks = true, bool align = false)
    {
        var bits = new BitWriter();
        for (var y = 0; y < d.Height; y++)
        {
            if (align) bits.Align();
            if (marks) bits.Put(Mark);
            if (k > 0) bits.Put(y % k == 0 ? "1" : "0");
            if (k > 0 && y % k != 0) AfterAbove(bits, d, y);
            else
                for (int x = 0, colour = 0; x < d.Width; colour ^= 1)
                {
                    var run = 0;
                    while (x + run < d.Width && d[x + run, y] == (colour == 1)) run++;
                    Run(bits, run, colour == 1);
                    x += run;
                }
        }
        if (marks)
            for (var i = 0; i < 6; i++) bits.Put(Mark + (k > 0 ? "1" : ""));
        return bits.ToArray();
    }

    private static void Run(BitWriter bits, int run, bool black)
    {
        var codes = (black ? CcittFax.BlackCodes : CcittFax.WhiteCodes).Split(' ');
        for (; run > 2560; run -= 2560) bits.Put(codes[63 + 40]);
        if (run >= 64) bits.Put(codes[63 + run / 64]);
        bits.Put(codes[run % 64]);
    }

    private static void AfterAbove(BitWriter bits, Drawing d, int y)
    {
        // The next place after `x` where the row changes, to the colour given if that matters; x may be the imaginary white pixel before the row.
        int Change(int x, int row, bool? to = null)
        {
            for (x++; x < d.Width; x++)
                if (d[x, row] != d[x - 1, row] && (to is null || d[x, row] == to)) return x;
            return d.Width;
        }
        var black = false;
        for (var a0 = -1; a0 < d.Width;)
        {
            int a1 = a0 < 0 ? d[0, y] ? 0 : Change(0, y) : Next(a0), b1 = Change(a0, y - 1, !black), b2 = Change(b1, y - 1);
            if (b2 < a1)
            {
                bits.Put("0001");
                a0 = b2;
            }
            else if (Math.Abs(a1 - b1) <= 3)
            {
                bits.Put((a1 - b1) switch { 0 => "1", 1 => "011", 2 => "000011", 3 => "0000011", -1 => "010", -2 => "000010", _ => "0000010" });
                a0 = a1;
                black = !black;
            }
            else
            {
                var a2 = Change(a1, y);
                bits.Put("001");
                Run(bits, a1 - Math.Max(a0, 0), black);
                Run(bits, a2 - a1, !black);
                a0 = a2;
            }
        }

        int Next(int x)
        {
            while (x < d.Width && d[x, y] == black) x++;
            return x;
        }
    }
}

/// <summary>The arithmetic encoder of T.88, E.2, and what is written with it.</summary>
internal sealed class ArithmeticWriter
{
    private readonly List<byte> _bytes = [0]; // the byte before the first, which is dropped
    private readonly Dictionary<string, byte[]> _numbers = [];
    private uint _c, _a = 0x8000;
    private int _left = 12;

    public void Decide(ref byte state, int answer)
    {
        var entry = Jbig2Arithmetic.States[state];
        uint chance = entry >> 16;
        _a -= chance;
        if (answer == (state & 1))
        {
            if ((_a & 0x8000) != 0)
            {
                _c += chance;
                return;
            }
            if (_a < chance) _a = chance;
            else _c += chance;
            state = (byte)(entry >> 8);
        }
        else
        {
            if (_a < chance) _c += chance;
            else _a = chance;
            state = (byte)entry;
        }
        do
        {
            _a <<= 1;
            _c <<= 1;
            if (--_left == 0) ByteOut();
        }
        while ((_a & 0x8000) == 0);
    }

    private void ByteOut()
    {
        if (_bytes[^1] != 0xFF && _c >= 0x8000000)
        {
            _bytes[^1]++;
            _c &= 0x7FFFFFF;
        }
        var stuffed = _bytes[^1] == 0xFF;
        _bytes.Add((byte)(_c >> (stuffed ? 20 : 19)));
        _c &= stuffed ? 0xFFFFFu : 0x7FFFFu;
        _left = stuffed ? 7 : 8;
    }

    public byte[] Finish()
    {
        var most = _c + _a;
        _c |= 0xFFFF;
        if (_c >= most) _c -= 0x8000;
        _c <<= _left;
        ByteOut();
        _c <<= _left;
        ByteOut();
        if (_bytes[^1] != 0xFF) _bytes.Add(0xFF);
        _bytes.Add(0xAC);
        return [.. _bytes[1..]];
    }

    /// <summary>A number of the kind named (annex A), null for the end of a list.</summary>
    public ArithmeticWriter Number(string kind, long? value)
    {
        if (!_numbers.TryGetValue(kind, out var states)) _numbers[kind] = states = new byte[512];
        var size = Math.Abs(value ?? 0);
        var (prefix, bits, from) = size switch
        {
            < 4 => ("0", 2, 0), < 20 => ("10", 4, 4), < 84 => ("110", 6, 20), < 340 => ("1110", 8, 84), < 4436 => ("11110", 12, 340), _ => ("11111", 32, 4436),
        };
        var before = 1;
        foreach (var c in (value is null or < 0 ? "1" : "0") + prefix + Convert.ToString(size - from, 2).PadLeft(bits, '0'))
        {
            Decide(ref states[before], c - '0');
            before = before < 256 ? before << 1 | c - '0' : (before << 1 | c - '0') & 511 | 256;
        }
        return this;
    }

    public ArithmeticWriter Symbol(int number, int bits)
    {
        if (!_numbers.TryGetValue("symbol", out var states)) _numbers["symbol"] = states = new byte[1 << bits];
        for (int i = bits - 1, before = 1; i >= 0; i--)
        {
            Decide(ref states[before], number >> i & 1);
            before = before << 1 | number >> i & 1;
        }
        return this;
    }

    // From the highest bit down, as in figures 3 to 6; the movable ones come from outside.
    private static readonly (int X, int Y)[][] Neighbours =
    [
        [(-2, -2), (-1, -2), (0, -2), (1, -2), (2, -2), (-3, -1), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (3, -1), (-4, 0), (-3, 0), (-2, 0), (-1, 0)],
        [(-1, -2), (0, -2), (1, -2), (2, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (3, -1), (-3, 0), (-2, 0), (-1, 0)],
        [(-1, -2), (0, -2), (1, -2), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (-2, 0), (-1, 0)],
        [(-3, -1), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (-4, 0), (-3, 0), (-2, 0), (-1, 0)],
    ];

    private static readonly int[][] Movable = [[11, 5, 4, 0], [9], [7], [5]];
    private static readonly int[] Typical = [0x9B25, 0x0795, 0x00E5, 0x0195];

    public static sbyte[] Usual(int template) => [.. Movable[template].SelectMany(i => new[] { (sbyte)Neighbours[template][i].X, (sbyte)Neighbours[template][i].Y })];

    public ArithmeticWriter Direct(Drawing d, int template, bool typical, sbyte[] places, byte[] states)
    {
        var from = ((int X, int Y)[])Neighbours[template].Clone();
        for (var i = 0; i < Movable[template].Length; i++) from[Movable[template][i]] = (places[2 * i], places[2 * i + 1]);
        var last = false;
        for (var y = 0; y < d.Height; y++)
        {
            var same = Enumerable.Range(0, d.Width).All(x => d[x, y] == d[x, y - 1]);
            if (typical)
            {
                Decide(ref states[Typical[template]], same != last ? 1 : 0);
                last = same;
                if (same) continue;
            }
            for (var x = 0; x < d.Width; x++)
            {
                var number = 0;
                foreach (var (dx, dy) in from) number = number << 1 | (d[x + dx, y + dy] ? 1 : 0);
                Decide(ref states[number], d[x, y] ? 1 : 0);
            }
        }
        return this;
    }

    /// <summary>A drawing as a better version of another that lies at (dx, dy) in it, with the larger template.</summary>
    public ArithmeticWriter Better(Drawing d, Drawing old, int dx, int dy, byte[] states)
    {
        for (var y = 0; y < d.Height; y++)
            for (var x = 0; x < d.Width; x++)
            {
                int number = 0, a = x - dx, b = y - dy;
                foreach (var black in (bool[])[d[x - 1, y - 1], d[x, y - 1], d[x + 1, y - 1], d[x - 1, y], old[a - 1, b - 1], old[a, b - 1], old[a + 1, b - 1],
                    old[a - 1, b], old[a, b], old[a + 1, b], old[a - 1, b + 1], old[a, b + 1], old[a + 1, b + 1]]) number = number << 1 | (black ? 1 : 0);
                Decide(ref states[number], d[x, y] ? 1 : 0);
            }
        return this;
    }
}

/// <summary>Puts segments of JBIG2 together (T.88, clause 7).</summary>
internal sealed class Jbig2Writer
{
    private readonly List<byte> _bytes = [];

    public byte[] ToArray() => [.. _bytes];

    public static byte[] Four(params long[] values) => [.. values.SelectMany(v => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v })];

    public Jbig2Writer Segment(int number, int type, byte[] data, int[]? needs = null, long? length = null)
    {
        needs ??= [];
        _bytes.AddRange([.. Four(number), (byte)type]);
        if (needs.Length < 5) _bytes.Add((byte)(needs.Length << 5));
        else _bytes.AddRange([.. Four(0xE000_0000 | needs.Length), .. new byte[(needs.Length + 8) / 8]]);
        _bytes.AddRange(needs.Select(n => (byte)n));
        _bytes.Add(1);
        _bytes.AddRange([.. Four(length ?? data.Length), .. data]);
        return this;
    }

    public Jbig2Writer Page(long width, long height, int flags = 0) => Segment(0, 48, [.. Four(width, height, 0, 0), (byte)flags, 0, 0]);

    public static byte[] Region(long width, long height, long x = 0, long y = 0, int how = 0) => [.. Four(width, height, x, y), (byte)how];

    public static byte[] Bytes(sbyte[] places) => [.. places.Select(p => (byte)p)];

    public static byte[] Direct(Drawing d, int template = 0, bool typical = false, sbyte[]? places = null, int x = 0, int y = 0, int how = 0)
    {
        places ??= ArithmeticWriter.Usual(template);
        return [.. Region(d.Width, d.Height, x, y, how), (byte)(template << 1 | (typical ? 8 : 0)), .. Bytes(places),
            .. new ArithmeticWriter().Direct(d, template, typical, places, new byte[1 << 16]).Finish()];
    }
}
