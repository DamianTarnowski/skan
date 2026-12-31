using System.Diagnostics;
using System.Text;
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

    /// <summary>The parts of one text, made anew for every place where a format or a cell puts it: a few thousand bytes that took gigabytes.</summary>
    [Theory]
    [InlineData("format", 2_000, 1_000, 20_000_000)]
    [InlineData("format", 18_000, 1_000, null)]
    [InlineData("cells", 18_000, 1_000, null)]
    [InlineData("text", 3_600_000, 1, null)]
    public void Parts_of_a_text_are_counted_wherever_they_come(string trap, int runs, int times, int? most)
    {
        const string tiny = "<rPr><sz val=\"1\"/></rPr>";
        var words = string.Concat(Enumerable.Range(0, runs / 3).Select(i => $"<r>{tiny}<t>a</t></r><r><rPr><b/></rPr><t>b</t></r><r><rPr><i/></rPr><t>c</t></r>"));
        var format = ("xl/styles.xml", $"<styleSheet><numFmts><numFmt numFmtId=\"171\" formatCode=\"{new string('@', times)}\"/></numFmts><cellXfs><xf/><xf numFmtId=\"171\"/></cellXfs></styleSheet>");
        var file = trap == "cells" ? Xlsx([$"<sheetData><row>{Many(times, "<c t=\"s\"><v>0</v></c>")}</row></sheetData>"], ("xl/sharedStrings.xml", Strings(words)))
            : Xlsx([$"<sheetData><row><c t=\"inlineStr\"{(trap == "format" ? " s=\"1\"" : "")}><is>{words}</is></c></row></sheetData>"], format);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = Read(file, most is { } bytes ? new() { MaxUnpackedBytes = bytes } : null);
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(result).Reason);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 900_000_000);
    }

    [Fact]
    public void One_text_of_many_parts_in_many_cells_and_a_long_format_around_a_letter_are_counted()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // The parts are spaces that are cut off, so the text itself is one letter.
        var parts = Many(50_000, "<r><rPr><sz val=\"11\"/></rPr><t xml:space=\"preserve\"> </t></r>") + "<r><rPr><sz val=\"11\"/></rPr><t>x</t></r>";
        var many = Read(Xlsx([$"<sheetData>{Many(1_000, "<row>" + Many(400, "<c t=\"s\"><v>0</v></c>") + "</row>")}</sheetData>"], ("xl/sharedStrings.xml", Strings(parts))));
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(many).Reason);
        var around = Read(Xlsx([$"<sheetData>{Many(1_000, "<row>" + Many(400, "<c t=\"inlineStr\" s=\"1\"><is><t>a</t></is></c>") + "</row>")}</sheetData>"],
            ("xl/styles.xml", $"<styleSheet><numFmts><numFmt numFmtId=\"171\" formatCode=\";;;&quot;{new string('X', 1_000)}&quot;@\"/></numFmts><cellXfs><xf/><xf numFmtId=\"171\"/></cellXfs></styleSheet>")));
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(around).Reason);
        Assert.True(clock.Elapsed < Patience.Seconds(20), clock.Elapsed.ToString());
    }

    /// <summary>Each of these is a megabyte or less, and used to take gigabytes in the reader of XML or in the lists made of it.</summary>
    [Theory]
    [InlineData("attributes")]
    [InlineData("attributes in UTF-16")]
    [InlineData("levels")]
    [InlineData("names")]
    [InlineData("fonts")]
    [InlineData("styles")]
    [InlineData("formats")]
    [InlineData("sheets")]
    public void Small_things_in_great_numbers(string trap)
    {
        const string sheet = "<sheetData><row><c><v>1</v></c></row></sheetData>";
        (string, string) Styles(string inner) => ("xl/styles.xml", $"<styleSheet>{inner}</styleSheet>");
        var zeros = new string('0', 1_000);
        var file = trap switch
        {
            "attributes" => Xlsx([$"{sheet}<x {Many(3_000_000, "a=\"\" ")}/>"]),
            "attributes in UTF-16" => Docx(P("x"), ("word/styles.xml", "")),
            "levels" => Xlsx([sheet + Many(3_000_000, "<a>")]),
            "names" => Xlsx([sheet + string.Concat(Enumerable.Range(1_000_000, 5_000_000).Select(i => $"<a{i}/>"))]),
            "fonts" => Xlsx([sheet], Styles($"<fonts>{Many(6_000_000, "<font/>")}</fonts>")),
            "styles" => Xlsx([sheet], Styles($"<cellXfs>{Many(5_000_000, "<xf/>")}</cellXfs>")),
            "formats" => Xlsx([sheet], Styles($"<numFmts>{string.Concat(Enumerable.Range(200, 20_000).Select(i => $"<numFmt numFmtId=\"{i}\" formatCode=\"{zeros}\"/>"))}</numFmts><cellXfs>{string.Concat(Enumerable.Range(200, 20_000).Select(i => $"<xf numFmtId=\"{i}\"/>"))}</cellXfs>")),
            _ => Zip(("_rels/.rels", Relations("r1 officeDocument xl/workbook.xml")), ("xl/workbook.xml", Workbook(Many(6_000_000, "<sheet/>")))),
        };
        if (trap == "attributes in UTF-16") file = WithPart(file, "word/styles.xml", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes($"<w:styles {Many(1_000_000, "a=\"\u3C00\" ")}/>")]);
        if (trap != "levels") { Assert.Equal(ReadRejection.TooLarge, Refused(file).Reason); return; }
        // What stands before the depths stays.
        var document = OfficeFiles.Read(file);
        Assert.Equal("1", Assert.Single(document.Blocks.OfType<Table>().Single().Cells).Text);
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut);
    }

    private static byte[] WithPart(byte[] file, string name, byte[] data)
    {
        var stream = new MemoryStream();
        stream.Write(file);
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Update, true))
        {
            zip.GetEntry(name)!.Delete();
            using var part = zip.CreateEntry(name).Open();
            part.Write(data);
        }
        return stream.ToArray();
    }

    [Fact]
    public void A_long_format_used_by_a_hundred_thousand_styles()
    {
        var styles = $"<styleSheet><numFmts><numFmt numFmtId=\"200\" formatCode=\"{new string('0', 5_000_000)}\"/></numFmts><cellXfs>{Many(100_000, "<xf numFmtId=\"200\"/>")}</cellXfs></styleSheet>";
        Assert.EndsWith("7", Assert.IsType<ReadResult.Done>(Read(Xlsx([Cells(("A1", 7))], ("xl/styles.xml", styles)))).Document.ToText().TrimEnd());
    }
}
