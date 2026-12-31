using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Skan.Extensions.AI;
using Skan.Tests.Office;
using static Skan.Tests.Envelopes.SignedFiles;

namespace Skan.Tests.Envelopes;

/// <summary>Files that hold a document and its signature: CMS and ASiC. What is inside comes out, and what the signature says is told as a claim.</summary>
public class SignedFileTests
{
    private static readonly byte[] Contract = Page("Umowa najmu lokalu");

    private static Document Open(byte[] data, string name = "umowa.pdf.p7m") => Strict.Read(data, new() { FileName = name });

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)]
    public void A_signed_file_gives_the_file_inside(bool byKey, bool isText)
    {
        var data = Cms(Contract, true, [Person()], byKey);
        var document = Open(isText ? Encoding.ASCII.GetBytes(Pem(data)) : data);
        Assert.Equal(DocumentFormat.Signed, document.Format);
        Assert.Empty(document.Warnings);
        Assert.Empty(document.Blocks);
        var inside = Assert.Single(document.Attachments);
        Assert.Equal("umowa.pdf", inside.Name);
        Assert.Equal(Contract, inside.Data.ToArray());
        Assert.Equal("Umowa najmu lokalu", Assert.IsType<ReadResult.Done>(inside.Read()).Document.ToText().Trim());
        var claim = Assert.Single(document.Signatures);
        Assert.Equal(new(SignatureKind.Cms) { ClaimedSigner = "Anna Żółć", ClaimedOrganization = "Zielony Ogród sp. z o.o.", ClaimedIssuer = "Anna Żółć", ClaimedDate = Day, Coverage = SignatureCoverage.WholeFile }, claim);
    }

    [Fact]
    public void It_is_known_by_its_bytes_and_not_by_its_name()
    {
        var data = Cms(Contract, true, [Person()]);
        Assert.Equal(DocumentFormat.Signed, Document.DetectFormat(data));
        Assert.Equal(DocumentFormat.Signed, Document.DetectFormat(Encoding.ASCII.GetBytes(Convert.ToBase64String(data)), "x.txt"));
        Assert.Null(Document.DetectFormat(Person().RawData));
        Assert.Equal(DocumentFormat.Text, Document.DetectFormat("MIIB is how such files begin in Base64."u8.ToArray()));
        Assert.Equal(ReadRejection.FormatNotAllowed, Strict.Refusal(data, limits: new() { Formats = new HashSet<DocumentFormat> { DocumentFormat.Pdf } }));
    }

    [Theory]
    [InlineData("umowa.pdf.p7m", "umowa.pdf")]
    [InlineData("umowa.pdf.p7m.p7m", "umowa.pdf.p7m")]
    [InlineData("C:\\pisma\\umowa.p7m", "umowa.pdf")]
    [InlineData(null, "document.pdf")]
    [InlineData(".p7m", "document.pdf")]
    public void What_is_inside_has_a_name(string? outer, string inner) => Assert.Equal(inner, Strict.Read(Cms(Contract, true, [Person()]), new() { FileName = outer }).Attachments[0].Name);

    [Fact]
    public void A_file_written_piece_by_piece_is_put_together()
    {
        // As openssl does with -stream: nothing says how long it is, and the content comes in pieces, here one in another.
        byte[] identifier = [0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07];
        byte[] data = [0x30, 0x80, .. identifier, 2, 0xA0, 0x80, 0x30, 0x80, 2, 1, 1, 0x31, 0, 0x30, 0x80, .. identifier, 1, 0xA0, 0x80, 0x24, 0x80, 4, 3, .. "Umo"u8, 0x24, 0x80, 4, 1, .. "w"u8, 0, 0, 4, 0, 4, 1, .. "a"u8, 0, 0, 0, 0, 0, 0, 0x31, 0, 0, 0, 0, 0, 0, 0];
        Assert.Equal("Umowa", Encoding.UTF8.GetString(Open(data, "a.txt.p7m").Attachments[0].Data.Span));
    }

    [Fact]
    public void The_signer_is_found_among_all_the_certificates()
    {
        using var office = Authority();
        var (first, second) = (Issued(office, "CN=Jan Dębowy", 1), Issued(office, "SN=Klonowa, G=Ewa", 2));
        var claims = Open(Cms(Contract, true, [first, second], others: [office])).Signatures;
        Assert.Equal(["Ewa Klonowa", "Jan Dębowy"], claims.Select(c => c.ClaimedSigner!).Order(StringComparer.Ordinal)); // DER sorts them by their bytes
        Assert.All(claims, c => Assert.Equal("Centrum Zaufania Dąb", c.ClaimedIssuer));
    }

    [Fact]
    public void Nobody_is_named_when_the_certificate_is_not_clear()
    {
        using var office = Authority(); // its certificate gives no number of its key
        var good = Cms(Contract, true, [Person()], byKey: true, others: [office]);
        Assert.Equal("Anna Żółć", Open(good).Signatures[0].ClaimedSigner);
        // The number of the key that signed is taken out, and must not match the certificate that has none.
        var none = HostileEnvelopeTests.Message([4, 0], office.RawData, HostileEnvelopeTests.Signer([0x80, 0], []));
        Assert.Null(Open(none).Signatures[0].ClaimedSigner);
        // Two certificates of different people under one number of one office.
        var twice = Cms(Contract, true, [Issued(office, "CN=Jan Dębowy", 1)], others: [Issued(office, "CN=Ewa Klonowa", 1)]);
        Assert.Equal((null, "Centrum Zaufania Dąb"), (Open(twice).Signatures[0].ClaimedSigner, Open(twice).Signatures[0].ClaimedIssuer));
    }

    [Fact]
    public void Elements_with_odd_heads_end_where_they_say()
    {
        // An element without a kind whose length is written long, before the certificates, is no end of what holds it.
        byte[] identifier = [0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07];
        byte[] data = [0x30, 0x80, .. identifier, 2, 0xA0, 0x80, 0x30, 0x80, 2, 1, 1, 0x31, 0, 0, 0x81, 0, 0x30, 0x80, .. identifier, 1, 0xA0, 0x80, 4, 5, .. "Umowa"u8, 0, 0, 0, 0, 0x31, 0, 0, 0, 0, 0, 0, 0];
        Assert.Equal("Umowa", Encoding.UTF8.GetString(Open(data, "a.txt.p7m").Attachments[0].Data.Span));
        var context = new Skan.Reading.ReadContext(new(), new(), default);
        Assert.Null(new Skan.Envelopes.Ber(new byte[] { 0x1F, 0x81, 0x82, 0x83, 0x84, 0x85, 0x01, 0x02, 0x41, 0x42 }, context).At(0, 10));
        Assert.Equal(6, new Skan.Envelopes.Ber(new byte[] { 0x1F, 0x81, 0x02, 0x02, 0x41, 0x42 }, context).At(0, 6)?.End);
    }

    [Fact]
    public void A_signature_without_the_document_says_so()
    {
        var document = Open(Cms(Contract, false, [Person()]), "umowa.pdf.p7s");
        Assert.Empty(document.Attachments);
        Assert.Equal(SignatureCoverage.Unknown, Assert.Single(document.Signatures).Coverage);
        Assert.Contains("another file", Assert.Single(document.Warnings).Message);
    }

    [Fact]
    public void Encrypted_and_empty_ones_are_refused_with_a_sentence()
    {
        byte[] encrypted = [0x30, 0x80, 0x06, 0x09, 0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x03, 0xA0, 0x80, 0x30, 0x80, 0, 0, 0, 0, 0, 0];
        var refused = Assert.IsType<ReadResult.Rejected>(Document.Read(encrypted, new() { FileName = "a.pdf.p7m" }));
        Assert.Equal(ReadRejection.Unsupported, refused.Reason);
        Assert.Contains("encrypted", refused.Message);
        Assert.Equal(ReadRejection.Unsupported, Strict.Refusal(Cms([], false, [], others: [Person()])));
        Assert.Equal(ReadRejection.Damaged, Strict.Refusal(Cms(Contract, true, [Person()])[..500]));
    }

    // ---- ASiC ----

    private const string Type = "application/vnd.etsi.asic-e+zip";

    private static (string, string) Xades(string number, params string[] files) =>
        ($"META-INF/signatures{number}.xml", $"<asic:XAdESSignatures xmlns:asic=\"http://uri.etsi.org/02918/v1.2.1#\">{Signature(Person(), string.Concat(files.Select(f => $"<ds:Reference URI=\"{f}\"/>")))}</asic:XAdESSignatures>");

    [Fact]
    public void A_container_gives_its_files_and_who_is_said_to_have_signed_each()
    {
        var document = Strict.Read(OfficeFiles.Zip(("mimetype", Type), ("umowa.txt", "Umowa"), ("pisma/załącznik 1.txt", "Plan"), Xades("0", "umowa.txt", "pisma/za%C5%82%C4%85cznik%201.txt"), Xades("1", "umowa.txt"), ("META-INF/manifest.xml", "<m/>")));
        Assert.Equal(DocumentFormat.Signed, document.Format);
        Assert.Empty(document.Warnings);
        Assert.Equal(["umowa.txt", "załącznik 1.txt"], document.Attachments.Select(a => a.Name));
        Assert.Equal([SignatureCoverage.WholeFile, SignatureCoverage.PartOfFile], document.Signatures.Select(s => s.Coverage));
        Assert.Equal(["umowa.txt", "załącznik 1.txt"], document.Signatures[0].Files);
        Assert.All(document.Signatures, s => Assert.Equal((SignatureKind.Xml, "Anna Żółć", new DateTimeOffset(2026, 5, 4, 12, 20, 30, TimeSpan.FromHours(2))), (s.Kind, s.ClaimedSigner, s.ClaimedDate!.Value)));
    }

    [Fact]
    public void Signatures_that_are_no_XML_are_read_with_the_list_of_their_files()
    {
        var p7s = Encoding.ASCII.GetString(Encoding.ASCII.GetBytes(Pem(Cms("Umowa"u8.ToArray(), false, [Person()]))));
        const string list = "<ASiCManifest xmlns=\"http://uri.etsi.org/02918/v1.2.1#\"><SigReference URI=\"META-INF/signature001.p7s\"/><DataObjectReference URI=\"a.txt\"/><DataObjectReference URI=\"gone.txt\"/></ASiCManifest>";
        var several = Strict.Read(OfficeFiles.Zip(("mimetype", Type), ("a.txt", "Umowa"), ("b.txt", "Plan"), ("META-INF/ASiCManifest001.xml", list), ("META-INF/signature001.p7s", p7s)));
        Assert.Equal((SignatureKind.Cms, SignatureCoverage.PartOfFile, "a.txt"), several.Signatures is [var s] ? (s.Kind, s.Coverage, Assert.Single(s.Files)) : default);
        Assert.Contains("not in the container", Assert.Single(several.Warnings).Message);
        // One file needs no list, and a container is known without the part that names its type.
        var one = Strict.Read(OfficeFiles.Zip(("a.txt", "Umowa"), ("META-INF/signature.p7s", p7s)));
        Assert.Equal(SignatureCoverage.WholeFile, Assert.Single(one.Signatures).Coverage);
    }

    [Fact]
    public void A_damaged_signature_does_not_take_the_files_with_it()
    {
        var document = Strict.Read(OfficeFiles.Zip(("mimetype", Type), ("a.txt", "Umowa"), ("META-INF/signature.p7s", "?"), ("META-INF/signatures1.xml", "<a><b")));
        Assert.Single(document.Attachments);
        Assert.Empty(document.Signatures);
        Assert.Equal(WarningKind.Damaged, Assert.Single(document.Warnings).Kind);
    }

    [Fact]
    public void Two_files_of_one_name_are_told_apart()
    {
        var document = Strict.Read(OfficeFiles.Zip(("mimetype", Type), ("signed/umowa.pdf", "Umowa"), ("other/umowa.pdf", "Plan"), ("UMOWA (2).pdf", "x"), Xades("", "other/umowa.pdf")));
        Assert.Equal(3, document.Attachments.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var signed = Assert.Single(document.Attachments, a => a.Name == Assert.Single(document.Signatures).Files.Single());
        Assert.Equal("Plan", Encoding.UTF8.GetString(signed.Data.Span));
    }

    private const string Manifest = "<ASiCManifest xmlns=\"http://uri.etsi.org/02918/v1.2.1#\"><SigReference URI=\"META-INF/signature.p7s\"/><DataObjectReference URI=\"a.txt\"/></ASiCManifest>";

    [Theory]
    [InlineData("a.txt", "signature.p7s", null, null, true)]
    [InlineData("a.txt", "signature.p7s", "application/vnd.etsi.asic-s+zip", null, true)]
    [InlineData("a.txt", "signature.p7s", Type, Manifest, true)]
    [InlineData("a.txt", "signature.p7s", Type, null, false)] // this kind of container has to have a list
    [InlineData("a.txt", "signature.p7s", null, "<ASiCManifest><SigRef", false)] // the list is damaged
    [InlineData("b/a.txt", "signature.p7s", null, null, false)]
    [InlineData("a.txt", "signature-extra.p7s", null, null, false)]
    public void What_a_signature_without_a_list_covers_is_not_guessed(string file, string signature, string? type, string? list, bool isKnown)
    {
        var parts = new List<(string, string)> { (file, "Umowa"), ($"META-INF/{signature}", Pem(Cms("Umowa"u8.ToArray(), false, [Person()]))) };
        if (type is not null) parts.Insert(0, ("mimetype", type));
        if (list is not null) parts.Add(("META-INF/ASiCManifest001.xml", list));
        var document = Strict.Read(OfficeFiles.Zip([.. parts]));
        var claim = Assert.Single(document.Signatures);
        Assert.Equal((isKnown ? SignatureCoverage.WholeFile : SignatureCoverage.Unknown, isKnown ? 1 : 0), (claim.Coverage, claim.Files.Count));
        Assert.Equal(list?.Contains("SigRef\"", StringComparison.Ordinal) != false || isKnown, document.Warnings.Count == 0);
    }

    [Fact]
    public void Two_lists_for_one_signature_make_neither_true()
    {
        var p7s = Pem(Cms("Umowa"u8.ToArray(), false, [Person()]));
        var document = Strict.Read(OfficeFiles.Zip(("mimetype", Type), ("a.txt", "Umowa"), ("META-INF/ASiCManifest0.xml", Manifest), ("META-INF/ASiCManifest1.xml", Manifest.Replace("a.txt", "b.txt", StringComparison.Ordinal)), ("META-INF/signature.p7s", p7s)));
        Assert.Equal(SignatureCoverage.Unknown, Assert.Single(document.Signatures).Coverage);
        Assert.Contains("Several lists", Assert.Single(document.Warnings).Message);
    }

    [Fact]
    public void A_signature_that_holds_what_it_is_over_covers_no_file_beside_it()
    {
        var document = Strict.Read(OfficeFiles.Zip(("a.txt", "Umowa"), ("META-INF/signature.p7s", Pem(Cms("Plan"u8.ToArray(), true, [Person()])))));
        Assert.Equal(SignatureCoverage.Unknown, Assert.Single(document.Signatures).Coverage);
    }

    [Theory]
    [InlineData("<ds:Reference URI='#P'/>", "<ds:Object><ds:Manifest><ds:Reference URI='a.txt'/></ds:Manifest></ds:Object>", SignatureCoverage.Unknown)] // nobody signed that list
    [InlineData("<ds:Reference URI='a.txt#part'/>", "", SignatureCoverage.Unknown)]
    [InlineData("<ds:Reference URI='a.txt'><ds:Transforms><ds:Transform Algorithm='http://www.w3.org/TR/1999/REC-xpath-19991116'/></ds:Transforms></ds:Reference>", "", SignatureCoverage.Unknown)] // it may be over one word
    [InlineData("<ds:Reference URI='a.txt'><ds:Transforms><ds:Transform Algorithm='http://www.w3.org/2001/10/xml-exc-c14n#'/></ds:Transforms></ds:Reference>", "", SignatureCoverage.WholeFile)]
    public void Only_what_was_signed_counts_as_covered(string references, string objects, SignatureCoverage coverage)
    {
        var document = Strict.Read(OfficeFiles.Zip(("mimetype", Type), ("a.txt", "Umowa"), ("META-INF/signatures.xml", Signature(Person(), references, objects))));
        Assert.Equal(coverage, Assert.Single(document.Signatures).Coverage);
    }

    [Theory]
    [InlineData("-----BEGIN ")]
    [InlineData("-----BEGIN CMS")]
    [InlineData("-----BEGIN PKCS7\nMIIB")]
    public void A_first_line_without_an_end_is_damage(string text)
    {
        var document = Strict.Read(OfficeFiles.Zip(("a.txt", "Umowa"), ("META-INF/signature.p7s", text)));
        Assert.Empty(document.Signatures);
        Assert.Contains("could not be read", Assert.Single(document.Warnings).Message);
    }

    // ---- mail ----

    private const string Head = "From: Jan Nowak <jan@example.com>\r\nTo: a@example.com\r\nSubject: Oferta\r\nDate: Mon, 4 May 2026 12:00:00 +0200\r\nMIME-Version: 1.0\r\n";
    private const string Body = "Content-Type: text/plain; charset=utf-8\r\n\r\nCena wynosi 5 zł.\r\n";

    [Fact]
    public void A_mail_packed_in_its_signature_is_read_like_any_other()
    {
        var mail = Strict.Read(Encoding.UTF8.GetBytes(Head + "Content-Type: application/pkcs7-mime; smime-type=signed-data; name=smime.p7m\r\nContent-Transfer-Encoding: base64\r\n\r\n" + Convert.ToBase64String(Cms(Encoding.UTF8.GetBytes(Body), true, [Person()]), Base64FormattingOptions.InsertLineBreaks)));
        Assert.Equal("Cena wynosi 5 zł.", mail.ToText().Trim());
        Assert.Empty(mail.Warnings);
        Assert.Empty(mail.Attachments);
        Assert.Equal(("Anna Żółć", SignatureCoverage.PartOfFile), mail.Signatures is [var s] ? (s.ClaimedSigner, s.Coverage) : default);
        // The same saved without the mail around it.
        Assert.Equal("Cena wynosi 5 zł.", Assert.IsType<ReadResult.Done>(Open(Cms(Encoding.UTF8.GetBytes(Body), true, [Person()]), "smime.p7m").Attachments[0].Read()).Document.ToText().Trim());
    }

    [Fact]
    public void A_mail_with_its_signature_beside_it_stays_as_it_was()
    {
        var mail = Strict.Read(Encoding.UTF8.GetBytes(Head + "Content-Type: multipart/signed; boundary=b; protocol=\"application/pkcs7-signature\"\r\n\r\n--b\r\n" + Body + "--b\r\nContent-Type: application/pkcs7-signature; name=smime.p7s\r\nContent-Transfer-Encoding: base64\r\n\r\n"
            + Convert.ToBase64String(Cms(Encoding.UTF8.GetBytes(Body), false, [Person()])) + "\r\n--b--\r\n"));
        Assert.Equal("Cena wynosi 5 zł.", mail.ToText().Trim());
        Assert.Equal("smime.p7s", Assert.Single(mail.Attachments).Name);
        Assert.Equal("Anna Żółć", Assert.Single(mail.Signatures).ClaimedSigner);
    }

    [Fact]
    public void A_signed_document_attached_to_a_mail_stays_an_attachment()
    {
        var mail = Strict.Read(Encoding.UTF8.GetBytes(Head + "Content-Type: multipart/mixed; boundary=b\r\n\r\n--b\r\n" + Body + "--b\r\nContent-Type: application/pkcs7-mime; name=umowa.pdf.p7m\r\nContent-Transfer-Encoding: base64\r\n\r\n" + Convert.ToBase64String(Cms(Contract, true, [Person()])) + "\r\n--b--\r\n"));
        Assert.Empty(mail.Signatures);
        Assert.Empty(mail.Warnings);
        var inside = Assert.IsType<ReadResult.Done>(Assert.Single(mail.Attachments).Read()).Document;
        Assert.Equal(("umowa.pdf", "Anna Żółć"), (inside.Attachments[0].Name, inside.Signatures[0].ClaimedSigner));
    }

    // ---- what programs and models get ----

    [Fact]
    public void Claims_go_through_JSON()
    {
        var claim = new SignatureClaim(SignatureKind.Pdf) { ClaimedSigner = "Anna", ClaimedOrganization = "O", ClaimedIssuer = "I", ClaimedDate = Day, Reason = "R", Location = "L", Coverage = SignatureCoverage.EarlierVersion, Page = 2, Files = ["a", "b"] };
        var json = new Document { Format = DocumentFormat.Signed, Signatures = [claim, new(SignatureKind.Timestamp)] }.ToJson();
        Assert.Contains("""{"kind":"pdf","claimedSigner":"Anna","claimedOrganization":"O","claimedIssuer":"I","claimedDate":"2026-05-04T10:20:30+00:00","reason":"R","location":"L","coverage":"earlierVersion","page":2,"files":["a","b"]},{"kind":"timestamp"}""", json);
        Assert.Equal(json, Document.FromJson(json).ToJson());
        Assert.ThrowsAny<JsonException>(() => Document.FromJson(json.Replace("\"timestamp\"", "\"valid\"", StringComparison.Ordinal)));
    }

    private static async Task<JsonElement> Info(Document document) =>
        JsonDocument.Parse(Assert.IsType<string>(await DocumentTools.For(document).Single(t => t.Name == "document_info").InvokeAsync(new(), TestContext.Current.CancellationToken))).RootElement;

    [Fact]
    public async Task A_model_is_told_that_nobody_checked()
    {
        var info = await Info(Strict.Read(Sign(Page("Umowa"), Person())));
        var signatures = info.GetProperty("signatures");
        Assert.Contains("not checked", signatures.GetProperty("note").GetString());
        var claim = signatures.GetProperty("claims")[0];
        Assert.Equal(("Anna Żółć", "the whole file"), (claim.GetProperty("claimedSigner").GetString(), claim.GetProperty("madeOver").GetString()));
        Assert.Empty(info.GetProperty("warnings").EnumerateArray());
        Assert.False((await Info(Strict.Read(Page("Umowa")))).TryGetProperty("signatures", out _));
    }

    [Fact]
    public async Task A_model_is_told_when_something_came_after_the_signature()
    {
        var once = Sign(Page("Umowa"), Person());
        async Task<string[]> Notes(Document document) => [.. (await Info(document)).GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).Where(w => w.Contains("sign", StringComparison.Ordinal))];
        Assert.Contains("added to the file after", Assert.Single(await Notes(Strict.Read([.. once, .. "% more\n"u8]))));
        Assert.Empty(await Notes(Strict.Read(Sign(once, Person())))); // a second signature is not a change
        var container = Strict.Read(OfficeFiles.Zip(("mimetype", Type), ("a.txt", "A"), ("b.txt", "B"), Xades("", "a.txt")));
        Assert.Contains("added after it was signed", Assert.Single(await Notes(container)));
    }
}
