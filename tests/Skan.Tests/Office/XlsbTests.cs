using System.Diagnostics;
using static Skan.Tests.Office.XlsbFile;

namespace Skan.Tests.Office;

/// <summary>Binary workbooks. The reader was held against 84 workbooks that Excel saved both ways; these files are made by hand, so that each thing is seen by itself.</summary>
public class XlsbTests
{
    private static Table One(Document document) => Assert.IsType<Table>(Assert.Single(document.Blocks));

    private static byte[] Styles => [.. Part(44, U16(170), Wide("#,##0.00\\ \"zł\"")), .. Part(44, U16(171), Wide(";;;")), .. Font(), .. Font(700), .. Font(colour: [6, 0, 0, 0, 0, 0, 0, 0]),
        .. Part(45, U32(0), new byte[60]), .. Style(171), .. Part(617, U32(6)), .. Style(), .. Style(14), .. Style(170), .. Style(9), .. Style(171), .. Style(font: 2), .. Part(618)];

    private static byte[] Strings => [.. Text("Price"), .. Text("Łódź"), .. Part(19, Rich("Price", (3, 1)))];

    private static byte[] Shared(int column, uint text, int style = 0) => Cell(7, column, U32(text), style);

    [Fact]
    public void Cells_have_the_text_people_see_and_the_number_behind_it()
    {
        var document = Strict.Read(new XlsbFile { Styles = Styles, Strings = Strings }.Sheet("Prices", Row(1), Shared(1, 0), Real(2, 45417, 1), Real(3, 1234.5, 2), Cell(2, 4, U32(50 << 2 | 3), 3), Cell(4, 5, [1]),
            Cell(3, 6, [7]), Cell(2, 7, U32(0x3FF80000)), Shared(8, 1), Cell(6, 9, Wide("in place")), Cell(62, 10, Rich("x2", (1, 1))), Cell(1, 11, [])).Build());
        var table = One(document);
        Assert.Equal(["Price", "2024-05-05", "1,234.50 zł", "50%", "TRUE", "#DIV/0!", "1.5", "Łódź", "in place", "x2"], table.Cells.Select(c => c.Text));
        Assert.Equal([null, 45417, 1234.5, 0.5, null, null, 1.5, null, null, null], table.Cells.Select(c => c.Number));
        Assert.Equal(["B2", "C2", "D2", "E2", "F2", "G2", "H2", "I2", "J2", "K2"], table.Cells.Select(c => c.Address));
        Assert.Equal(new TextSpan(1, 1, TextStyle.Bold), Assert.Single(table.Cells[9].Spans));
        Assert.Equal((DocumentFormat.Xlsb, "Prices", "Prices", 1), (document.Format, table.Name, document.Pages[0].Name, document.PageCount));
        Assert.Empty(document.Warnings);
        Assert.Equal(document.ToJson(), Document.FromJson(document.ToJson()).ToJson());
    }

    [Fact]
    public void Days_are_counted_from_1904_when_the_file_says_so() =>
        Assert.Equal("2024-05-05", One(Strict.Read(new XlsbFile { Styles = Styles, Before = Part(153, U32(1), U32(0), Wide("")) }.Sheet("s", Row(0), Real(0, 45417 - 1462, 1)).Build())).Cells[0].Text);

    [Fact]
    public void What_people_do_not_see_is_told_apart()
    {
        var document = Strict.Read(new XlsbFile { Styles = Styles, Strings = Strings }
            .Sheet("s", Part(60, U32(2), U32(3), U32(2000), U32(0), U16(1)), Row(0), Real(0, 1), Real(2, 77), Row(1, hidden: true), Real(0, 88), Row(2, height: 0, own: true), Real(0, 99), Row(3, height: 0), Shared(0, 1, 5), Real(1, 2))
            .Sheet("gone", 1, [], Row(0), Real(0, 55)).Build());
        Assert.Equal(["1", "2"], document.Blocks.OfType<Table>().SelectMany(b => b.Cells).Select(c => c.Text));
        var hidden = string.Join(" ", document.Hidden.Select(h => h.Text));
        foreach (var text in (string[])["77", "88", "99", "Łódź", "55"]) Assert.Contains(text, hidden);
    }

    [Fact]
    public void Formulas_are_written_as_people_write_them()
    {
        static byte[] Ref(int step, int row, int column) => [(byte)step, .. U32((uint)row), .. U16(column)];
        static byte[] Wide3(int step, int sheet, int row, int column) => [(byte)step, .. U16(sheet), .. U32((uint)row), .. U16(column)];
        static byte[] List(int bits, uint table, int first = 0, int last = 0) => [0x18, 0x19, 0, 0, .. U16(bits), .. U32(table), .. U16(first), .. U16(last)];
        byte[] a1 = Ref(0x44, 0, 0xC000), fixedB2 = Ref(0x44, 1, 1), one = [0x1E, 1, 0];
        (byte[] Steps, byte[]? After, string? Text)[] expected =
        [
            ([.. a1, .. fixedB2, 3], null, "=A1+$B$2"),
            (Ref(0x44, 1_048_575, 0xC000 | 16_383), null, "=XFD1048576"),
            ([0x25, .. U32(0), .. U32(1_048_575), .. U16(0xC000), .. U16(0xC001), 0x19, 0x10, 0, 0], null, "=SUM(A:B)"),
            ([0x25, .. U32(2), .. U32(4), .. U16(0xC000), .. U16(0xC000 | 16_383)], null, "=3:5"),
            (Wide3(0x3A, 0, 0, 0xC000), null, "='Two words'!A1"),
            ([0x23, .. U32(1)], null, "=Rate"),
            ([0x23, .. U32(2)], null, null),
            ([0x17, .. U16(3), (byte)'a', 0, (byte)'"', 0, (byte)'B', 0], null, "=\"a\"\"B\""),
            ([0x1F, .. F64(0.000015)], null, "=0.000015"),
            ([.. a1, .. one, 0x41, .. U16(480)], null, "=IFERROR(A1,1)"),
            ([.. a1, .. one, .. one, 0x42, 3, .. U16(482)], null, "=SUMIFS(A1,1,1)"),
            ([0x20, .. new byte[14]], [.. U32(2), .. U32(2), 0, .. F64(1), 1, .. U16(1), (byte)'x', 0, 2, 1, 4, 7, 0, 0, 0], "={1,\"x\";TRUE,#DIV/0!}"),
            (List(1, 7, 1), null, "=Sales[Net '[PLN']]"),
            (List(1 | 16 << 2, 7), null, "=Sales[[#This Row],[Code]]"),
            (List(2 | 1 << 2, 7, 0, 1), null, "=Sales[[#All],[Code]:[Net '[PLN']]]"),
            (List(0, 7), null, "=Sales[]"),
            (List(8 << 2, 7), null, "=Sales[#Totals]"),
            (List(1, 7, 9), null, null),
            (List(0, 8), null, null),
            (List(0x1000, 7), null, "=#REF!"),
            ([.. a1, 3], null, null),
            ([0x7F], null, null),
            ([.. a1, 0x1C, 0x2C, 3], null, null),
            (Ref(0x44, 1_048_576, 0xC000), null, null),
            (Ref(0x44, -1, 0xC000), null, null),
            ([0x1F, .. F64(-1.2345678901234567E-05)], null, "=-1.2345678901234568E-05"),
            (Wide3(0x3A, 1, 0, 0xC000), null, null),
            ([0x1F, .. F64(1e-19)], null, "=0.0000000000000000001"),
            ([0x1F, .. F64(1.5e-19)], null, "=1.5E-19"),
            ([0x1F, .. F64(-1e20)], null, "=-100000000000000000000"),
            ([0x1F, .. F64(1e21)], null, "=1E+21"),
            ([0x1F, .. F64(1234567890123456.8)], null, "=1234567890123456.8"),
            ([0x20, .. new byte[14]], [.. U32(0), .. U32(2)], null),
            ([.. one, .. one, .. one, 0x41, .. U16(468)], null, "=CONVERT(1,1,1)"),
            ([.. one, 0x41, .. U16(244)], null, "=INFO(1)"),
        ];
        var table = (byte[])[.. Part(343, Area(20, 22, 0, 1), U32(0), U32(7), U32(1), U32(0), U32(0), new byte[28], U32(uint.MaxValue), Wide("Sales"), U32(0)),
            .. Part(347, new byte[24], U32(uint.MaxValue), Wide("Code")), .. Part(347, new byte[24], U32(uint.MaxValue), Wide("Net [PLN]"))];
        var file = new XlsbFile { After = [.. Part(357), .. Part(362, U32(2), U32(0), U32(1), U32(1), U32(0), U32(65_536), U32(65_536)), .. Part(39, U32(0), [0], U32(uint.MaxValue), Wide("Rate"))] }
            .Sheet("s", 0, ["t1 table ../tables/table1.bin"], [.. expected.SelectMany((e, i) => (byte[])[.. Row(i), .. Formula(0, i, e.Steps, e.After)]), .. Part(660, U32(1))]).Sheet("Two words");
        file.More.Add(("xl/tables/table1.bin", table));
        Assert.Equal(expected.Select(e => e.Text), Strict.Read(file.Build()).Blocks.OfType<Table>().SelectMany(t => t.Cells).OrderBy(c => c.Number).Select(c => c.Formula));
    }

    [Fact]
    public void A_shared_formula_moves_with_its_cell_and_an_array_stands_in_the_first()
    {
        byte[] Points(int row, int column) => [1, .. U32((uint)row)];
        byte[] steps = [0x4C, .. U32(0), .. U16(0xC000 | 16_383), 0x1E, 2, 0, 5]; // the cell to the left, times two
        var cells = One(Strict.Read(new XlsbFile().Sheet("s", Row(0), Real(0, 1), Formula(1, 2, Points(0, 1), U32(1)), Part(427, Area(0, 2, 1, 1), U32((uint)steps.Length), steps, U32(0)),
            Row(1), Real(0, 2), Formula(1, 4, Points(0, 1), U32(1)), Row(2), Real(0, 3), Formula(1, 6, Points(9, 1), U32(1)),
            Row(3), Formula(0, 8, Points(3, 0), U32(0)), Part(426, Area(3, 3, 0, 1), [0], U32(3), [0x1E, 9, 0], U32(0)), Formula(1, 8, Points(3, 0), U32(0))).Build())).Cells;
        Assert.Equal(["=A1*2", "=A2*2", null, "=9", null], cells.Where(c => c.Number % 2 == 0 && c.Address != "A2").Select(c => c.Formula));
    }

    [Fact]
    public void Places_in_a_shared_formula_may_lie_above_it_and_be_whole_columns()
    {
        byte[] Points(int row, int column) => [1, .. U32((uint)row)];
        // Two rows up, as the specification writes it and as Excel does; then a column beside the cell.
        foreach (var up in (uint[])[0xFFFFFFFE, 0xFFFFE])
            Assert.Equal("=A3", One(Strict.Read(new XlsbFile().Sheet("s", Row(4), Formula(0, 1, Points(4, 0), U32(0)), Part(427, Area(4, 5, 0, 0), U32(7), [0x4C, .. U32(up), .. U16(0xC000)], U32(0))).Build())).Cells[0].Formula);
        byte[] column = [0x2D, .. U32(0), .. U32(1_048_575), .. U16(0x4001), .. U16(0x4001), 0x19, 0x10, 0, 0];
        Assert.Equal("=SUM(B:B)", One(Strict.Read(new XlsbFile().Sheet("s", Row(4), Formula(0, 1, Points(4, 0), U32(0)), Part(427, Area(4, 5, 0, 0), U32((uint)column.Length), column, U32(0))).Build())).Cells[0].Formula);
    }

    [Fact]
    public void A_cell_behind_another_may_come_without_its_column()
    {
        static byte[] Next(int type, params byte[] value) => Part(type, U32(0), value);
        var document = Strict.Read(new XlsbFile { Strings = Strings }.Sheet("s", Row(0), Real(1, 1), Next(13, U32(2 << 2 | 2)), Next(12), Next(14, 7), Next(15, 1), Next(16, F64(2.5)), Next(17, Wide("in place")), Next(18, U32(1)), Row(1), Next(16, F64(9))).Build());
        Assert.Equal(["B1 1", "C1 2", "E1 #DIV/0!", "F1 TRUE", "G1 2.5", "H1 in place", "I1 Łódź", "A2 9"], document.Blocks.OfType<Table>().SelectMany(t => t.Cells).Select(c => $"{c.Address} {c.Text}"));
        Assert.Empty(document.Warnings);
    }

    [Fact]
    public void What_is_broken_off_is_told()
    {
        foreach (var file in (XlsbFile[])
        [
            new XlsbFile { Strings = Part(19, [0], U32(50), new byte[10]) }.Sheet("s", Row(0), Real(0, 1), Shared(1, 0)),
            new XlsbFile().Sheet("s", Row(0), Real(0, 1), Part(0, [1, 0]), Real(0, 2)),
        ])
        {
            var document = Strict.Read(file.Build());
            Assert.Equal("1", One(document).Cells[0].Text);
            Assert.Contains(document.Warnings, w => w.Kind == WarningKind.Damaged);
        }
        // An area beside the sheet is no area.
        Assert.Single(One(Strict.Read(new XlsbFile().Sheet("s", Row(0), Real(0, 1), Part(176, Area(600, 600, 1 << 24, 1 << 24))).Build())).Cells);
    }

    [Fact]
    public void The_header_counts_as_text() =>
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(new XlsbFile().Sheet("s", Row(0), Real(0, 1), Part(479, U16(0), Wide("&L" + new string('h', 5_000)), Wide(""), Wide(""), Wide(""), Wide(""), Wide(""))).Build(), null, new() { MaxCharacters = 100 }));

    [Fact]
    public void A_part_of_a_text_with_letters_of_its_own_does_not_take_the_white_of_its_cell()
    {
        // The cell is white on white, the last letters have the usual colour.
        byte[] white = [5, 0, 0, 0, 255, 255, 255, 255], usual = [0, 0, 0, 0, 0, 0, 0, 255];
        byte[] styles = [.. Font(), .. Font(colour: white), .. Font(colour: usual), .. Part(45, U32(0), new byte[60]), .. Part(617, U32(2)), .. Style(), .. Style(font: 1), .. Part(618)];
        var document = Strict.Read(new XlsbFile { Styles = styles, Strings = Part(19, Rich("secret seen", (7, 2))) }.Sheet("s", Row(0), Real(0, 1), Shared(1, 0, 1)).Build());
        Assert.Equal(("seen", "secret"), (One(document).Cells[1].Text.Trim(), Assert.Single(document.Hidden).Text.Trim()));
    }

    [Fact]
    public void A_view_that_somebody_keeps_is_not_the_sheet()
    {
        byte[] pane = Part(151, F64(0), F64(1), U32(1), U32(0), U32(2), [1]), header = Part(479, U16(0), Wide("&LDraft"), Wide(""), Wide(""), Wide(""), Wide(""), Wide(""));
        var document = Strict.Read(new XlsbFile().Sheet("s", Row(0), Real(0, 1), Row(1), Real(0, 2), Part(422), Part(423, new byte[40]), pane, header, Part(424), Part(425)).Build());
        Assert.Equal(0, One(document).HeaderRows);
    }

    [Fact]
    public void An_error_without_a_name_and_a_broken_formula_are_told()
    {
        Assert.Equal("#UNKNOWN!", One(Strict.Read(new XlsbFile().Sheet("s", Row(0), Cell(3, 0, [0x2C])).Build())).Cells[0].Text);
        var broken = Strict.Read(new XlsbFile().Sheet("s", Row(0), Cell(9, 0, [.. F64(5), 0, 0, .. U32(50), 0x1E, 1, 0])).Build());
        Assert.Equal(("5", null), (One(broken).Cells[0].Text, One(broken).Cells[0].Formula));
        Assert.Equal(WarningKind.Damaged, Assert.Single(broken.Warnings).Kind);
    }

    [Fact]
    public void The_sheet_has_its_merged_cells_links_header_and_comments()
    {
        var file = new XlsbFile { Styles = Styles, Strings = Strings }.Sheet("s", 0, ["h1 hyperlink https://example.com/a", "c1 comments ../comments1.bin"],
            Part(151, F64(0), F64(1), U32(1), U32(0), U32(2), [1]), Row(0), Shared(0, 0), Shared(2, 1), Row(1), Real(0, 1), Real(1, 2), Real(2, 3), Part(176, Area(0, 0, 0, 1)),
            Part(494, Area(1, 1, 0, 0), Wide("h1"), Wide(""), Wide(""), Wide("")), Part(479, U16(0), Wide("&LLeft &P"), Wide("Foot"), Wide("even"), Wide(""), Wide("first"), Wide("")));
        file.More.Add(("xl/comments1.bin", [.. Part(632, Wide("Ada")), .. Part(635, U32(0), Area(1, 1, 1, 1), new byte[16]), .. Part(637, Rich("Why two?"))]));
        var document = Strict.Read(file.Build());
        var table = document.Blocks.OfType<Table>().Single();
        Assert.Equal((2, 1), (table.Cells[0].ColumnSpan, table.HeaderRows));
        Assert.Contains("https://example.com/a", document.ToMarkdown());
        Assert.Contains(document.Blocks, b => b is Paragraph { Role: BlockRole.PageHeader, Text: var text } && text.Contains("Left"));
        Assert.DoesNotContain(document.Blocks, b => b is Paragraph { Text: "even" or "first" });
        var comment = Assert.Single(document.Comments);
        Assert.Equal(("Why two?", "Ada", "B2"), (comment.Text, comment.Author, comment.Address));
    }

    [Fact]
    public void Counts_and_lengths_that_lie_cost_nothing()
    {
        var clock = Stopwatch.StartNew();
        byte[] text = [.. U32(0x7FFFFFF0), 1, 2];
        byte[][] sheets =
        [
            [.. Row(0), .. Cell(6, 0, text)], [.. Row(0), .. Cell(7, 0, U32(uint.MaxValue))], [.. Row(-1), .. Real(0, 1)], [.. Row(0), .. Real(-1, 1)], [.. Row(0), .. Cell(9, 0, [1])],
            [.. Row(0), .. Cell(62, 0, [1, .. Wide("ab"), .. U32(uint.MaxValue), 0, 0, 1, 0])], [.. Row(0), .. Real(0, 1, 0xFFFFFF)], [.. Row(0), .. Formula(0, 1, [0x20, .. new byte[14]], [.. U32(uint.MaxValue), .. U32(16_384)])],
            [.. Part(60, U32(0), U32(uint.MaxValue), U32(0), U32(0), U16(1)), .. Row(0), .. Real(0, 1)], [.. Row(0), .. Real(0, 1), .. Part(176, Area(-1, -1, -1, -1)), .. Part(176, Area(0, -1, 0, -1))],
            [.. Row(0), .. Real(0, 1), 5, 0xFF, 0xFF, 0xFF, 0xFF], [.. Row(0), .. Real(0, double.NaN)], [0x80], [.. Row(0), .. Real(0, 1), .. Part(151, F64(0), F64(1e300), new byte[12], [1])],
            [.. Row(0), .. Formula(0, 1, [1, .. U32(0)], U32(0)), .. Part(427, Area(0, 0, 0, 0), U32(5), [1, .. U32(0)], U32(4), U32(0))],
        ];
        foreach (var records in sheets)
            if (Document.Read(new XlsbFile { Styles = Styles, Strings = [.. Strings, .. Part(19, [1], text)] }.Sheet("s", records).Build()) is ReadResult.Done { Document: var document }) _ = document.ToMarkdown();
        _ = Document.Read(new XlsbFile { After = [.. Part(362, U32(uint.MaxValue), U32(0)), .. Part(39, [1, 2])] }.Sheet("s", Row(0), Real(0, 1)).Build());
        Assert.Equal(ReadRejection.Damaged, Strict.Refusal(new XlsbFile().Build()));
        Assert.True(clock.Elapsed < Patience.Seconds(10), clock.Elapsed.ToString());
    }

    /// <summary>Files of a few hundred kilobytes that would grow without end.</summary>
    [Fact]
    public void A_small_file_cannot_ask_for_much()
    {
        var clock = Stopwatch.StartNew();
        // A long name of a column in every cell.
        var long1 = new XlsbFile().Sheet("s", 0, ["t1 table ../tables/table1.bin"], Row(0), [.. Enumerable.Range(0, 16_000).SelectMany(i => Formula(i, 1, [0x18, 0x19, 0, 0, 1, 0, 7, 0, 0, 0, 0, 0, 0, 0]))]);
        long1.More.Add(("xl/tables/table1.bin", [.. Part(343, Area(0, 1, 0, 1), U32(0), U32(7), new byte[40], U32(0), Wide("T")), .. Part(347, new byte[24], U32(0), Wide(new string('x', 5_000_000)))]));
        Assert.All(One(Strict.Read(long1.Build())).Cells, c => Assert.Null(c.Formula));
        // Long names and a long text in formulas.
        var huge = new string('n', 5_000_000);
        byte[] Cells(byte[] steps) => [.. Enumerable.Range(0, 30).SelectMany(r => (byte[])[.. Row(r), .. Enumerable.Range(0, 1_000).SelectMany(c => Formula(c, 1, steps))])];
        byte[] own = [.. Part(357), .. Part(362, U32(1), U32(0), U32(1), U32(1))];
        XlsbFile[] named =
        [
            new XlsbFile { After = [.. own, .. Part(39, U32(0), [0], U32(1), Wide(huge))] }.Sheet("s", Cells([0x23, .. U32(1)])).Sheet("Two words"),
            new XlsbFile { After = own }.Sheet("s", Cells([0x3A, 0, 0, .. U32(0), .. U16(0xC000)])).Sheet(huge),
            new XlsbFile().Sheet("s", [.. Enumerable.Range(0, 100).SelectMany(r => (byte[])[.. Row(r), .. Enumerable.Range(0, 1_000).SelectMany(c => (byte[])[.. Formula(c, 1, [1, .. U32(0)], U32(0)),
                .. r + c == 0 ? Part(427, Area(0, 99, 0, 999), U32(131_073), [0x17, 0xFF, 0xFF], new byte[131_070], U32(0)) : []])])]),
        ];
        foreach (var file in named) Assert.All(Strict.Read(file.Build()).Blocks.OfType<Table>().SelectMany(t => t.Cells), c => Assert.Null(c.Formula));
        var table = new XlsbFile().Sheet("s", 0, ["t1 table ../tables/table1.bin"], Cells([0x18, 0x19, 0, 0, 0, 0, 7, 0, 0, 0, 0, 0, 0, 0]));
        table.More.Add(("xl/tables/table1.bin", Part(343, Area(0, 1, 0, 1), U32(0), U32(7), new byte[40], U32(0), Wide(huge))));
        Assert.All(One(Strict.Read(table.Build())).Cells, c => Assert.Null(c.Formula));
        // One text of a megabyte in a hundred thousand cells.
        var shared = new XlsbFile { Strings = Text(new string('x', 1_000_000)) }.Sheet("s", [.. Enumerable.Range(0, 100).SelectMany(r => (byte[])[.. Row(r), .. Enumerable.Range(0, 1_000).SelectMany(c => Shared(c, 0))])]);
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(shared.Build()));
        // Steps of a megabyte that a hundred thousand cells share.
        byte[] steps = [.. Enumerable.Repeat((byte)0x12, 1_000_000)];
        var formulas = new XlsbFile().Sheet("s", [.. Enumerable.Range(0, 100).SelectMany(r => (byte[])[.. Row(r), .. Enumerable.Range(0, 1_000).SelectMany(c => (byte[])[.. Formula(c, 1, [1, .. U32(0)], U32(0)),
            .. r + c == 0 ? Part(427, Area(0, 99, 0, 999), U32((uint)steps.Length + 3), [0x1E, 1, 0], steps, U32(0)) : []])])]);
        _ = Document.Read(formulas.Build());
        Assert.True(clock.Elapsed < Patience.Seconds(30), clock.Elapsed.ToString());
    }

    [Fact]
    public void Damage_anywhere_ends_in_an_answer()
    {
        var file = new XlsbFile { Styles = Styles, Strings = Strings, After = [.. Part(357), .. Part(362, U32(1), U32(0), U32(0), U32(0)), .. Part(39, U32(0), [0], U32(uint.MaxValue), Wide("Rate"))] };
        byte[] sheet = [.. Part(60, U32(2), U32(3), U32(0), U32(0), U16(1)), .. Row(0), .. Shared(0, 2, 2), .. Real(1, 45000.5, 1), .. Formula(4, 1, [0x23, .. U32(1), 0x3A, 0, 0, .. U32(0), .. U16(0xC000), 3]),
            .. Row(1), .. Cell(8, 0, [.. Wide("x"), 0, 0, .. U32(5), 1, .. U32(1), .. U32(4), .. U32(0)]), .. Part(427, Area(1, 2, 0, 0), U32(7), [0x4C, .. U32(0), .. U16(0xC001)], U32(0)), .. Cell(62, 1, Rich("abc", (1, 1), (2, 2))), .. Part(176, Area(0, 1, 0, 0)),
            .. Part(479, U16(3), Wide("a"), Wide("b"), Wide("c"), Wide("d"), Wide("e"), Wide("f"))];
        var random = new Random(5);
        for (var i = 0; i < 4_000; i++)
        {
            // Inside the archive, where no check sum stands in the way.
            byte[] Broken(byte[] good) => i % 3 == 0 ? Damage.Do(good, i) : Changed(good);
            byte[] Changed(byte[] good) { var bytes = (byte[])good.Clone(); for (var j = 0; j <= i % 4; j++) bytes[random.Next(bytes.Length)] = (byte)(random.Next(3) == 0 ? 255 : random.Next(256)); return bytes; }
            var which = i % 4;
            var broken = new XlsbFile { Styles = which == 1 ? Broken(file.Styles) : file.Styles, Strings = which == 2 ? Broken(file.Strings) : file.Strings, After = which == 3 ? Broken(file.After) : file.After }.Sheet("s", which == 0 ? Broken(sheet) : sheet);
            if (Document.Read(broken.Build(), null, new() { MaxWork = 20_000_000 }) is ReadResult.Done { Document: var document }) _ = document.ToMarkdown();
        }
    }
}
