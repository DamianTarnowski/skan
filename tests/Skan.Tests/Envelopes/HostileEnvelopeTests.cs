using System.Diagnostics;
using System.Text;
using Skan.Tests.Office;
using Skan.Tests.Pdf;
using static Skan.Tests.Envelopes.SignedFiles;

namespace Skan.Tests.Envelopes;

/// <summary>Signed files made to keep a reader busy for ever, to fill its memory or its stack.</summary>
public class HostileEnvelopeTests(ITestOutputHelper log)
{
    private static readonly byte[] SignedData = [0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x02];
    private static readonly byte[] Data = [0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x01];

    private static byte[] Tlv(byte tag, params byte[][] parts)
    {
        var length = parts.Sum(p => p.Length);
        return [tag, 0x84, (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length, .. parts.SelectMany(p => p)];
    }

    private static byte[] Times(int count, params byte[] one)
    {
        var to = new byte[count * one.Length];
        for (var i = 0; i < count; i++) one.CopyTo(to, i * one.Length);
        return to;
    }

    /// <summary>A message whose content, certificates and signers are given as they are.</summary>
    internal static byte[] Message(byte[] content, byte[] certificates, byte[] signers) =>
        Tlv(0x30, SignedData, Tlv(0xA0, Tlv(0x30, [2, 1, 1], Tlv(0x31), Tlv(0x30, Data, Tlv(0xA0, content)), Tlv(0xA0, certificates), Tlv(0x31, signers))));

    private static readonly byte[] Attribute = Tlv(0x30, [0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x09, 0x05], Tlv(0x31));

    internal static byte[] Signer(byte[] who, byte[] attributes) => Tlv(0x30, [2, 1, 1], who, Tlv(0x30), Tlv(0xA0, attributes), Tlv(0x30), [4, 0]);

    private static byte[] Chain(int depth)
    {
        var data = "x"u8.ToArray();
        for (var i = 0; i < depth; i++) data = Message(Tlv(4, data), [], []);
        return data;
    }

    private static byte[] Asic(params (string, string)[] parts) => OfficeFiles.Zip([("mimetype", "application/vnd.etsi.asic-e+zip"), ("a.txt", "A"), .. parts]);

    private static string Repeat(int count, string one) => new StringBuilder().Insert(0, one, count).ToString();

    private const string Space = "xmlns:ds='http://www.w3.org/2000/09/xmldsig#'";

    private static readonly Dictionary<string, Func<byte[]>> Files = new()
    {
        ["sequences without a length in each other"] = () => [0x30, 0x80, .. SignedData, .. Times(1_000_000, 0x30, 0x80)],
        ["the same, closed"] = () => [0x30, 0x80, .. SignedData, 0xA0, 0x80, .. Times(1_000_000, 0x30, 0x80), .. Times(1_000_002, 0, 0)],
        ["strings in strings"] = () => [0x30, 0x80, .. SignedData, 0xA0, 0x80, 0x30, 0x80, 2, 1, 1, 0x31, 0, 0x30, 0x80, .. Data, 0xA0, 0x80, .. Times(1_000_000, 0x24, 0x80), 4, 1, 65, .. Times(1_000_006, 0, 0)],
        ["a string in a million pieces"] = () => Message(Tlv(0x24, Times(2_000_000, 4, 1, 65)), [], []),
        ["empty pieces"] = () => Message(Tlv(0x24, Times(5_000_000, 4, 0)), [], []),
        ["many certificates and many signers"] = () => Message(Tlv(4), Times(3_000, Person().RawData), Times(3_000, Signer(Tlv(0x30, Tlv(0x30), [2, 1, 9]), Attribute))),
        ["many lists of certificates and a long name of the signer"] = () => ManyCertificates(20),
        ["many files of one name"] = () => Asic([.. Enumerable.Range(0, 30_000).Select(i => ($"{i}/a", "x")), .. Enumerable.Range(2, 20_000).Select(i => ($"a ({i})", "x"))]),
        ["many lists for one signature"] = () => Asic([.. Enumerable.Range(0, 5_000).Select(i => ($"META-INF/ASiCManifest{i}.xml", "<a><SigReference URI='META-INF/signature.p7s'/><DataObjectReference URI='a'/></a>"))]),
        ["many attributes"] = () => Message(Tlv(4), [], Signer(Tlv(0x30, Tlv(0x30), [2, 1, 9]), Times(300_000, Attribute))),
        ["a certificate of names"] = () => Message(Tlv(4), Tlv(0x30, Tlv(0x30, [2, 1, 1], Tlv(0x30), Tlv(0x30), Tlv(0x30), Tlv(0x30, Tlv(0x31, Times(5_000, Tlv(0x30, [6, 3, 0x55, 4, 3], [12, 1, 65])))), Tlv(0x30))), []),
        ["long tags"] = () => [0x30, 0x80, .. SignedData, .. Times(3_000_000, 0xFF)],
        ["an envelope in an envelope"] = () => Chain(400),
        ["long Base64"] = () => Encoding.ASCII.GetBytes(Convert.ToBase64String(Message(Tlv(4, new byte[40_000_000]), [], []))),
        ["Base64 with a space after each letter"] = () => Encoding.ASCII.GetBytes(string.Join(' ', Convert.ToBase64String(Message(Tlv(4, new byte[5_000_000]), [], [])).ToCharArray())),
        ["mails in the signatures of mails"] = () =>
        {
            var mail = "Content-Type: text/plain\r\n\r\nx"u8.ToArray();
            for (var i = 0; i < 300; i++) mail = [.. "MIME-Version: 1.0\r\nContent-Type: application/pkcs7-mime; smime-type=signed-data\r\nContent-Transfer-Encoding: binary\r\n\r\n"u8, .. Message(Tlv(4, mail), [], [])];
            return mail;
        },
        ["a container of many files and signatures"] = () => Asic([.. Enumerable.Range(0, 3_000).Select(i => ($"f{i}", "x")), .. Enumerable.Range(0, 300).Select(i => ($"META-INF/signatures{i}.xml", $"<ds:Signature {Space}>{string.Concat(Enumerable.Range(0, 3_000).Select(f => $"<ds:Reference URI='f{f}'/>"))}</ds:Signature>"))]),
        ["a manifest without an end"] = () => Asic(("META-INF/ASiCManifest.xml", "<a>" + Repeat(1_000_000, "<DataObjectReference URI='x'/>"))),
        ["deep signatures in a container"] = () => Asic(("META-INF/signatures.xml", $"<ds:Signature {Space}>" + Repeat(300_000, "<a>"))),
        ["signatures in signatures"] = () => Encoding.ASCII.GetBytes($"<?xml version='1.0'?><a {Space}>" + Repeat(100_000, "<ds:Signature>")),
        ["signatures in objects of signatures"] = () => Encoding.ASCII.GetBytes($"<?xml version='1.0'?><a {Space}>" + Repeat(100_000, "<ds:Signature><ds:Object>")),
        ["many signatures"] = () => Encoding.ASCII.GetBytes($"<?xml version='1.0'?><a {Space}>" + Repeat(300_000, "<ds:Signature><ds:Object>x</ds:Object><SigningTime>2026-01-01</SigningTime></ds:Signature>") + "</a>"),
        ["a signature of a million elements"] = () => Encoding.ASCII.GetBytes($"<?xml version='1.0'?><ds:Signature {Space}>" + "<ds:KeyInfo>" + Repeat(1_000_000, "<ds:X509Certificate>AA</ds:X509Certificate>") + "</ds:KeyInfo></ds:Signature>"),
        ["a certificate of forty million letters"] = () => Encoding.ASCII.GetBytes($"<?xml version='1.0'?><ds:Signature {Space}><ds:KeyInfo><ds:X509Certificate>{new string('A', 40_000_000)}</ds:X509Certificate></ds:KeyInfo></ds:Signature>"),
        ["an object of a million elements"] = () => Encoding.ASCII.GetBytes($"<?xml version='1.0'?><ds:Signature {Space}><ds:Object>" + Repeat(1_000_000, "<b>1</b>") + "</ds:Object></ds:Signature>"),
        ["a very deep file"] = () => Encoding.ASCII.GetBytes("<?xml version='1.0'?>" + Repeat(10_000_000, "<a>")),
        ["signature fields in a ring"] = () => PdfBuilder.With(b =>
        {
            b.Page(PdfBuilder.At(72, 700, "x"));
            var field = b.Add("");
            b.Set(field, $"<</FT/Sig/V {field} 0 R/Contents<30>/Parent {field} 0 R/Kids[{Repeat(100_000, $"{field} 0 R ")}]>>");
            b.Catalogue = $"/AcroForm<</Fields[{Repeat(100_000, $"{field} 0 R ")}]>>";
        }),
        ["many signatures that leave out the same long place"] = () => PdfBuilder.With(b =>
        {
            b.Page(PdfBuilder.At(72, 700, "x"));
            b.Add($"<{new string('0', 20_000_000)}>");
            var fields = string.Concat(Enumerable.Range(0, 5_000).Select(i => $"<</FT/Sig/V<</ByteRange[0 2000 20000000 100]/Contents<3080>>>>>"));
            b.Catalogue = $"/AcroForm<</Fields[{fields}]>>";
        }),
        ["many signatures over one another's long place"] = () =>
        {
            var file = PdfBuilder.With(b =>
            {
                b.Page(PdfBuilder.At(72, 700, "x"));
                b.Add($"<</Contents<{new string('0', 20_000_000)}>>>");
                var contents = b.Add($"<{new string('0', 20_000_000)}>");
                b.Catalogue = $"/AcroForm<</Fields[{string.Concat(Enumerable.Range(0, 1_000).Select(i => $"<</FT/Sig/V<</ByteRange[0 1111111111 2222222222 100]/Contents {contents} 0 R/T({i})>>>>"))}]>>";
            });
            var from = file.AsSpan().IndexOf("/Contents<"u8) + 9;
            return Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(file).Replace("1111111111", from.ToString("D10", null), StringComparison.Ordinal).Replace("2222222222", (from + 20_000_002).ToString("D10", null), StringComparison.Ordinal));
        },
        ["a long line of fields, and widgets at its end"] = () => PdfBuilder.With(b =>
        {
            b.Page(PdfBuilder.At(72, 700, "x"));
            var field = b.Add("<</FT/Sig/V<</Contents<30>>>>>");
            for (var i = 0; i < 20_000; i++) field = b.Add($"<</Parent {field} 0 R>>");
            b.Catalogue = $"/AcroForm<</Fields[{string.Concat(Enumerable.Range(0, 100_000).Select(i => $"<</Parent {field} 0 R>>"))}]>>";
        }),
        ["many signatures with one long message"] = () => PdfBuilder.With(b =>
        {
            b.Page(PdfBuilder.At(72, 700, "x"));
            var message = b.Add($"<{Convert.ToHexString(Message(Tlv(4), [], Signer(Tlv(0x30, Tlv(0x30), [2, 1, 9]), Times(100_000, Attribute))))}>");
            b.Catalogue = $"/AcroForm<</Fields[{string.Concat(Enumerable.Range(0, 5_000).Select(i => $"<</FT/Sig/V<</Contents {message} 0 R/T({i})>>>>"))}]>>";
        }),
    };

    /// <summary>50,000 small certificates in 200 lists, and signers whose number is a million bytes long: more work than an int can count.</summary>
    private static byte[] ManyCertificates(int signers)
    {
        byte[] small = [0x30, 0x0F, 0x30, 0x0D, 2, 1, 0, 5, 0, 0x30, 0, 5, 0, 0x30, 0, 5, 0];
        var list = Tlv(0xA0, Times(250, small));
        return Tlv(0x30, SignedData, Tlv(0xA0, Tlv(0x30, [2, 1, 1], Tlv(0x31), Tlv(0x30, Data, Tlv(0xA0, Tlv(4))), Times(200, list), Tlv(0x31, Times(signers, Signer(Tlv(0x80, new byte[1_000_000]), []))))));
    }

    [Fact]
    public void Certificates_are_counted_over_all_lists_and_so_is_the_work_with_them()
    {
        Assert.IsType<ReadResult.Done>(Document.Read(ManyCertificates(1), new() { FileName = "a.p7m" }));
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(Document.Read(ManyCertificates(20), new() { FileName = "a.p7m" })).Reason);
    }

    public static TheoryData<string> Names => [.. Files.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void It_ends_soon(string name)
    {
        var data = Files[name]();
        var clock = Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = Document.Read(data, new() { FileName = "a" });
        log.WriteLine($"{clock.Elapsed.TotalSeconds:0.00} s, {(GC.GetAllocatedBytesForCurrentThread() - before) >> 20} MB, {(result is ReadResult.Rejected no ? no.Message : ((ReadResult.Done)result).Document.ToString())}");
        Assert.True(clock.Elapsed < Patience.Seconds(6), $"{clock.Elapsed}");
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 3L << 30);
    }

    [Fact]
    public void Lengths_that_lie_end_in_a_refusal_or_in_what_is_there()
    {
        var good = Cms("Umowa najmu"u8.ToArray(), true, [Person()]);
        foreach (var length in new byte[][] { [0x84, 0x7F, 0xFF, 0xFF, 0xFF], [0x88, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], [0x84, 0xFF, 0xFF, 0xFF, 0xFF], [0x7F], [0x80], [0xFF], [0x81] })
            for (var at = 1; at < 60; at++)
                Document.Read((byte[])[.. good.AsSpan(0, at), .. length, .. good.AsSpan(at + 1)], new() { FileName = "a.p7m" }); // strict, so that a mistake is thrown
    }

    [Fact]
    public void Damage_never_throws()
    {
        var files = new List<byte[]> { Cms("Umowa najmu"u8.ToArray(), true, [Person()]), Encoding.ASCII.GetBytes(Pem(Cms("Umowa"u8.ToArray(), true, [Person()], true))), Sign(SignedFiles.Page("Umowa"), Person()), Encoding.UTF8.GetBytes(Signature(Person(), objects: "<ds:Object><a>1</a></ds:Object>")) };
        // Damage to a packed part would only show that it is damaged, so here the parts are damaged before they are packed.
        for (var seed = 0; seed < 1_500; seed++)
        {
            foreach (var file in files) Document.Read(Damage.Do(file, seed), new() { FileName = "a.xml" });
            Document.Read(Asic(("META-INF/signatures.xml", Encoding.UTF8.GetString(Damage.Do(files[3], seed))), ("META-INF/signature.p7s", Encoding.UTF8.GetString(Damage.Do(files[1], seed)))));
        }
    }
}
