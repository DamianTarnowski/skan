using System.Buffers.Binary;
using System.Security.Cryptography;
using Skan.Reading;

namespace Skan.Crypt;

/// <summary>A hash function by the name that a file gives it.</summary>
internal sealed class Hashes
{
    private delegate int Function(ReadOnlySpan<byte> data, Span<byte> to);

    private readonly Function _hash;
    private readonly Func<byte[], ReadOnlySpan<byte>, byte[]> _keyed;

    private Hashes(int size, Function hash, Func<byte[], ReadOnlySpan<byte>, byte[]> keyed) => (Size, _hash, _keyed) = (size, hash, keyed);

    public int Size { get; }

    public static Hashes Sha1 { get; } = new(20, SHA1.HashData, (key, data) => HMACSHA1.HashData(key, data));

    public static Hashes Named(string? name) => name?.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant() switch
    {
        "SHA1" => Sha1,
        "SHA256" => new(32, SHA256.HashData, (key, data) => HMACSHA256.HashData(key, data)),
        "SHA384" => new(48, SHA384.HashData, (key, data) => HMACSHA384.HashData(key, data)),
        "SHA512" => new(64, SHA512.HashData, (key, data) => HMACSHA512.HashData(key, data)),
        _ => throw ReadStopped.Unsupported("The file is encrypted with a hash function that is not known here."),
    };

    public byte[] Of(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        var hash = new byte[Size];
        byte[] all = [.. first, .. second];
        _hash(all, hash);
        return hash;
    }

    public byte[] Keyed(byte[] key, ReadOnlySpan<byte> data) => _keyed(key, data);

    /// <summary>Hashes a start again and again, each time with the number of the round in front ([MS-OFFCRYPTO] 2.3.4.7 and 2.3.4.11). It is meant to be slow, and the file says how slow, so every round is counted.</summary>
    public byte[] Rounds(byte[] start, int rounds, ReadContext context)
    {
        var buffer = new byte[4 + Size];
        var hash = new byte[Size];
        start.CopyTo(buffer, 4);
        for (var i = 0; i < rounds; i++)
        {
            context.Work(50);
            BinaryPrimitives.WriteInt32LittleEndian(buffer, i);
            _hash(buffer, hash);
            hash.CopyTo(buffer, 4);
        }
        return buffer[4..];
    }
}
