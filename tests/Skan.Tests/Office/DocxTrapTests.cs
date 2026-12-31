using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

/// <summary>Word documents that hide something, or that cost more than they look.</summary>
public class DocxTrapTests
{
    private const string Vanish = "<w:rPr><w:vanish/></w:rPr>";

    private static string[] Texts(Document document) => [.. document.Blocks.OfType<TextBlock>().Select(b => b.Text)];

    private static (string, string) Styles(string styles) => ("word/styles.xml", Element("w:styles", styles));

    private static string Style(string type, string id, string inner) => $"<w:style w:type=\"{type}\" w:styleId=\"{id}\">{inner}</w:style>";

    private static string Box(string inner, string name = "<wp:docPr id=\"1\" name=\"a\"/>") => $"<w:drawing><wp:inline>{name}<a:graphic><a:graphicData><w:txbxContent>{inner}</w:txbxContent></a:graphicData></a:graphic></wp:inline></w:drawing>";

    [Fact]
    public void What_hangs_in_a_hidden_run_is_hidden_with_it()
    {
        var document = Read(Docx(P("seen") + $"<w:p><w:r>{Vanish}{Box(P("boxed"))}</w:r><w:r>{Vanish}<w:pict><v:shape><v:textpath string=\"art\"/></v:shape></w:pict></w:r><w:r>{Vanish}<w:footnoteReference w:id=\"2\"/></w:r></w:p>"
            + $"<w:p><w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r>{Box(P("in the code"))}</w:r><w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>result</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r></w:p>"
            // A style that hides, and a run that says it is seen all the same.
            + $"<w:p><w:pPr><w:pStyle w:val=\"H\"/></w:pPr><w:r><w:rPr><w:vanish w:val=\"0\"/></w:rPr><w:t>back</w:t>{Box(P("again"))}</w:r></w:p>",
            Styles(Style("paragraph", "H", "<w:rPr><w:vanish/></w:rPr>"))));
        Assert.Equal(["seen", "result", "back", "again"], Texts(document));
        Assert.Equal(["boxed", "art", "in the code"], document.Hidden.Select(h => h.Text));
    }

    [Theory]
    [InlineData("<wp:docPr id=\"1\" name=\"a\" hidden=\"1\" descr=\"told\"/>")]
    [InlineData("<w:nvSpPr><w:cNvPr id=\"1\" name=\"a\" hidden=\"true\" descr=\"told\"/></w:nvSpPr>")]
    public void A_hidden_drawing_is_hidden(string name)
    {
        var document = Read(Docx("<w:p><w:r><w:t>seen</w:t></w:r><w:r>" + Box(P("boxed"), name) + "</w:r><w:r>" + Box(P("next")) + "</w:r></w:p>"));
        Assert.Equal(["seen", "next"], Texts(document));
        Assert.Equal(["told", "boxed"], document.Hidden.Select(h => h.Text));
    }

    [Fact]
    public void A_hidden_shape_of_old_is_hidden()
    {
        var document = Read(Docx($"<w:p><w:r><w:pict><v:shape style=\"width:1pt;visibility:hidden\"><v:textbox><w:txbxContent>{P("boxed")}</w:txbxContent></v:textbox></v:shape><v:shape><v:textbox><w:txbxContent>{P("next")}</w:txbxContent></v:textbox></v:shape></w:pict></w:r></w:p>"));
        Assert.Equal(["next"], Texts(document));
        Assert.Equal("boxed", Assert.Single(document.Hidden).Text);
    }

    [Fact]
    public void A_reading_above_letters_is_judged_as_they_are()
    {
        static string Ruby(string reading) => "<w:p><w:r><w:ruby><w:rt>" + reading + "</w:rt><w:rubyBase><w:r><w:t>base</w:t></w:r></w:rubyBase></w:ruby></w:r></w:p>";
        var document = Read(Docx(Ruby("<w:r><w:t>read</w:t></w:r>") + Ruby($"<w:r>{Vanish}<w:t>hidden</w:t></w:r>") + Ruby("<w:del><w:r><w:delText>gone</w:delText></w:r></w:del>")));
        Assert.Equal(["base(read)", "base", "base"], Texts(document));
        Assert.Equal("hidden", Assert.Single(document.Hidden).Text);
    }

    [Fact]
    public void A_style_of_letters_named_for_a_paragraph_stays_what_it_is()
    {
        var document = Read(Docx("<w:p><w:pPr><w:pStyle w:val=\"H\"/></w:pPr></w:p>" + P("hidden", run: "<w:rStyle w:val=\"H\"/>") + P("seen"), Styles(Style("character", "H", "<w:rPr><w:vanish/></w:rPr>"))));
        Assert.Equal(["seen"], Texts(document));
    }

    [Fact]
    public void Tiny_letters_are_tiny_whatever_is_said_of_other_scripts()
    {
        const string sizes = "<w:sz w:val=\"2\"/><w:szCs w:val=\"24\"/>";
        var document = Read(Docx(P("obey", run: sizes) + P("שלום", run: sizes)));
        Assert.Equal(["שלום"], Texts(document));
        Assert.Equal(("obey", HiddenReason.TooSmall), (Assert.Single(document.Hidden).Text, document.Hidden[0].Reason));
    }

    [Fact]
    public void A_comment_the_text_does_not_refer_to_is_not_shown()
    {
        var document = Read(Remarked(P("text")));
        Assert.Equal(["text"], Texts(document));
        Assert.Equal("a remark", Assert.Single(document.Hidden).Text);
        // One whose text was only marked as deleted is still shown by Word, beside the text that is crossed out.
        document = Read(Remarked(P("text") + "<w:p><w:del><w:r><w:commentReference w:id=\"0\"/></w:r></w:del></w:p>"));
        Assert.Equal(["text", "a remark"], Texts(document));
        Assert.Equal(BlockRole.Comment, document.Blocks[1].Role);
        Assert.Empty(document.Hidden);

        static byte[] Remarked(string body) => Docx(body, ("word/_rels/document.xml.rels", Relations("c comments comments.xml")),
            ("word/comments.xml", Element("w:comments", "<w:comment w:id=\"0\">" + P("a remark") + "</w:comment>")));
    }

    [Fact]
    public void A_style_that_says_it_is_ordinary_text_makes_no_heading()
    {
        var document = Read(Docx(P("Contents", "<w:pStyle w:val=\"T\"/>") + P("One", "<w:pStyle w:val=\"H\"/>"),
            Styles(Style("paragraph", "H", "<w:name w:val=\"heading 1\"/>") + Style("paragraph", "T", "<w:name w:val=\"TOC Heading\"/><w:basedOn w:val=\"H\"/><w:pPr><w:outlineLvl w:val=\"9\"/></w:pPr>"))));
        Assert.IsType<Paragraph>(document.Blocks[0]);
        Assert.Equal(1, Assert.IsType<Heading>(document.Blocks[1]).Level);
    }

    [Fact]
    public void A_cell_goes_on_to_the_right_or_down()
    {
        static string Cell(string text, string merge = "") => $"<w:tc><w:tcPr>{merge}</w:tcPr>{(text.Length > 0 ? P(text) : "<w:p/>")}</w:tc>";
        var table = Assert.IsType<Table>(Assert.Single(Read(Docx("<w:tbl><w:tr>" + Cell("a") + Cell("b") + Cell("c") + "</w:tr><w:tr>" + Cell("wide", "<w:hMerge w:val=\"restart\"/>") + Cell("", "<w:hMerge/>") + Cell("d") + "</w:tr></w:tbl>")).Blocks));
        Assert.Equal([("a", 0, 0, 1, 1), ("b", 0, 1, 1, 1), ("c", 0, 2, 1, 1), ("wide", 1, 0, 1, 2), ("d", 1, 2, 1, 1)], table.Cells.Select(c => (c.Text, c.Row, c.Column, c.RowSpan, c.ColumnSpan)));
    }

    [Fact]
    public void A_header_with_the_end_of_a_section_in_it_ends()
    {
        const string section = "<w:sectPr><w:headerReference r:id=\"h\"/></w:sectPr>";
        Assert.Equal(["top", "text"], Texts(Read(Docx(P("text") + section, ("word/_rels/document.xml.rels", Relations("h header header1.xml")), ("word/header1.xml", Element("w:hdr", P("top") + section))))));
    }

    [Fact]
    public void A_giant_mark_of_a_list_is_not_written_for_every_paragraph()
    {
        const string list = "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>";
        var numbering = ("word/numbering.xml", Element("w:numbering", $"<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.{new string('x', 5_000_000)}\"/></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>"));
        var file = Docx(string.Concat(Enumerable.Repeat(P("", list), 5_000)) + P("last", list), numbering);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.StartsWith("5001.x", Assert.IsType<ListItem>(Assert.Single(Read(file).Blocks)).Marker);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 300 << 20);
    }

    [Fact]
    public void The_old_way_to_say_a_thing_does_not_bring_back_what_the_new_one_hides()
    {
        var document = Read(Docx($"<w:p><w:r><w:t>seen</w:t></w:r><w:r><mc:AlternateContent><mc:Choice>{Box(P("boxed"), "<wp:docPr id=\"1\" name=\"a\" hidden=\"1\"/>")}</mc:Choice><mc:Fallback><w:pict><v:shape><v:textbox><w:txbxContent>{P("boxed")}</w:txbxContent></v:textbox></v:shape></w:pict></mc:Fallback></mc:AlternateContent></w:r></w:p>"));
        Assert.Equal(["seen"], Texts(document));
        Assert.Equal("boxed", Assert.Single(document.Hidden).Text);
    }

    [Fact]
    public void Hidden_letters_of_an_equation_are_hidden()
    {
        var document = Read(Docx("<w:p><m:oMath><m:r><m:t>a+b</m:t></m:r><m:r><w:rPr><w:vanish/></w:rPr><m:t>secret</m:t></m:r></m:oMath></w:p>"));
        Assert.Equal(["a+b"], Texts(document));
        Assert.Equal("secret", Assert.Single(document.Hidden).Text);
    }

    [Fact]
    public void Notes_that_nobody_sees_referred_to_are_hidden()
    {
        var document = Read(Docx($"<w:p><w:r><w:t>seen</w:t></w:r><w:r>{Vanish}<w:footnoteReference w:id=\"2\"/></w:r></w:p>", ("word/_rels/document.xml.rels", Relations("f footnotes footnotes.xml")),
            ("word/footnotes.xml", Element("w:footnotes", $"<w:footnote w:type=\"separator\" w:id=\"0\">{P("line")}</w:footnote><w:footnote w:id=\"2\">{P("quiet")}</w:footnote><w:footnote w:id=\"3\">{P("nowhere")}</w:footnote>"))));
        Assert.Equal(["seen"], Texts(document));
        Assert.Equal(["quiet", "nowhere"], document.Hidden.Select(h => h.Text));
    }
}
