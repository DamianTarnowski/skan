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
    public void Text_cannot_become_a_tag_a_heading_or_a_column()
    {
        Assert.Equal("\\# not a heading\n", Markdown(new Paragraph("# not a heading")));
        Assert.Equal("&lt;script>x\n", Markdown(new Paragraph("<script>x")));
        Assert.Equal("| a\\|b |\n|---|\n", Markdown(new Table(1, 1, [new(0, 0, "a|b")])));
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
        Assert.Equal("'=cmd|x,-5\r\n\"a \"\"b\"\"\"", new Table(2, 2, [new(0, 0, "=cmd|x"), new(0, 1, "-5"), new(1, 0, "a \"b\"")]).ToCsv());
}
