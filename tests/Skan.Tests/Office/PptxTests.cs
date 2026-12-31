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

    [Fact]
    public void Labels_of_a_chart_that_all_lie_in_one_place_are_paid_for()
    {
        var labels = string.Concat(Enumerable.Repeat($"<c:pt idx=\"0\"><c:v>{new string('x', 100)}</c:v></c:pt>", 5_000));
        var file = Pptx(["<p:graphicFrame><a:graphic><a:graphicData><c:chart r:id=\"c\"/></a:graphicData></a:graphic></p:graphicFrame>"], ("ppt/slides/_rels/slide1.xml.rels", Relations("c chart ../charts/chart1.xml")),
            ("ppt/charts/chart1.xml", Element("c:chartSpace", $"<c:chart><c:plotArea><c:barChart><c:ser><c:cat><c:multiLvlStrRef>{labels}</c:multiLvlStrRef></c:cat></c:ser></c:barChart></c:plotArea></c:chart>")));
        Assert.Equal(ReadRejection.TooLarge, Refused(file).Reason);
    }

    [Fact]
    public void Looking_for_the_place_of_a_text_is_paid_for()
    {
        var places = string.Concat(Enumerable.Range(0, 20_000).Select(i => Shape(A("x"), $"<p:ph type=\"pic\" idx=\"{i}\"/>")));
        var texts = string.Concat(Enumerable.Repeat(Shape(A("x"), "<p:ph type=\"dt\" idx=\"99999\"/>"), 20_000));
        var file = Pptx([Slide(texts)], ("ppt/slides/_rels/slide1.xml.rels", Relations("l slideLayout ../slideLayouts/slideLayout1.xml")),
            ("ppt/slideLayouts/slideLayout1.xml", Element("p:sldLayout", $"<p:cSld><p:spTree>{places}</p:spTree></p:cSld>")));
        Assert.Equal(ReadRejection.TooLarge, Refused(file).Reason);
    }

    [Theory]
    [InlineData("hidden=\"1\"", 0, HiddenReason.Marked)]
    [InlineData("", -9_000_000, HiddenReason.OutsidePage)]
    public void Tables_and_charts_that_nobody_sees_are_set_apart(string attributes, int left, HiddenReason reason)
    {
        string Frame(string inner) => $"<p:graphicFrame><p:nvGraphicFramePr><p:cNvPr id=\"1\" {attributes}/></p:nvGraphicFramePr><p:xfrm><a:off x=\"{left}\" y=\"0\"/><a:ext cx=\"100000\" cy=\"100000\"/></p:xfrm><a:graphic><a:graphicData>{inner}</a:graphicData></a:graphic></p:graphicFrame>";
        var file = Pptx([Shape(A("seen")) + Frame($"<a:tbl><a:tr><a:tc><a:txBody>{A("cell")}</a:txBody></a:tc></a:tr></a:tbl>") + Frame("<c:chart r:id=\"c\"/>")], ("ppt/slides/_rels/slide1.xml.rels", Relations("c chart ../charts/chart1.xml")),
            ("ppt/charts/chart1.xml", Element("c:chartSpace", $"<c:chart><c:title><c:tx><c:rich>{A("numbers")}</c:rich></c:tx></c:title></c:chart>")));
        var document = Read(file);
        Assert.Equal("seen", ((Paragraph)Assert.Single(document.Blocks)).Text);
        Assert.Equal([("cell", reason), ("numbers", reason)], document.Hidden.Select(h => (h.Text, h.Reason)));
    }

    [Fact]
    public void Numbers_of_a_chart_that_are_left_out_are_mentioned()
    {
        var points = string.Concat(Enumerable.Range(0, 100_001).Select(i => $"<c:pt idx=\"{i}\"><c:v>1</c:v></c:pt>"));
        var file = Pptx(["<p:graphicFrame><a:graphic><a:graphicData><c:chart r:id=\"c\"/></a:graphicData></a:graphic></p:graphicFrame>"], ("ppt/slides/_rels/slide1.xml.rels", Relations("c chart ../charts/chart1.xml")),
            ("ppt/charts/chart1.xml", Element("c:chartSpace", $"<c:chart><c:plotArea><c:barChart><c:ser><c:val><c:numRef>{points}</c:numRef></c:val></c:ser></c:barChart></c:plotArea></c:chart>")));
        Assert.Equal(WarningKind.LeftOut, Assert.Single(Read(file).Warnings).Kind);
    }

    private const string OnWhite = "<a:solidFill><a:schemeClr val=\"tx1\"/></a:solidFill>";

    /// <summary>A slide with a layout, whose master has the colours the other way round, as dark designs do, and says so after its shapes, as all of them do.</summary>
    private static byte[] Dark(string slide, string mapping = "") => Pptx([Element("p:sld", $"<p:cSld><p:spTree>{slide}</p:spTree></p:cSld>{mapping}")],
        ("ppt/slides/_rels/slide1.xml.rels", Relations("l slideLayout ../slideLayouts/slideLayout1.xml")),
        ("ppt/slideLayouts/slideLayout1.xml", Element("p:sldLayout", "<p:cSld><p:spTree>" + Shape("", "<p:ph idx=\"1\"/>") + "</p:spTree></p:cSld>")),
        ("ppt/slideLayouts/_rels/slideLayout1.xml.rels", Relations("m slideMaster ../slideMasters/slideMaster1.xml")),
        ("ppt/slideMasters/slideMaster1.xml", Element("p:sldMaster", "<p:cSld><p:bg><p:bgRef idx=\"1001\"><a:schemeClr val=\"bg1\"/></p:bgRef></p:bg><p:spTree>" + Shape("", "<p:ph type=\"body\" idx=\"1\"/>")
            + "</p:spTree></p:cSld><p:clrMap bg1=\"dk1\" tx1=\"lt1\"/><p:txStyles><p:bodyStyle><a:lvl1pPr><a:buChar char=\"•\"/></a:lvl1pPr></p:bodyStyle></p:txStyles>")));

    [Fact]
    public void White_text_of_a_dark_design_is_seen_and_has_the_bullets_of_its_master()
    {
        var document = Read(Dark(Shape(A("white", run: OnWhite)) + Shape(A("white too", run: "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>")) + Shape(A("black", run: "<a:solidFill><a:schemeClr val=\"dk1\"/></a:solidFill>")) + Shape(A("point"), "<p:ph idx=\"1\"/>")));
        Assert.Equal(["white", "white too", "point"], document.Blocks.Select(b => ((TextBlock)b).Text));
        Assert.IsType<ListItem>(document.Blocks[2]);
        Assert.Equal("black", Assert.Single(document.Hidden).Text);
    }

    [Fact]
    public void A_slide_may_turn_the_colours_round_again()
    {
        var document = Read(Dark(Shape(A("black", run: OnWhite)), "<p:clrMapOvr><a:overrideClrMapping bg1=\"lt1\" tx1=\"dk1\"/></p:clrMapOvr>"));
        Assert.Equal("black", Assert.Single(document.Hidden).Text); // its background is still that of the master
    }

    [Theory]
    [InlineData("<a:ln><a:noFill/></a:ln><a:noFill/>", true)]
    [InlineData("<a:ln><a:solidFill><a:srgbClr val=\"FF0000\"/></a:solidFill></a:ln><a:noFill/>", false)]
    [InlineData("<a:solidFill><a:srgbClr val=\"000000\"><a:alpha val=\"0\"/></a:srgbClr></a:solidFill>", true)]
    [InlineData("<a:solidFill><a:srgbClr val=\"FFFFFF\"><a:alpha val=\"100000\"/></a:srgbClr></a:solidFill>", true)]
    [InlineData("<a:solidFill><a:srgbClr val=\"FFFFFF\"><a:alpha val=\"50000\"/></a:srgbClr></a:solidFill>", false)]
    public void Letters_that_let_everything_through_are_not_seen(string run, bool hidden)
    {
        var document = Read(Pptx([Shape(A("x", run: run))]));
        Assert.Equal((hidden ? 0 : 1, hidden ? 1 : 0), (document.Blocks.Count, document.Hidden.Count));
    }

    [Theory]
    [InlineData("<a:noFill/>", 1, true)]
    [InlineData("", 0, true)]
    [InlineData("", 1, false)]
    public void A_shape_without_a_fill_shows_the_slide_behind_it(string fill, int index, bool hidden)
    {
        var shape = $"<p:sp><p:spPr>{fill}</p:spPr><p:style><a:fillRef idx=\"{index}\"/></p:style><p:txBody>{A("x", run: "<a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill>")}</p:txBody></p:sp>";
        Assert.Equal(hidden ? 1 : 0, Read(Pptx([shape])).Hidden.Count);
    }

    [Fact]
    public void Pictures_equations_and_far_places_outside_of_a_slide_are_set_apart()
    {
        const string far = "<a:xfrm><a:off x=\"3000000000\" y=\"0\"/><a:ext cx=\"100\" cy=\"100\"/></a:xfrm>";
        var document = Read(Pptx([Shape(A("far") + "<a:p><m:oMath><m:r><m:t>a+b</m:t></m:r></m:oMath></a:p>", properties: far)
            + $"<p:pic><p:nvPicPr><p:cNvPr id=\"1\" descr=\"a sign\"/></p:nvPicPr><p:spPr>{far}</p:spPr></p:pic>"]));
        Assert.Empty(document.Blocks);
        Assert.Equal(["far", "a+b", "a sign"], document.Hidden.Select(h => h.Text));
    }

    [Fact]
    public void Of_two_ways_to_say_a_thing_only_one_is_read()
    {
        const string white = "<a:rPr><a:solidFill><a:srgbClr val=\"FFFFFF\"/></a:solidFill></a:rPr>";
        var picture = "<p:pic><p:nvPicPr><p:cNvPr id=\"1\" descr=\"sheet\"/></p:nvPicPr></p:pic>";
        var document = Read(Pptx([Shape($"<a:p><mc:AlternateContent><mc:Choice><a:r>{white}<a:t>one</a:t></a:r></mc:Choice><mc:Fallback><a:r><a:t>two</a:t></a:r></mc:Fallback></mc:AlternateContent></a:p>")
            + $"<p:graphicFrame><a:graphic><a:graphicData><mc:AlternateContent><mc:Choice><p:oleObj>{picture}</p:oleObj></mc:Choice><mc:Fallback><p:oleObj>{picture}</p:oleObj></mc:Fallback></mc:AlternateContent></a:graphicData></a:graphic></p:graphicFrame>"]));
        Assert.Equal("sheet", ((Picture)Assert.Single(document.Blocks)).Description);
        Assert.Equal("one", Assert.Single(document.Hidden).Text);
    }

    [Fact]
    public void The_title_of_a_hidden_slide_is_not_its_name() =>
        Assert.Null(Read(Pptx([Slide(Shape(A("draft"), Title), "show=\"0\"")])).Pages[0].Name);

    [Fact]
    public void An_empty_value_in_a_chart_takes_nothing_with_it()
    {
        const string value = "<c:pt idx=\"0\"><c:v>{0}</c:v></c:pt>";
        var file = Pptx(["<p:graphicFrame><a:graphic><a:graphicData><c:chart r:id=\"c\"/></a:graphicData></a:graphic></p:graphicFrame>"], ("ppt/slides/_rels/slide1.xml.rels", Relations("c chart ../charts/chart1.xml")),
            ("ppt/charts/chart1.xml", Element("c:chartSpace", $"<c:chart><c:plotArea><c:barChart><c:ser><c:tx><c:v> </c:v></c:tx><c:cat><c:strCache>{string.Format(value, "Q1")}</c:strCache></c:cat><c:val><c:numCache>{string.Format(value, "42")}</c:numCache></c:val></c:ser></c:barChart></c:plotArea></c:chart>")));
        Assert.Equal(["Q1", "42"], ((Table)Assert.Single(Read(file).Blocks)).Cells.Select(c => c.Text));
    }

    [Fact]
    public void A_sign_of_an_equation_is_not_a_text()
    {
        var file = Pptx([Shape($"<a:p><m:oMath><m:d><m:dPr><m:sepChr m:val=\"{new string('x', 100_000)}\"/></m:dPr>{string.Concat(Enumerable.Repeat("<m:e/>", 100_000))}</m:d></m:oMath></a:p>")]);
        Assert.Equal("()", ((Paragraph)Assert.Single(Read(file).Blocks)).Text);
    }

    [Fact]
    public void A_title_of_a_chart_may_come_from_a_cell()
    {
        var file = Pptx(["<p:graphicFrame><a:graphic><a:graphicData><c:chart r:id=\"c\"/></a:graphicData></a:graphic></p:graphicFrame>"], ("ppt/slides/_rels/slide1.xml.rels", Relations("c chart ../charts/chart1.xml")),
            ("ppt/charts/chart1.xml", Element("c:chartSpace", "<c:chart><c:title><c:tx><c:strRef><c:f>Sheet1!$A$1</c:f><c:strCache><c:pt idx=\"0\"><c:v>Sales</c:v></c:pt></c:strCache></c:strRef></c:tx></c:title></c:chart>")));
        Assert.Equal("Sales", ((Paragraph)Assert.Single(Read(file).Blocks)).Text);
    }
}
