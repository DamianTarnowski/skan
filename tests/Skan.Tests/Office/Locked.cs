using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Skan.Tests.Mail;

namespace Skan.Tests.Office;

/// <summary>Encrypts small files the way Office does ([MS-OFFCRYPTO]). The reader itself was held against files of Word, Excel and PowerPoint, which carry the names of those who made them and so do not lie here.</summary>
internal static class Locked
{
    private static readonly byte[] Salt = [.. Enumerable.Range(1, 16).Select(i => (byte)(i * 7))];

    /// <summary>Encryption of Office 2010 and later. The key of the package and the key made from the password may differ in size and in hash.</summary>
    public static byte[] Agile(byte[] package, string password, string hash = "SHA512", int bits = 256, string innerHash = "SHA512", int innerBits = 256, string rounds = "1000", bool damaged = false, string cipher = "AES", string? extra = null)
    {
        byte[] key = [.. Enumerable.Range(0, innerBits / 8).Select(i => (byte)(i * 3 + 1))], check = [.. Enumerable.Range(0, 16).Select(i => (byte)(i + 100))], secret = Padded(new byte[Hash(innerHash, []).Length], 16);
        var start = Hash(hash, [.. Salt, .. Encoding.Unicode.GetBytes(password)]);
        for (var i = 0; i < Math.Min(long.Parse(rounds), 10_000); i++) start = Hash(hash, [.. BitConverter.GetBytes(i), .. start]);

        var body = new List<byte>(BitConverter.GetBytes((long)package.Length));
        for (int at = 0, part = 0; at < package.Length; at += 4096, part++)
            body.AddRange(Cbc(key, Hash(innerHash, [.. Salt, .. BitConverter.GetBytes(part)])[..16], Padded(package[at..Math.Min(package.Length, at + 4096)], 16)));
        byte[] packed = [.. body], sum = Padded(Hmac(innerHash, secret[..Hash(innerHash, []).Length], packed), 16);
        if (damaged) packed[packed.Length / 2] ^= 1;

        string Wrapped(byte[] data, params byte[] purpose) => Convert.ToBase64String(Cbc(Sized(Hash(hash, [.. start, .. purpose]), bits / 8), Salt, Padded(data, 16)));
        string Inner(byte[] data, params byte[] purpose) => Convert.ToBase64String(Cbc(key, Hash(innerHash, [.. Salt, .. purpose])[..16], data));
        string Kind(string function, int size) => $"""saltSize="16" blockSize="16" keyBits="{size}" hashSize="{Hash(function, []).Length}" cipherAlgorithm="{cipher}" cipherChaining="ChainingModeCBC" hashAlgorithm="{function}" saltValue="{Convert.ToBase64String(Salt)}" """;
        var info = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <encryption xmlns="http://schemas.microsoft.com/office/2006/encryption" xmlns:p="http://schemas.microsoft.com/office/2006/keyEncryptor/password"><keyData {Kind(innerHash, innerBits)}/>
            <dataIntegrity encryptedHmacKey="{Inner(secret, 0x5F, 0xB2, 0xAD, 0x01, 0x0C, 0xB9, 0xE1, 0xF6)}" encryptedHmacValue="{Inner(sum, 0xA0, 0x67, 0x7F, 0x02, 0xB2, 0x2C, 0x84, 0x33)}"/>
            <keyEncryptors>{extra}<keyEncryptor uri="http://schemas.microsoft.com/office/2006/keyEncryptor/password"><p:encryptedKey spinCount="{rounds}" {Kind(hash, bits)}
            encryptedVerifierHashInput="{Wrapped(check, 0xFE, 0xA7, 0xD2, 0x76, 0x3B, 0x4B, 0x9E, 0x79)}" encryptedVerifierHashValue="{Wrapped(Hash(hash, check), 0xD7, 0xAA, 0x0F, 0x6D, 0x30, 0x61, 0x34, 0x4E)}"
            encryptedKeyValue="{Wrapped(key, 0x14, 0x6E, 0x0B, 0xE7, 0xAB, 0xAC, 0xD0, 0xD6)}"/></keyEncryptor></keyEncryptors></encryption>
            """;
        return File([4, 0, 4, 0, 0x40, 0, 0, 0, .. Encoding.UTF8.GetBytes(info)], packed);
    }

    /// <summary>Encryption of Office 2007.</summary>
    public static byte[] Standard(byte[] package, string password, int bits = 128)
    {
        var hash = SHA1.HashData([.. Salt, .. Encoding.Unicode.GetBytes(password)]);
        for (var i = 0; i < 50_000; i++) hash = SHA1.HashData([.. BitConverter.GetBytes(i), .. hash]);
        hash = SHA1.HashData([.. hash, 0, 0, 0, 0]);
        byte[] Half(byte with) => SHA1.HashData([.. Enumerable.Range(0, 64).Select(i => (byte)(with ^ (i < 20 ? hash[i] : 0)))]);
        using var aes = Aes.Create();
        aes.Key = ((byte[])[.. Half(0x36), .. Half(0x5C)])[..(bits / 8)];
        byte[] check = [.. Enumerable.Range(0, 16).Select(i => (byte)(i + 50))];
        byte[] info = [3, 0, 2, 0, 0x24, 0, 0, 0, .. Header(0x24, 0x660E + (bits - 128) / 64, 0x8004, bits), 16, 0, 0, 0, .. Salt, .. aes.EncryptEcb(check, PaddingMode.None), 20, 0, 0, 0, .. aes.EncryptEcb(Padded(SHA1.HashData(check), 16), PaddingMode.None)];
        return File(info, [.. BitConverter.GetBytes((long)package.Length), .. aes.EncryptEcb(Padded(package, 16), PaddingMode.None)]);
    }

    /// <summary>RC4 of old files: what says how, and a function that gives the bytes each block of a stream is mixed with. With 0 bits it is the older way, with MD5.</summary>
    public static (byte[] Info, Func<int, byte[], byte[]> Block) Rc4(string password, int bits)
    {
        byte[] check = [.. Enumerable.Range(0, 16).Select(i => (byte)(i + 30))];
        if (bits == 0)
        {
            var start = MD5.HashData(Encoding.Unicode.GetBytes(password))[..5];
            var all = MD5.HashData([.. Enumerable.Repeat((byte[])[.. start, .. Salt], 16).SelectMany(b => b)])[..5];
            byte[] Old(int block, byte[] data) => Mixed(MD5.HashData([.. all, .. BitConverter.GetBytes(block)]), data);
            return ([1, 0, 1, 0, .. Salt, .. Old(0, [.. check, .. MD5.HashData(check)])], Old);
        }
        var hash = SHA1.HashData([.. Salt, .. Encoding.Unicode.GetBytes(password)]);
        byte[] Key(int block) => SHA1.HashData([.. hash, .. BitConverter.GetBytes(block)])[..(bits / 8)];
        byte[] New(int block, byte[] data) => Mixed(bits == 40 ? [.. Key(block), .. new byte[11]] : Key(block), data);
        return ([2, 0, 2, 0, 4, 0, 0, 0, .. Header(4, 0x6801, 0x8004, bits), 16, 0, 0, 0, .. Salt, .. New(0, [.. check, .. SHA1.HashData(check)]) is var both ? both[..16] : [], 20, 0, 0, 0, .. both[16..]], New);
    }

    /// <summary>Mixes a whole stream, block by block.</summary>
    public static byte[] Stream(byte[] plain, int size, Func<int, byte[], byte[]> block) => [.. plain.Chunk(size).SelectMany((part, i) => block(i, part))];

    private static byte[] Header(int flags, int cipher, int hash, int bits)
    {
        byte[] name = [.. Encoding.Unicode.GetBytes("Microsoft Enhanced Cryptographic Provider v1.0\0")];
        return [.. BitConverter.GetBytes(32 + name.Length), .. BitConverter.GetBytes(flags), .. new byte[4], .. BitConverter.GetBytes(cipher), .. BitConverter.GetBytes(hash), .. BitConverter.GetBytes(bits), .. new byte[12], .. name];
    }

    private static byte[] File(byte[] info, byte[] package)
    {
        var root = new MsgFile.Folder();
        root.Items["EncryptionInfo"] = info;
        root.Items["EncryptedPackage"] = package;
        return MsgFile.Build(root);
    }

    private static byte[] Mixed(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).ToArray();
        for (int i = 0, j = 0; i < 256; i++) { j = (j + s[i] + key[i % key.Length]) % 256; (s[i], s[j]) = (s[j], s[i]); }
        var (a, b) = (0, 0);
        return [.. data.Select(d => { a = (a + 1) % 256; b = (b + s[a]) % 256; (s[a], s[b]) = (s[b], s[a]); return (byte)(d ^ s[(s[a] + s[b]) % 256]); })];
    }

    private static byte[] Padded(byte[] data, int to) => [.. data, .. new byte[(to - data.Length % to) % to]];
    private static byte[] Sized(byte[] data, int size) => data.Length >= size ? data[..size] : [.. data, .. Enumerable.Repeat((byte)0x36, size - data.Length)];
    private static byte[] Hash(string name, byte[] data) => CryptographicOperations.HashData(new HashAlgorithmName(name), data);
    private static byte[] Hmac(string name, byte[] key, byte[] data) => CryptographicOperations.HmacData(new HashAlgorithmName(name), key, data);

    private static byte[] Cbc(byte[] key, byte[] start, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, start, PaddingMode.None);
    }
}
