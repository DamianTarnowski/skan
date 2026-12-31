using System.Diagnostics;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

public class OdsTests
{
    [Fact]
    public void A_formula_with_an_empty_result_is_left_out_with_a_word()
    {
        const string formula = "table:formula=\"of:=IF([.A1]=1;&quot;&quot;;[.A1])\"";
        var document = Read(Ods($"<table:table-row><table:table-cell office:value-type=\"float\" office:value=\"1\"><text:p>1</text:p></table:table-cell><table:table-cell {formula} office:value-type=\"string\" office:string-value=\"\"/>"
            + $"<table:table-cell {formula} office:value-type=\"string\"><text:p/></table:table-cell><table:table-cell {formula}/></table:table-row>"));
        // The last one says nothing about its result, so the program did not calculate.
        Assert.Equal(["1", "=IF(A1=1,\"\",A1)"], One(document).Cells.Select(c => c.Text));
        Assert.Equal("D1", One(document).Cells[^1].Address);
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut && w.Message.Contains("empty text"));
        Assert.Contains(document.Warnings, w => w.Message.Contains("did not calculate"));
    }

    private static Table One(Document document) => Assert.IsType<Table>(Assert.Single(document.Blocks));

    private static string Row(string cells, string attributes = "") => $"<table:table-row {attributes}>{cells}</table:table-row>";

    private static string Cell(string text, string attributes = "") => $"<table:table-cell {attributes}>{(text.Length > 0 ? $"<text:p>{text}</text:p>" : "")}</table:table-cell>";

    private static string Value(double value, string text = "", string attributes = "") => Cell(text, FormattableString.Invariant($"office:value-type=\"float\" office:value=\"{value}\" {attributes}"));

    [Fact]
    public void Cells_have_the_text_people_see_and_the_number_behind_it()
    {
        var document = Read(Ods(Row("<table:table-cell/>", "table:number-rows-repeated=\"3\"") + Row("<table:table-cell/>" + Cell("Price") + Value(1234.5, "1.234,50 zł") + Cell("5 May", "office:value-type=\"date\" office:date-value=\"2024-05-05\"")
            + Cell("", "office:value-type=\"date\" office:date-value=\"2024-05-05T12:00:00\"") + Cell("", "office:value-type=\"time\" office:time-value=\"PT36H30M00S\"") + Cell("", "office:value-type=\"boolean\" office:boolean-value=\"true\"")
            + Cell("", "office:value-type=\"percentage\" office:value=\"0.25\"") + Cell("", "office:value-type=\"string\" office:string-value=\"said\"") + Value(7))));
        var table = One(document);
        Assert.Equal(["Price", "1.234,50 zł", "5 May", "2024-05-05 12:00:00", "36:30:00", "TRUE", "25%", "said", "7"], table.Cells.Select(c => c.Text));
        Assert.Equal([null, 1234.5, 45417, 45417.5, 36.5 / 24, null, 0.25, null, 7], table.Cells.Select(c => c.Number));
        Assert.Equal(("B4", "J4"), (table.Cells[0].Address, table.Cells[^1].Address));
        Assert.Equal((DocumentFormat.Ods, "Data", 1), (document.Format, document.Pages[0].Name, document.PageCount));
    }

    [Theory]
    [InlineData("of:=SUM([.A1:.B2];[$Data.C1])", "=SUM(A1:B2,Data!C1)")]
    [InlineData("of:=IF([.A1]=\"a;b\";[$'My data'.$B$2];-1.5)", "=IF(A1=\"a;b\",'My data'!$B$2,-1.5)")]
    [InlineData("of:=SUM([$One.A1:$Three.B2])", "=SUM(One:Three!A1:B2)")]
    [InlineData("of:={1;2|3;4}", "={1,2;3,4}")]
    [InlineData("oooc:=[.A1]*2", "=A1*2")]
    [InlineData("msoxl:=A1&\"x\"", "=A1&\"x\"")]
    [InlineData("of:=['file:///other.ods'#$Data.A1]", null)]
    [InlineData("of:=[.A1", null)]
    [InlineData("nothing", null)]
    public void Formulas_are_written_as_in_Excel(string written, string? expected)
    {
        var table = One(Read(Ods(Row(Value(1, "1", $"table:formula=\"{written.Replace("&", "&amp;").Replace("\"", "&quot;")}\"")))));
        Assert.Equal(expected, table.Cells[0].Formula);
    }

    [Fact]
    public void Merged_repeated_and_covered_cells()
    {
        var table = One(Read(Ods("<table:table-header-rows>" + Row(Cell("wide", "table:number-columns-spanned=\"2\" table:number-rows-spanned=\"1\"") + "<table:covered-table-cell/>" + Cell("z")) + "</table:table-header-rows>"
            + Row(Value(1, "1", "table:number-columns-repeated=\"3\""), "table:number-rows-repeated=\"2\"") + Row("<table:table-cell table:number-columns-repeated=\"16384\"/>", "table:number-rows-repeated=\"1048573\""))));
        Assert.Equal((1, 2, 2), (table.HeaderRows, table.Cells[0].ColumnSpan, table.Cells[1].Column));
        Assert.Equal(["A1", "C1", "A2", "B2", "C2", "A3", "B3", "C3"], table.Cells.Select(c => c.Address));
    }

    [Fact]
    public void Hidden_rows_columns_and_sheets_are_set_apart()
    {
        var file = Open("spreadsheet", "<table:table table:name=\"a\"><table:table-column/><table:table-column table:visibility=\"collapse\"/>" + Row(Value(1, "1") + Value(2, "2")) + Row(Value(3, "3"), "table:visibility=\"filter\"") + "</table:table>"
            + "<table:table table:name=\"b\" table:style-name=\"T\">" + Row(Cell("secret")) + "</table:table>", "<style:style style:name=\"T\" style:family=\"table\"><style:table-properties table:display=\"false\"/></style:style>");
        var document = Read(file);
        Assert.Equal(["1"], One(document).Cells.Select(c => c.Text));
        Assert.Equal(["2\n3", "b\nsecret"], document.Hidden.Select(h => h.Text.Replace("\r", "")));
        Assert.Equal(2, Read(file, new() { HiddenText = HiddenTextMode.Keep }).Blocks.Count);
    }

    [Fact]
    public void Comments_links_shapes_and_rows_that_stay_in_view()
    {
        var document = Read(Ods(Row("<table:table-cell><office:annotation><dc:creator>Ann</dc:creator><text:p>look here</text:p></office:annotation><text:p><text:a xlink:href=\"https://example.com/\">site</text:a></text:p></table:table-cell>"
                + "<table:table-cell><draw:custom-shape><text:p>in a shape</text:p></draw:custom-shape><text:p>x</text:p></table:table-cell>") + Row(Value(1, "1") + Value(2, "2")), "",
            ("settings.xml", "<office:document-settings NAMES><office:settings><config:config-item-set><config:config-item-map-indexed config:name=\"Views\"><config:config-item-map-entry><config:config-item-map-named config:name=\"Tables\"><config:config-item-map-entry config:name=\"Data\">"
                + "<config:config-item config:name=\"VerticalSplitMode\">2</config:config-item><config:config-item config:name=\"VerticalSplitPosition\">1</config:config-item></config:config-item-map-entry></config:config-item-map-named></config:config-item-map-entry></config:config-item-map-indexed></config:config-item-set></office:settings></office:document-settings>")));
        var table = Assert.IsType<Table>(document.Blocks[0]);
        Assert.Equal((1, "https://example.com/"), (table.HeaderRows, Assert.Single(table.Cells[0].Spans).Link));
        Assert.Contains(document.Blocks, b => b is Paragraph { Text: "in a shape" });
        Assert.StartsWith("A1: ", Assert.IsType<Paragraph>(document.Blocks.Single(b => b.Role == BlockRole.Comment)).Text);
    }

    [Fact]
    public void Letters_in_their_own_colour_are_seen_when_they_are_outlines()
    {
        string Style(string name, string more) => $"<style:style style:name=\"{name}\" style:family=\"text\"><style:text-properties fo:color=\"#000000\" fo:background-color=\"#000000\" {more}/></style:style>";
        var document = Read(Ods(Row(Cell("<text:span text:style-name=\"A\">seen</text:span>") + Cell("<text:span text:style-name=\"B\">not</text:span>")), Style("A", "style:text-outline=\"true\"") + Style("B", "")));
        Assert.Equal(("seen", "not"), (One(document).Cells[0].Text, Assert.Single(document.Hidden).Text));
    }

    [Fact]
    public void Letters_with_a_colour_of_their_own_are_seen_in_a_cell_whose_letters_are_not()
    {
        const string styles = "<style:style style:name=\"W\" style:family=\"table-cell\"><style:text-properties fo:color=\"#ffffff\"/></style:style><style:style style:name=\"B\" style:family=\"text\"><style:text-properties fo:color=\"#000000\"/></style:style>";
        var document = Read(Ods(Row(Cell("<text:span text:style-name=\"B\">seen</text:span> not", "table:style-name=\"W\"") + Cell("  <text:span text:style-name=\"B\">one</text:span></text:p><text:p>white</text:p><text:p><text:span text:style-name=\"B\">two</text:span>", "table:style-name=\"W\"")
            + Cell("nothing", "table:style-name=\"W\"")), styles));
        Assert.Equal(["seen", "one\n\ntwo"], One(document).Cells.Select(c => c.Text));
        Assert.Equal(["not", "white", "nothing"], document.Hidden.Select(h => h.Text));
    }

    [Theory]
    [InlineData("rows")]
    [InlineData("columns")]
    [InlineData("merged")]
    [InlineData("hidden")]
    [InlineData("formula")]
    [InlineData("groups")]
    [InlineData("long text")]
    [InlineData("long text in white")]
    public void A_file_made_to_hurt_ends_soon(string trap)
    {
        const string most = "2147483647";
        var file = Ods(trap switch
        {
            "rows" => Row(Value(1, "1"), $"table:number-rows-repeated=\"{most}\""),
            "columns" => string.Concat(Enumerable.Repeat(Row(Value(1, "1", $"table:number-columns-repeated=\"{most}\"")), 2_000)),
            "merged" => Row(Cell("", $"table:number-columns-spanned=\"{most}\" table:number-rows-spanned=\"{most}\" table:number-columns-repeated=\"{most}\""), $"table:number-rows-repeated=\"{most}\""),
            "hidden" => string.Concat(Enumerable.Repeat($"<table:table-column table:visibility=\"collapse\" table:number-columns-repeated=\"1000\"/>", 50_000)) + Row(Cell("x")),
            "formula" => Row(Value(1, "1", $"table:formula=\"of:={string.Concat(Enumerable.Repeat("[.A1]", 20_000))}\" table:number-columns-repeated=\"16384\""), "table:number-rows-repeated=\"1000\""),
            "long text" => Row(Cell(new string('a', 1_000_000), "table:number-columns-repeated=\"16384\"")),
            "long text in white" => Row(Cell(new string('a', 1_000_000), "table:style-name=\"W\" table:number-columns-repeated=\"16384\"")),
            _ => string.Concat(Enumerable.Repeat("<table:table-row-group>", 100_000)),
        }, "<style:style style:name=\"W\" style:family=\"table-cell\"><style:text-properties fo:color=\"#ffffff\"/></style:style>");
        var watch = Stopwatch.StartNew();
        var result = Document.Read(file);
        // A text that stands in a thousand cells is counted a thousand times.
        if (trap.StartsWith("long", StringComparison.Ordinal)) Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(result).Reason);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, Patience.Seconds(20));
    }

    [Theory]
    [InlineData("four cells")]
    [InlineData("without texts")]
    [InlineData("white")]
    [InlineData("hidden")]
    [InlineData("wide")]
    public void A_row_that_says_it_stands_a_million_times_is_refused_before_it_is_made(string trap)
    {
        const string most = "table:number-rows-repeated=\"2147483647\"";
        var four = string.Concat(Enumerable.Repeat(trap == "without texts" ? Value(1) : trap == "white" ? Cell("a", "table:style-name=\"W\"") : Value(1, "1"), 4));
        var file = Ods(trap == "wide" ? string.Concat(Enumerable.Repeat(Row(Value(1, "1", "table:number-columns-repeated=\"16384\"")), 2_000)) : Row(four, most + (trap == "hidden" ? " table:visibility=\"collapse\"" : "")),
            "<style:style style:name=\"W\" style:family=\"table-cell\"><style:text-properties fo:color=\"#ffffff\"/></style:style>");
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(ReadRejection.TooLarge, Refused(file).Reason);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, trap == "wide" ? 400_000_000 : 5_000_000);
    }

    [Fact]
    public void Rows_and_cells_that_stand_many_times_are_all_there()
    {
        // A column filled to its end, and below other rows merged cells with nothing in them, as LibreOffice writes them down to the last row.
        var table = One(Read(Ods(Row(Value(0, "0"), "table:number-rows-repeated=\"1048576\""))));
        Assert.Equal((1_048_576, "A1048576", "0"), (table.Cells.Count, table.Cells[^1].Address, table.Cells[^1].Text));
        table = One(Read(Ods(Row(Cell("a") + Cell("b", "table:number-columns-repeated=\"3\""), "table:number-rows-repeated=\"5000\"") + Row(Cell("", "table:number-columns-spanned=\"2\" table:number-rows-spanned=\"1\"") + "<table:covered-table-cell/>", "table:number-rows-repeated=\"1043576\""))));
        Assert.Equal((20_000, 5_000, 4), (table.Cells.Count, table.RowCount, table.ColumnCount));
        Assert.Equal(("C4999", "b"), (table.Cells[^6].Address, table.Cells[^6].Text));
        // What is counted is the text of each of them.
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(Ods(Row(Cell("0123456789"), "table:number-rows-repeated=\"1001\"")), null, new() { MaxCharacters = 10_000 }));
        Assert.Equal(1_000, One(Strict.Read(Ods(Row(Cell("0123456789"), "table:number-rows-repeated=\"1000\"")), null, new() { MaxCharacters = 10_004 })).Cells.Count);
    }

    [Fact]
    public void Slides_are_pages_with_a_title_and_the_words_of_the_speaker()
    {
        var document = Read(Open("presentation", "<draw:page draw:name=\"p1\"><draw:frame svg:x=\"1in\" svg:y=\"1in\" svg:width=\"2in\" svg:height=\"1in\"><draw:text-box><text:p>body</text:p></draw:text-box></draw:frame>"
            + "<draw:frame presentation:class=\"title\"><draw:text-box><text:p>Title</text:p></draw:text-box></draw:frame><presentation:notes><draw:frame><draw:text-box><text:p>say this</text:p></draw:text-box></draw:frame></presentation:notes></draw:page>"
            + "<draw:page draw:name=\"p2\" draw:style-name=\"H\"><draw:frame><draw:text-box><text:p>skipped</text:p></draw:text-box></draw:frame></draw:page>",
            "<style:style style:name=\"H\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:visibility=\"hidden\"/></style:style>"));
        Assert.Equal((DocumentFormat.Odp, 2, "Title"), (document.Format, document.PageCount, document.Pages[0].Name));
        Assert.Equal("Title", Assert.IsType<Heading>(document.Blocks[0]).Text);
        Assert.Equal(new Bounds(72, 72, 216, 144), document.Blocks[1].Bounds);
        Assert.Equal((BlockRole.SpeakerNotes, 3), (document.Blocks[2].Role, document.Blocks.Count));
        Assert.Equal("skipped", Assert.Single(document.Hidden).Text);
    }
}
