using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Skan.Office;
using Skan.Reading;

namespace Skan.Crypt;

/// <summary>
/// Opens OpenDocument files with a password (OpenDocument 1.3, part 2, 3.4 and 4.4 to 4.8). Until 2024 programs encrypted every part by itself; since LibreOffice 24.8 the whole document is one
/// encrypted package within another. What was done with a part is written in the manifest, which everybody can read.
/// </summary>
internal sealed class OdfCrypt
{
    private const string Whole = "encrypted-package";
    private const int MostRounds = 2_000_000; // usual are 100,000, which take about 60 ms

    private enum Cipher { Blowfish, Cbc, Gcm }

    private sealed class Lock
    {
        public required long Size { get; init; }
        public Cipher Cipher { get; set; }
        public byte[] Start { get; set; } = [];
        public bool IsSha256 { get; set; }
        public byte[] Salt { get; set; } = [];
        public int KeySize { get; set; } = 16;
        public int Rounds { get; set; } = 1024;
        public bool IsArgon { get; set; }
        public int Memory { get; set; }
        public int Lanes { get; set; }
        public byte[] Sum { get; set; } = [];
        public bool IsSum256 { get; set; }
        public bool IsSumOfStart { get; set; } // of the first 1,024 bytes
    }

    private readonly Dictionary<string, Lock> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ReadContext _context;
    private bool _isRight; // whether a part was opened, so that the password is known to be the right one

    private OdfCrypt(ReadContext context) => _context = context;

    /// <summary>The package of a document, ready to be read, whether it is encrypted or not.</summary>
    public static Package Open(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var package = Package.Open(data, context);
        for (var depth = 0; ; depth++)
        {
            var crypt = new OdfCrypt(context);
            using (var manifest = package.Xml("META-INF/manifest.xml")) if (manifest is not null && manifest.Root()) crypt.Read(manifest);
            if (crypt._locks.Count == 0) return package;
            if (context.Options.Password is null) throw OfficeCrypt.Refused(context);
            context.WasEncrypted = true;
            package.Locks = crypt;
            if (depth > 0 || !crypt._locks.ContainsKey(Whole)) return package;
            package = Package.Open(package.Bytes(Whole) ?? throw ReadStopped.Damaged("The encrypted part of the file is missing."), context);
        }
    }

    private void Read(XmlPart xml)
    {
        for (var at = xml.Enter(); xml.Next(at);)
        {
            if (xml.Name == "encrypted-key") throw Foreign();
            if (xml.Name != "file-entry" || xml["full-path"] is not { } path) continue;
            var size = xml.Long("size") ?? -1;
            for (var entry = xml.Enter(); xml.Next(entry);)
            {
                if (xml.Name != "encryption-data") continue;
                var one = new Lock { Size = size, Sum = Bytes(xml["checksum"]), IsSum256 = Says("sha256"), IsSumOfStart = Says("1k") };
                for (var inner = xml.Enter(); xml.Next(inner);)
                    switch (xml.Name)
                    {
                        case "algorithm":
                            one.Start = Bytes(xml["initialisation-vector"]);
                            one.Cipher = xml["algorithm-name"] switch
                            {
                                { } name when name.EndsWith("-cbc", StringComparison.OrdinalIgnoreCase) && name.Contains("#aes", StringComparison.OrdinalIgnoreCase) => Cipher.Cbc,
                                { } name when name.EndsWith("-gcm", StringComparison.OrdinalIgnoreCase) && name.Contains("#aes", StringComparison.OrdinalIgnoreCase) => Cipher.Gcm,
                                { } name when name.Contains("blowfish", StringComparison.OrdinalIgnoreCase) => Cipher.Blowfish,
                                _ => throw ReadStopped.Unsupported("The file is encrypted with a cipher that is not known here."),
                            };
                            break;
                        case "start-key-generation":
                            one.IsSha256 = xml["start-key-generation-name"] switch
                            {
                                { } name when name.EndsWith("sha256", StringComparison.OrdinalIgnoreCase) => true,
                                { } name when name.EndsWith("sha1", StringComparison.OrdinalIgnoreCase) => false,
                                _ => throw ReadStopped.Unsupported("The file is encrypted with a hash function that is not known here."),
                            };
                            break;
                        case "key-derivation":
                            one.Salt = Bytes(xml["salt"]);
                            one.KeySize = xml.Int("key-size") ?? 16;
                            if (xml["key-derivation-name"] is { } way && way.EndsWith("argon2id", StringComparison.OrdinalIgnoreCase))
                                (one.IsArgon, one.Rounds, one.Memory, one.Lanes) = (true, xml.Int("argon2-iterations") ?? 0, xml.Int("argon2-memory") ?? 0, xml.Int("argon2-lanes") ?? 0);
                            else if (xml["key-derivation-name"] is "PGP") throw Foreign();
                            else if (xml["key-derivation-name"] is { } other && !other.EndsWith("pbkdf2", StringComparison.OrdinalIgnoreCase)) throw ReadStopped.Unsupported("The file is encrypted in a way that is not known here.");
                            else (one.IsArgon, one.Rounds) = (false, xml.Int("iteration-count") ?? 1024);
                            break;
                    }
                _context.Held(500 + path.Length * 2L + one.Sum.Length + one.Start.Length + one.Salt.Length);
                _locks.TryAdd(path, one);
            }
        }

        bool Says(string what) => xml["checksum-type"] is { } type && type.Contains(what, StringComparison.OrdinalIgnoreCase);

        static ReadStopped Foreign() => ReadStopped.Unsupported("The file is encrypted for the keys of certain people and not with a password.");
    }

    private static byte[] Bytes(string? text)
    {
        var bytes = new byte[Math.Min(text?.Length ?? 0, 1_000)];
        return text is not null && text.Length <= 1_000 && Convert.TryFromBase64String(text, bytes, out var count) ? bytes[..count] : [];
    }

    /// <summary>A part as it was before it was encrypted, still packed, and its size unpacked; null when the part is not encrypted.</summary>
    public (byte[] Packed, long Size)? Part(string path, ReadOnlySpan<byte> data)
    {
        if (!_locks.TryGetValue(path, out var one)) return null;
        if (data.Length > _context.LargestPart) throw new ReadStopped(ReadRejection.TooLarge, $"A part of the document takes more than {_context.LargestPart} bytes.");
        if (one.Size < 0 || one.Start.Length != (one.Cipher switch { Cipher.Blowfish => 8, Cipher.Cbc => 16, _ => 12 }))
            throw ReadStopped.Damaged("The part that says how the file is encrypted is damaged.");
        if (one.Cipher == Cipher.Cbc && (data.Length == 0 || data.Length % 16 != 0) || one.Cipher == Cipher.Gcm && data.Length < 16) throw ReadStopped.Damaged("An encrypted part is broken off.");
        if (one.Size > _context.UnpackedLeft) _context.Unpacked(one.Size); // before the work on the password
        _context.Unpacked(data.Length);
        _context.Work(data.Length / 8);
        var plain = Decrypt(one, Key(one), data);
        if (plain is not null) _isRight = true;
        else if (!_isRight) throw OfficeCrypt.Refused(_context);
        else throw ReadStopped.Damaged("An encrypted part is not as it was when it was encrypted.");
        return (plain, one.Size);
    }

    private byte[] Key(Lock one)
    {
        var password = Encoding.UTF8.GetBytes(_context.Options.Password ?? "");
        var start = one.IsSha256 ? SHA256.HashData(password) : SHA1.HashData(password);
        if (one.KeySize is not (16 or 24 or 32) || one.Salt.Length < 8 || one.Rounds < 1) throw ReadStopped.Damaged("The part that says how the file is encrypted is damaged.");
        if (!one.IsArgon)
        {
            if (one.Rounds > MostRounds) throw Slow();
            _context.Work(10L * one.Rounds);
            return Rfc2898DeriveBytes.Pbkdf2(start, one.Salt, one.Rounds, HashAlgorithmName.SHA1, one.KeySize);
        }
        if (one.Lanes is < 1 or > 255 || one.Memory < 8 * one.Lanes) throw ReadStopped.Damaged("The part that says how the file is encrypted is damaged.");
        if (one.Memory > Argon2.MostMemory || one.Memory * 1024L > _context.Limits.MaxUnpackedBytes || (long)one.Memory * one.Rounds > Argon2.MostWork) throw Slow();
        return Argon2.Id(start, one.Salt, one.Rounds, one.Memory, one.Lanes, one.KeySize, _context);

        static ReadStopped Slow() => new(ReadRejection.TooLarge, "The file asks for more work on its password than is done here.");
    }

    /// <summary>Null when the key is not the right one.</summary>
    private static byte[]? Decrypt(Lock one, byte[] key, ReadOnlySpan<byte> data)
    {
        byte[] plain;
        switch (one.Cipher)
        {
            case Cipher.Blowfish:
                plain = data.ToArray();
                new Blowfish(key).Decrypt(one.Start, plain);
                break;
            case Cipher.Cbc:
                plain = new byte[data.Length];
                using (var aes = Aes.Create())
                {
                    aes.Key = key;
                    aes.DecryptCbc(data, one.Start, plain, PaddingMode.None);
                }
                // The last byte says how many there are too many.
                if (plain is not [.., > 0 and <= 16 and var more]) return null;
                plain = plain[..^more];
                break;
            default:
                if (!AesGcm.IsSupported) throw ReadStopped.Unsupported("The file is encrypted with AES-GCM, which this system does not have.");
                // The start value stands in front of the data once more.
                var start = one.Start.AsSpan();
                if (data.StartsWith(start)) data = data[12..];
                if (data.Length < 16) return null;
                plain = new byte[data.Length - 16];
                using (var aes = new AesGcm(key, 16))
                    try { aes.Decrypt(start, data[..^16], data[^16..], plain); }
                    catch (AuthenticationTagMismatchException) { return null; }
                return plain;
        }
        // Without a sum that is known here, a wrong password shows only in that nothing can be unpacked.
        if (one.Sum.Length != (one.IsSum256 ? 32 : 20)) return CanUnpack(plain) ? plain : null;
        var first = one.IsSumOfStart ? plain.AsSpan(0, Math.Min(plain.Length, 1024)) : plain;
        return (one.IsSum256 ? SHA256.HashData(first) : SHA1.HashData(first)).AsSpan().SequenceEqual(one.Sum) ? plain : null;
    }

    private static bool CanUnpack(byte[] packed)
    {
        using var stream = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
        try { return stream.ReadAtLeast(new byte[16_384], 16_384, throwOnEndOfStream: false) > 0; }
        catch (InvalidDataException) { return false; }
    }
}
