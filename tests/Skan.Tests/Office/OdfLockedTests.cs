using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Skan.Crypt;
using Skan.Reading;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

/// <summary>OpenDocument files with a password. The reader was held against files of LibreOffice in every version of the format; these are locked here, part by part or as a whole.</summary>
public class OdfLockedTests
{
    private const string Right = "Zażółć 7!", Argon = "urn:org:documentfoundation:names:experimental:office:manifest:argon2id";

    private static readonly byte[] Salt = [.. Enumerable.Range(1, 16).Select(i => (byte)i)], Start = [.. Enumerable.Range(40, 16).Select(i => (byte)i)];

    private static readonly byte[] Plain = Odt("<text:p>Locked text</text:p>" + string.Concat(Enumerable.Range(0, 400).Select(i => $"<text:p>line {i * 7919 % 10007}</text:p>")));

    private static byte[] Deflate(byte[] data)
    {
        var to = new MemoryStream();
        using (var packed = new DeflateStream(to, CompressionLevel.Fastest)) packed.Write(data);
        return to.ToArray();
    }

    private static byte[] Pack(params (string Name, byte[] Data)[] parts)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (name, data) in parts)
            {
                using var part = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                part.Write(data);
            }
        return stream.ToArray();
    }

    private static string Entry(string path, long size, string algorithm, int start, string keys, string sum = "") => $"<m:file-entry m:full-path=\"{path}\" m:size=\"{size}\"><m:encryption-data {sum}>"
        + $"<m:algorithm m:algorithm-name=\"{algorithm}\" m:initialisation-vector=\"{Convert.ToBase64String(Start.AsSpan(0, start))}\"/>{keys}</m:encryption-data></m:file-entry>";

    private static (string, byte[]) Manifest(string entries) => ("META-INF/manifest.xml", Encoding.UTF8.GetBytes($"<m:manifest xmlns:m=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" xmlns:x=\"x\">{entries}</m:manifest>"));

    private static string Derived(string way, string more, int size = 32) => $"<m:start-key-generation m:start-key-generation-name=\"http://www.w3.org/2000/09/xmldsig#sha256\" m:key-size=\"32\"/><m:key-derivation m:key-derivation-name=\"{way}\" {more} m:salt=\"{Convert.ToBase64String(Salt)}\" m:key-size=\"{size}\"/>";

    /// <summary>As since LibreOffice 24.8: the document as a whole.</summary>
    private static byte[] Whole(string password, byte[]? inside = null, string memory = "256", string passes = "3", string lanes = "4", bool isStartRepeated = false)
    {
        inside ??= Plain;
        var key = Argon2.Id(SHA256.HashData(Encoding.UTF8.GetBytes(password)), Salt, 3, 256, 4, 32, new ReadContext(new(), new(), default));
        var packed = Deflate(inside);
        byte[] locked = new byte[packed.Length], tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(Start.AsSpan(0, 12), packed, locked, tag);
        return Pack(("mimetype", "application/vnd.oasis.opendocument.text"u8.ToArray()), ("encrypted-package", [.. isStartRepeated ? Start[..12] : [], .. locked, .. tag]),
            Manifest(Entry("encrypted-package", inside.Length, "http://www.w3.org/2009/xmlenc11#aes256-gcm", 12, Derived(Argon, $"x:argon2-iterations=\"{passes}\" x:argon2-memory=\"{memory}\" x:argon2-lanes=\"{lanes}\""))));
    }

    /// <summary>As before: every part by itself, with AES or with Blowfish.</summary>
    private static byte[] Parts(string password, bool isOld = false, string rounds = "1000", string sum1 = "SHA1/1K", bool hasSum = true)
    {
        using var zip = new ZipArchive(new MemoryStream(Plain));
        var parts = new List<(string, byte[])>();
        var entries = new StringBuilder();
        var secret = Encoding.UTF8.GetBytes(password);
        var key = Rfc2898DeriveBytes.Pbkdf2(isOld ? SHA1.HashData(secret) : SHA256.HashData(secret), Salt, 1_000, HashAlgorithmName.SHA1, isOld ? 16 : 32);
        foreach (var part in zip.Entries)
        {
            var memory = new MemoryStream();
            using (var from = part.Open()) from.CopyTo(memory);
            var data = memory.ToArray();
            if (part.FullName == "mimetype") { parts.Add((part.FullName, data)); continue; }
            var packed = Deflate(data);
            var sum = Convert.ToBase64String(isOld ? SHA1.HashData(packed.AsSpan(0, sum1 == "SHA1/1K" ? Math.Min(1024, packed.Length) : packed.Length)) : SHA256.HashData(packed.AsSpan(0, Math.Min(1024, packed.Length))));
            if (isOld)
            {
                Mix(key, packed);
                entries.Append(Entry(part.FullName, data.Length, "Blowfish CFB", 8, $"<m:key-derivation m:key-derivation-name=\"PBKDF2\" m:iteration-count=\"{rounds}\" m:salt=\"{Convert.ToBase64String(Salt)}\"/>", $"m:checksum-type=\"{sum1}\" m:checksum=\"{sum}\""));
            }
            else
            {
                using var aes = Aes.Create();
                aes.Key = key;
                var more = 16 - packed.Length % 16;
                packed = aes.EncryptCbc((byte[])[.. packed, .. new byte[more - 1], (byte)more], Start, PaddingMode.None); // only the last byte of what fills up is said to count
                entries.Append(Entry(part.FullName, data.Length, "http://www.w3.org/2001/04/xmlenc#aes256-cbc", 16, Derived("PBKDF2", $"m:iteration-count=\"{rounds}\""), $"m:checksum-type=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0#sha256-1k\" m:checksum=\"{sum}\""));
            }
            if (!hasSum) entries.Replace($"m:checksum=\"{sum}\"", "");
            parts.Add((part.FullName, packed));
        }
        return Pack([.. parts, Manifest(entries.ToString())]);
    }

    /// <summary>Encrypts with Blowfish. That differs from decrypting only in what is fed back, so each block is done by itself.</summary>
    private static void Mix(byte[] key, byte[] data)
    {
        var cipher = new Blowfish(key);
        var before = Start[..8];
        for (var at = 0; at < data.Length; at += 8)
        {
            var block = data.AsSpan(at, Math.Min(8, data.Length - at));
            cipher.Decrypt(before, block);
            if (block.Length == 8) before = block.ToArray();
        }
    }

    private static byte[] File(string way, string password) => way switch { "whole" => Whole(password), "whole, start repeated" => Whole(password, isStartRepeated: true), "parts" => Parts(password), _ => Parts(password, true) };

    [Theory]
    [InlineData("whole")]
    [InlineData("whole, start repeated")]
    [InlineData("parts")]
    [InlineData("old parts")]
    public void Only_the_password_opens_it(string way)
    {
        var file = File(way, Right);
        Assert.Equal(ReadRejection.Password, Strict.Refusal(file));
        Assert.Equal(ReadRejection.Password, Strict.Refusal(file, new() { Password = "Zażółć 8!" }));
        Assert.Equal(ReadRejection.Password, Strict.Refusal(file, new() { Password = "" }));
        var document = Strict.Read(file, new() { Password = Right });
        Assert.Equal(DocumentFormat.Odt, document.Format);
        Assert.Equal(Strict.Read(Plain).ToText(), document.ToText());
        Assert.True(document.IsEncrypted);
        Assert.Empty(document.Warnings);
    }

    [Fact]
    public void The_ciphers_give_what_their_authors_say()
    {
        static byte[] Of(int count, byte value) => [.. Enumerable.Repeat(value, count)];
        var context = new ReadContext(new(), new(), default);
        // RFC 9106, 5.3, and RFC 7693, appendix A.
        Assert.Equal("0D640DF58D78766C08C037A34A8B53C9D01EF0452D75B65EB52520E96B01E659", Convert.ToHexString(Argon2.Id(Of(32, 1), Of(16, 2), 3, 32, 4, 32, context, Of(8, 3), Of(12, 4))));
        Assert.StartsWith("BA80A53F981C4D0D6A2797B69F12F6E94C212F14685AC4B74B12BB6FDBFFA2D1", Convert.ToHexString(Argon2.Blake(64, "abc"u8)));
        // The first of the vectors of Eric Young for Blowfish: nothing encrypted with nothing.
        var block = new byte[8];
        new Blowfish(new byte[8]).Decrypt(new byte[8], block);
        Assert.Equal("4EF997456198DD78", Convert.ToHexString(block));
    }

    [Theory]
    [InlineData("SHA1/1K", false)]
    [InlineData("http://www.w3.org/2000/09/xmldsig#sha1", true)]
    public void A_sum_may_be_missing_or_of_all_bytes(string type, bool hasSum)
    {
        foreach (var isOld in new[] { true, false })
        {
            var file = Parts(Right, isOld, sum1: type, hasSum: hasSum);
            Assert.Contains("Locked text", Strict.Read(file, new() { Password = Right }).ToText());
            for (var i = 0; i < 20; i++) Assert.Equal(ReadRejection.Password, Strict.Refusal(file, new() { Password = $"wrong {i}" }));
        }
    }

    [Theory]
    [InlineData("0", "3", "0", ReadRejection.Damaged)]
    [InlineData("2147483647", "1", "1", ReadRejection.TooLarge)]
    [InlineData("262144", "1000", "1", ReadRejection.TooLarge)]
    [InlineData("8", "2147483647", "1", ReadRejection.TooLarge)]
    [InlineData("8", "3", "4", ReadRejection.Damaged)]
    [InlineData("-5", "3", "1", ReadRejection.Damaged)]
    [InlineData("64", "0", "1", ReadRejection.Damaged)]
    [InlineData("64", "1", "0", ReadRejection.Damaged)]
    [InlineData("x", "1", "1", ReadRejection.Damaged)]
    public void A_file_that_asks_for_too_much_memory_or_time_is_turned_away(string memory, string passes, string lanes, ReadRejection reason) =>
        Assert.Equal(reason, Strict.Refusal(Whole(Right, memory: memory, passes: passes, lanes: lanes), new() { Password = Right }));

    [Theory]
    [InlineData("2000001", ReadRejection.TooLarge)]
    [InlineData("0", ReadRejection.Damaged)]
    public void So_is_one_with_too_many_rounds(string rounds, ReadRejection reason) => Assert.Equal(reason, Strict.Refusal(Parts(Right, rounds: rounds), new() { Password = Right }));

    [Fact]
    public void Ways_that_are_not_known_are_named()
    {
        byte[] With(string entry) => Pack(("mimetype", "application/vnd.oasis.opendocument.text"u8.ToArray()), ("content.xml", new byte[64]), Manifest(entry));
        foreach (var file in new[]
        {
            With("<m:keyinfo><m:encrypted-key/></m:keyinfo>" + Entry("content.xml", 9, "http://www.w3.org/2001/04/xmlenc#aes256-cbc", 16, Derived("PGP", ""))),
            With("<m:encrypted-key/>"), With(Entry("content.xml", 9, "serpent", 16, "")), With(Entry("content.xml", 9, "Blowfish CFB", 8, Derived("scrypt", ""))),
        }) Assert.Equal(ReadRejection.Unsupported, Strict.Refusal(file, new() { Password = Right }));
        Assert.Equal(ReadRejection.Damaged, Strict.Refusal(With("<m:file-entry m:full-path=\"content.xml\"><m:encryption-data/></m:file-entry>"), new() { Password = Right }));
    }

    [Fact]
    public void A_package_in_a_package_obeys_the_limits_and_goes_no_deeper()
    {
        var file = Whole(Right);
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(file, new() { Password = Right }, new() { MaxUnpackedBytes = 1_000 }));
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(Whole(Right, memory: "65536"), new() { Password = Right }, new() { MaxUnpackedBytes = 1 << 24 }));
        Assert.Equal(ReadRejection.Damaged, Strict.Refusal(Whole(Right, Whole(Right)), new() { Password = Right }));
        Assert.Equal(ReadRejection.Damaged, Strict.Refusal(Whole(Right, [1, 2, 3]), new() { Password = Right }));
        // Locked as a whole and then part by part is odd, but can be read.
        Assert.Contains("Locked text", Strict.Read(Whole(Right, Parts(Right)), new() { Password = Right }).ToText());
    }

    [Fact]
    public void Damage_anywhere_ends_in_an_answer()
    {
        foreach (var way in new[] { "whole", "parts", "old parts" })
        {
            var good = File(way, Right);
            for (var seed = 0; seed < 300; seed++) Document.Read(Damage.Do(good, seed), new() { Password = Right }, new() { MaxWork = 20_000_000 });
        }
    }

    [Fact]
    public void Many_parts_that_are_each_slow_to_open_end_soon()
    {
        // Pictures, each with a key that takes two million rounds.
        var clock = Stopwatch.StartNew();
        var keys = $"<m:key-derivation m:key-derivation-name=\"PBKDF2\" m:iteration-count=\"2000000\" m:salt=\"{Convert.ToBase64String(Salt)}\"/>";
        using var zip = new ZipArchive(new MemoryStream(Odt(string.Concat(Enumerable.Range(0, 200).Select(i => $"<text:p><draw:frame><draw:image xlink:href=\"p{i}\"/></draw:frame></text:p>")))));
        using var content = zip.GetEntry("content.xml")!.Open();
        var text = new MemoryStream();
        content.CopyTo(text);
        var picture = Deflate(new byte[64]);
        Mix(Rfc2898DeriveBytes.Pbkdf2(SHA1.HashData("any"u8), Salt, 2_000_000, HashAlgorithmName.SHA1, 16), picture);
        var file = Pack([("mimetype", "application/vnd.oasis.opendocument.text"u8.ToArray()), ("content.xml", text.ToArray()), .. Enumerable.Range(0, 200).Select(i => ($"p{i}", picture)),
            Manifest(string.Concat(Enumerable.Range(0, 200).Select(i => Entry($"p{i}", 64, "Blowfish CFB", 8, keys))))]);
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(file, new() { Password = "any", PictureData = true }));
        Assert.True(clock.Elapsed < Patience.Seconds(20), clock.Elapsed.ToString());
    }
}
