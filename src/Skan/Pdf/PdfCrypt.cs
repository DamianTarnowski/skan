using System.Security.Cryptography;
using System.Text;

namespace Skan.Pdf;

/// <summary>
/// The standard security handler, revisions 2 to 6 (ISO 32000-1, 7.6; ISO 32000-2, 7.6). Many files are encrypted and yet open without a password: only printing or copying was
/// meant to be forbidden. RC4 is written here because .NET does not have it.
/// </summary>
internal sealed class PdfCrypt
{
    private static ReadOnlySpan<byte> Padding =>
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    private readonly byte[] _key;
    private readonly string _streams, _strings, _files;
    private readonly Func<string, string> _methods;
    private readonly bool _oneKey; // from revision 5 on, every object has the same key

    private PdfCrypt(byte[] key, string streams, string strings, string files, bool oneKey, Func<string, string> methods) =>
        (_key, _streams, _strings, _files, _oneKey, _methods) = (key, streams, strings, files, oneKey, methods);

    /// <summary>Whether the document is open to everybody and only the files attached to it need a password (7.6.5.1).</summary>
    public bool AreFilesLocked => _key.Length == 0;

    /// <summary>The handler, or null when neither the password nor an empty one opens the file.</summary>
    public static PdfCrypt? Open(Dict e, byte[] id, string? password, Func<object?, object?> get)
    {
        double Number(string key, double otherwise) => get(e[key]) is double d ? d : otherwise;
        byte[] Bytes(string key) => get(e[key]) as byte[] ?? [];
        if (get(e["Filter"]) is Name { Value: not "Standard" }) return null;
        int version = (int)Number("V", 0), revision = (int)Number("R", 2);
        var length = version == 1 ? 5 : version == 4 ? 16 : (int)Math.Clamp(Number("Length", 40) / 8, 5, 16);
        string streams = "V2", strings = "V2", files = "V2";
        if (version >= 4) (streams, strings, files) = (Method("StmF"), Method("StrF"), Method(e.Has("EFF") ? "EFF" : "StmF"));
        byte[] owner = Bytes("O"), user = Bytes("U");
        foreach (var attempt in password is null ? [""] : new[] { password, "" })
        {
            var key = revision >= 5 ? Key5(revision, Encoding.UTF8.GetBytes(attempt), owner, user, Bytes("OE"), Bytes("UE"))
                : Key4(revision, length, Encoding.Latin1.GetBytes(attempt), owner, user, id, unchecked((int)(long)Number("P", 0)), get(e["EncryptMetadata"]) is not false);
            if (key is not null) return new(key, streams, strings, files, revision >= 5, Named);
        }
        return streams == "None" && strings == "None" && files != "None" ? new([], streams, strings, files, false, Named) : null;

        string Method(string which) => get(e[which]) is Name { Value: var name } ? Named(name) : "None";
        string Named(string name) => name != "Identity" && get((get((get(e["CF"]) as Dict)?[name]) as Dict)?["CFM"]) is Name method ? method.Value : "None";
    }

    /// <summary>Algorithms 2 to 7: the password of the user first, then that of the owner, which only leads to the other.</summary>
    private static byte[]? Key4(int revision, int length, byte[] password, byte[] owner, byte[] user, byte[] id, int permissions, bool metadata)
    {
        if (owner.Length < 32 || user.Length < 16) return null;
        if (revision < 3) length = 5;
        return Check(password) ?? Check(FromOwner());

        byte[]? Check(byte[] attempt)
        {
            Span<byte> flags = [(byte)permissions, (byte)(permissions >> 8), (byte)(permissions >> 16), (byte)(permissions >> 24)];
            byte[] all = [.. Padded(attempt), .. owner.AsSpan(0, 32), .. flags, .. id, .. revision >= 4 && !metadata ? [255, 255, 255, 255] : Array.Empty<byte>()];
            var key = MD5.HashData(all);
            if (revision >= 3) for (var i = 0; i < 50; i++) key = MD5.HashData(key.AsSpan(0, length));
            key = key[..length];
            if (revision < 3) return user.Length >= 32 && Rc4(key, Padding).AsSpan().SequenceEqual(user.AsSpan(0, 32)) ? key : null;
            var check = MD5.HashData([.. Padding, .. id]);
            for (var i = 0; i < 20; i++) check = Rc4(Mixed(key, i), check);
            return check.AsSpan(0, 16).SequenceEqual(user.AsSpan(0, 16)) ? key : null;
        }

        byte[] FromOwner()
        {
            var key = MD5.HashData(Padded(password));
            if (revision >= 3) for (var i = 0; i < 50; i++) key = MD5.HashData(key);
            key = key[..length];
            var result = owner[..32];
            if (revision < 3) return Rc4(key, result);
            for (var i = 19; i >= 0; i--) result = Rc4(Mixed(key, i), result);
            return result;
        }

        static byte[] Mixed(byte[] key, int with) => [.. key.Select(b => (byte)(b ^ with))];
        static byte[] Padded(byte[] password) => [.. password.AsSpan(0, Math.Min(32, password.Length)), .. Padding[..(32 - Math.Min(32, password.Length))]];
    }

    /// <summary>Algorithm 2.A.</summary>
    private static byte[]? Key5(int revision, byte[] password, byte[] owner, byte[] user, byte[] ownerKey, byte[] userKey)
    {
        if (password.Length > 127) password = password[..127];
        if (user.Length < 48) return null;
        if (Hash(revision, password, user.AsSpan(32, 8), []).AsSpan().SequenceEqual(user.AsSpan(0, 32)) && userKey.Length >= 32)
            return Unwrap(Hash(revision, password, user.AsSpan(40, 8), []), userKey);
        if (owner.Length < 48 || ownerKey.Length < 32) return null;
        var whole = user[..48];
        return Hash(revision, password, owner.AsSpan(32, 8), whole).AsSpan().SequenceEqual(owner.AsSpan(0, 32)) ? Unwrap(Hash(revision, password, owner.AsSpan(40, 8), whole), ownerKey) : null;

        static byte[] Unwrap(byte[] key, byte[] wrapped)
        {
            using var aes = Aes.Create();
            aes.Key = key;
            return aes.DecryptCbc(wrapped.AsSpan(0, 32), new byte[16], PaddingMode.None);
        }
    }

    /// <summary>Algorithm 2.B: from 64 rounds on, until the last byte lets go. It ends for any input after a few dozen rounds more; the bound is only there so that it need not be believed.</summary>
    private static byte[] Hash(int revision, byte[] password, ReadOnlySpan<byte> salt, byte[] user)
    {
        var key = SHA256.HashData([.. password, .. salt, .. user]);
        if (revision < 6) return key;
        using var aes = Aes.Create();
        for (var round = 0; round < 1024; round++)
        {
            byte[] one = [.. password, .. key, .. user];
            var block = new byte[one.Length * 64];
            for (var i = 0; i < 64; i++) one.CopyTo(block, i * one.Length);
            aes.Key = key[..16];
            var e = aes.EncryptCbc(block, key.AsSpan(16, 16), PaddingMode.None);
            var sum = 0;
            for (var i = 0; i < 16; i++) sum += e[i];
            key = (sum % 3) switch { 0 => SHA256.HashData(e), 1 => SHA384.HashData(e), _ => SHA512.HashData(e) };
            if (round >= 63 && e[^1] <= round - 31) break;
        }
        return key[..32];
    }

    /// <summary>The bytes of a stream.</summary>
    /// <param name="data">What stands in the file.</param>
    /// <param name="number">The number of the object.</param>
    /// <param name="generation">Its generation.</param>
    /// <param name="isFile">Whether it is a file attached to the document.</param>
    /// <param name="own">The crypt filter that the stream itself asks for, if it does (7.4.10).</param>
    public ReadOnlyMemory<byte> Stream(ReadOnlyMemory<byte> data, int number, int generation, bool isFile, string? own)
    {
        var method = own is not null ? _methods(own) : isFile ? _files : _streams;
        return method != "None" && _key.Length == 0 ? default : Decrypt(data, number, generation, method);
    }

    public byte[] String(byte[] data, int number, int generation) => _strings == "None" ? data : Decrypt(data, number, generation, _strings).ToArray();

    private ReadOnlyMemory<byte> Decrypt(ReadOnlyMemory<byte> data, int number, int generation, string method)
    {
        if (method == "None" || data.IsEmpty) return data;
        var isAes = method.StartsWith("AES", StringComparison.Ordinal);
        var key = _key;
        if (!_oneKey)
        {
            Span<byte> tail = [(byte)number, (byte)(number >> 8), (byte)(number >> 16), (byte)generation, (byte)(generation >> 8)];
            key = MD5.HashData([.. _key, .. tail, .. isAes ? "sAlT"u8 : default])[..Math.Min(16, _key.Length + 5)];
        }
        if (!isAes) return Rc4(key, data.Span);
        if (data.Length < 32) return default;
        using var aes = Aes.Create();
        aes.Key = key;
        var plain = aes.DecryptCbc(data.Span.Slice(16, (data.Length - 16) / 16 * 16), data.Span[..16], PaddingMode.None);
        return plain.AsMemory(0, plain[^1] is > 0 and <= 16 and var padding ? plain.Length - padding : plain.Length);
    }

    private static byte[] Rc4(byte[] key, ReadOnlySpan<byte> data)
    {
        Span<byte> s = stackalloc byte[256];
        for (var i = 0; i < 256; i++) s[i] = (byte)i;
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
        }
        var output = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 255;
            j = (j + s[i]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
            output[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 255]);
        }
        return output;
    }
}
