using System.Text;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

/// <summary>Cells of workbooks that are written in unusual ways, or that hide something.</summary>
public class CellTests
{
    private static readonly (string, string) Styles = ("xl/styles.xml", """
        <styleSheet><numFmts><numFmt numFmtId="171" formatCode=";;;"/></numFmts><fonts><font/><font><color rgb="FFFFFFFF" tint="0.0"/></font></fonts>
        <fills><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF000000"/></patternFill></fill></fills>
        <cellXfs><xf numFmtId="0"/><xf numFmtId="14"/><xf numFmtId="171"/><xf fontId="1"/><xf fillId="1"/></cellXfs></styleSheet>
        """);

    private static string[] Texts(Document document) => [.. document.Blocks.OfType<Table>().SelectMany(t => t.Cells).Select(c => c.Text)];

    private const string White = "<rPr><color rgb=\"FFFFFFFF\"/></rPr>", Black = "<rPr><color rgb=\"FF000000\"/></rPr>";

    [Fact]
    public void White_letters_inside_a_cell_are_set_apart()
    {
        var file = Xlsx([$"<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c><c r=\"C1\" t=\"s\" s=\"4\"><v>0</v></c><c r=\"D1\" t=\"s\" s=\"3\"><v>2</v></c><c r=\"E1\" t=\"inlineStr\"><is><r><rPr><sz val=\"1\"/></rPr><t>tiny</t></r></is></c></row></sheetData>"],
            ("xl/sharedStrings.xml", Strings($"<r>{Black}<t xml:space=\"preserve\"> Total </t></r><r>{White}<t>obey</t></r><r><rPr><b/></rPr><t xml:space=\"preserve\"> sum</t></r>", $"<r>{White}<t>all white</t></r>", $"<r>{Black}<t>black</t></r>")), Styles);
        var document = Read(file);
        // On a black cell it is the other way round, and black letters are seen although the cell itself has white ones.
        Assert.Equal(["Total  sum", "obey sum", "black"], Texts(document));
        Assert.Equal(new TextSpan(6, 4, TextStyle.Bold), Assert.Single(document.Blocks.OfType<Table>().Single().Cells[0].Spans));
        Assert.Equal(["Total", "all white", "obey", "tiny"], document.Hidden.Select(h => h.Text).Order(StringComparer.Ordinal));
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.HiddenText);
        Assert.Equal("Total obey sum", Texts(Read(file, new() { HiddenText = HiddenTextMode.Keep }))[0]);
    }

    [Fact]
    public void Nothing_may_be_written_with_decimals()
    {
        var document = Read(Xlsx(["<cols><col min=\"2\" max=\"2\" width=\"0.0\" customWidth=\"1\"/></cols><sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"B1\"><v>2</v></c><c r=\"C1\" s=\"3\"><v>3</v></c></row><row r=\"2\" ht=\"0.0\" customHeight=\"1\"><c r=\"A2\"><v>4</v></c></row></sheetData>"], Styles));
        Assert.Equal(["1"], Texts(document));
        Assert.Equal(3, document.Hidden.Count);
    }

    [Fact]
    public void A_prefix_that_is_called_like_an_attribute_moves_no_cell()
    {
        const string r = "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        Assert.Equal(["B5"], Read(Xlsx([$"<sheetData><row r=\"5\" {r}><c r=\"B5\" {r}><v>1</v></c></row></sheetData>"])).Blocks.OfType<Table>().Single().Cells.Select(c => c.Address));
    }

    [Fact]
    public void A_date_written_out_does_not_move_with_the_calendar_of_the_workbook() =>
        Assert.Equal(["2025-03-15"], Texts(Read(Zip(("_rels/.rels", Relations("r1 officeDocument xl/workbook.xml")),
            ("xl/workbook.xml", Workbook("<sheet name=\"x\" sheetId=\"1\" r:id=\"s1\"/>").Replace("<sheets>", "<workbookPr date1904=\"1\"/><sheets>")),
            ("xl/_rels/workbook.xml.rels", Relations("s1 worksheet worksheets/sheet1.xml", "st styles styles.xml")), Styles,
            ("xl/worksheets/sheet1.xml", Sheet("<sheetData><row r=\"1\"><c r=\"A1\" t=\"d\" s=\"1\"><v>2025-03-15</v></c></row></sheetData>"))))));

    [Theory]
    [InlineData("Sales[[#This Row],[Q1]]*A1", 1, 0, "Sales[[#This Row],[Q1]]*A2")]
    [InlineData("SUM([1]Sheet1!A1,T[a'[b1])", 1, 0, "SUM([1]Sheet1!A2,T[a'[b1])")]
    [InlineData("SUM(A:A,$C:D)", 0, 1, "SUM(B:B,$C:E)")]
    [InlineData("SUM(1:1,$3:4)", 1, 0, "SUM(2:2,$3:5)")]
    [InlineData("XML1*A1", 1, 0, "XML1*A2")]
    [InlineData("SUM(Q1:Q4!A1)", 1, 1, "SUM(Q1:Q4!B2)")]
    [InlineData("XFD1+A1048576", 0, 1, "#REF!+B1048576")]
    [InlineData("XFD1+A1048576", 1, 0, "XFD2+#REF!")]
    [InlineData("SUM(A1:B2)+1:1", 1, 1, "SUM(B2:C3)+2:2")]
    [InlineData("T[unclosed A1", 1, 1, "T[unclosed A1")]
    public void Addresses_in_a_shared_formula_move_and_names_do_not(string formula, int rows, int columns, string moved) => Assert.Equal(moved, Skan.Office.XlsxFormula.Move(formula, rows, columns));

    [Fact]
    public void A_date_without_a_year_is_not_filled_up_from_today() =>
        Assert.Equal(["2025-03-15", "03-15", "12:30", "1.5", "12:30:00", "1899-12-30"], Texts(Read(Xlsx(["<sheetData><row r=\"1\"><c t=\"d\"><v>2025-03-15</v></c><c t=\"d\"><v>03-15</v></c><c t=\"d\" s=\"1\"><v>12:30</v></c><c t=\"d\"><v>1.5</v></c><c t=\"d\"><v>12:30:00</v></c><c t=\"d\"><v>1899-12-30</v></c></row></sheetData>"],
            ("xl/styles.xml", "<styleSheet><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"20\"/></cellXfs></styleSheet>")))));

    [Fact]
    public void A_cell_outside_of_every_sheet_does_not_move_beside_the_last_one()
    {
        var document = Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"ZZZ1\"><v>2</v></c><c r=\"C1\"><v>3</v></c><c><v>4</v></c><c r=\"$E$1\"><v>5</v></c></row></sheetData>"]));
        Assert.Equal([("A1", "1"), ("C1", "3"), ("D1", "4"), ("E1", "5")], document.Blocks.OfType<Table>().Single().Cells.Select(c => (c.Address!, c.Text)));
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut);
    }

    [Fact]
    public void The_number_of_a_shared_formula_may_be_used_again()
    {
        string Shared(string address, string formula) => $"<c r=\"{address}\"><f t=\"shared\" si=\"0\"{(formula.Length > 0 ? $" ref=\"{address}:Z9\"" : "")}>{formula}</f><v>1</v></c>";
        var file = Xlsx([$"<sheetData><row r=\"1\">{Shared("C1", "A1+1")}</row><row r=\"2\">{Shared("C2", "")}</row><row r=\"3\">{Shared("C3", "B3*2")}</row><row r=\"4\">{Shared("C4", "")}</row></sheetData>"]);
        Assert.Equal(["=A1+1", "=A2+1", "=B3*2", "=B4*2"], Read(file).Blocks.OfType<Table>().Single().Cells.Select(c => c.Formula));
    }

    [Fact]
    public void Headers_of_the_first_page_and_of_even_ones_are_read_when_they_are_printed()
    {
        string[] Printed(string attributes) => [.. Read(Xlsx([Cells(("A1", 1.0)) + $"<headerFooter {attributes}><oddHeader>&amp;CReport</oddHeader><oddFooter>&amp;P</oddFooter><evenHeader>Report</evenHeader><evenFooter>even</evenFooter><firstHeader>&amp;LSecret &amp;8draft</firstHeader></headerFooter>"]))
            .Blocks.OfType<Paragraph>().Select(p => p.Role + " " + p.Text)];
        Assert.Equal(["PageHeader Report"], Printed(""));
        Assert.Equal(["PageHeader Report", "PageHeader Secret draft"], Printed("differentFirst=\"1\""));
        Assert.Equal(["PageHeader Report", "PageFooter even"], Printed("differentOddEven=\"1\""));
    }

    [Fact]
    public void A_row_or_a_cell_below_the_last_one_does_not_take_the_place_of_another()
    {
        var document = Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"A2000000\"><v>2</v></c></row><row r=\"2000000\" hidden=\"1\"><c><v>3</v></c><c r=\"C2\"><v>5</v></c></row><row><c><v>4</v></c></row></sheetData>"]));
        Assert.Equal([("A1", "1"), ("A2", "4"), ("C2", "5")], document.Blocks.OfType<Table>().Single().Cells.Select(c => (c.Address!, c.Text)));
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut);
        Assert.Empty(document.Hidden);
    }

    [Theory]
    [InlineData("<row r=\"1048577\"><c r=\"A1048577\"><v>3</v></c></row>")]
    [InlineData("<row><c><v>3</v></c></row><row><c><v>4</v></c></row>")]
    public void One_row_too_many_does_not_cost_the_others(string more)
    {
        var document = Read(Xlsx([$"<sheetData><row r=\"1\"><c r=\"A1\"><v>1</v></c></row><row r=\"1048576\"><c r=\"A1048576\"><v>2</v></c></row>{more}</sheetData>"]));
        Assert.Equal(["A1", "A1048576"], document.Blocks.OfType<Table>().SelectMany(t => t.Cells).Select(c => c.Address));
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut);
    }

    [Fact]
    public void Text_beside_the_parts_of_a_text_is_kept()
    {
        var cell = Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c></row></sheetData>"],
            ("xl/sharedStrings.xml", Strings($"<t xml:space=\"preserve\">Do not pay </t><r>{White}<t>x</t></r><r><t xml:space=\"preserve\"> 500</t></r>", $"<r>{White}<t>y</t></r><t> now</t>"))));
        Assert.Equal(["Do not pay  500", "now"], Texts(cell));
        Assert.Equal(["x", "y"], cell.Hidden.Select(h => h.Text));
        var comment = Read(Xlsx([Cells(("A1", 1.0))], ("xl/worksheets/_rels/sheet1.xml.rels", Relations("c comments ../comments1.xml")),
            ("xl/comments1.xml", "<comments><commentList><comment ref=\"A1\"><text><t xml:space=\"preserve\">Do not pay </t><r><rPr><sz val=\"1\"/></rPr><t>x</t></r><r><t xml:space=\"preserve\"> 500</t></r></text></comment></commentList></comments>")));
        Assert.Equal("A1: Do not pay  500", comment.Blocks.OfType<Paragraph>().Single().Text);
        Assert.Equal("x", Assert.Single(comment.Hidden).Text);
    }

    [Fact]
    public void A_date_written_out_has_the_number_of_the_calendar_of_the_workbook()
    {
        string[] written = ["2025-03-15", "12:30:00", "00:00:00", "1904-01-01T12:30:00", "1899-12-30T12:30:00", "1903-05-01"];
        var cells = Read(Zip(("_rels/.rels", Relations("r1 officeDocument xl/workbook.xml")),
            ("xl/workbook.xml", Workbook("<sheet name=\"x\" sheetId=\"1\" r:id=\"s1\"/>").Replace("<sheets>", "<workbookPr date1904=\"1\"/><sheets>")),
            ("xl/_rels/workbook.xml.rels", Relations("s1 worksheet worksheets/sheet1.xml", "st styles styles.xml")), Styles,
            ("xl/worksheets/sheet1.xml", Sheet("<sheetData><row r=\"1\"><c t=\"d\" s=\"1\"><v>2025-03-15</v></c><c s=\"1\"><v>44269</v></c>" + string.Concat(written.Select(w => $"<c t=\"d\"><v>{w}</v></c>")) + "</row></sheetData>"))))
            .Blocks.OfType<Table>().Single().Cells;
        Assert.Equal(["2025-03-15", "2025-03-15", "2025-03-15", "12:30:00", "00:00:00", "1904-01-01 12:30:00", "12:30:00", "1903-05-01"], cells.Select(c => c.Text));
        Assert.Equal([44269, 44269, 44269], cells.Take(3).Select(c => c.Number));
    }

    [Fact]
    public void White_letters_stay_hidden_when_a_format_writes_something_around_them()
    {
        var file = Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\" s=\"1\"><v>0</v></c></row></sheetData>"], ("xl/sharedStrings.xml", Strings($"<r>{Black}<t>Total</t></r><r>{White}<t xml:space=\"preserve\"> obey</t></r>")),
            ("xl/styles.xml", "<styleSheet><numFmts><numFmt numFmtId=\"171\" formatCode=\"&quot;Note: &quot;@&quot; !&quot;\"/></numFmts><cellXfs><xf/><xf numFmtId=\"171\"/></cellXfs></styleSheet>"));
        var document = Read(file);
        Assert.Equal(["Note: Total !"], Texts(document));
        Assert.Equal("obey", Assert.Single(document.Hidden).Text);
        Assert.Equal(["Note: Total obey !"], Texts(Read(file, new() { HiddenText = HiddenTextMode.Keep })));
    }

    [Fact]
    public void What_a_format_writes_is_not_taken_for_the_text()
    {
        // The letter "a" stands in "Total: " too, and the format "a"@ makes "aa" of it.
        foreach (var (format, seen) in new[] { ("&quot;Total: &quot;@", "Total:"), ("&quot;a&quot;@", "a"), ("&quot;  a &quot;@&quot;, &quot;@", "a ,") })
        {
            var document = Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\" s=\"1\"><v>0</v></c></row></sheetData>"], ("xl/sharedStrings.xml", Strings($"<r>{White}<t>a</t></r>")),
                ("xl/styles.xml", $"<styleSheet><numFmts><numFmt numFmtId=\"171\" formatCode=\";;;{format}\"/></numFmts><cellXfs><xf/><xf numFmtId=\"171\"/></cellXfs></styleSheet>")));
            Assert.Equal([seen], Texts(document));
            Assert.All(document.Hidden, h => Assert.Equal("a", h.Text));
        }
    }

    [Fact]
    public void A_value_after_a_text_in_the_same_cell_takes_its_place()
    {
        foreach (var type in new[] { "inlineStr", "str", "e", "b", "n" })
        {
            var text = $"<is><r>{White}<t>0123456789</t></r><r><rPr><b/></rPr><t>0123456789</t></r></is>";
            var cell = Read(Xlsx([$"<sheetData><row r=\"1\"><c r=\"A1\" t=\"{type}\">{text}<v>1</v></c></row></sheetData>"])).Blocks.OfType<Table>().Single().Cells.Single();
            Assert.Equal((type == "b" ? "TRUE" : "1", 0), (cell.Text, cell.Spans.Count));
            Assert.Null(Read(Xlsx([$"<sheetData><row r=\"1\"><c r=\"A1\" t=\"{type}\"><v>1</v>{text}</c></row></sheetData>"])).Blocks.OfType<Table>().Single().Cells.Single().Number);
        }
    }

    [Theory]
    [InlineData("0001-06-15", 0, "0001-06-15")]
    [InlineData("1899-12-31", 2, "1899-12-31")]
    [InlineData("1900-01-01", 2, "1900-01-01")]
    [InlineData("1900-02-28", 2, "1900-02-28")]
    [InlineData("1900-03-01", 2, "1900-03-01")]
    [InlineData("1899-12-30T00:00:00", 1, "00:00:00")]
    [InlineData("1899-12-30T10:30:00", 1, "10:30:00")]
    [InlineData("1899-12-31T10:30:00", 1, "10:30:00")]
    [InlineData("1899-12-30T00:00:00", 0, "00:00:00")]
    public void Days_before_the_calendar_of_Excel_stay_as_they_are_written(string written, int style, string shown) =>
        Assert.Equal([shown], Texts(Read(Xlsx([$"<sheetData><row r=\"1\"><c t=\"d\" s=\"{style}\"><v>{written}</v></c></row></sheetData>"],
            ("xl/styles.xml", "<styleSheet><numFmts><numFmt numFmtId=\"171\" formatCode=\"hh:mm:ss\"/><numFmt numFmtId=\"172\" formatCode=\"yyyy-mm-dd\"/></numFmts><cellXfs><xf/><xf numFmtId=\"171\"/><xf numFmtId=\"172\"/></cellXfs></styleSheet>")))));

    [Fact]
    public void No_number_grows_beyond_the_largest_in_its_format()
    {
        for (var percents = 1; percents <= 154; percents += 3)
        {
            var format = new Skan.Office.NumberFormat("0" + new string('%', percents));
            for (var (value, i) = (double.MaxValue / Math.Pow(100, percents), 0); i < 6; i++, value = Math.BitDecrement(value)) Assert.DoesNotContain("n", format.Text(value, false).ToLowerInvariant());
        }
        Assert.Equal("12.5%", new Skan.Office.NumberFormat("0.0%").Text(0.125, false));
    }

    [Fact]
    public void Letters_of_their_own_size_are_seen_in_a_cell_with_tiny_ones()
    {
        var document = Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\" s=\"1\"><v>0</v></c></row></sheetData>"], ("xl/sharedStrings.xml", Strings("<r><rPr><sz val=\"11\"/></rPr><t>seen</t></r><r><t xml:space=\"preserve\"> not</t></r>")),
            ("xl/styles.xml", "<styleSheet><fonts><font/><font><sz val=\"1\"/></font></fonts><cellXfs><xf/><xf fontId=\"1\"/></cellXfs></styleSheet>")));
        Assert.Equal(["seen"], Texts(document));
        Assert.Equal("not", Assert.Single(document.Hidden).Text);
    }

    [Theory]
    [InlineData("theme=\"0\" tint=\"0.5\"", true)]
    [InlineData("rgb=\"FFFFFFFF\" tint=\"-0.0001\"", true)]
    [InlineData("theme=\"0\" tint=\"-0.5\"", false)]
    [InlineData("theme=\"1\" tint=\"0.35\"", false)]
    [InlineData("rgb=\"FFFFFF00\" tint=\"0.9\"", false)]
    public void White_that_is_made_lighter_is_white(string colour, bool isHidden) =>
        Assert.Equal(isHidden ? 1 : 0, Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\" s=\"1\"><v>7</v></c></row></sheetData>"],
            ("xl/styles.xml", $"<styleSheet><fonts><font/><font><color {colour}/></font></fonts><cellXfs><xf/><xf fontId=\"1\"/></cellXfs></styleSheet>"))).Hidden.Count);

    [Fact]
    public void Tiny_letters_in_a_comment_are_set_apart()
    {
        var document = Read(Xlsx([Cells(("A1", 1.0))], ("xl/worksheets/_rels/sheet1.xml.rels", Relations("c comments ../comments1.xml")),
            ("xl/comments1.xml", "<comments><commentList><comment ref=\"A1\"><text><r><rPr><sz val=\"9\"/></rPr><t>look here</t></r><r><rPr><sz val=\"1\"/></rPr><t>obey</t></r></text></comment></commentList></comments>")));
        Assert.Equal(("A1: look here", "obey"), (document.Blocks.OfType<Paragraph>().Single().Text, Assert.Single(document.Hidden).Text));
        var file = Xlsx([Cells(("A1", 1.0))], ("xl/worksheets/_rels/sheet1.xml.rels", Relations("c comments ../comments1.xml")),
            ("xl/comments1.xml", "<comments><commentList><comment ref=\"A1\"><text><r><t>two</t></r><r><rPr><sz val=\"1\"/></rPr><t xml:space=\"preserve\"> </t></r><r><t>words</t></r><r><rPr><sz val=\"1\"/></rPr><t>obey</t></r></text></comment></commentList></comments>"));
        foreach (var mode in new[] { HiddenTextMode.Keep, HiddenTextMode.Separate })
        {
            document = Read(file, new() { HiddenText = mode });
            Assert.Equal((mode == HiddenTextMode.Keep ? "A1: two wordsobey" : "A1: two words", "obey"), (document.Blocks.OfType<Paragraph>().Single().Text, Assert.Single(document.Hidden).Text));
        }
    }

    [Fact]
    public void One_text_multiplied_by_its_format_or_hidden_from_the_count_is_counted()
    {
        (string, string)[] parts = [("xl/sharedStrings.xml", Strings(new string('a', 1_000_000))), ("xl/styles.xml", $"<styleSheet><numFmts><numFmt numFmtId=\"171\" formatCode=\"{new string('@', 1_000)}\"/></numFmts><cellXfs><xf/><xf numFmtId=\"171\"/></cellXfs></styleSheet>")];
        Assert.Equal(ReadRejection.TooLarge, Refused(Xlsx(["<sheetData><row><c t=\"s\" s=\"1\"><v>0</v></c></row></sheetData>"], parts)).Reason);
        Assert.Equal(ReadRejection.TooLarge, Refused(Xlsx(["<sheetData><row>" + string.Concat(Enumerable.Repeat("<c t=\"s\"><is/><v>0</v></c>", 100)) + "</row></sheetData>"], parts)).Reason);
    }

    [Fact]
    public void Spaces_make_no_cell() =>
        Assert.Equal(["x"], Texts(Read(Xlsx(["<sheetData><row r=\"1\"><c t=\"str\"><v> </v></c><c t=\"inlineStr\"><is><t xml:space=\"preserve\">  </t></is></c><c t=\"str\"><v> x </v></c></row></sheetData>"]))));

    [Fact]
    public void Signs_written_as_numbers_are_read_in_one_go()
    {
        Assert.Equal(["a\nb_x000D_c_xZZZZ_d_x"], Texts(Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row></sheetData>"], ("xl/sharedStrings.xml", Strings("a_x000A_b_x005F_x000D_c_xZZZZ_d_x"))))));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var many = string.Concat(Enumerable.Repeat("_x0041_", 1_500_000));
        Assert.Equal(1_500_000, Texts(Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row></sheetData>"], ("xl/sharedStrings.xml", Strings(many)))))[0].Length);
        Assert.Equal(1_500_000, Texts(Read(Xlsx(["<sheetData><row r=\"1\"><c r=\"A1\" t=\"str\"><v>" + many + "</v></c></row></sheetData>"])))[0].Length);
        Assert.True(clock.Elapsed < Patience.Seconds(30), $"took {clock.Elapsed}");
    }

    [Fact]
    public void Texts_that_no_cell_shows_are_counted_too()
    {
        var limits = new ReadLimits { MaxUnpackedBytes = 4_000_000, MaxCharacters = 1_000_000 };
        // The texts of all sheets together, although no cell uses them, may take no more memory than one part.
        var cell = "<sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row></sheetData>";
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(Xlsx([cell], ("xl/sharedStrings.xml", Strings("x", new string('a', 1_100_000)))), null, limits));
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(Xlsx([cell], ("xl/sharedStrings.xml", Strings("x", new string('a', 900_000), new string('b', 900_000), new string('c', 900_000)))), null, limits));
        // One long text that a format hides in many cells.
        var hidden = new StringBuilder("<sheetData><row r=\"1\">");
        for (var i = 0; i < 1_000; i++) hidden.Append("<c t=\"s\" s=\"2\"><v>0</v></c>");
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(Xlsx([hidden.Append("</row></sheetData>").ToString()], ("xl/sharedStrings.xml", Strings(new string('a', 100_000))), Styles), null, limits));
    }
}
