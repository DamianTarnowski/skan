using System.Diagnostics;
using System.Text;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

/// <summary>Files that make changes and comments cost as much as they can. Each has to be read, written as Markdown and as JSON soon, or be refused.</summary>
public class HostileChangesTests(ITestOutputHelper log)
{
    private static string Many(int count, Func<int, string> text) => string.Concat(Enumerable.Range(0, count).Select(text));

    private Document? Read(byte[] file, double seconds = 15)
    {
        var (clock, before) = (Stopwatch.StartNew(), GC.GetAllocatedBytesForCurrentThread());
        var document = (Document.Read(file) as ReadResult.Done)?.Document;
        var read = clock.ElapsedMilliseconds;
        var markdown = document?.ToMarkdown(new() { Changes = true }).Length;
        document?.ToMarkdown(new() { Changes = true, Tables = TableStyle.Html });
        var written = clock.ElapsedMilliseconds;
        var json = document?.ToJson();
        if (json is not null) Assert.Equal(json.Length, Document.FromJson(json).ToJson().Length);
        log.WriteLine($"{file.Length / 1024.0:0.0} KB: read {read} ms, Markdown {written - read} ms, JSON {clock.ElapsedMilliseconds - written} ms, {(GC.GetAllocatedBytesForCurrentThread() - before) >> 20} MB, "
            + (document is null ? "refused" : $"{document.Changes.Count} changes, {document.Comments.Count} comments, {markdown} characters"));
        Assert.True(clock.Elapsed < Patience.Seconds(seconds), $"{clock.Elapsed}");
        return document;
    }

    private static byte[] Commented(string body, string comments, string extended = "") => Docx(body, ("word/_rels/document.xml.rels", Relations("c comments comments.xml", "x commentsExtended commentsExtended.xml")),
        ("word/comments.xml", Element("w:comments", comments)), ("word/commentsExtended.xml", Element("w:commentsEx", extended)));

    [Fact]
    public void A_million_empty_changes()
    {
        Assert.Empty(Read(Docx("<w:p>" + Many(1_000_000, _ => "<w:del/>") + "<w:r><w:t>a</w:t></w:r></w:p>"))!.Changes);
        Assert.Empty(Read(Docx("<w:p>" + Many(500_000, _ => "<w:ins w:author=\"a\"><w:r><w:t/></w:r></w:ins>") + "<w:r><w:t>a</w:t></w:r></w:p>"))!.Changes);
        Assert.Empty(Read(Docx(Many(300_000, _ => "<w:p><w:del><w:r><w:delText/></w:r></w:del></w:p>") + P("a")))!.Changes);
    }

    [Fact]
    public void Hundreds_of_thousands_of_changes()
    {
        Read(Docx("<w:p>" + Many(100_000, i => $"<w:del w:author=\"a{i}\"><w:r><w:delText>x</w:delText></w:r></w:del>") + "</w:p>"));
        Read(Docx("<w:p>" + Many(75_000, i => "<w:ins w:author=\"a\"><w:r><w:t>i</w:t></w:r></w:ins><w:del w:author=\"b\"><w:r><w:delText>d</w:delText></w:r></w:del>") + "</w:p>"));
        Assert.Single(Read(Docx("<w:p>" + Many(500_000, _ => "<w:del w:author=\"a\"><w:r><w:delText>x</w:delText></w:r></w:del>") + "</w:p>"))!.Changes);
        Assert.Single(Read(Docx(Many(200_000, _ => "<w:p><w:del w:author=\"a\"><w:r><w:delText>x</w:delText></w:r></w:del></w:p>") + P("a")))!.Changes);
        Read(Docx(Many(100_000, _ => "<w:p><w:r><w:t>a</w:t></w:r><w:del w:author=\"a\"><w:r><w:delText>x</w:delText></w:r></w:del></w:p>")));
    }

    [Fact]
    public void Changes_in_changes()
    {
        var deep = Many(5_000, i => i % 2 == 0 ? "<w:ins w:author=\"a\">" : "<w:del w:author=\"b\">");
        Read(Docx("<w:p>" + deep + "<w:r><w:t>a</w:t></w:r></w:p>"));
        Read(Docx("<w:p>" + string.Concat(Enumerable.Repeat("<w:ins w:author=\"a\">", 200)) + "<w:r><w:t>a</w:t></w:r>" + string.Concat(Enumerable.Repeat("</w:ins>", 200)) + "</w:p>"));
        // Tables in tables, each with something that is gone.
        var open = string.Concat(Enumerable.Repeat("<w:tbl><w:tr><w:tc><w:p><w:r><w:t>a</w:t></w:r><w:del w:author=\"a\"><w:r><w:delText>x</w:delText></w:r></w:del></w:p>", 80));
        Read(Docx(Many(300, _ => open + string.Concat(Enumerable.Repeat("</w:tc></w:tr></w:tbl>", 80)))));
    }

    [Fact]
    public void Tables_of_nothing_but_changes()
    {
        const string gone = "<w:del w:author=\"a\"><w:r><w:delText>x</w:delText></w:r></w:del>";
        Read(Docx("<w:tbl>" + Many(100_000, _ => $"<w:tr><w:trPr><w:del w:author=\"a\"/></w:trPr><w:tc><w:p><w:r><w:t>x</w:t></w:r></w:p></w:tc></w:tr>") + "</w:tbl>"));
        Read(Docx("<w:tbl>" + Many(60_000, i => $"<w:tr><w:tc>{P(i % 2 == 0 ? "a" : "")}</w:tc><w:tc><w:p>{gone}</w:p></w:tc></w:tr>") + "</w:tbl>"));
        Read(Docx("<w:tbl>" + Many(300, _ => "<w:tr>" + Many(300, _ => $"<w:tc><w:p>{gone}</w:p></w:tc>") + "</w:tr>") + "<w:tr><w:tc><w:p><w:r><w:t>a</w:t></w:r></w:p></w:tc></w:tr></w:tbl>"));
    }

    [Fact]
    public void A_name_as_long_as_a_book_in_every_change()
    {
        var name = new string('n', 60_000);
        var rtf = @"{\rtf1{\*\revtbl{Unknown;}{" + name + ";}}" + Many(60_000, _ => @"a{\revised\revauth1 b}") + "}";
        Read(Encoding.ASCII.GetBytes(rtf));
        Read(Docx("<w:p>" + Many(2_000, _ => $"<w:r><w:t>a</w:t></w:r><w:del w:author=\"{name}\"><w:r><w:delText>x</w:delText></w:r></w:del>") + "</w:p>"));
    }

    [Theory]
    [InlineData("all at one place")]
    [InlineData("none of them ends")]
    [InlineData("each about all of the text")]
    [InlineData("each answers the one before")]
    [InlineData("about a large table")]
    public void A_hundred_thousand_comments(string how)
    {
        const int count = 100_000;
        static string From(int i) => $"<w:commentRangeStart w:id=\"{i}\"/>";
        static string To(int i) => $"<w:commentRangeEnd w:id=\"{i}\"/>";
        static string Here(int i) => $"<w:r><w:commentReference w:id=\"{i}\"/></w:r>";
        var comments = Many(count, i => $"<w:comment w:id=\"{i}\" w:author=\"a\"><w:p w:paraId=\"P{i}\"><w:r><w:t>c</w:t></w:r></w:p></w:comment>");
        var file = how switch
        {
            "all at one place" => Commented("<w:p><w:r><w:t>a</w:t></w:r>" + Many(count, i => From(i) + To(i) + Here(i)) + "</w:p>", comments),
            "none of them ends" => Commented(Many(count, i => $"<w:p>{From(i)}<w:r><w:t>a</w:t></w:r></w:p>"), comments),
            "each about all of the text" => Commented("<w:p>" + Many(count, From) + "</w:p>" + Many(20_000, _ => P("some words")) + "<w:p>" + Many(count, i => To(i) + Here(i)) + "</w:p>", comments),
            "each answers the one before" => Commented("<w:p>" + Many(count, Here) + "</w:p>", comments, Many(count, i => $"<w:commentEx w:paraId=\"P{i}\" w:paraIdParent=\"P{(i + count - 1) % count}\"/>")),
            _ => Commented("<w:tbl>" + Many(5_000, _ => $"<w:tr><w:tc>{P("a")}</w:tc><w:tc><w:p/></w:tc><w:tc>{P("b")}</w:tc></w:tr>") + "<w:tr><w:tc><w:p>" + Many(count, From) + "</w:p></w:tc></w:tr>"
                + Many(5_000, _ => $"<w:tr><w:tc>{P("a")}</w:tc></w:tr>") + "<w:tr><w:tc><w:p>" + Many(count, i => To(i) + Here(i)) + "</w:p></w:tc></w:tr></w:tbl>", comments),
        };
        Assert.Equal(count, Read(file)!.Comments.Count);
    }

    [Fact]
    public void Open_document_with_changes_used_again_and_again()
    {
        static string Region(int i, string kind, string inner) => $"<text:changed-region text:id=\"c{i}\"><text:{kind}><office:change-info><dc:creator>a</dc:creator></office:change-info>{inner}</text:{kind}></text:changed-region>";
        var once = Read(Odt("<text:tracked-changes>" + Region(1, "deletion", "<text:p>" + new string('x', 100_000) + "</text:p>") + "</text:tracked-changes><text:p>a" + Many(300_000, _ => "<text:change text:change-id=\"c1\"/>") + "</text:p>"));
        Assert.Single(once!.Changes);
        // All begin, and end in the order they began in or never.
        Read(Odt("<text:tracked-changes>" + Many(100_000, i => Region(i, "insertion", "")) + "</text:tracked-changes><text:p>" + Many(100_000, i => $"<text:change-start text:change-id=\"c{i}\"/>") + "a" + Many(100_000, i => $"b<text:change-end text:change-id=\"c{i}\"/>") + "</text:p>"));
        Read(Odt("<text:tracked-changes>" + Region(1, "insertion", "") + "</text:tracked-changes>" + Many(200_000, i => $"<text:p><text:change-start text:change-id=\"c1\"/>a<text:change-end text:change-id=\"c1\"/>b</text:p>")));
        Read(Odt(Many(100_000, _ => "<text:p>a<office:annotation office:name=\"n\"><text:p>c</text:p></office:annotation></text:p>")));
    }

    [Fact]
    public void Rich_text_with_changes_without_end()
    {
        Read(Encoding.ASCII.GetBytes(@"{\rtf1 a{\deleted " + Many(300_000, _ => @"x\par ") + "}b}"));
        Read(Encoding.ASCII.GetBytes(@"{\rtf1 " + Many(300_000, _ => @"{\deleted\revauthdel1 x}a") + "}"));
        Read(Encoding.ASCII.GetBytes(@"{\rtf1 a" + Many(100_000, _ => @"{\*\atrfstart 1}{\*\atnauthor a}{\*\annotation{\*\atnref 1}c}") + "}"));
        Read(Encoding.ASCII.GetBytes(@"{\rtf1 " + Many(50_000, _ => @"\trowd\cellx100\intbl{\deleted x}\cell\row") + "}"));
    }

    [Fact]
    public void A_comment_for_every_cell_of_a_sheet()
    {
        var cells = "<sheetData>" + Many(1_000, r => $"<row r=\"{r + 1}\">" + Many(26, c => $"<c r=\"{(char)('A' + c)}{r + 1}\"><v>1</v></c>") + "</row>") + "</sheetData>";
        var comments = "<comments><authors>" + Many(100_000, _ => "<author>a</author>") + "</authors><commentList>" + Many(26_000, i => $"<comment ref=\"{(char)('A' + i % 26)}{i / 26 + 1}\" authorId=\"{i}\"><text><t>c</t></text></comment>")
            + Many(50_000, _ => "<comment ref=\"A1\"><text><t>c</t></text></comment>") + Many(50_000, i => $"<comment ref=\"ZZ{i + 1}\"><text><t>c</t></text></comment>") + "</commentList></comments>";
        Assert.Equal(126_000, Read(Xlsx([cells], ("xl/worksheets/_rels/sheet1.xml.rels", Relations("c comments ../comments1.xml")), ("xl/comments1.xml", comments)))!.Comments.Count);
    }
}
