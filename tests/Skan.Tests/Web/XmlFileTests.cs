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
    [InlineData("<a><c>Note<net>100</net><vat>23</vat></c></a>", "#a|c: Note 100 23")]
    [InlineData("<a><c>w<b>or</b>d<br/>next</c></a>", "#a|c: word next")]
    [InlineData("<a>Draft<s><n>Acme</n><k>1</k></s><r><n>Beta</n><k>2</k></r></a>", "#a|Draft|s/n: Acme|s/k: 1|r/n: Beta|r/k: 2")] // a stray word does not turn records into a paragraph
    [InlineData("<a><b><p>100.00</p><p/></b><b><p>200.00</p></b></a>", "#a|#b|[0,0=p 1,0=100.00 2,0=200.00]")]
    [InlineData("<a><b><n>x</n></b><b/><b><n>y</n></b></a>", "#a|#b|[0,0=n 1,0=x 3,0=y]")]
    [InlineData("<a><b c='1'>10</b><b c='2'><b>20</b></b></a>", "#a|b: 10 (c: 1)|b (2): (c: 2)|b (2)/b: 20")] // no two columns of one name
    // Nobody could tell which rate belongs to which amount.
    [InlineData("<a><b><n>1</n><t>0</t><t r='23'>230</t></b><b><n>2</n><t r='8'>16</t><t>0</t></b></a>", "#a|#b (1)|n: 1|#t|[0,0=t 0,1=@r 1,0=0 2,0=230 2,1=23]|#b (2)|n: 2|#t|[0,0=@r 0,1=t 1,0=8 1,1=16 2,1=0]")]
    [InlineData("<a z='1'><b/><c> </c><d>&#x141;&amp;&lt;</d></a>", "#a|z: 1|b:|c:|d: Ł&<")]
    [InlineData("<x:a xmlns:x='u'><x:b><![CDATA[1 < 2]]></x:b><!-- no --><?no no?></x:a>", "#a|b: 1 < 2")]
    [InlineData("<a>only text</a>", "a: only text")]
    [InlineData("<a><p>Read <a><b>Part 1</b> <i>Overview</i></a> now.</p></a>", "#a|Read Part 1 Overview now.")] // a link with two words that look different is part of its sentence
    [InlineData("<a><note>Urgent<party><name>Acme</name><city>Warsaw</city></party></note></a>", "#a|note: Urgent|note/party/name: Acme|note/party/city: Warsaw")]
    // A word in front of everything, and one element around it all.
    [InlineData("<a>Secret<b><list><it><n>A</n><p>1</p></it><it><n>B</n><p>2</p></it></list></b></a>", "#a|Secret|#b|#list|#it|[0,0=n 0,1=p 1,0=A 1,1=1 2,0=B 2,1=2]")]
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
    public void A_name_belongs_to_one_file_and_only_to_one_that_can_have_it()
    {
        var pdf = Convert.ToBase64String(Encoding.ASCII.GetBytes("%PDF-1.4\n" + new string('x', 300)));
        var key = Convert.ToBase64String([.. Enumerable.Range(0, 300).Select(i => (byte)(i * 7 | 128))]);
        var titled = Read($"<?xml version='1.0'?><a><t>Title</t><d>{pdf}</d><n>first.pdf</n><d>{pdf}</d><n>second.pdf</n></a>");
        Assert.Equal(["first.pdf", "second.pdf"], titled.Attachments.Select(a => a.Name));
        var signed = Read($"<?xml version='1.0'?><a><n>decision.pdf</n><SignatureValue>{key}</SignatureValue><c>{pdf}</c></a>");
        Assert.Equal("decision.pdf", Assert.Single(signed.Attachments).Name);
        Assert.Contains("SignatureValue: [300 bytes]", signed.ToText());
        Assert.Contains("c: [decision.pdf]", signed.ToText());
    }

    [Fact]
    public void A_name_is_not_lost_to_what_is_no_file_or_a_file_of_another_kind()
    {
        var text = Convert.ToBase64String(Encoding.ASCII.GetBytes("This is a text attachment with letters only. " + new string('x', 200)));
        var sum = Convert.ToBase64String([.. Enumerable.Range(0, 64).Select(i => (byte)(i * 7 | 128))]);
        var summed = Read($"<?xml version='1.0'?><a><n>notes.csv</n><sha512>{sum}</sha512><c>{text}</c></a>");
        Assert.Equal("notes.csv", Assert.Single(summed.Attachments).Name);
        Assert.Contains($"sha512: {sum}", summed.ToText());
        var picture = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, .. new byte[300]]);
        var pdf = Convert.ToBase64String(Encoding.ASCII.GetBytes("%PDF-1.4\n" + new string('x', 300)));
        var shown = Read($"<?xml version='1.0'?><a><n>invoice.pdf</n><preview>{picture}</preview><c>{pdf}</c></a>");
        Assert.Equal(["preview-1.png", "invoice.pdf"], shown.Attachments.Select(a => a.Name));
    }

    [Fact]
    public void A_long_text_full_of_signs_is_no_element_with_too_many_attributes()
    {
        var document = Strict.Read(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes($"<?xml version='1.0' encoding='utf-16'?><a><b>{new string('н', 300_000)}</b><c>{new string('=', 300_000)}</c></a>")).ToArray(), new() { FileName = "a.xml" });
        Assert.Equal(300_000, document.Blocks.OfType<ListItem>().First().Text.Count(c => c == 'н'));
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

    private static string Entry(System.Security.Cryptography.X509Certificates.X509Certificate2 one, string prefix = "ds:") => $"<{prefix}X509Certificate>{Convert.ToBase64String(one.RawData)}</{prefix}X509Certificate>";

    [Fact]
    public void An_office_or_somebody_else_is_never_named_as_the_signer()
    {
        using var office = SignedFiles.Authority();
        using var other = SignedFiles.Authority();
        var (signer, third) = (SignedFiles.Issued(office, "CN=Ewa Klonowa", 3), SignedFiles.Issued(other, "CN=Jan Dębowy", 4));
        string? Name(string info, string objects = "") => Read($"<a xmlns:ds='http://www.w3.org/2000/09/xmldsig#'><ds:Signature><ds:SignedInfo/>{info}{objects}</ds:Signature></a>").Signatures.Single().ClaimedSigner;
        string Info(params string[] all) => $"<ds:KeyInfo><ds:X509Data>{string.Concat(all)}</ds:X509Data></ds:KeyInfo>";
        Assert.Equal("Ewa Klonowa", Name(Info(Entry(other), Entry(office), Entry(signer))));
        Assert.Equal("Ewa Klonowa", Name(Info(Entry(signer), Entry(signer)))); // twice the same
        Assert.Null(Name(Info(Entry(office)))); // the one of the signer was left out
        Assert.Null(Name(Info(Entry(signer), Entry(third)))); // one of two, and nothing says which
        Assert.Null(Name(Info("<ds:X509Certificate>AAAA</ds:X509Certificate>", Entry(third))));
        Assert.Null(Name("", $"<ds:Object><ds:X509Certificate/>{Entry(third)}</ds:Object>"));
        Assert.Null(Name(Info($"<x xmlns='u'>{Entry(third, "")}</x>")));
        Assert.Equal("Ewa Klonowa", Name(Info(Entry(signer)), $"<ds:Object><ds:KeyInfo>{Entry(third)}</ds:KeyInfo></ds:Object>"));
    }

    [Fact]
    public void Only_the_signature_itself_says_when_it_was_made()
    {
        const string fake = "<ds:Object><note xmlns='http://uri.etsi.org/01903/v1.3.2#'><SigningTime/>2000-01-01T00:00:00Z<SigningTime>2001-01-01T00:00:00Z</SigningTime></note></ds:Object>";
        Assert.Equal(2026, Read($"<a>{SignedFiles.Signature(SignedFiles.Person(), objects: fake)}</a>").Signatures.Single().ClaimedDate?.Year);
        Assert.Null(Read($"<a>{SignedFiles.Signature(SignedFiles.Person(), objects: fake, time: null)}</a>").Signatures.Single().ClaimedDate);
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
    [InlineData("long name of the parent")]
    [InlineData("many attributes of the parent")]
    [InlineData("levels")]
    [InlineData("one long attribute")]
    public void A_file_made_to_do_harm_does_none(string kind)
    {
        static string Many(int n, Func<int, string> one) { var to = new StringBuilder(); for (var i = 0; i < n; i++) to.Append(one(i)); return to.ToString(); }
        var data = Encoding.UTF8.GetBytes("<?xml version='1.0'?>" + kind switch
        {
            "files" => $"<a>{Many(60_000, _ => $"<p>{new string('Q', 64)}</p>")}</a>",
            "deep" => Many(100_000, _ => "<a>") + "x" + Many(100_000, _ => "</a>"),
            "records" => $"<a>{Many(100_000, i => $"<b><c>{i}</c></b>")}<b>text<c/></b></a>",
            "columns" => $"<a>{Many(3_000, i => $"<b><c{i}>1</c{i}></b>")}</a>",
            "long name of the parent" => $"<a n=' /{new string('x', 1_000_000)}... '>{Many(30_000, _ => $"<f>{new string('Q', 64)}</f>")}</a>",
            "many attributes of the parent" => $"<a {Many(20_000, i => $"n{i}='x' ")}>{Many(30_000, _ => $"<f>{new string('Q', 64)}</f>")}</a>",
            "levels" => Many(2_000_000, _ => "<a>"),
            "one long attribute" => $"<a b='{new string('x', 60_000_000)}'/>",
            "names" => $"<{new string('n', 50_000)}>{Many(100, _ => $"<{new string('m', 5_000)}><x>1</x><x>2</x></{new string('m', 5_000)}>")}</{new string('n', 50_000)}>",
            "mixed" => $"<a>w{Many(200_000, _ => "<b>x</b> ")}</a>",
            "alternating" => $"<a>{Many(80_000, _ => "<b>1</b><c><d>2</d></c>")}</a>",
            "entities" => "<!DOCTYPE a [<!ENTITY x \"" + new string('y', 1_000) + "\"><!ENTITY z \"" + Many(1_000, _ => "&x;") + "\">]><a>" + Many(1_000, _ => "&z;") + "</a>",
            _ => $"<a>{Many(150, _ => "<b><c>1</c>")}{Many(20_000, _ => "<d><e><f>1</f></e></d><g/>")}{Many(150, _ => "</b>")}</a>",
        });
        var clock = Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = Document.Read(data, new() { FileName = "a.xml" });
        Assert.True(clock.Elapsed < Patience.Seconds(8), $"{clock.Elapsed}");
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1L << 30);
        if (result is ReadResult.Done { Document: var document }) document.ToMarkdown();
        Assert.True(clock.Elapsed < Patience.Seconds(16), $"{clock.Elapsed}");
    }
}
