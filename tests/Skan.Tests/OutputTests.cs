using System.Globalization;
namespace Skan.Tests;

public class OutputTests
{
    private static string Markdown(params Block[] blocks) => new Document { Format = DocumentFormat.Text, Blocks = blocks }.ToMarkdown();

    [Fact]
    public void A_raised_digit_does_not_join_the_number_before_it()
    {
        var text = new Paragraph("art. 1092 of the act") { Spans = [new(8, 1, TextStyle.Superscript)] };
        Assert.Equal("art. 109² of the act\n", Markdown(text));
        Assert.Equal("art. 109² of the act\n", new Document { Format = DocumentFormat.Text, Blocks = [text] }.ToText());
    }

    [Fact]
    public void Letters_after_a_raised_digit_are_raised_in_plain_text()
    {
        var text = new Paragraph("art. 47930a and the 1st") { Spans = [new(8, 3, TextStyle.Superscript), new(21, 2, TextStyle.Superscript)] };
        var document = new Document { Format = DocumentFormat.Text, Blocks = [text] };
        Assert.Equal("art. 479³⁰ᵃ and the 1st\n", document.ToText());
        Assert.Equal("art. 479<sup>30a</sup> and the 1<sup>st</sup>\n", document.ToMarkdown());
        Assert.Equal(QuoteMatchKind.Exact, document.Locate("art. 479³⁰ᵃ and")[0].Kind);
    }

    [Fact]
    public void A_place_is_written_the_same_in_every_country()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
            Assert.Equal("[72, 90.5, 180.2, 104.123]", new Bounds(72, 90.5, 180.20000000000002, 104.1234).ToString());
            Assert.Equal("PageArea { Page = 3, Bounds = [1, 2, 3, 4] }", new PageArea(3, new(1, 2, 3, 4)).ToString());
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Text_cannot_become_a_tag_a_heading_or_a_column()
    {
        Assert.Equal("\\# not a heading\n", Markdown(new Paragraph("# not a heading")));
        Assert.Equal("text  \n\\# not a heading\n", Markdown(new Paragraph("text\n# not a heading")));
        Assert.Equal("&lt;script>x\n", Markdown(new Paragraph("<script>x")));
        Assert.Equal("| a\\|b |\n|---|\n", Markdown(new Table(1, 1, [new(0, 0, "a|b")])));
    }

    [Fact]
    public void Text_does_not_get_out_of_code_and_is_no_link()
    {
        static TextSpan[] Whole(string text) => [new(0, text.Length, TextStyle.Code)];
        const string tag = "a`<img src=x>", bars = "a|b\nc";
        Assert.Equal("``a`<img src=x>``\n", Markdown(new Paragraph(tag) { Spans = Whole(tag) }));
        Assert.Equal("| `a\\|b c` |\n|---|\n", Markdown(new Table(1, 1, [new(0, 0, bars) { Spans = Whole(bars) }])));
        Assert.Equal("| x**y**<br>z |\n|---|\n", Markdown(new Table(1, 1, [new(0, 0, "xy\nz") { Spans = [new(1, 2, TextStyle.Bold)] }])));
        Assert.StartsWith(new string('`', 101) + "\n", Markdown(new Code(new string('`', 100) + "\n<img src=x>")));
        Assert.Equal("![x]\\(https://example.com/?all)\n", Markdown(new Paragraph("![x](https://example.com/?all)")));
    }

    [Fact]
    public void Items_of_a_list_stay_together() =>
        Assert.Equal("- one\n    1. two\n\nafter\n", Markdown(new ListItem("one"), new ListItem("two") { Level = 1, Marker = "1." }, new Paragraph("after")));

    [Fact]
    public void Page_headers_are_left_out_unless_asked_for()
    {
        Block[] blocks = [new Paragraph("Signpost Ltd") { Role = BlockRole.PageHeader, Page = 1 }, new Paragraph("text") { Page = 1 }, new Paragraph("more") { Page = 2 }];
        var document = new Document { Format = DocumentFormat.Pdf, Blocks = blocks };
        Assert.Equal("text\n\nmore\n", document.ToMarkdown());
        Assert.Equal("<!-- page 1 -->\n\nSignpost Ltd\n\ntext\n\n<!-- page 2 -->\n\nmore\n", document.ToMarkdown(new() { PageHeadersAndFooters = true, PageMarkers = true }));
    }

    [Fact]
    public void A_merged_cell_is_found_in_every_place_it_covers()
    {
        var table = new Table(3, 2, [new(0, 0, "wide") { ColumnSpan = 2 }, new(1, 0, "tall") { RowSpan = 2 }, new(1, 1, "a"), new(2, 1, "b")]);
        Assert.Equal("wide", table[0, 1]!.Text);
        Assert.Equal("tall", table[2, 0]!.Text);
        Assert.Equal("b", table[2, 1]!.Text);
        Assert.Contains("rowspan=\"2\"", table.ToHtml());
    }

    [Fact]
    public void A_table_with_merged_cells_becomes_html_and_keeps_links_and_styles()
    {
        var table = new Table(2, 2,
        [
            new(0, 0, "Art. 1092 <b>") { ColumnSpan = 2, Spans = [new(8, 1, TextStyle.Superscript)] },
            new(1, 0, "terms\nof sale") { Spans = [new(0, 5, TextStyle.Bold) { Link = "https://example.com/a?b=1&c=\"2\"" }] },
            new(1, 1, "run") { Spans = [new(0, 3, TextStyle.None) { Link = "javascript:alert(1)" }] },
        ]) { HeaderRows = 1 };
        Assert.Equal("""
            <table>
            <tr><th colspan="2">Art. 109² &lt;b&gt;</th></tr>
            <tr><td><a href="https://example.com/a?b=1&amp;c=&quot;2&quot;"><b>terms</b></a><br>of sale</td><td>run</td></tr>
            </table>

            """.ReplaceLineEndings("\n"), Markdown(table));
        Assert.StartsWith("| Art. 109² &lt;b> |  |", table.ToMarkdown());
    }

    [Fact]
    public void Cells_that_are_not_there_leave_room_in_html()
    {
        // As a sheet gives it: nothing at B1 and B2, and A2 goes down over the row under it.
        var table = new Table(4, 4, [new(0, 0, "a"), new(0, 2, "c"), new(1, 0, "tall") { RowSpan = 2 }, new(1, 1, "x"), new(1, 2, "y"), new(2, 2, "z"), new(3, 1, "wide") { ColumnSpan = 2 }]);
        Assert.Equal("""
            <table>
            <tr><td>a</td><td></td><td>c</td></tr>
            <tr><td rowspan="2">tall</td><td>x</td><td>y</td></tr>
            <tr><td></td><td>z</td></tr>
            <tr><td></td><td colspan="2">wide</td></tr>
            </table>
            """.ReplaceLineEndings("\n"), table.ToHtml());
    }

    [Fact]
    public void Cells_far_apart_do_not_become_gigabytes_of_nothing()
    {
        // The corners of the largest sheet, a cell that covers all of it, and cells along a line across it.
        var corners = new Table(1_048_576, 16_384, [new(0, 0, "first") { RowSpan = 1_048_576, ColumnSpan = 16_384 }, new(0, 16_383, "right"), new(1_048_575, 16_383, "last")]);
        Assert.Equal("| first | right |\n|---|---|\n|  | last |", corners.ToMarkdown());
        Assert.InRange(corners.ToHtml().Length, 50, 200);
        var across = new Table(16_384, 16_384, [.. Enumerable.Range(0, 16_384).Select(i => new TableCell(i, i, $"{i}"))]);
        Assert.StartsWith("- 1, 1: 0\n- 2, 2: 1\n", across.ToMarkdown());
        Assert.All((string[])[across.ToMarkdown(), across.ToHtml(), across.ToCsv()], text => Assert.InRange(text.Length, 16_384, 1_000_000));
        Assert.InRange(new Table(1_000_000, 16_384, [.. Enumerable.Range(0, 1_000_000).Select(i => new TableCell(i, 16_383, "x"))]).ToCsv().Length, 1_000_000, 4_000_000);
    }

    [Theory]
    [InlineData("https://example.com/", "[x](https://example.com/)")]
    [InlineData("#part-2", "[x](#part-2)")]
    [InlineData("javascript:alert(1)", "x")]
    [InlineData("file://server/share/tool.exe", "x")]
    [InlineData("data:text/html,<b>", "x")]
    public void Only_links_that_lead_somewhere_harmless_are_written(string link, string expected) =>
        Assert.Equal(expected + "\n", Markdown(new Paragraph("x") { Spans = [new(0, 1, TextStyle.None) { Link = link }] }));

    [Fact]
    public void Csv_holds_no_formula_of_a_stranger() =>
        Assert.Equal("'=cmd|x,-5\r\n\"a \"\"b\"\"\",", new Table(2, 2, [new(0, 0, "=cmd|x"), new(0, 1, "-5"), new(1, 0, "a \"b\"")]).ToCsv());

    [Fact]
    public void Text_does_not_put_a_tag_or_a_link_together_from_its_parts()
    {
        static TextSpan[] Bold(int start, int length) => [new(start, length, TextStyle.Bold)];
        Assert.Equal("[click]\\(javascript:x)\n", new Document { Format = DocumentFormat.Text, Blocks = [new Paragraph("[click](javascript:x)") { Spans = Bold(0, 7) }] }.ToMarkdown(new() { Styles = false }));
        Assert.Equal("&lt;img src=x>\n", new Document { Format = DocumentFormat.Text, Blocks = [new Paragraph("<img src=x>") { Spans = Bold(1, 3) }] }.ToMarkdown(new() { Styles = false }));
        Assert.Equal("<**b**> 3 <\n", Markdown(new Paragraph("<b> 3 <") { Spans = Bold(1, 1) })); // no tag, for a mark stands between
        Assert.Equal("[click]\\(x) &lt;script>\n", Markdown(new Paragraph("[click]\r(x) <\rscript>")));
    }

    [Fact]
    public void Raised_digits_stay_raised_beside_a_space()
    {
        Assert.Equal("| 10\u00B3 |\n|---|\n", Markdown(new Table(1, 1, [new(0, 0, " 103 ") { Spans = [new(3, 1, TextStyle.Superscript)] }])));
        var far = new Table(20_000, 20_000, [.. Enumerable.Range(0, 20_000).Select(i => new TableCell(i, i, "a\r\n103") { Spans = [new(5, 1, TextStyle.Superscript)] })]);
        Assert.StartsWith("- 1, 1: a 10\u00B3\n", far.ToMarkdown());
    }

    [Fact]
    public void Far_cells_do_not_become_gigabytes_of_tabs()
    {
        static string Text(params Block[] blocks) => new Document { Format = DocumentFormat.Xlsx, Blocks = blocks }.ToText();
        Assert.Equal("a\t\tb\nc\n", Text(new Table(2, 3, [new(0, 0, "a"), new(0, 2, "b"), new(1, 0, "c")])));
        Assert.Equal(200_000, Text(new Table(100_000, 16_384, [.. Enumerable.Range(0, 100_000).Select(i => new TableCell(i, 16_383, "x"))])).Length);
        Assert.InRange(Text(new Table(16_384, 16_384, [.. Enumerable.Range(0, 16_384).Select(i => new TableCell(i, i, "x"))])).Length, 32_768, 100_000);
        var lines = Enumerable.Range(0, 100).Select(_ => (Block)new Table(1_000, 1_000, [.. Enumerable.Range(0, 1_000).Select(i => new TableCell(i, i, "x"))])).ToArray();
        Assert.InRange(Markdown(lines).Length, 100_000, 3_000_000);
    }
}
