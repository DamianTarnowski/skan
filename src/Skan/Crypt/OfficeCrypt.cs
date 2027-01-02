using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Skan.Mail;
using Skan.Reading;

namespace Skan.Crypt;

/// <summary>
/// Opens files of Office that are encrypted with a password ([MS-OFFCRYPTO]). Those of Office 2007 and later are a package of their own inside a compound file, encrypted as a whole; a .doc or an .xls
/// keeps its streams, and what stands in them is mixed with RC4.
/// </summary>
internal static class OfficeCrypt
{
    /// <summary>What Excel encrypts with when a workbook is only protected against changes. It opens such a file without asking, and so do we.</summary>
    private const string Usual = "VelvetSweatshop";

    /// <summary>The same of PowerPoint, for presentations with a password only against changes.</summary>
    private const string UsualOfSlides = "/01Hannes Ruescher/01";

    private const int MostRounds = 10_000_000, Segment = 4_096, MostLetters = 255;

    /// <summary>The sentence when no password was given.</summary>
    public const string Needed = "The file is encrypted and needs a password.";

    public static ReadStopped Refused(ReadContext context) => new(ReadRejection.Password, context.Options.Password is null ? Needed : "The password does not open the file.");

    private static IEnumerable<byte[]> Attempts(ReadContext context)
    {
        foreach (var attempt in context.Options.Password is { } password ? new[] { password, Usual, UsualOfSlides } : [Usual, UsualOfSlides])
            yield return Encoding.Unicode.GetBytes(attempt.Length > MostLetters ? attempt[..MostLetters] : attempt);
    }

    /// <summary>The package inside an encrypted .docx, .xlsx, .xlsb or .pptx.</summary>
    public static ReadOnlyMemory<byte> Package(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var file = new CompoundFile(data, context);
        var streams = file.Children(file.Root).Where(e => e.IsStream).ToList();
        var content = streams.Find(e => e.Is("EncryptedPackage"));
        if (streams.Find(e => e.Is("EncryptionInfo")) is not { } about)
            throw content is null ? ReadStopped.Damaged("The part that says how the file is encrypted is missing.") : ReadStopped.Unsupported("The file is protected by rights management, which only a server can open; save it without that.");
        if (content is null) throw ReadStopped.Damaged("The encrypted part of the file is missing.");
        var info = file.Read(about);
        if (info.Length < 8) throw ReadStopped.Damaged("The part that says how the file is encrypted is broken off.");
        int major = U16(info, 0), minor = U16(info, 2);
        var agile = (major, minor) == (4, 4) ? ReadAgile(info.AsMemory(8), context) : null;
        if (agile is null && !(major is 2 or 3 or 4 && minor == 2)) throw ReadStopped.Unsupported("The file is encrypted in a way that is not known here.");
        var key = agile is not null ? agile.Key(context) : StandardKey(info, context);
        if (key is null) throw Refused(context);

        var packed = file.Read(content);
        if (packed.Length < 8) throw ReadStopped.Damaged("The encrypted part of the file is broken off.");
        if (agile is not null && !agile.IsWhole(key, packed)) context.Warn(WarningKind.Damaged, "The file is not as it was when it was encrypted: its check sum is wrong.");
        var size = BinaryPrimitives.ReadInt64LittleEndian(packed);
        var body = packed.AsSpan(8);
        if (size < 0 || size > body.Length) context.Warn(WarningKind.Damaged, "The encrypted part of the file is broken off.");
        var whole = body[..(body.Length & ~15)]; // the cipher takes 16 bytes at a time
        context.Unpacked(whole.Length);
        context.Work(whole.Length / 64);
        var plain = new byte[whole.Length];
        using var aes = Aes.Create();
        aes.Key = key;
        if (agile is null) aes.DecryptEcb(whole, plain, PaddingMode.None);
        else
            for (int at = 0, i = 0; at < whole.Length; at += Segment, i++)
            {
                var part = whole.Slice(at, Math.Min(Segment, whole.Length - at));
                aes.DecryptCbc(part, agile.Start(i), plain.AsSpan(at, part.Length), PaddingMode.None);
            }
        return plain.AsMemory(0, (int)Math.Clamp(size, 0, plain.Length));
    }

    /// <summary>"Standard encryption" of Office 2007 (2.3.4.5 to 2.3.4.9): AES, with 50,000 rounds of SHA-1.</summary>
    private static byte[]? StandardKey(byte[] info, ReadContext context)
    {
        var size = info.Length < 12 ? 0 : (long)U32(info, 8);
        if (size < 32 || size > info.Length - 12 - 72) throw ReadStopped.Damaged("The part that says how the file is encrypted is broken off.");
        uint cipher = U32(info, 20), bits = U32(info, 28);
        if (cipher is not (0x660E or 0x660F or 0x6610) || bits is not (128 or 192 or 256)) throw ReadStopped.Unsupported("The file is encrypted with a cipher that is not known here.");
        var at = 12 + (int)size;
        if (U32(info, at) != 16) throw ReadStopped.Damaged("The part that says how the file is encrypted is damaged.");
        var salt = info[(at + 4)..(at + 20)];
        foreach (var password in Attempts(context))
        {
            var hash = Hashes.Sha1.Of(Hashes.Sha1.Rounds(Hashes.Sha1.Of(salt, password), 50_000, context), [0, 0, 0, 0]);
            var key = (byte[])[.. Mixed(hash, 0x36), .. Mixed(hash, 0x5C)];
            using var aes = Aes.Create();
            aes.Key = key[..((int)bits / 8)];
            var check = aes.DecryptEcb(info.AsSpan(at + 20, 16), PaddingMode.None);
            var expected = aes.DecryptEcb(info.AsSpan(at + 40, 32), PaddingMode.None);
            if (SHA1.HashData(check).AsSpan().SequenceEqual(expected.AsSpan(0, 20))) return aes.Key;
        }
        return null;

        static byte[] Mixed(byte[] hash, byte with)
        {
            var block = new byte[64];
            Array.Fill(block, with);
            for (var i = 0; i < hash.Length; i++) block[i] ^= hash[i];
            return SHA1.HashData(block);
        }
    }

    /// <summary>"Agile encryption" of Office 2010 and later (2.3.4.10 to 2.3.4.15). The file names the functions itself, in XML.</summary>
    private sealed class Agile
    {
        public required Hashes Hash { get; init; }
        public required byte[] Salt { get; init; }
        public required Hashes KeyHash { get; init; }
        public required byte[] KeySalt { get; init; }
        public required int Rounds { get; init; }
        public required int KeySize { get; init; }
        public required int InnerSize { get; init; } // of the key the package is encrypted with; the two may differ
        public required byte[] Check { get; init; }
        public required byte[] CheckHash { get; init; }
        public required byte[] Wrapped { get; init; }
        public byte[] HmacKey { get; init; } = [];
        public byte[] HmacValue { get; init; } = [];

        public byte[]? Key(ReadContext context)
        {
            foreach (var password in Attempts(context))
            {
                var hash = KeyHash.Rounds(KeyHash.Of(KeySalt, password), Rounds, context);
                var check = Unwrap(Check, [0xFE, 0xA7, 0xD2, 0x76, 0x3B, 0x4B, 0x9E, 0x79]);
                var expected = Unwrap(CheckHash, [0xD7, 0xAA, 0x0F, 0x6D, 0x30, 0x61, 0x34, 0x4E]);
                if (!KeyHash.Of(check.AsSpan(0, Math.Min(check.Length, KeySalt.Length)), []).AsSpan().SequenceEqual(expected.AsSpan(0, Math.Min(expected.Length, KeyHash.Size)))) continue;
                var key = Unwrap(Wrapped, [0x14, 0x6E, 0x0B, 0xE7, 0xAB, 0xAC, 0xD0, 0xD6]);
                return key.Length >= InnerSize ? key[..InnerSize] : throw ReadStopped.Damaged("The part that says how the file is encrypted is damaged.");

                byte[] Unwrap(byte[] wrapped, ReadOnlySpan<byte> purpose) => Decrypt(Fitted(KeyHash.Of(hash, purpose), KeySize), Fitted(KeySalt, 16), wrapped);
            }
            return null;
        }

        /// <summary>The start value of a part of 4,096 bytes.</summary>
        public byte[] Start(int part)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(number, part);
            return Fitted(Hash.Of(Salt, number), 16);
        }

        /// <summary>Whether the check sum over the encrypted bytes is right (2.3.4.14). A file without one is not called damaged.</summary>
        public bool IsWhole(byte[] key, byte[] packed)
        {
            if (HmacKey.Length < Hash.Size || HmacValue.Length < Hash.Size) return true;
            var secret = Decrypt(key, Fitted(Hash.Of(Salt, [0x5F, 0xB2, 0xAD, 0x01, 0x0C, 0xB9, 0xE1, 0xF6]), 16), HmacKey);
            var expected = Decrypt(key, Fitted(Hash.Of(Salt, [0xA0, 0x67, 0x7F, 0x02, 0xB2, 0x2C, 0x84, 0x33]), 16), HmacValue);
            return Hash.Keyed(secret[..Hash.Size], packed).AsSpan().SequenceEqual(expected.AsSpan(0, Hash.Size));
        }

        private static byte[] Decrypt(byte[] key, byte[] start, byte[] data)
        {
            using var aes = Aes.Create();
            aes.Key = key;
            return aes.DecryptCbc(data, start, PaddingMode.None);
        }

        private static byte[] Fitted(byte[] bytes, int size)
        {
            if (bytes.Length >= size) return bytes[..size];
            var longer = new byte[size];
            Array.Fill(longer, (byte)0x36);
            bytes.CopyTo(longer, 0);
            return longer;
        }
    }

    private static Agile ReadAgile(ReadOnlyMemory<byte> text, ReadContext context)
    {
        Dictionary<string, string> data = [], key = [], whole = [];
        using (var xml = new Office.XmlPart(new MemoryStream(text.ToArray(), false), context))
        {
            if (!xml.Root()) throw Broken();
            for (var at = xml.Enter(); xml.Next(at);)
                switch (xml.Name)
                {
                    case "keyData": Take(data, "saltValue", "hashAlgorithm", "cipherAlgorithm", "cipherChaining", "blockSize", "keyBits"); break;
                    case "dataIntegrity": Take(whole, "encryptedHmacKey", "encryptedHmacValue"); break;
                    case "keyEncryptors":
                        // A file may have keys for certificates beside the one for a password.
                        for (var encryptor = xml.Enter(); xml.Next(encryptor);)
                            for (var last = xml.Enter(); xml.Next(last);)
                                if (key.Count == 0 && xml.Name == "encryptedKey" && xml["spinCount"] is not null)
                                    Take(key, "saltValue", "hashAlgorithm", "cipherAlgorithm", "cipherChaining", "blockSize", "keyBits", "spinCount", "encryptedVerifierHashInput", "encryptedVerifierHashValue", "encryptedKeyValue");
                        break;
                }

            void Take(Dictionary<string, string> to, params ReadOnlySpan<string> names)
            {
                foreach (var name in names) if (xml[name] is { } value) to[name] = value;
            }
        }
        if (data.Count == 0) throw Broken();
        if (key.Count == 0) throw ReadStopped.Unsupported("The file is encrypted for a certificate and not with a password.");
        foreach (var one in (ReadOnlySpan<Dictionary<string, string>>)[data, key])
            if (one.GetValueOrDefault("cipherAlgorithm") != "AES" || one.GetValueOrDefault("cipherChaining") != "ChainingModeCBC" || one.GetValueOrDefault("blockSize") != "16")
                throw ReadStopped.Unsupported("The file is encrypted with a cipher that is not known here.");
        int rounds = Number(key, "spinCount"), bits = Number(key, "keyBits"), inner = Number(data, "keyBits");
        if (rounds is < 0 or > MostRounds || bits is not (128 or 192 or 256) || inner is not (128 or 192 or 256)) throw Broken();
        return new()
        {
            Hash = Hashes.Named(data.GetValueOrDefault("hashAlgorithm")), Salt = Bytes(data, "saltValue"),
            KeyHash = Hashes.Named(key.GetValueOrDefault("hashAlgorithm")), KeySalt = Bytes(key, "saltValue"), Rounds = rounds, KeySize = bits / 8, InnerSize = inner / 8,
            Check = Blocks(key, "encryptedVerifierHashInput"), CheckHash = Blocks(key, "encryptedVerifierHashValue"), Wrapped = Blocks(key, "encryptedKeyValue"),
            HmacKey = whole.ContainsKey("encryptedHmacKey") ? Blocks(whole, "encryptedHmacKey") : [], HmacValue = whole.ContainsKey("encryptedHmacValue") ? Blocks(whole, "encryptedHmacValue") : [],
        };

        static ReadStopped Broken() => ReadStopped.Damaged("The part that says how the file is encrypted is damaged.");
        static int Number(Dictionary<string, string> from, string name) => int.TryParse(from.GetValueOrDefault(name), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : throw Broken();

        static byte[] Bytes(Dictionary<string, string> from, string name)
        {
            var value = from.GetValueOrDefault(name) ?? throw Broken();
            var bytes = new byte[value.Length];
            return Convert.TryFromBase64String(value, bytes, out var count) && count is > 0 and <= 1_024 ? bytes[..count] : throw Broken();
        }

        static byte[] Blocks(Dictionary<string, string> from, string name) => Bytes(from, name) is var bytes && bytes.Length % 16 == 0 ? bytes : throw Broken();
    }

    /// <summary>RC4 of a .doc or an .xls. Every 512 or 1,024 bytes of a stream have a key of their own.</summary>
    public sealed class Old
    {
        private readonly byte[] _hash;
        private readonly int _keySize; // 0 in the older of the two ways, which uses MD5
        private readonly int _block;

        private Old(byte[] hash, int keySize, int block) => (_hash, _keySize, _block) = (hash, keySize, block);

        /// <param name="info">What the file says about its encryption, from the version on.</param>
        /// <param name="block">How many bytes have the same key.</param>
        /// <param name="context">What was asked for, with the password.</param>
        public static Old Open(ReadOnlySpan<byte> info, int block, ReadContext context)
        {
            if (info.Length < 52) throw ReadStopped.Damaged("The part that says how the file is encrypted is broken off.");
            int major = U16(info, 0), minor = U16(info, 2);
            if ((major, minor) == (1, 1))
            {
                // 2.3.6: 40 bits, whatever the password.
                var salt = info.Slice(4, 16);
                foreach (var password in Attempts(context))
                {
                    var start = MD5.HashData(password).AsSpan(0, 5);
                    var all = new byte[16 * 21];
                    for (var i = 0; i < 16; i++)
                    {
                        start.CopyTo(all.AsSpan(i * 21));
                        salt.CopyTo(all.AsSpan(i * 21 + 5));
                    }
                    if (Checked(new(MD5.HashData(all)[..5], 0, block), info.Slice(20, 16), info.Slice(36, 16), MD5.HashData) is { } open) return open;
                }
                throw Refused(context);
            }
            if (!(major is 2 or 3 or 4 && minor == 2)) throw ReadStopped.Unsupported("The file is encrypted in a way that is not known here.");
            var size = (long)U32(info, 8);
            if (size < 32 || size > info.Length - 12 - 60) throw ReadStopped.Damaged("The part that says how the file is encrypted is broken off.");
            uint cipher = U32(info, 20), bits = U32(info, 28);
            if (bits == 0) bits = 40;
            if (cipher != 0x6801 || bits is < 40 or > 128 || bits % 8 != 0) throw ReadStopped.Unsupported("The file is encrypted with a cipher that is not known here.");
            var at = 12 + (int)size;
            if (U32(info, at) != 16) throw ReadStopped.Damaged("The part that says how the file is encrypted is damaged.");
            foreach (var password in Attempts(context))
                if (Checked(new(Hashes.Sha1.Of(info.Slice(at + 4, 16), password), (int)bits / 8, block), info.Slice(at + 20, 16), info.Slice(at + 40, 20), SHA1.HashData) is { } open) return open;
            throw Refused(context);
        }

        private static Old? Checked(Old attempt, ReadOnlySpan<byte> check, ReadOnlySpan<byte> expected, Func<byte[], byte[]> hash)
        {
            var plain = Rc4.Apply(attempt.Key(0), (byte[])[.. check, .. expected]);
            return hash(plain[..16]).AsSpan().SequenceEqual(plain.AsSpan(16)) ? attempt : null;
        }

        private byte[] Key(int block)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(number, block);
            if (_keySize == 0) return MD5.HashData([.. _hash, .. number]);
            var key = Hashes.Sha1.Of(_hash, number)[..Math.Max(_keySize, 16)];
            if (_keySize == 5) key.AsSpan(5).Clear(); // 2.3.5.2: a key of 40 bits is made longer with zeros
            return key[..(_keySize == 5 ? 16 : _keySize)];
        }

        /// <summary>Opens bytes that have a key for themselves, as the slides of a .ppt do.</summary>
        public void Apply(Span<byte> bytes, int block)
        {
            var cipher = new Rc4(Key(block));
            foreach (ref var one in bytes) one ^= cipher.Next();
        }

        /// <summary>Goes through a stream from its start, and hands out what each byte is mixed with.</summary>
        public sealed class Walk(Old key, ReadContext context)
        {
            private Rc4? _cipher;
            private int _at;

            /// <summary>Opens bytes in their place. They have to lie after those opened before.</summary>
            public void Open(Span<byte> stream, int from, int length)
            {
                // Blocks in which nothing is opened need no key.
                if (from / key._block > _at / key._block) (_cipher, _at) = (null, from / key._block * key._block);
                for (var end = from + length; _at < end; _at++)
                {
                    if (_cipher is null || _at % key._block == 0)
                    {
                        context.Work(8);
                        _cipher = new(key.Key(_at / key._block));
                    }
                    var with = _cipher.Next();
                    if (_at >= from) stream[_at] ^= with;
                }
            }
        }
    }

    private static int U16(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);
    private static uint U32(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);
}
