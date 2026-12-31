using System.Diagnostics;
using System.Text;
using Skan.Tests.Envelopes;
using Skan.Tests.Office;

namespace Skan.Tests.Web;

/// <summary>Files of XML that people get and have to read: invoices, ledgers, letters of offices.</summary>
public class XmlFileTests
{
    private static Document Read(string xml) => Strict.Read(Encoding.UTF8.GetBytes(xml), new() { FileName = "a.xml" });
    private static string Lines(string xml) => string.Join('|', Read(xml).Blocks.Select(b => b switch { Heading h => $"#{h.Text}", TextBlock t => t.Text, Table t => $"[{string.Join(' ', t.Cells.Select(c => $"{c.Row},{c.Column}={c.Text}"))}]", _ => "?" }));

    [Fact]
    public void An_invoice()
    {
        var document = Read("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Faktura xmlns="http://example.org/faktura/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:schemaLocation="a b">
              <Naglowek><KodFormularza kodSystemowy="FA (3)">FA</KodFormularza><Data>2026-02-01</Data></Naglowek>
              <Podmiot1>
                <DaneIdentyfikacyjne><NIP>1111111111</NIP><Nazwa>Zielony  Ogród
                    sp. z o.o.</Nazwa></DaneIdentyfikacyjne>
                <Adres><KodKraju>PL</KodKraju></Adres>
              </Podmiot1>
              <Fa>
                <P_2>7/2026</P_2><P_15>2460.00</P_15>
                <FaWiersz><NrWiersza>1</NrWiersza><P_7>Projekt ogrodu</P_7><P_11>2000.00</P_11></FaWiersz>
                <FaWiersz><NrWiersza>2</NrWiersza><P_7>Dojazd</P_7><P_11>0.00</P_11><Uwaga>gratis</Uwaga></FaWiersz>
                <P_16>2</P_16>
              </Fa>
            </Faktura>
            """);
        Assert.Equal(DocumentFormat.Xml, document.Format);
        Assert.Empty(document.Warnings);
        Assert.Equal("""
            # Faktura

            - Naglowek/KodFormularza: FA (kodSystemowy: FA (3))
            - Naglowek/Data: 2026-02-01
            - Podmiot1/DaneIdentyfikacyjne/NIP: 1111111111
            - Podmiot1/DaneIdentyfikacyjne/Nazwa: Zielony Ogród\
            sp. z o.o.
            - Podmiot1/Adres/KodKraju: PL

            ## Fa

            - P_2: 7/2026
            - P_15: 2460.00

            ### FaWiersz

            | NrWiersza | P_7 | P_11 | Uwaga |
            |---|---|---|---|
            | 1 | Projekt ogrodu | 2000.00 |  |
            | 2 | Dojazd | 0.00 | gratis |

            ## Fa

            - P_16: 2
            """.ReplaceLineEndings("\n"), document.ToMarkdown().Trim().Replace("\\_", "_", StringComparison.Ordinal).Replace("  \n", "\\\n", StringComparison.Ordinal));
        // Numbers of a table can be counted with, and a place in the text can be shown.
        Assert.Equal(2000m, document.Blocks.OfType<Table>().Single().Records()[0].Fields[2].Value);
        Assert.Single(document.LocateNumber(2460m));
    }

    [Theory]
    [InlineData("<a><b>1</b><b>2</b></a>", "#a|b: 1|b: 2")] // values and no records
    [InlineData("<a><b x='1' y='2'/><b x='3'/></a>", "#a|#b|[0,0=@x 0,1=@y 1,0=1 1,1=2 2,0=3]")]
    [InlineData("<a><b x='1'>k</b><b x='2'>l</b></a>", "#a|#b|[0,0=@x 0,1=b 1,0=1 1,1=k 2,0=2 2,1=l]")]
    [InlineData("<a><b><c>1</c><c>2</c></b><b><c>3</c></b></a>", "#a|#b|[0,0=c 1,0=1; 2 2,0=3]")]
    [InlineData("<a><b><c><d>1</d></c></b><b><c><d>2</d><e>3</e></c></b></a>", "#a|#b|[0,0=c/d 0,1=c/e 1,0=1 2,0=2 2,1=3]")]
    [InlineData("<a><p>Some <b>bold</b> <i>words</i>, and more.</p></a>", "#a|Some bold words, and more.")]
    [InlineData("<a><c>See <see to='X'/> now.</c></a>", "#a|c: See (to: X) now.")]
    [InlineData("<a><c>As in <t2>x</t2><term>y</term><i>z</i><b>H</b><sub>2</sub><b>O</b></c></a>", "#a|c: As in x y zH2O")]
    [InlineData("<a z='1'><b/><c> </c><d>&#x141;&amp;&lt;</d></a>", "#a|z: 1|b:|c:|d: Ł&<")]
    [InlineData("<x:a xmlns:x='u'><x:b><![CDATA[1 < 2]]></x:b><!-- no --><?no no?></x:a>", "#a|b: 1 < 2")]
    [InlineData("<a>only text</a>", "a: only text")]
    public void Elements_attributes_and_text(string xml, string lines) => Assert.Equal(lines, Lines("<?xml version='1.0'?>" + xml));

    [Fact]
    public void Records_too_different_for_a_table_are_told_apart_by_number()
    {
        var long1 = string.Concat(Enumerable.Repeat("long text ", 60));
        var text = Lines($"<a><b><c>1</c><d>{long1}</d></b><b><c>2</c><d>x</d></b></a>");
        Assert.StartsWith("#a|b (1)/c: 1|b (1)/d: long text", text);
        Assert.EndsWith("|b (2)/c: 2|b (2)/d: x", text);
    }

    [Fact]
    public void Files_inside_become_attachments()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n" + new string('x', 300));
        var noise = Enumerable.Range(0, 300).Select(i => (byte)(i * 7 + i / 3 | 128)).ToArray();
        var document = Read($"""
            <?xml version="1.0"?>
            <Pismo><Tresc>Dzień dobry</Tresc>
              <Zalacznik nazwaPliku="C:\temp\decyzja.pdf" format="application/pdf"><DaneZalacznika>{Convert.ToBase64String(pdf)}</DaneZalacznika></Zalacznik>
              <Plik><Nazwa>zdjecie.dwg</Nazwa><Tresc>{Convert.ToBase64String(noise)}</Tresc></Plik>
              <Bez>{Convert.ToBase64String(pdf, Base64FormattingOptions.InsertLineBreaks)}</Bez>
              <Klucz>{Convert.ToBase64String(noise)}</Klucz>
              <Skrot>2jmj7l5rSw0yVb/vlWAYkK/YBwk=</Skrot>
            </Pismo>
            """);
        Assert.Equal(["decyzja.pdf", "zdjecie.dwg", "Bez-3.pdf"], document.Attachments.Select(a => a.Name));
        Assert.Equal(pdf, document.Attachments[0].Data.ToArray());
        Assert.Equal(noise, document.Attachments[1].Data.ToArray());
        var text = document.ToText();
        Assert.Contains("DaneZalacznika: [decyzja.pdf]", text);
        Assert.Contains("Klucz: [300 bytes]", text);
        Assert.Contains("2jmj7l5rSw0yVb/vlWAYkK/YBwk=", text);
        Assert.Contains("Base64", Assert.Single(document.Warnings).Message);
    }

    [Fact]
    public void Of_several_files_side_by_side_each_has_its_own_name()
    {
        string Data(char c) => Convert.ToBase64String(Encoding.ASCII.GetBytes("%PDF-1.4\n" + new string(c, 300)));
        var before = Read($"<?xml version='1.0'?><a><n>a.pdf</n><d>{Data('a')}</d><n>b.pdf</n><d>{Data('b')}</d></a>");
        var behind = Read($"<?xml version='1.0'?><a><d>{Data('a')}</d><n>a.pdf</n><d>{Data('b')}</d><n>b.pdf</n></a>");
        foreach (var document in new[] { before, behind })
            Assert.Equal(["a.pdf a", "b.pdf b"], document.Attachments.Select(a => $"{a.Name} {(char)a.Data.Span[^1]}"));
    }

    [Fact]
    public void A_signature_is_told_apart_from_the_text()
    {
        var document = Read("<?xml version='1.0'?><a><b>1</b><ds:Signature xmlns:ds='http://www.w3.org/2000/09/xmldsig#'><ds:SignedInfo><ds:X>abc</ds:X></ds:SignedInfo></ds:Signature><c>2</c></a>");
        Assert.Equal("a\nb: 1\nc: 2", document.ToText().Trim().Replace("\n\n", "\n", StringComparison.Ordinal).Replace("• ", "", StringComparison.Ordinal));
        Assert.Empty(document.Warnings);
        Assert.Equal(new(SignatureKind.Xml), Assert.Single(document.Signatures)); // it names nobody
        Assert.Empty(Read("<?xml version='1.0'?><a><Signature>Anna</Signature></a>").Signatures);
    }

    [Fact]
    public void A_signature_says_who_and_when()
    {
        using var office = SignedFiles.Authority();
        var signer = SignedFiles.Issued(office, "CN=Ewa Klonowa, O=Urząd Miasta", 3);
        var document = Read($"<Pismo><Tresc>Decyzja</Tresc>{SignedFiles.Signature(signer, more: $"<ds:X509Certificate>{Convert.ToBase64String(office.RawData)}</ds:X509Certificate>")}</Pismo>");
        Assert.Equal("#Pismo|Tresc: Decyzja", Lines($"<Pismo><Tresc>Decyzja</Tresc>{SignedFiles.Signature(signer)}</Pismo>"));
        Assert.Equal(new(SignatureKind.Xml) { ClaimedSigner = "Ewa Klonowa", ClaimedOrganization = "Urząd Miasta", ClaimedIssuer = "Centrum Zaufania Dąb", ClaimedDate = new DateTimeOffset(2026, 5, 4, 12, 20, 30, TimeSpan.FromHours(2)) }, Assert.Single(document.Signatures));
    }

    [Fact]
    public void Somebody_may_sign_the_signature_of_another()
    {
        var second = SignedFiles.Signature(SignedFiles.Person("CN=Jan Dębowy"), time: "2026-05-05");
        var first = SignedFiles.Signature(SignedFiles.Person(), objects: $"<ds:Object><xades:CounterSignature xmlns:xades='http://uri.etsi.org/01903/v1.3.2#'>{second}</xades:CounterSignature></ds:Object>");
        var document = Read($"<a><b>1</b>{first}</a>");
        Assert.Equal(["Anna Żółć 4", "Jan Dębowy 5"], document.Signatures.Select(s => $"{s.ClaimedSigner} {s.ClaimedDate!.Value.Day}"));
        Assert.Equal("a\nb: 1", document.ToText().Trim().Replace("\n\n", "\n", StringComparison.Ordinal).Replace("• ", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<ds:Object Id='O'><Pismo xmlns='u'><Tresc>Decyzja</Tresc><Data>2026</Data></Pismo></ds:Object>", "#Pismo|Tresc: Decyzja|Data: 2026")]
    [InlineData("<ds:Object><a>1</a></ds:Object><ds:Object><b>2</b><c><d>3</d></c></ds:Object>", "#Signature|a: 1|b: 2|c/d: 3")]
    [InlineData("<ds:Object>Some words</ds:Object>", "Object: Some words")]
    [InlineData("<ds:Object><Pismo><a>1</a><ds:Signature><ds:Object><b>2</b></ds:Object></ds:Signature><c>3</c></Pismo></ds:Object>", "#Pismo|a: 1|b: 2|c: 3")]
    [InlineData("<ds:Object><ds:Manifest><ds:Reference URI='x'/></ds:Manifest></ds:Object>", "")]
    public void What_was_signed_inside_of_the_signature_is_read(string objects, string lines)
    {
        var xml = SignedFiles.Signature(SignedFiles.Person(), objects: objects);
        Assert.Equal(lines, Lines(xml));
        Assert.Equal("Anna Żółć", Read(xml).Signatures[0].ClaimedSigner);
        Assert.Equal(lines.Length == 0 ? 1 : 0, Read(xml).Warnings.Count);
    }

    [Fact]
    public void A_document_in_Base64_inside_of_the_signature_becomes_an_attachment()
    {
        var pdf = SignedFiles.Page("Umowa");
        var document = Read(SignedFiles.Signature(SignedFiles.Person(), objects: $"<ds:Object Encoding='http://www.w3.org/2000/09/xmldsig#base64'>{Convert.ToBase64String(pdf, Base64FormattingOptions.InsertLineBreaks)}</ds:Object>"));
        Assert.Equal(("Object-1.pdf", pdf.Length), (Assert.Single(document.Attachments).Name, document.Attachments[0].Data.Length));
    }

    [Fact]
    public void What_was_read_before_the_damage_stays()
    {
        var document = Read("<?xml version='1.0'?><a><b>1</b><c>2</d></a>");
        Assert.Contains("b: 1", document.ToText());
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.Damaged);
    }

    [Theory]
    [InlineData("<?xml version='1.0'?><a/>", "x.bin", DocumentFormat.Xml)]
    [InlineData("<!-- c -->\n<b2 xmlns='u'/>", "", DocumentFormat.Xml)]
    [InlineData("<a>1</a>", "x.xml", DocumentFormat.Xml)]
    [InlineData("<?xml version='1.0'?><!DOCTYPE html><html xmlns='http://www.w3.org/1999/xhtml'><p>x</p></html>", "x.xml", DocumentFormat.Html)]
    [InlineData("x < y", "x.xml", DocumentFormat.Text)]
    [InlineData("<unknown>word", "", DocumentFormat.Text)]
    public void What_is_XML(string text, string name, DocumentFormat format) => Assert.Equal(format, Strict.Read(Encoding.UTF8.GetBytes(text), new() { FileName = name }).Format);

    [Theory]
    [InlineData("files")]
    [InlineData("deep")]
    [InlineData("records")]
    [InlineData("columns")]
    [InlineData("names")]
    [InlineData("mixed")]
    [InlineData("alternating")]
    [InlineData("entities")]
    [InlineData("nested groups")]
    public void A_file_made_to_do_harm_does_none(string kind)
    {
        static string Many(int n, Func<int, string> one) { var to = new StringBuilder(); for (var i = 0; i < n; i++) to.Append(one(i)); return to.ToString(); }
        var data = Encoding.UTF8.GetBytes("<?xml version='1.0'?>" + kind switch
        {
            "files" => $"<a>{Many(60_000, _ => $"<p>{new string('Q', 64)}</p>")}</a>",
            "deep" => Many(100_000, _ => "<a>") + "x" + Many(100_000, _ => "</a>"),
            "records" => $"<a>{Many(100_000, i => $"<b><c>{i}</c></b>")}<b>text<c/></b></a>",
            "columns" => $"<a>{Many(3_000, i => $"<b><c{i}>1</c{i}></b>")}</a>",
            "names" => $"<{new string('n', 50_000)}>{Many(100, _ => $"<{new string('m', 5_000)}><x>1</x><x>2</x></{new string('m', 5_000)}>")}</{new string('n', 50_000)}>",
            "mixed" => $"<a>w{Many(200_000, _ => "<b>x</b> ")}</a>",
            "alternating" => $"<a>{Many(80_000, _ => "<b>1</b><c><d>2</d></c>")}</a>",
            "entities" => "<!DOCTYPE a [<!ENTITY x \"" + new string('y', 1_000) + "\"><!ENTITY z \"" + Many(1_000, _ => "&x;") + "\">]><a>" + Many(1_000, _ => "&z;") + "</a>",
            _ => $"<a>{Many(150, _ => "<b><c>1</c>")}{Many(20_000, _ => "<d><e><f>1</f></e></d><g/>")}{Many(150, _ => "</b>")}</a>",
        });
        var clock = Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = Document.Read(data, new() { FileName = "a.xml" });
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1L << 30);
        if (result is ReadResult.Done { Document: var document }) document.ToMarkdown();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
    }
}
