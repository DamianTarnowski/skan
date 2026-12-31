namespace Skan.Pdf;

/// <summary>How a picture is laid over another (T.88, 7.4.1.5).</summary>
internal enum Jbig2Operator { Or, And, Xor, Xnor, Replace }

/// <summary>A black and white picture inside JBIG2: 8 pixels a byte, black as 1. Bits after the last pixel of a row are always 0, which lets the readers look past the edge.</summary>
internal sealed class Jbig2Picture(int width, int height)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int Stride { get; } = (width + 7) / 8;
    public byte[] Bytes { get; } = new byte[(width + 7) / 8 * height];

    public Span<byte> Row(int y) => Bytes.AsSpan(y * Stride, Stride);

    /// <summary>A pixel, 0 when it is outside.</summary>
    public int this[int x, int y] => (uint)x < (uint)Width && (uint)y < (uint)Height ? Bytes[y * Stride + (x >> 3)] >> (7 - (x & 7)) & 1 : 0;

    /// <summary>The bits that hold pixels in the last byte of a row.</summary>
    private int LastByte => 0xFF00 >> ((Width - 1 & 7) + 1) & 0xFF;

    public void Blacken()
    {
        Bytes.AsSpan().Fill(0xFF);
        CleanEdge();
    }

    /// <summary>Sets the bits after the last pixel of every row to 0.</summary>
    public void CleanEdge()
    {
        if ((Width & 7) == 0) return;
        for (var i = Stride - 1; i < Bytes.Length; i += Stride) Bytes[i] &= (byte)LastByte;
    }

    /// <summary>A part of the picture; what is outside comes out white.</summary>
    public Jbig2Picture Cut(int x, int y, int width, int height)
    {
        var part = new Jbig2Picture(width, height);
        part.Draw(this, -(long)x, -(long)y, Jbig2Operator.Replace);
        return part;
    }

    /// <summary>Lays another picture over this one with its top left corner at the place given. What falls outside is left out.</summary>
    public void Draw(Jbig2Picture other, long x, long y, Jbig2Operator how)
    {
        long left = Math.Max(0, x), right = Math.Min(Width, x + other.Width), top = Math.Max(0, y), bottom = Math.Min(Height, y + other.Height);
        if (left >= right || top >= bottom) return;
        int first = (int)(left >> 3), last = (int)(right - 1 >> 3);
        int head = 0xFF >> (int)(left & 7), tail = 0xFF00 >> (int)((right - 1 & 7) + 1) & 0xFF;
        // Bits of the other picture that go into the byte `first` begin at `from`, which may lie up to 7 bits before its first pixel.
        var from = first * 8L - x;
        int skip = (int)(from >> 3), shift = (int)(from & 7);
        for (var row = (int)top; row < bottom; row++)
        {
            var to = Row(row);
            var source = other.Row((int)(row - y));
            for (int i = first, s = skip; i <= last; i++, s++)
            {
                var two = ((uint)s < (uint)source.Length ? source[s] << 8 : 0) | ((uint)(s + 1) < (uint)source.Length ? source[s + 1] : 0);
                var value = two >> (8 - shift) & 0xFF;
                var mask = (i == first ? head : 0xFF) & (i == last ? tail : 0xFF);
                int old = to[i];
                var now = how switch
                {
                    Jbig2Operator.Or => old | value,
                    Jbig2Operator.And => old & value,
                    Jbig2Operator.Xor => old ^ value,
                    Jbig2Operator.Xnor => ~(old ^ value),
                    _ => value,
                };
                to[i] = (byte)(old & ~mask | now & mask);
            }
        }
    }
}
