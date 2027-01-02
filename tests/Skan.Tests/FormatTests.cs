using System.Text;
using Skan.Tests.Mail;
using Skan.Tests.Office;

namespace Skan.Tests;

public class FormatTests
{
    [Fact]
    public void An_empty_file_is_an_answer() => Assert.Equal(ReadRejection.Empty, Assert.IsType<ReadResult.Rejected>(Document.Read(default)).Reason);

    [Theory]
    [InlineData("%PDF-1.7\n", null, DocumentFormat.Pdf)]
    [InlineData("From: a@example.com\nSubject: x\n\nhello", null, DocumentFormat.Eml)]
    [InlineData("<!DOCTYPE html><p>x", null, DocumentFormat.Html)]
    [InlineData("a;b\n1;2", "prices.csv", DocumentFormat.Csv)]
    [InlineData("just text", null, DocumentFormat.Text)]
    public void Formats_are_recognised(string start, string? name, DocumentFormat format) => Assert.Equal(format, Document.DetectFormat(Encoding.UTF8.GetBytes(start), name));

    [Fact]
    public void Bytes_that_mean_nothing_are_turned_away() =>
        Assert.All(new[] { "\u0001\u0002\u0003\0\u00FF", "<!--\0\0\u0001\u0002-->", "<!--\0\0\u0001\u0002-->text" }, bytes =>
            Assert.Equal(ReadRejection.UnknownFormat, Assert.IsType<ReadResult.Rejected>(Document.Read(Encoding.Latin1.GetBytes(bytes))).Reason));

    [Theory]
    [InlineData("ppt/presentation.xml ppt/embeddings/xl/workbook.xml word/media/a.png", DocumentFormat.Pptx)]
    [InlineData("[content_types].xml xl\\workbook.xml", DocumentFormat.Xlsx)]
    [InlineData("_rels/.rels word/document2.xml", DocumentFormat.Docx)]
    [InlineData("content.xml mimetype", DocumentFormat.Odt)]
    [InlineData("readme.txt picture.png", null)]
    public void Office_files_are_told_apart_by_the_names_of_their_parts(string parts, DocumentFormat? format)
    {
        var data = OfficeFiles.Zip([.. parts.Split(' ').Select(p => (p, p == "mimetype" ? "application/vnd.oasis.opendocument.text" : "word/ xl/ ppt/ "))]);
        Assert.Equal(format, Document.DetectFormat(data));
    }

    [Fact]
    public void An_office_file_with_a_password_is_told_from_one_that_is_not_read()
    {
        byte[] Compound(string name) => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[512], .. Encoding.Unicode.GetBytes(name + "\0")];
        Assert.Equal(ReadRejection.Password, Assert.IsType<ReadResult.Rejected>(Document.Read(Office.Locked.Agile([1], "x"))).Reason);
        Assert.Equal(ReadRejection.Unsupported, Assert.IsType<ReadResult.Rejected>(Document.Read(Compound("PowerPoint Document"))).Reason);
    }

    [Theory]
    [InlineData("PK,Name\n1,Alice", "users.csv", DocumentFormat.Csv)]
    [InlineData("PKO wrote to us", null, DocumentFormat.Text)]
    [InlineData("PK\n1", null, DocumentFormat.Text)]
    public void A_text_that_begins_like_an_archive_is_a_text(string text, string? name, DocumentFormat format) => Assert.Equal(format, Document.DetectFormat(Encoding.UTF8.GetBytes(text), name));

    private const string Pdf = "%PDF-1.4\n1 0 obj\n<</Type/Catalog/Pages 2 0 R>>\nendobj\n2 0 obj\n<</Type/Pages/Kids[3 0 R]/Count 1>>\nendobj\n3 0 obj\n<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>\nendobj\ntrailer\n<</Root 1 0 R/Size 4>>\nstartxref\n0\n%%EOF\n";
    private const string Headers = "From: a@example.com\nTo: b@example.com\nSubject: x\n";

    [Theory]
    [InlineData("A file that begins with %PDF-1.4 is a PDF.", null, DocumentFormat.Text)]
    [InlineData("%PDF- is how a PDF begins.", "a.txt", DocumentFormat.Text)]
    [InlineData("%PDF-1.7 is the first line of most files.\n\nNothing else.", null, DocumentFormat.Text)]
    [InlineData(Headers + "\nThe file must start with %PDF-1.7.", null, DocumentFormat.Eml)]
    [InlineData(Headers + "\nThe file must start with %PDF-1.7.", "a.eml", DocumentFormat.Eml)]
    [InlineData("name,mark\npdf,%PDF-1.7", "a.csv", DocumentFormat.Csv)]
    [InlineData("<!DOCTYPE html><p>It begins with %PDF-1.7.", null, DocumentFormat.Html)]
    [InlineData("{\\rtf1 It begins with %PDF-1.7.}", null, DocumentFormat.Rtf)]
    [InlineData("# A small one\n\n```\n" + Pdf + "```\n", "a.md", DocumentFormat.Text)]
    [InlineData("A small one:\n\n" + Pdf, "a.txt", DocumentFormat.Text)]
    [InlineData("A small one:\n\n" + Pdf + "\nThat is all.", null, DocumentFormat.Text)]
    [InlineData(Headers + "MIME-Version: 1.0\nContent-Type: multipart/mixed; boundary=x\n\n--x\nContent-Type: application/pdf\nContent-Transfer-Encoding: binary\n\n" + Pdf + "\n--x--\n", null, DocumentFormat.Eml)]
    [InlineData("# A small one\n\n```\n%PDF-1.7\n%\u00E2\u00E3\u00CF\u00D3\n1 0 obj\n<<>>\nendobj\n```\n", "a.md", DocumentFormat.Text)]
    [InlineData("A small one:\n\n" + Pdf + "\u001A", "a.txt", DocumentFormat.Text)]
    // Real ones with something in front, or without the mark.
    [InlineData("Some junk\n\n" + Pdf, null, DocumentFormat.Pdf)]
    [InlineData("\0\u0001\u0002" + Pdf + "\nmore", null, DocumentFormat.Pdf)]
    [InlineData("\uFEFF\r\n" + Pdf, null, DocumentFormat.Pdf)]
    [InlineData("Some junk\n\n%PDF-1.1\n1 0 obj\n<<>>\nendobj\nstartxref\n", null, DocumentFormat.Pdf)]
    [InlineData("'%PDF-1.6\n%\u00E2\u00E3\u00CF\u00D3\n1 0 obj\n<<", null, DocumentFormat.Pdf)]
    [InlineData("'%PDF-1.4\n1 0 obj\n<<", "a.pdf", DocumentFormat.Pdf)]
    [InlineData("%PDF\n1 0 obj\n<<>>\nendobj\nstartxref\n0", null, DocumentFormat.Pdf)]
    [InlineData("%PDF-1.7\n%\u00E2", null, DocumentFormat.Pdf)]
    public void A_text_that_speaks_of_a_PDF_is_none(string text, string? name, DocumentFormat format) => Assert.Equal(format, Document.DetectFormat(Encoding.UTF8.GetBytes(text), name));

    [Theory]
    [InlineData("<!-- made by hand --><p>Hello</p>", null, DocumentFormat.Html)]
    [InlineData("<table><tr><td>a</table>", null, DocumentFormat.Html)]
    [InlineData("<HEAD><TITLE>x</TITLE></HEAD>", null, DocumentFormat.Html)]
    [InlineData("<!DOCTYPE html><p>Not found", "report.pdf", DocumentFormat.Html)]
    [InlineData("<?xml version=\"1.0\"?><!-- a --><html xmlns=\"http://www.w3.org/1999/xhtml\"/>", null, DocumentFormat.Html)]
    [InlineData("<?xml version=\"1.0\"?><rss><item><![CDATA[<html><p>x</html>]]></item></rss>", null, DocumentFormat.Xml)]
    [InlineData("<xsl:stylesheet><html/></xsl:stylesheet>", null, DocumentFormat.Text)]
    [InlineData("<!-- badges -->\n# Title\n\n`<html>` is a tag.", "readme.md", DocumentFormat.Text)]
    [InlineData("title: x\ndate: 2026-12-31\nsubject: y@z\n\n# Text", "post.md", DocumentFormat.Text)]
    [InlineData("{\\rtf is how an RTF file begins.", null, DocumentFormat.Text)]
    [InlineData("{\\rtf \\ansi text}", null, DocumentFormat.Rtf)]
    [InlineData("{\\rtf\n{\\fonttbl}", null, DocumentFormat.Rtf)]
    [InlineData(Headers + "\n{\\rtf1 body}", null, DocumentFormat.Eml)]
    [InlineData("\uFEFF" + Headers + "\nText.", null, DocumentFormat.Eml)]
    [InlineData("\r\n\r\n" + Headers + "\nText.", null, DocumentFormat.Eml)]
    [InlineData("From a@example.com Fri Dec 31 10:00:00 2026\n" + Headers + "\nText.", null, DocumentFormat.Eml)]
    [InlineData("From a@example.com Fri Dec 31 10:00:00 2026\n" + Headers + "\nOne.\n\nFrom a@example.com Fri Dec 31 11:00:00 2026\n" + Headers + "\nTwo.", null, DocumentFormat.Text)]
    [InlineData("From here it is far.\nTo: get there\nSubject: none\n\nText", null, DocumentFormat.Text)]
    [InlineData("From a@example.com Fri Dec 31 10:00:00 2026\n" + Headers + "\nHello.\n\nFrom now on we meet on Mondays.\n", null, DocumentFormat.Eml)]
    [InlineData("From a@example.com Fri Dec 31 10:00:00 2026\r\n" + Headers + "\r\nHello.\r\n\r\nFrom Monday we meet at 10:00, not at 9:30\r\nas before: come", null, DocumentFormat.Eml)]
    [InlineData("From a@example.com Fri Dec 31 10:00:00 2026\n" + Headers + "\nOne.\n\nFrom now on.\n\nFrom b@example.com Fri Dec 31 11:00:00 2026\r\n" + Headers + "\nTwo.", null, DocumentFormat.Text)]
    [InlineData("{\\rtf Hello {\\b world}}", "a.rtf", DocumentFormat.Rtf)]
    [InlineData("{\\rtf is how such files begin", "a.txt", DocumentFormat.Text)]
    [InlineData("Date: Friday\nTo: the team\n\nBring the boxes.", null, DocumentFormat.Text)]
    [InlineData("From: city,To: city\nRome,Paris\n", null, DocumentFormat.Text)]
    [InlineData("Old text\r\n\u001A", null, DocumentFormat.Text)]
    [InlineData("<!-- A template -->\n" + Headers + "\nText.", null, DocumentFormat.Text)]
    public void Kinds_of_text_are_told_apart(string text, string? name, DocumentFormat format) => Assert.Equal(format, Document.DetectFormat(Encoding.UTF8.GetBytes(text), name));

    [Fact]
    public void Headers_and_comments_longer_than_what_is_looked_at_mislead_nobody()
    {
        // Wherever the look at the first bytes ends, a half of a line is no reason to say that this is no mail.
        for (var length = 4_000; length < 4_100; length += 7)
            Assert.Equal(DocumentFormat.Eml, Document.DetectFormat(Encoding.UTF8.GetBytes(Headers + "X-Long: " + new string('a', length - Headers.Length) + "\nX-Another-Header: x\n\nText.")));
        Assert.Equal(DocumentFormat.Html, Document.DetectFormat(Encoding.UTF8.GetBytes("<!-- " + new string('x', 10_000) + " -->\n<html><p>x")));
    }

    [Fact]
    public void The_sign_that_ended_the_files_of_DOS_is_no_part_of_the_text()
    {
        Assert.Equal("Old text", Assert.IsType<Paragraph>(Assert.Single(Strict.Read(Encoding.ASCII.GetBytes("Old text\r\n\u001A")).Blocks)).Text);
        Assert.Equal(["a", "b", "1", "2"], Assert.IsType<Table>(Assert.Single(Strict.Read(Encoding.ASCII.GetBytes("a;b\r\n1;2\r\n\u001A"), new() { FileName = "a.csv" }).Blocks)).Cells.Select(c => c.Text));
    }

    [Fact]
    public void A_document_that_carries_another_is_not_taken_for_it()
    {
        var carried = new MsgFile.Folder().Text(0x37, "a mail").Close(32);
        var word = new MsgFile.Folder();
        word.Items["WordDocument"] = new byte[600];
        word.Add("ObjectPool", carried);
        Assert.Equal(DocumentFormat.Doc, Document.DetectFormat(MsgFile.Build(word)));
        var sheet = new MsgFile.Folder();
        sheet.Items["Workbook"] = new byte[600];
        var locked = new MsgFile.Folder();
        locked.Items["EncryptedPackage"] = new byte[600];
        sheet.Add("MBD0001", locked);
        Assert.Equal(DocumentFormat.Xls, Document.DetectFormat(MsgFile.Build(sheet)));
        var mail = new MsgFile.Folder().Text(0x37, "a mail").Close(32);
        mail.Add("__attach_version1.0_#00000000", word);
        Assert.Equal(DocumentFormat.Msg, Document.DetectFormat(MsgFile.Build(mail)));
    }

    private const string Declared = "<?xml version=\"1.0\"?>\r\n";

    [Theory]
    [InlineData(Declared + "<?mso-application progid=\"Word.Document\"?><w:wordDocument/>", ".docx")]
    [InlineData(Declared + "<!-- > --><w:wordDocument xmlns:w=\"http://schemas.microsoft.com/office/word/2003/wordml\">", ".docx")]
    [InlineData(Declared + "<?mso-application progid=\"Excel.Sheet\"?><Workbook/>", ".xlsx")]
    [InlineData("<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\">", ".xlsx")]
    [InlineData(Declared + "<office:document xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" office:version=\"1.3\">", ".ods")]
    public void Documents_that_office_saved_as_xml_are_turned_away_with_advice(string text, string advice)
    {
        var rejected = Assert.IsType<ReadResult.Rejected>(Document.Read(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(ReadRejection.Unsupported, rejected.Reason);
        Assert.Contains(advice, rejected.Message);
    }

    [Theory]
    [InlineData(Declared + "<a>Word.Document</a>", DocumentFormat.Xml)]
    [InlineData(Declared + "<xsl:stylesheet xmlns:w=\"http://schemas.microsoft.com/office/word/2003/wordml\"><w:wordDocument/></xsl:stylesheet>", DocumentFormat.Xml)]
    [InlineData("<?xml", DocumentFormat.Text)]
    [InlineData("<?xml version=\"1.0\"?>", DocumentFormat.Text)]
    [InlineData("<!-- -->", DocumentFormat.Text)]
    public void Other_xml_is_not_turned_away(string text, DocumentFormat format) => Assert.Equal(format, Document.DetectFormat(Encoding.UTF8.GetBytes(text)));
}
