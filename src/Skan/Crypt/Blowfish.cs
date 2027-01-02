using System.Buffers.Binary;
using System.Numerics;

namespace Skan.Crypt;

/// <summary>The cipher of Bruce Schneier (1993), with which OpenDocument files were encrypted before 2011. .NET does not have it.</summary>
internal sealed class Blowfish
{
    private const int Rounds = 16, Boxes = 4 * 256;

    /// <summary>What the cipher starts from: the digits of pi after the point, 32 bits at a time.</summary>
    private static readonly Lazy<uint[]> Digits = new(Pi);

    private readonly uint[] _p, _s;

    public Blowfish(ReadOnlySpan<byte> key)
    {
        _p = Digits.Value[..(Rounds + 2)];
        _s = Digits.Value[(Rounds + 2)..];
        for (int i = 0, at = 0; i < _p.Length; i++)
        {
            var word = 0u;
            for (var n = 0; n < 4; n++, at++) word = word << 8 | key[at % key.Length];
            _p[i] ^= word;
        }
        uint left = 0, right = 0;
        foreach (var table in (uint[][])[_p, _s])
            for (var i = 0; i < table.Length; i += 2)
            {
                Encrypt(ref left, ref right);
                (table[i], table[i + 1]) = (left, right);
            }
    }

    private void Encrypt(ref uint left, ref uint right)
    {
        var (a, b) = (left, right);
        for (var i = 0; i < Rounds; i++)
        {
            a ^= _p[i];
            b ^= (_s[a >> 24] + _s[256 + (a >> 16 & 0xFF)] ^ _s[512 + (a >> 8 & 0xFF)]) + _s[768 + (a & 0xFF)];
            (a, b) = (b, a);
        }
        (left, right) = (b ^ _p[Rounds + 1], a ^ _p[Rounds]);
    }

    /// <summary>Decrypts in the feedback mode with whole blocks of eight bytes. The specification speaks of eight bits; the programs took eight bytes.</summary>
    public void Decrypt(ReadOnlySpan<byte> start, Span<byte> data)
    {
        Span<byte> mask = stackalloc byte[8];
        uint left = BinaryPrimitives.ReadUInt32BigEndian(start), right = BinaryPrimitives.ReadUInt32BigEndian(start[4..]);
        for (var at = 0; at < data.Length; at += 8)
        {
            Encrypt(ref left, ref right);
            BinaryPrimitives.WriteUInt32BigEndian(mask, left);
            BinaryPrimitives.WriteUInt32BigEndian(mask[4..], right);
            var block = data[at..Math.Min(at + 8, data.Length)];
            if (block.Length == 8) (left, right) = (BinaryPrimitives.ReadUInt32BigEndian(block), BinaryPrimitives.ReadUInt32BigEndian(block[4..]));
            for (var i = 0; i < block.Length; i++) block[i] ^= mask[i];
        }
    }

    /// <summary>The digits by the formula of Machin: pi = 16 arctan(1/5) - 4 arctan(1/239). They are worked out once, in a few milliseconds.</summary>
    private static uint[] Pi()
    {
        const int words = Rounds + 2 + Boxes, spare = 64;
        var one = BigInteger.One << 32 * words + spare;
        var digits = (16 * Arctan(5) - 4 * Arctan(239) - 3 * one >> spare).ToByteArray(isUnsigned: true, isBigEndian: true);
        var result = new uint[words];
        var skip = 4 * words - digits.Length; // zeros in front, of which there are none
        for (var i = 0; i < digits.Length; i++) result[(i + skip) / 4] |= (uint)digits[i] << 8 * (3 - (i + skip) % 4);
        return result;

        BigInteger Arctan(int of)
        {
            BigInteger power = one / of, sum = power;
            for (var n = 3; !power.IsZero; n += 2)
            {
                power /= of * of;
                sum += n % 4 == 3 ? -(power / n) : power / n;
            }
            return sum;
        }
    }
}
