using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

public class PptxTests
{
    private const string Title = "<p:ph type=\"title\"/>";

    [Fact]
    public void A_slide_is_a_page_and_its_title_comes_first()
    {
        var document = Read(Pptx([Shape(A("point"), properties: "<a:xfrm><a:off x=\"127000\" y=\"254000\"/><a:ext cx=\"1270000\" cy=\"127000\"/></a:xfrm>") + Shape(A("The title"), Title), Shape(A("second"))]));
        Assert.Equal(["The title", "point", "second"], document.Blocks.Select(b => ((TextBlock)b).Text));
        Assert.Equal((1, new Bounds(10, 20, 110, 30)), (document.Blocks[1].Page, document.Blocks[1].Bounds));
        Assert.Equal(1, ((Heading)document.Blocks[0]).Level);
        Assert.Equal([(1, "The title", 720.0, 540.0), (2, null, 720.0, 540.0)], document.Pages.Select(p => (p.Number, p.Name, p.Width, p.Height)));
    }

    [Fact]
    public void Bullets_come_from_the_layout_and_numbers_are_counted()
    {
        var slide = Shape(A("dot") + A("none", "<a:pPr><a:buNone/></a:pPr>") + A("x", "<a:pPr lvl=\"1\"><a:buAutoNum type=\"alphaLcParenR\"/></a:pPr>") + A("y", "<a:pPr lvl=\"1\"><a:buAutoNum type=\"alphaLcParenR\"/></a:pPr>"), "<p:ph idx=\"1\"/>");
        var document = Read(Pptx([slide], ("ppt/slides/_rels/slide1.xml.rels", Relations("l slideLayout ../slideLayouts/slideLayout1.xml")),
            ("ppt/slideLayouts/slideLayout1.xml", Element("p:sldLayout", "<p:cSld><p:spTree>" + Shape("<a:lstStyle><a:lvl1pPr><a:buChar char=\"•\"/></a:lvl1pPr></a:lstStyle>" + A("Click here"), "<p:ph idx=\"1\"/>") + "</p:spTree></p:cSld>"))));
        Assert.Collection(document.Blocks,
            b => Assert.Null(Assert.IsType<ListItem>(b).Marker),
            b => Assert.IsType<Paragraph>(b),
            b => Assert.Equal(("a)", 1), (((ListItem)b).Marker, ((ListItem)b).Level)),
            b => Assert.Equal("b)", ((ListItem)b).Marker));
    }

    [Fact]
    public void Tables_have_their_merged_cells()
    {
        static string Cell(string text, string attributes = "") => $"<a:tc {attributes}><a:txBody>{A(text)}</a:txBody></a:tc>";
        var table = Assert.IsType<Table>(Assert.Single(Read(Pptx(["<p:graphicFrame><p:nvGraphicFramePr><p:nvPr/></p:nvGraphicFramePr><a:graphic><a:graphicData><a:tbl><a:tblPr firstRow=\"1\"/><a:tr>"
            + Cell("wide", "gridSpan=\"2\"") + Cell("", "hMerge=\"1\"") + Cell("c") + "</a:tr><a:tr>" + Cell("1") + Cell("2") + Cell("3") + "</a:tr></a:tbl></a:graphicData></a:graphic></p:graphicFrame>"])).Blocks));
        Assert.Equal([("wide", 0, 0, 2), ("c", 0, 2, 1), ("1", 1, 0, 1), ("2", 1, 1, 1), ("3", 1, 2, 1)], table.Cells.Select(c => (c.Text, c.Row, c.Column, c.ColumnSpan)));
        Assert.Equal(1, table.HeaderRows);
    }

    [Fact]
    public void Notes_and_footers_have_their_roles()
    {
        var document = Read(Pptx([Shape(A("text")) + Shape(A("7"), "<p:ph type=\"sldNum\"/>")], ("ppt/slides/_rels/slide1.xml.rels", Relations("n notesSlide ../notesSlides/notesSlide1.xml")),
            ("ppt/notesSlides/notesSlide1.xml", Element("p:notes", "<p:cSld><p:spTree>" + Shape(A("say hello"), "<p:ph type=\"body\"/>") + "</p:spTree></p:cSld>"))));
        Assert.Equal([(BlockRole.Body, "text"), (BlockRole.PageFooter, "7"), (BlockRole.SpeakerNotes, "say hello")], document.Blocks.Select(b => (b.Role, ((Paragraph)b).Text)));
    }

    [Fact]
    public void Slides_and_shapes_that_nobody_sees_are_set_apart()
    {
        const string away = "<a:xfrm><a:off x=\"-9000000\" y=\"0\"/><a:ext cx=\"100000\" cy=\"100000\"/></a:xfrm>";
        var document = Read(Pptx([Shape(A("seen")) + Shape(A("beside"), properties: away) + Shape(A("white", run: "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>")), Slide(Shape(A("skipped")), "show=\"0\"")]));
        Assert.Equal("seen", ((Paragraph)Assert.Single(document.Blocks)).Text);
        Assert.Equal([(HiddenReason.OutsidePage, "beside", 1), (HiddenReason.SameColour, "white", 1), (HiddenReason.Marked, "skipped", 2)], document.Hidden.Select(h => (h.Reason, h.Text, h.Page ?? 0)));
        Assert.Equal(PageContent.Empty, document.Pages[1].Content);
    }

    [Fact]
    public void A_presentation_with_a_workbook_inside_is_still_a_presentation() =>
        Assert.Equal(DocumentFormat.Pptx, Read(Pptx([Shape(A("x"))], ("ppt/embeddings/xl/data.txt", "x"))).Format);
}
