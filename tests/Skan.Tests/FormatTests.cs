using System.Text;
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
        Assert.Equal(ReadRejection.UnknownFormat, Assert.IsType<ReadResult.Rejected>(Document.Read(new byte[] { 1, 2, 3, 0, 255 })).Reason);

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
        Assert.Equal(ReadRejection.Password, Assert.IsType<ReadResult.Rejected>(Document.Read(Compound("EncryptedPackage"))).Reason);
        Assert.Equal(ReadRejection.Unsupported, Assert.IsType<ReadResult.Rejected>(Document.Read(Compound("PowerPoint Document"))).Reason);
    }

    [Theory]
    [InlineData("PK,Name\n1,Alice", "users.csv", DocumentFormat.Csv)]
    [InlineData("PKO wrote to us", null, DocumentFormat.Text)]
    [InlineData("PK\n1", null, DocumentFormat.Text)]
    public void A_text_that_begins_like_an_archive_is_a_text(string text, string? name, DocumentFormat format) => Assert.Equal(format, Document.DetectFormat(Encoding.UTF8.GetBytes(text), name));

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
    [InlineData(Declared + "<a>Word.Document</a>")]
    [InlineData(Declared + "<xsl:stylesheet xmlns:w=\"http://schemas.microsoft.com/office/word/2003/wordml\"><w:wordDocument/></xsl:stylesheet>")]
    [InlineData("<?xml")]
    [InlineData("<?xml version=\"1.0\"?>")]
    [InlineData("<!-- -->")]
    public void Other_xml_stays_a_text(string text) => Assert.Equal(DocumentFormat.Text, Document.DetectFormat(Encoding.UTF8.GetBytes(text)));
}
