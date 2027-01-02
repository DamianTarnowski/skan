using System.Buffers.Binary;
using System.Numerics;
using Skan.Reading;

namespace Skan.Crypt;

/// <summary>Argon2id (RFC 9106), which makes a key out of a password in a way that takes much memory, and BLAKE2b (RFC 7693), on which it is built. .NET has neither.</summary>
internal static class Argon2
{
    private const int Words = 128, Slices = 4, Version = 0x13, TypeId = 2;

    /// <summary>The most memory, in KiB, and the most of it that is gone through in all passes together. LibreOffice asks for 64 MiB and three passes.</summary>
    public const int MostMemory = 1 << 17, MostWork = 1 << 20;

    private static ReadOnlySpan<ulong> Start =>
    [
        0x6A09E667F3BCC908, 0xBB67AE8584CAA73B, 0x3C6EF372FE94F82B, 0xA54FF53A5F1D36F1, 0x510E527FADE682D1, 0x9B05688C2B3E6C1F, 0x1F83D9ABFB41BD6B, 0x5BE0CD19137E2179,
    ];

    private static ReadOnlySpan<byte> Order =>
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
        11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
        7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
        9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
        2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
        12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
        13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
        6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
        10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
    ];

    /// <summary>A key. The memory is in KiB, at least eight for each lane, and the caller has checked it against <see cref="MostMemory"/>.</summary>
    public static byte[] Id(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int passes, int memory, int lanes, int length, ReadContext context, ReadOnlySpan<byte> secret = default, ReadOnlySpan<byte> with = default)
    {
        byte[] first =
        [
            .. Blake(64,
            [
                .. Low(lanes), .. Low(length), .. Low(memory), .. Low(passes), .. Low(Version), .. Low(TypeId), .. Low(password.Length), .. password, .. Low(salt.Length), .. salt,
                .. Low(secret.Length), .. secret, .. Low(with.Length), .. with,
            ]), .. new byte[8],
        ];
        int segment = memory / (Slices * lanes), columns = segment * Slices, blocks = columns * lanes;
        context.Work(200L * lanes); // the first two blocks of each
        var all = new ulong[blocks * Words];
        for (var lane = 0; lane < lanes; lane++)
            for (var column = 0; column < 2; column++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(first.AsSpan(64), column);
                BinaryPrimitives.WriteInt32LittleEndian(first.AsSpan(68), lane);
                var block = Long(1024, first);
                for (var i = 0; i < Words; i++) all[(lane * columns + column) * Words + i] = BinaryPrimitives.ReadUInt64LittleEndian(block.AsSpan(8 * i));
            }

        ulong[] input = new ulong[Words], places = new ulong[Words], zero = new ulong[Words], mixed = new ulong[Words];
        for (var pass = 0; pass < passes; pass++)
            for (var slice = 0; slice < Slices; slice++)
                for (var lane = 0; lane < lanes; lane++)
                {
                    context.Work(60L * segment);
                    // In the first half of the first pass the places do not depend on the password, so that nobody can learn it from them.
                    var isApart = pass == 0 && slice < Slices / 2;
                    if (isApart)
                    {
                        Array.Clear(input);
                        (input[0], input[1], input[2], input[3], input[4], input[5]) = ((ulong)pass, (ulong)lane, (ulong)slice, (ulong)blocks, (ulong)passes, TypeId);
                    }
                    for (var i = 0; i < segment; i++)
                    {
                        if (isApart && i % Words == 0)
                        {
                            input[6]++;
                            Mix(zero, input, places, mixed, false);
                            Mix(zero, places, places, mixed, false);
                        }
                        if (pass == 0 && slice == 0 && i < 2) continue;
                        var column = slice * segment + i;
                        var before = all.AsSpan((lane * columns + (column + columns - 1) % columns) * Words, Words);
                        var random = isApart ? places[i % Words] : before[0];
                        var from = pass == 0 && slice == 0 ? lane : (int)((uint)(random >> 32) % (uint)lanes);
                        // How many blocks may be taken from: those of the three slices before, and in the same lane those of this one too.
                        var ready = (pass == 0 ? slice : Slices - 1) * segment + (from == lane ? i - 1 : i == 0 ? -1 : 0);
                        ulong low = (uint)random, near = (ulong)ready * (low * low >> 32) >> 32;
                        var place = ready - 1 - (int)near;
                        var start = pass == 0 || slice == Slices - 1 ? 0 : (slice + 1) * segment;
                        Mix(before, all.AsSpan((from * columns + (start + place) % columns) * Words, Words), all.AsSpan((lane * columns + column) * Words, Words), mixed, pass > 0);
                    }
                }

        var last = new byte[1024];
        for (var i = 0; i < Words; i++)
        {
            var sum = 0UL;
            for (var lane = 0; lane < lanes; lane++) sum ^= all[((lane + 1) * columns - 1) * Words + i];
            BinaryPrimitives.WriteUInt64LittleEndian(last.AsSpan(8 * i), sum);
        }
        return Long(length, last);
    }

    /// <summary>The function G of 3.5.</summary>
    private static void Mix(ReadOnlySpan<ulong> x, ReadOnlySpan<ulong> y, Span<ulong> to, Span<ulong> z, bool isAdded)
    {
        x = x[..Words];
        y = y[..Words];
        to = to[..Words];
        z = z[..Words];
        for (var i = 0; i < z.Length; i++) z[i] = x[i] ^ y[i];
        // What was there before belongs to the result, and so does the sum; both are put in now, because the target may be one of the two.
        if (isAdded) for (var i = 0; i < z.Length; i++) to[i] ^= z[i];
        else z.CopyTo(to);
        for (var i = 0; i < Words; i += 16)
            Round(ref z[i], ref z[i + 1], ref z[i + 2], ref z[i + 3], ref z[i + 4], ref z[i + 5], ref z[i + 6], ref z[i + 7], ref z[i + 8], ref z[i + 9], ref z[i + 10], ref z[i + 11], ref z[i + 12], ref z[i + 13], ref z[i + 14], ref z[i + 15]);
        for (var i = 0; i < 16; i += 2)
            Round(ref z[i], ref z[i + 1], ref z[i + 16], ref z[i + 17], ref z[i + 32], ref z[i + 33], ref z[i + 48], ref z[i + 49], ref z[i + 64], ref z[i + 65], ref z[i + 80], ref z[i + 81], ref z[i + 96], ref z[i + 97], ref z[i + 112], ref z[i + 113]);
        for (var i = 0; i < z.Length; i++) to[i] ^= z[i];
    }

    private static void Round(ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3, ref ulong v4, ref ulong v5, ref ulong v6, ref ulong v7, ref ulong v8, ref ulong v9, ref ulong v10, ref ulong v11, ref ulong v12, ref ulong v13, ref ulong v14, ref ulong v15)
    {
        Quarter(ref v0, ref v4, ref v8, ref v12);
        Quarter(ref v1, ref v5, ref v9, ref v13);
        Quarter(ref v2, ref v6, ref v10, ref v14);
        Quarter(ref v3, ref v7, ref v11, ref v15);
        Quarter(ref v0, ref v5, ref v10, ref v15);
        Quarter(ref v1, ref v6, ref v11, ref v12);
        Quarter(ref v2, ref v7, ref v8, ref v13);
        Quarter(ref v3, ref v4, ref v9, ref v14);
    }

    private static void Quarter(ref ulong first, ref ulong second, ref ulong third, ref ulong fourth)
    {
        ulong a = first, b = second, c = third, d = fourth;
        a += b + 2 * (ulong)(uint)a * (uint)b;
        d = BitOperations.RotateRight(d ^ a, 32);
        c += d + 2 * (ulong)(uint)c * (uint)d;
        b = BitOperations.RotateRight(b ^ c, 24);
        a += b + 2 * (ulong)(uint)a * (uint)b;
        d = BitOperations.RotateRight(d ^ a, 16);
        c += d + 2 * (ulong)(uint)c * (uint)d;
        b = BitOperations.RotateRight(b ^ c, 63);
        (first, second, third, fourth) = (a, b, c, d);
    }

    /// <summary>The function H' of 3.3, for results of any length.</summary>
    private static byte[] Long(int length, ReadOnlySpan<byte> data)
    {
        byte[] all = [.. Low(length), .. data];
        if (length <= 64) return Blake(length, all);
        var result = new byte[length];
        var part = Blake(64, all);
        var at = 0;
        for (; length - at > 64; at += 32)
        {
            part.AsSpan(0, 32).CopyTo(result.AsSpan(at));
            part = Blake(length - at - 32 > 64 ? 64 : length - at - 32, part);
        }
        part.CopyTo(result, at);
        return result;
    }

    private static byte[] Low(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }

    /// <summary>BLAKE2b without a key.</summary>
    public static byte[] Blake(int length, ReadOnlySpan<byte> data)
    {
        Span<ulong> h = stackalloc ulong[8], m = stackalloc ulong[16], v = stackalloc ulong[16];
        Span<byte> block = stackalloc byte[128];
        Start.CopyTo(h);
        h[0] ^= 0x01010000UL ^ (uint)length;
        var at = 0;
        bool isLast;
        do
        {
            isLast = data.Length - at <= 128;
            var part = data.Slice(at, isLast ? data.Length - at : 128);
            block.Clear();
            part.CopyTo(block);
            at += part.Length;
            for (var i = 0; i < 16; i++) m[i] = BinaryPrimitives.ReadUInt64LittleEndian(block[(8 * i)..]);
            h.CopyTo(v);
            Start.CopyTo(v[8..]);
            v[12] ^= (ulong)at;
            if (isLast) v[14] = ~v[14];
            for (var round = 0; round < 12; round++)
            {
                var order = Order.Slice(round % 10 * 16, 16);
                for (var i = 0; i < 8; i++)
                {
                    // The four columns, and then the four diagonals.
                    var turn = i < 4 ? 0 : 1;
                    int a = i & 3, b = 4 + (i + turn & 3), c = 8 + (i + 2 * turn & 3), d = 12 + (i + 3 * turn & 3);
                    v[a] += v[b] + m[order[2 * i]];
                    v[d] = BitOperations.RotateRight(v[d] ^ v[a], 32);
                    v[c] += v[d];
                    v[b] = BitOperations.RotateRight(v[b] ^ v[c], 24);
                    v[a] += v[b] + m[order[2 * i + 1]];
                    v[d] = BitOperations.RotateRight(v[d] ^ v[a], 16);
                    v[c] += v[d];
                    v[b] = BitOperations.RotateRight(v[b] ^ v[c], 63);
                }
            }
            for (var i = 0; i < 8; i++) h[i] ^= v[i] ^ v[i + 8];
        }
        while (!isLast);
        var hash = new byte[64];
        for (var i = 0; i < 8; i++) BinaryPrimitives.WriteUInt64LittleEndian(hash.AsSpan(8 * i), h[i]);
        return hash[..length];
    }
}
