using System.Diagnostics;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

/// <summary>Small Office files in which something written once is used thousands of times. Each has to end soon, with a document or a refusal, and to cost no more memory than the limits say.</summary>
public class HostileOfficeTests(ITestOutputHelper log)
{
    private static string Many(int count, string text) => string.Concat(Enumerable.Repeat(text, count));

    private ReadResult Read(byte[] file, ReadLimits? limits = null)
    {
        var (clock, before) = (Stopwatch.StartNew(), GC.GetAllocatedBytesForCurrentThread());
        var result = Document.Read(file, limits: limits);
        log.WriteLine($"{file.Length / 1024.0:0.0} KB: {clock.ElapsedMilliseconds} ms, {(GC.GetAllocatedBytesForCurrentThread() - before) >> 20} MB, {(result is ReadResult.Rejected no ? no.Reason : "read")}");
        return result;
    }

    private static int Characters(ReadResult result) => result is ReadResult.Done { Document: var document } ? document.ToText().Length : 0;

    [Fact]
    public void A_long_sign_between_thousands_of_parts_of_an_equation()
    {
        var equation = $"<m:oMath><m:d><m:dPr><m:sepChr m:val=\"{new string('x', 100_000)}\"/></m:dPr>{Many(10_000, "<m:e><m:r><m:t>a</m:t></m:r></m:e>")}</m:d></m:oMath>";
        Assert.InRange(Characters(Read(Docx($"<w:p>{equation}</w:p>"))), 10_000, 100_000);
        Assert.InRange(Characters(Read(Pptx([$"<p:sp><p:txBody><a:p>{equation}</a:p></p:txBody></p:sp>"]))), 10_000, 100_000);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<w:tcPr><w:shd w:fill=\"000000\"/></w:tcPr>")]
    public void Fifty_thousand_paragraphs_in_one_cell(string properties)
    {
        var result = Read(Docx($"<w:tbl><w:tr><w:tc>{properties}{Many(50_000, "<w:p><w:r><w:t>a</w:t></w:r></w:p>")}</w:tc></w:tr></w:tbl>"));
        Assert.InRange(Characters(result), 50_000, 200_000);
    }

    [Theory]
    [InlineData("<w:p><w:r><w:fldChar w:fldCharType=\"begin\"/></w:r></w:p>")]
    [InlineData("<w:p><w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText>HYPERLINK \"https://example.com\"</w:instrText></w:r><w:r><w:t>a</w:t></w:r></w:p>")]
    [InlineData("<w:p><w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>a</w:t></w:r></w:p>")]
    public void Thousands_of_fields_that_never_end(string field)
    {
        Read(Docx(Many(100_000, field) + P("last")));
        Read(Docx("<w:p>" + Many(100_000, field.Replace("<w:p>", "").Replace("</w:p>", "")) + "</w:p>" + P("last")));
    }

    [Fact]
    public void One_slide_shown_thousands_of_times()
    {
        var text = Many(200, "<a:p><a:r><a:t>" + new string('a', 1_000) + "</a:t></a:r></a:p>");
        var result = Read(Again($"<p:sp><p:txBody>{text}</p:txBody></p:sp>", 4_000));
        Assert.InRange(Characters(result), 200_000, 300_000);
        Assert.Contains(Assert.IsType<ReadResult.Done>(result).Document.Warnings, w => w.Message.Contains("more than once"));
        Read(Again($"<p:sp><p:txBody>{Many(20_000, "<a:p/>")}</p:txBody></p:sp>", 4_000));
        Read(Again($"<!--{new string('x', 120_000)}-->", 4_000));

        static byte[] Again(string shapes, int times) => Zip(("_rels/.rels", Relations("r1 officeDocument ppt/presentation.xml")),
            ("ppt/presentation.xml", Element("p:presentation", $"<p:sldIdLst>{Many(times, "<p:sldId r:id=\"s1\"/>")}</p:sldIdLst>")), ("ppt/_rels/presentation.xml.rels", Relations("s1 slide slides/slide1.xml")),
            ("ppt/slides/slide1.xml", Element("p:sld", $"<p:cSld><p:spTree>{shapes}</p:spTree></p:cSld>")));
    }

    [Fact]
    public void A_part_in_a_very_long_folder_with_thousands_of_relations()
    {
        var folder = "word/" + new string('f', 60_000);
        byte[] Far(int relations) => Zip(("_rels/.rels", Relations($"r1 officeDocument {folder}/document.xml")), (folder + "/document.xml", Element("w:document", "<w:body>" + P("text") + "</w:body>")),
            (folder + "/_rels/document.xml.rels", Relations([.. Enumerable.Range(0, relations).Select(i => $"i{i} image a{i}")])));
        Assert.Equal(4, Characters(Read(Far(100))) - 1);
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(Read(Far(30_000))).Reason);
    }

    [Fact]
    public void A_long_format_used_by_a_hundred_thousand_styles()
    {
        var styles = $"<styleSheet><numFmts><numFmt numFmtId=\"200\" formatCode=\"{new string('0', 5_000_000)}\"/></numFmts><cellXfs>{Many(100_000, "<xf numFmtId=\"200\"/>")}</cellXfs></styleSheet>";
        Assert.EndsWith("7", Assert.IsType<ReadResult.Done>(Read(Xlsx([Cells(("A1", 7))], ("xl/styles.xml", styles)))).Document.ToText().TrimEnd());
    }
}
