using System.Diagnostics;
using System.Text;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

public class XlsxTests
{
    private const string Styles = """
        <styleSheet><numFmts><numFmt numFmtId="170" formatCode="#,##0.00\ &quot;zł&quot;"/><numFmt numFmtId="171" formatCode=";;;"/></numFmts>
        <fonts><font/><font><color rgb="FFFFFFFF"/></font></fonts><fills><fill><patternFill patternType="none"/></fill></fills>
        <cellXfs><xf numFmtId="0"/><xf numFmtId="14"/><xf numFmtId="170"/><xf numFmtId="9"/><xf numFmtId="171"/><xf numFmtId="0" fontId="1"/></cellXfs></styleSheet>
        """;

    private static readonly (string, string) StylePart = ("xl/styles.xml", Styles);

    private static Table One(Document document) => Assert.IsType<Table>(Assert.Single(document.Blocks));

    [Fact]
    public void Cells_have_the_text_people_see_and_the_number_behind_it()
    {
        var document = Read(Xlsx(["<sheetData><row r=\"2\"><c r=\"B2\" t=\"s\"><v>0</v></c><c r=\"C2\" s=\"1\"><v>45417</v></c><c r=\"D2\" s=\"2\"><v>1234.5</v></c><c r=\"E2\" s=\"3\"><f>1/2</f><v>0.5</v></c><c r=\"F2\" t=\"b\"><v>1</v></c></row></sheetData>"],
            ("xl/sharedStrings.xml", Strings("<r><t>Pri</t></r><r><rPr><b/></rPr><t>ce</t></r><rPh sb=\"0\" eb=\"1\"><t>reading</t></rPh>")), StylePart));
        var table = One(document);
        Assert.Equal(["Price", "2024-05-05", "1,234.50 zł", "50%", "TRUE"], table.Cells.Select(c => c.Text));
        Assert.Equal([null, 45417, 1234.5, 0.5, null], table.Cells.Select(c => c.Number));
        Assert.Equal(["B2", "C2", "D2", "E2", "F2"], table.Cells.Select(c => c.Address));
        Assert.Equal("=1/2", table.Cells[3].Formula);
        Assert.Equal(new TextSpan(3, 2, TextStyle.Bold), Assert.Single(table.Cells[0].Spans));
        Assert.Equal(("Sheet1", 1, "Sheet1"), (table.Name, document.PageCount, document.Pages[0].Name));
    }

    [Fact]
    public void A_shared_formula_moves_with_its_cell()
    {
        var table = One(Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"C1\"><f t=\"shared\" ref=\"C1:C2\" si=\"0\">SUM(A1:$B$1)*LOG10(2)&amp;\"A1\"</f><v>1</v></c></row><row r=\"2\"><c r=\"C2\"><f t=\"shared\" si=\"0\"/><v>2</v></c></row></sheetData>"])));
        Assert.Equal("=SUM(A2:$B$1)*LOG10(2)&\"A1\"", table.Cells[1].Formula);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_formula_whose_result_is_an_empty_text_is_left_out_and_said_so(string result)
    {
        var document = Read(Xlsx([$"<sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"B1\" t=\"str\"><f>IF(A1=1,\"\",A1)</f><v>{result}</v></c></row></sheetData>"]));
        Assert.Equal("1", Assert.Single(One(document).Cells).Text);
        Assert.Equal(WarningKind.LeftOut, Assert.Single(document.Warnings).Kind);
    }

    [Fact]
    public void Tables_apart_on_one_sheet_come_apart()
    {
        var document = Read(Xlsx([Cells(("A1", "name"), ("B1", "sum"), ("E1", "x"), ("F1", "y"), ("A2", "a"), ("B2", 1.0), ("E2", 1.0), ("F2", 2.0), ("A3", "b"), ("B3", 2.0), ("A9", "note"), ("B9", "end"))]));
        Assert.Equal([["name", "sum", "a", "1", "b", "2"], ["x", "y", "1", "2"], ["note", "end"]], document.Blocks.Cast<Table>().Select(t => t.Cells.Select(c => c.Text).ToArray()));
        // A form with an empty column between names and values is one table.
        Assert.Single(Read(Xlsx([Cells(("A1", "Name:"), ("C1", "Ann"), ("A2", "Town:"), ("C2", "Rome"))])).Blocks);
    }

    [Fact]
    public void Merged_cells_and_rows_that_stay_in_view()
    {
        var table = One(Read(Xlsx(["<sheetViews><sheetView><pane ySplit=\"1\" state=\"frozen\"/></sheetView></sheetViews>" + Cells(("A1", "wide"), ("C1", "z"), ("A2", 1.0), ("B2", 2.0), ("C2", 3.0)) + "<mergeCells><mergeCell ref=\"A1:B1\"/></mergeCells>"])));
        Assert.Equal((1, 2, 1), (table.HeaderRows, table.Cells[0].ColumnSpan, table.Cells[0].RowSpan));
        Assert.Equal(2, table.Cells[1].Column);
    }

    [Fact]
    public void Hidden_cells_and_sheets_are_set_apart()
    {
        var file = Xlsx(["<cols><col min=\"3\" max=\"3\" hidden=\"1\"/></cols><sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"C1\"><v>7</v></c><c r=\"D1\" s=\"5\" t=\"str\"><v>white</v></c><c r=\"E1\" s=\"4\"><v>13</v></c></row><row r=\"2\" hidden=\"1\"><c r=\"A2\"><v>8</v></c></row></sheetData>", Cells(("A1", "secret"))], StylePart);
        file = Zip([.. Unzip(file).Select(p => p.Name == "xl/workbook.xml" ? (p.Name, p.Text.Replace("sheetId=\"2\"", "sheetId=\"2\" state=\"hidden\"")) : p)]);
        var document = Read(file);
        Assert.Equal(["1"], One(document).Cells.Select(c => c.Text));
        Assert.Equal([(HiddenReason.Invisible, "13"), (HiddenReason.Marked, "7"), (HiddenReason.SameColour, "white"), (HiddenReason.Marked, "8"), (HiddenReason.Marked, "Sheet2\nsecret")], document.Hidden.Select(h => (h.Reason, h.Text.Replace("\r", ""))));
        Assert.Equal(5, ((Table)Read(file, new() { HiddenText = HiddenTextMode.Keep }).Blocks[0]).Cells.Count);
    }

    private static IEnumerable<(string Name, string Text)> Unzip(byte[] file)
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(file));
        foreach (var part in zip.Entries)
        {
            using var reader = new StreamReader(part.Open());
            yield return (part.FullName, reader.ReadToEnd());
        }
    }

    [Fact]
    public void Only_the_sheets_asked_for_are_read()
    {
        var document = Read(Xlsx([Cells(("A1", "one")), Cells(("A1", "two")), Cells(("A1", "three"))]), new() { FirstPage = 2, LastPage = 2 });
        Assert.Equal("two", One(document).Cells[0].Text);
        Assert.Equal((3, 2), (document.PageCount, Assert.Single(document.Pages).Number));
    }

    [Fact]
    public void Comments_and_links_of_cells()
    {
        var document = Read(Xlsx([Cells(("A1", "site")) + "<hyperlinks><hyperlink ref=\"A1\" r:id=\"l\"/></hyperlinks>"],
            ("xl/worksheets/_rels/sheet1.xml.rels", Relations("l hyperlink https://example.com/", "c comments ../comments1.xml")), ("xl/comments1.xml", "<comments><commentList><comment ref=\"A1\"><text><t>look here</t></text></comment></commentList></comments>")));
        Assert.Equal("https://example.com/", ((Table)document.Blocks[0]).Cells[0].Spans[0].Link);
        Assert.Equal((BlockRole.Comment, "A1: look here"), (document.Blocks[1].Role, ((Paragraph)document.Blocks[1]).Text));
    }

    [Fact]
    public void Two_cells_at_the_corners_of_a_sheet_make_no_giant()
    {
        var document = Read(Xlsx([Cells(("A1", "first"), ("XFD1048576", "last"))]));
        Assert.True(document.Blocks.Cast<Table>().Sum(t => (long)t.RowCount * t.ColumnCount) <= 4);
        Assert.Equal("XFD1048576", ((Table)document.Blocks[^1]).Cells[^1].Address);
        // The same with a diagonal, where every cell has a row and a column of its own.
        var strewn = string.Concat(Enumerable.Range(1, 5_000).Select(i => $"<row r=\"{i}\"><c r=\"{Skan.Office.SheetCells.Letters(i)}{i}\"><v>{i}</v></c></row>"));
        Assert.True(Read(Xlsx(["<sheetData>" + strewn + "</sheetData>"])).ToMarkdown().Length < 2_000_000);
    }

    [Fact]
    public void One_long_text_used_many_times_is_turned_away_quickly()
    {
        var cells = new StringBuilder("<sheetData><row r=\"1\">");
        for (var i = 1; i <= 10_000; i++) cells.Append("<c t=\"s\"><v>0</v></c>");
        var watch = Stopwatch.StartNew();
        Assert.Equal(ReadRejection.TooLarge, Refused(Xlsx([cells.Append("</row></sheetData>").ToString()], ("xl/sharedStrings.xml", Strings(new string('a', 1_000_000))))).Reason);
        Assert.True(watch.Elapsed < Patience.Seconds(10));
    }

    [Fact]
    public void Merged_areas_that_cover_everything_many_times_cost_what_they_cost()
    {
        var cells = string.Concat(Enumerable.Range(1, 2_000).Select(i => $"<row r=\"{i}\"><c r=\"A{i}\"><v>1</v></c><c r=\"B{i}\"><v>1</v></c></row>"));
        var merges = string.Concat(Enumerable.Range(1, 90_000).Select(i => $"<mergeCell ref=\"A1:XFD{1_000_000 + i % 9}\"/>"));
        var watch = Stopwatch.StartNew();
        Assert.Equal(ReadRejection.TooLarge, Refused(Xlsx(["<sheetData>" + cells + "</sheetData><mergeCells>" + merges + "</mergeCells>"])).Reason);
        Assert.True(watch.Elapsed < Patience.Seconds(20));
    }

    [Fact]
    public void A_million_groups_of_hidden_columns_cost_little()
    {
        var watch = Stopwatch.StartNew();
        var file = Xlsx(["<cols>" + new StringBuilder().Insert(0, "<col min=\"1\" max=\"16384\" hidden=\"1\"/>", 900_000) + "</cols>" + Cells(("A1", "x"))]);
        Assert.Equal("x", Assert.Single(Read(file).Hidden).Text);
        Assert.True(watch.Elapsed < Patience.Seconds(10), $"took {watch.Elapsed}");
    }

    [Fact]
    public void Cells_written_backwards_and_twice_come_in_order_and_as_they_were_written_last()
    {
        var rows = string.Concat(Enumerable.Range(0, 3_000).Select(i => $"<row r=\"{3_000 - i}\"><c r=\"B{3_000 - i}\"><v>{i}</v></c><c r=\"A{3_000 - i}\"><v>1</v></c></row>"));
        var table = One(Read(Xlsx(["<sheetData>" + rows + "<row r=\"7\"><c r=\"A7\"><v>70</v></c></row></sheetData>"])));
        Assert.Equal((6_000, "A1", "2999", "B3000", "0"), (table.Cells.Count, table.Cells[0].Address, table.Cells[1].Text, table.Cells[^1].Address, table.Cells[^1].Text));
        Assert.Equal(("A7", "70"), (table.Cells[12].Address, table.Cells[12].Text));
    }

    [Theory]
    [InlineData("0.00", 1.005, "1.01")]
    [InlineData("#,##0", 1234567, "1,234,567")]
    [InlineData("0.0%", 0.1234, "12.3%")]
    [InlineData("# ?/?", 1.5, "1 1/2")]
    [InlineData("[Red]-0;0", -5, "5")]
    [InlineData("0.00E+00", 12345, "1.23E+04")]
    [InlineData("h:mm AM/PM", 0.75, "6:00 PM")]
    [InlineData("[h]:mm", 1.5, "36:00")]
    [InlineData("yyyy-mm-dd hh:mm", 45417.5, "2024-05-05 12:00")]
    [InlineData("000-000", 123456, "123-456")]
    [InlineData("General", 0.1, "0.1")]
    [InlineData("General", 2.0 / 3, "0.666666667")]
    [InlineData("General", 259103.248642121, "259103.2486")]
    [InlineData("General", 123456789012.0, "1.23457E+11")]
    [InlineData("General", 0.000012345, "1.2345E-05")]
    [InlineData("General", -0.00001, "-0.00001")]
    [InlineData("[hh]:mm:ss", 0.0001234567, "00:00:11")]
    [InlineData("h:mm", 0.4166, "9:59")]
    [InlineData("[$-F800]dddd, mmmm dd, yyyy", 40258, "Sunday, March 21, 2010")]
    [InlineData("0;-0;\"none\"", 0, "none")]
    [InlineData("\"Q\"0", 3, "Q3")]
    [InlineData("0,,\"M\"", 12000000, "12M")]
    // The last day of the calendar, which contracts without an end have, and the first ones, when Excel counts a 29 February that never was.
    [InlineData("yyyy-mm-dd", 2958465, "9999-12-31")]
    [InlineData("yyyy-mm-dd hh:mm", 2958465.999, "9999-12-31 23:58")]
    [InlineData("yyyy-mm-dd", 2958466, "2958466")]
    [InlineData("ddd d mmm yyyy", 1, "Sun 1 Jan 1900")]
    [InlineData("ddd yyyy-mm-dd", 59, "Tue 1900-02-28")]
    [InlineData("ddd yyyy-mm-dd", 60, "Wed 1900-02-29")]
    [InlineData("ddd yyyy-mm-dd", 61, "Thu 1900-03-01")]
    [InlineData("yyyy-mm-dd", 45417.999999, "2024-05-05")]
    [InlineData("yyyy-mm-dd", 45417.99999999999, "2024-05-06")]
    [InlineData("h:mm:ss", 0.9999999, "0:00:00")]
    // Fractions: without a place for whole numbers, with something around them, and larger than eleven digits.
    [InlineData("?/?", 1.5, "3/2")]
    [InlineData("?/?", 0, "0/1")]
    [InlineData("0/10", 0.5, "5/10")]
    [InlineData("# ?/?\" cal\"", 2.25, "2 1/4 cal")]
    [InlineData("\"ca. \"# ?/8\\\"", -1.5, "-ca. 1 4/8\"")]
    [InlineData("# ?/?", 123456789012, "123456789012")]
    // Digits after the fifteenth are zeros, and a mantissa that is rounded up to ten becomes one.
    [InlineData("0", 1.23456789012345678e29, "123456789012346000000000000000")]
    [InlineData("0.0%", 1.23456789012345678e27, "123456789012346000000000000000.0%")]
    [InlineData("0.00E+00", 9.995, "1.00E+01")]
    [InlineData("0%", 1e307, "1E+307")]
    [InlineData("0.00E+00", 5e-324, "4.94E-324")]
    [InlineData("000000000000000000000000000000E+0", 1e29, "000000000000000000000000000100E+27")]
    [InlineData("[h]:mm;([h]:mm)", -1.5, "(36:00)")]
    [InlineData("[h]:mm", -1.5, "-36:00")]
    [InlineData("#.##", 1, "1.")]
    [InlineData("0.", 12, "12.")]
    [InlineData("#.##", 0.5, ".5")]
    public void Numbers_look_as_their_format_says(string code, double value, string text) => Assert.Equal(text, new Skan.Office.NumberFormat(code).Text(value, false));
}
