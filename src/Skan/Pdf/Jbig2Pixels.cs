using Skan.Reading;

namespace Skan.Pdf;

/// <summary>The three ways JBIG2 writes pixels one by one: from their neighbours (T.88, 6.2), from another version of the picture (6.3), or as a fax does.</summary>
internal static class Jbig2Pixels
{
    /// <summary>
    /// Which pixels before this one are looked at, so many Bits of them. They make one number: from the lowest bit up some of this row, then, from the bit At1,
    /// of the row above, then, from At2, of the one above that, each with the nearest to the right lowest. The rows above reach Ahead1 and Ahead2 pixels to the right.
    /// Under the number Typical it is decided whether a row is like the last (figures 8 to 11). Movable are the bits of the pixels that may lie elsewhere,
    /// and Usual says where they lie when nobody moved them.
    /// </summary>
    private sealed record Template(int Bits, int At1, int Ahead1, int At2, int Ahead2, int Typical, int[] Movable, sbyte[] Usual);

    private static readonly Template[] Templates =
    [
        new(16, 4, 3, 11, 2, 0b10011_0110010_0101, [4, 10, 11, 15], [3, -1, -3, -1, 2, -2, -2, -2]),
        new(13, 3, 3, 9, 2, 0b0011_110010_101, [3], [3, -1]),
        new(10, 2, 2, 7, 1, 0b001_11001_01, [2], [2, -1]),
        new(10, 4, 2, 0, 0, 0b011001_0101, [4], [2, -1]), // looks only one row back
    ];

    /// <summary>How many states a template needs.</summary>
    public static int States(int template) => 1 << Templates[template].Bits;

    /// <summary>How many numbers say where the movable pixels lie.</summary>
    public static int Places(int template) => Templates[template].Usual.Length;

    public static sbyte[] UsualPlaces(int template) => Templates[template].Usual;

    /// <summary>Which of the movable pixels do not lie where they usually do, a bit for each.</summary>
    public static int Moved(int template, ReadOnlySpan<sbyte> places)
    {
        var (usual, moved) = (Templates[template].Usual, 0);
        for (var i = 0; i < usual.Length; i++)
            if (places[i] != usual[i]) moved |= 1 << i / 2;
        return moved;
    }

    /// <summary>Decodes a picture where every pixel is foretold from its neighbours. Those in <paramref name="skip"/> are not written and stay white.
    /// False when the data end before the picture does; what is missing stays white. The caller has counted the pixels.</summary>
    public static bool Direct(ref Jbig2Arithmetic coder, byte[] states, Jbig2Picture picture, int template, bool typical, ReadOnlySpan<sbyte> places, Jbig2Picture? skip, ReadContext context)
    {
        var t = Templates[template];
        int width = picture.Width, stride = picture.Stride;
        var moved = Moved(template, places);
        // After a step to the right each pixel is one bit higher; these are the bits that then hold a pixel of the same row, the others get a new one.
        var keep = (1 << t.Bits) - 1 & ~(1 | 1 << t.At1 | 1 << t.At2);
        ReadOnlySpan<byte> white = new byte[stride], above = white, before = white;
        int at1 = 1 << t.At1, at2 = 1 << t.At2;
        var plain = moved == 0 && skip is null;
        int same = 0, slow = 0;
        for (var y = 0; y < picture.Height; y++)
        {
            context.Work(1 + stride / 8);
            var row = picture.Row(y);
            if (typical) same ^= coder.Decide(ref states[t.Typical]);
            if (same != 0) above.CopyTo(row);
            else
            {
                var near = t.At2 > 0 ? before : white;
                var number = stride > 0 ? above[0] >> (8 - t.Ahead1) << t.At1 | near[0] >> (8 - t.Ahead2) << t.At2 : 0;
                for (int i = 0, bit = 0; i < row.Length; i++)
                {
                    var one = above[i] << 8 | (i + 1 < above.Length ? above[i + 1] : 0);
                    var two = near[i] << 8 | (i + 1 < near.Length ? near[i + 1] : 0);
                    if (plain && i * 8 + 8 <= width && (number << 1 & keep | bit | one | two) == 0 && coder.EightZeros(states[0]))
                    {
                        row[i] = 0;
                        number = 0;
                        continue;
                    }
                    if (++slow == 1024)
                    {
                        slow = 0;
                        context.Work(plain ? 512 : 3072);
                        if (!coder.GoesOn(context)) return false;
                    }
                    var end = Math.Min(8, width - i * 8);
                    var pixels = 0;
                    // Now the pixel that comes in next lies 7 bits above the place it has in the number.
                    one = one << t.At1 + t.Ahead1 >> 8;
                    two = two << t.At2 + t.Ahead2 >> 8;
                    for (var k = 0; k < end; k++)
                    {
                        number = number << 1 & keep | bit | one >> (7 - k) & at1 | two >> (7 - k) & at2;
                        if (plain) bit = coder.Decide(ref states[number]);
                        else if (skip is not null && skip[i * 8 + k, y] != 0) bit = 0;
                        else
                        {
                            row[i] = (byte)(pixels << (8 - k)); // a moved pixel may lie in the byte that is being made
                            bit = coder.Decide(ref states[Move(picture, t, places, moved, number, i * 8 + k, y)]);
                        }
                        pixels = pixels << 1 | bit;
                    }
                    row[i] = (byte)(pixels << (8 - end));
                }
            }
            before = above;
            above = row;
        }
        return coder.GoesOn(context);
    }

    private static int Move(Jbig2Picture picture, Template t, ReadOnlySpan<sbyte> places, int moved, int number, int x, int y)
    {
        for (var i = 0; i < t.Movable.Length; i++)
            if ((moved >> i & 1) != 0) number = number & ~(1 << t.Movable[i]) | picture[x + places[2 * i], y + places[2 * i + 1]] << t.Movable[i];
        return number;
    }

    public const int RefinementStates = 1 << 13;

    /// <summary>
    /// Decodes a picture that is a better version of another, which lies <paramref name="dx"/> to the right and <paramref name="dy"/> down (6.3).
    /// False when the data end before the picture does; what is missing stays white. The caller has counted the pixels.
    /// </summary>
    public static bool Refine(ref Jbig2Arithmetic coder, byte[] states, Jbig2Picture picture, int template, bool typical, ReadOnlySpan<sbyte> places, Jbig2Picture old, long dx, long dy, ReadContext context)
    {
        // Pixels far outside are all alike, so a place out of reach may as well be a near one, and then nothing below can overflow.
        int left = (int)Math.Clamp(-dx, -1 << 28, 1 << 28), top = (int)Math.Clamp(-dy, -1 << 28, 1 << 28);
        var usual = template != 0 || places[0] == -1 && places[1] == -1 && places[2] == -1 && places[3] == -1;
        int same = 0, next = 4096;
        for (var y = 0; y < picture.Height; y++)
        {
            context.Work();
            // Three pixels of the row above and of three rows of the old picture, the one furthest right lowest.
            int above = picture[0, y - 1], up = old[left - 1, top + y - 1] << 1 | old[left, top + y - 1], middle = old[left - 1, top + y] << 1 | old[left, top + y],
                down = old[left - 1, top + y + 1] << 1 | old[left, top + y + 1], last = 0;
            if (typical) same ^= coder.Decide(ref states[template == 0 ? 0b0000_000_010_000 : 0b0000_0_010_00]); // figures 14 and 15
            for (var x = 0; x < picture.Width; x++)
            {
                if (--next == 0)
                {
                    next = 4096;
                    context.Work(1366);
                    if (!coder.GoesOn(context)) return false;
                }
                above = above << 1 & 7 | picture[x + 1, y - 1];
                up = up << 1 & 7 | old[left + x + 1, top + y - 1];
                middle = middle << 1 & 7 | old[left + x + 1, top + y];
                down = down << 1 & 7 | old[left + x + 1, top + y + 1];
                if (same != 0 && up == middle && up == down && (up is 0 or 7)) last = up & 1;
                else
                {
                    int number;
                    if (template != 0) number = above << 7 | last << 6 | (up >> 1 & 1) << 5 | middle << 2 | down & 3;
                    else
                    {
                        number = above << 10 | last << 9 | up << 6 | middle << 3 | down;
                        if (!usual)
                            number = number & ~(1 << 12 | 1 << 8) | picture[x + places[0], y + places[1]] << 12 | old[left + x + places[2], top + y + places[3]] << 8;
                    }
                    last = coder.Decide(ref states[number]);
                }
                if (last != 0) picture.Bytes[y * picture.Stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
        }
        return coder.GoesOn(context);
    }
}
