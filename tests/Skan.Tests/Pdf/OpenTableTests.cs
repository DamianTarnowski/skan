using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Tables that are not a grid: with few lines or none, with cells of several lines, printed up the page; and what looks like a table and is none.</summary>
public class OpenTableTests
{
    private static readonly string[] Prose =
    [
        "The committee met twice during the year and went through all the reports that had",
        "been sent to it. Most of them were complete, and those that were not were given back",
        "to their authors with a list of what was missing. The second meeting took place in",
        "October and dealt with the plan for the next year, which was agreed without a vote.",
    ];

    /// <summary>Cells of one or more lines at given places, row by row, each row as high as its highest cell.</summary>
    private static (string Content, double Bottom) Rows(double top, double[] lefts, double gap, params string[][][] rows)
    {
        var text = "";
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Length; c++) text += Lines(lefts[c], top, 12, row[c]);
            top -= 12 * row.Max(cell => cell.Length) + gap;
        }
        return (text, top + gap + 9);
    }

    private static readonly string[][][] Methods =
    [
        [["Method"], ["What it is good for"], ["Files"]],
        [["Reading by rules"], ["Quick, says the same everywhere", "and needs no other program"], ["1,200"]],
        [["Reading by a", "large model"], ["Sees pictures as well, but costs", "more and may invent words that", "are not on the page"], ["310"]],
        [["Both together"], ["Rules first, and the model only", "for pages without any text"], ["95"]],
    ];

    private static readonly string[] Names = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh"];

    private static string Line(double y, double from = 72, double to = 460) => FormattableString.Invariant($"0.6 w {from} {y} m {to} {y} l S ");

    private static string[] Texts(Table table) => [.. table.Cells.Where(c => c.Text.Length > 0).OrderBy(c => c.Row).ThenBy(c => c.Column).Select(c => c.Text)];

    private static readonly string[] Expected = [.. Methods.SelectMany(r => r).Select(c => string.Join(' ', c))];

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Cells_of_several_lines_stay_whole_between_two_lines(double gap)
    {
        var (rows, bottom) = Rows(690, [76, 190, 400], gap, Methods);
        var document = Strict.Read(OnePage(Line(702) + Line(684) + rows + Line(bottom - 12) + Lines(72, bottom - 60, 12, Prose)));
        var table = Assert.Single(document.Blocks.OfType<Table>());
        Assert.Equal((4, 3), (table.RowCount, table.ColumnCount));
        Assert.Equal(Expected, Texts(table));
        Assert.Contains("The committee met twice", document.Blocks.OfType<TextBlock>().Last().Text);
    }

    [Fact]
    public void Sums_over_the_first_line_are_rows()
    {
        string[][] sums = [["74,386", "59,622"], ["5,541", "7,507"], ["9,476", "10,195"], ["89,403", "77,324"], ["17,363", "14,466"], ["7,970", "11,696"], ["25,333", "26,162"], ["1,100", "1,116"], ["1,203", "1,142"]];
        double[] tops = [690, 678, 666, 648, 636, 624, 606, 594, 582];
        var text = string.Concat(sums.Select((s, i) => (i > 5 ? At(76, tops[i], "Other") : "") + At(250, tops[i], s[0]) + At(400, tops[i], s[1])));
        var table = Assert.Single(Strict.Read(OnePage(Line(702) + text + Line(660) + Line(618) + Line(576))).Blocks.OfType<Table>());
        Assert.Equal(9, table.RowCount);
    }

    // The headings stand on the line under them, so the short ones begin lower than the long one.
    [Fact]
    public void Headings_of_several_lines_over_the_first_line_are_one_row()
    {
        string[][] costs = [["Salaries", "1,314,000", "", "373,250", "940,750"], ["Benefits", "352,000", "", "99,988", "252,012"], ["Travel", "94,000", "", "20,000", "74,000"], ["Debts", "10,000", "10,000", "", ""], ["Rent", "170,000", "", "20,000", "150,000"], ["Supplies", "161,000", "93,000", "11,000", "57,000"], ["Telephone", "109,400", "", "55,000", "54,400"], ["Printing", "48,000", "", "11,000", "37,000"], ["Insurance", "42,000", "", "42,000", ""]];
        double[] lefts = [76, 170, 250, 340, 410];
        var text = Lines(250, 690, 12, "Less:") + Lines(170, 678, 12, "Total Costs") + Lines(250, 678, 12, "Exclusions &") + Lines(340, 678, 12, "Indirect") + Lines(410, 678, 12, "Total Direct");
        string[] last = ["Category", "All Funds", "Unallowables", "Costs", "Costs"];
        for (var c = 0; c < 5; c++) text += Lines(lefts[c], 666, 12, last[c]);
        for (var r = 0; r < costs.Length; r++) for (var c = 0; c < 5; c++) if (costs[r][c].Length > 0) text += Lines(lefts[c], 644 - 16 * r, 12, costs[r][c]);
        var table = Assert.Single(Strict.Read(OnePage(Line(702, 72, 500) + text + Line(660, 72, 500) + Line(504, 72, 500))).Blocks.OfType<Table>());
        Assert.Equal((10, 5), (table.RowCount, table.ColumnCount));
        Assert.Equal(["Category", "Total Costs All Funds", "Less: Exclusions & Unallowables", "Indirect Costs", "Total Direct Costs"], Texts(table).Take(5));
    }

    [Fact]
    public void A_table_whose_last_line_was_left_out_ends_where_the_text_begins()
    {
        var (rows, bottom) = Rows(690, [76, 190, 400], 4, Methods);
        var document = Strict.Read(OnePage(Line(702) + Line(684) + rows + Lines(72, bottom - 40, 12, [.. Prose, .. Prose]) + Line(120)));
        var table = Assert.Single(document.Blocks.OfType<Table>());
        Assert.Equal(Expected, Texts(table));
        Assert.DoesNotContain("committee", string.Concat(table.Cells.Select(c => c.Text)));
    }

    [Theory]
    [InlineData("small squares")]
    [InlineData("full stops")]
    public void Points_in_a_row_are_a_line(string how)
    {
        string Points(double y) => how == "full stops"
            ? At(72, y, new string('.', 139))
            : string.Concat(Enumerable.Range(0, 194).Select(i => FormattableString.Invariant($"{72 + 2 * i} {y} 0.8 0.5 re "))) + "f ";
        string[][] rows = [["Kind", "Assumption", "Seen"], ["warm", "one without any other", "12"], ["cold", "more than one", "7"], ["both", "constant", "5"], ["none", "well mixed", "3"]];
        var content = Points(712) + string.Concat(rows.Select((r, i) => At(76, 700 - 40 * i, r[0]) + At(190, 700 - 40 * i, r[1]) + At(400, 700 - 40 * i, r[2]) + Points(692 - 40 * i)));
        var document = Strict.Read(OnePage(content));
        var table = Assert.IsType<Table>(Assert.Single(document.Blocks));
        Assert.Equal(rows.SelectMany(r => r), Texts(table));
    }

    [Fact]
    public void Points_that_lead_to_a_page_number_are_no_line()
    {
        var document = Strict.Read(OnePage(string.Concat(Enumerable.Range(1, 9).Select(i => At(72, 700 - 16 * i, $"{i}. What the chapter is called {new string('.', 60)} {i * 7}")))));
        Assert.Empty(document.Blocks.OfType<Table>());
        Assert.Contains("What the chapter is called", document.ToText());
    }

    [Fact]
    public void Places_to_fill_in_are_no_cells()
    {
        string Places(double y) => At(122, y, new string('.', 65)) + At(332, y, new string('.', 47));
        string Many(double top, string beside) => string.Concat(Enumerable.Range(0, 8).Select(i => Places(top - 12 * i) + At(312, top - 12 * i, beside)));
        var content = Many(700, "") + At(200, 580, "What is taught to all pupils") + Many(550, "a") + Many(454, "");
        Assert.Empty(Strict.Read(OnePage(content)).Blocks.OfType<Table>());
    }

    [Fact]
    public void Letters_that_the_font_does_not_name_are_no_table()
    {
        var random = new Random(7);
        var signs = "\u0099\u0089\u0086\u0087\u0098\u00A4\u00B6\u00A7a7";
        string Word(int length) => string.Concat(Enumerable.Range(0, length).Select(_ => signs[random.Next(signs.Length)]));
        foreach (var columns in (int[])[2, 3, 4, 5, 6, 8])
            foreach (var length in (int[])[1, 2, 3, 5])
            {
                var content = string.Concat(Enumerable.Range(0, 14 * columns).Select(i => At(72 + i % columns * 440 / columns, 700 - i / columns * 14, Word(length))));
                Assert.True(!Strict.Read(OnePage(content)).Blocks.OfType<Table>().Any(), $"{columns} columns, {length} signs");
            }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_table_printed_up_or_down_the_page_is_read_as_people_would_turn_it(int way)
    {
        // The rows of the table follow each other from the left to the right of the page, or the other way round.
        string Up(double along, double across, string text) => way > 0
            ? FormattableString.Invariant($"BT /F1 10 Tf 0 1 -1 0 {100 + across} {120 + along} Tm ({text}) Tj ET ")
            : FormattableString.Invariant($"BT /F1 10 Tf 0 -1 1 0 {500 - across} {720 - along} Tm ({text}) Tj ET ");
        string[][] rows = [["Place", "January", "February", "March"], .. Enumerable.Range(1, 9).Select(i => new[] { $"Station {i}", $"{i}.5", $"{i * 3}.1", $"{i * 7}.0" })];
        var content = At(72, 800, "Yearbook of the weather") + At(500, 800, "17") + string.Concat(rows.SelectMany((r, i) => r.Select((c, k) => Up(new[] { 0, 160, 260, 360 }[k], 18 * i, c))));
        var document = Strict.Read(OnePage(content));
        var table = Assert.Single(document.Blocks.OfType<Table>());
        Assert.Equal((10, 4), (table.RowCount, table.ColumnCount));
        Assert.Equal(rows.SelectMany(r => r), Texts(table));
        Assert.All(table.Cells, c => Assert.InRange(c.Bounds!.Value.Left, 60, 540));
    }

    [Fact]
    public void A_table_printed_up_the_page_beside_level_text_leaves_the_text_whole()
    {
        string Up(double along, double across, string text) => FormattableString.Invariant($"BT /F1 9 Tf 0 1 -1 0 {390 + across} {330 + along} Tm ({text}) Tj ET ");
        string[][] rows = [["Place", "January", "March"], .. Enumerable.Range(1, 9).Select(i => new[] { $"Station {i}", $"{i}.5", $"{i * 3}.1" })];
        string[] text = [.. Enumerable.Range(0, 40).Select(i => $"and line {i} of a long paragraph goes on beside the table")];
        var document = Strict.Read(OnePage(Lines(60, 760, 12, text) + string.Concat(rows.SelectMany((r, i) => r.Select((c, k) => Up(new[] { 0, 110, 200 }[k], 14 * i, c))))));
        Assert.Equal(rows.SelectMany(r => r), Texts(Assert.Single(document.Blocks.OfType<Table>())));
        Assert.Equal(string.Join(' ', text), Assert.Single(document.Blocks.OfType<TextBlock>()).Text);
    }

    [Theory]
    [InlineData("three")]
    [InlineData("box")]
    [InlineData("groups")]
    public void Rows_in_lower_case_and_of_yes_and_no_stay_rows(string style)
    {
        string[] things = ["window green", "lamp", "old ladder", "bottle", "wooden table", "market", "river", "narrow bridge"];
        string[][] rows = [["Feature", "Basic", "Plus", "Full"], .. Enumerable.Range(0, 24).Select(i => new[] { things[i * 5 % 8], i % 3 == 0 ? "yes" : "no", i % 2 == 0 ? "yes" : "no", i % 5 == 0 ? "no" : "yes" })];
        var content = string.Concat(rows.SelectMany((r, i) => r.Select((c, k) => At(new[] { 76, 260, 330, 400 }[k], 690 - 12 * i, c)))) + Line(702) + Line(686) + Line(398);
        if (style == "box") content += "0.6 w 72 702 m 72 398 l S 460 702 m 460 398 l S ";
        if (style == "groups") content += Line(626) + Line(566) + Line(506) + Line(446);
        var table = Assert.Single(Strict.Read(OnePage(content)).Blocks.OfType<Table>());
        Assert.Equal((25, 4), (table.RowCount, table.ColumnCount));
        Assert.Equal(rows.SelectMany(r => r), Texts(table));
    }

    [Fact]
    public void Two_tables_with_only_white_between_them_are_two()
    {
        string[] names = ["Alpha", "Beta", "Gamma", "Delta", "Epsilon", "Zeta"];
        string One(double top, string title) => string.Concat(new string[][] { [title, "Pieces", "Price", "Sum"] }.Concat(names.Select((n, i) => new[] { n, $"{i + 1}", $"{i * 7 + 2}.50", $"{i * 17 + 5}.00" }))
            .SelectMany((r, i) => r.Select((c, k) => At(new[] { 76, 200, 300, 400 }[k], top - 14 * i, c))));
        var document = Strict.Read(OnePage(One(720, "Fruit") + One(590, "Vegetable")));
        Assert.Equal([7, 7], document.Blocks.OfType<Table>().Select(t => t.RowCount));
    }

    [Fact]
    public void Places_to_fill_in_are_not_lost()
    {
        string Field(double x, double top, string name) => At(x, top, name) + At(x, top - 14, new string('.', 60));
        var document = Strict.Read(OnePage(At(72, 780, "Application form", 16) + string.Concat(Enumerable.Range(0, 8).Select(i => Field(72, 740 - 40 * i, $"{i + 1}. {Names[i % 7]} of the person") + Field(320, 740 - 40 * i, $"{Names[(i + 3) % 7]} of the place")))));
        Assert.Equal(16 * 60 + 8, document.ToText().Count(c => c == '.'));
    }

    [Fact]
    public void A_grid_with_places_to_fill_in_is_still_a_grid()
    {
        var content = string.Concat(Enumerable.Range(0, 6).Select(i => At(76, 688 - 20 * i, $"The {Names[i]} name") + At(216, 688 - 20 * i, new string('.', 60)))) + string.Concat(Enumerable.Range(0, 7).Select(i => Line(702 - 20 * i, 72, 400)))
            + "0.6 w 72 702 m 72 582 l S 210 702 m 210 582 l S 400 702 m 400 582 l S ";
        var table = Assert.Single(Strict.Read(OnePage(content)).Blocks.OfType<Table>());
        Assert.Equal((6, 2), (table.RowCount, table.ColumnCount));
        Assert.All(table.Cells.Where(c => c.Column == 1), c => Assert.Equal(new string('.', 60), c.Text));
    }

    [Fact]
    public void Titles_of_sections_under_each_other_are_no_table()
    {
        string[][] titles = [["4", "Empirical strategies and results"], ["4.1", "Who is affected by losses due to the crisis?"], ["4.1.1", "The model for the first question"]];
        var text = string.Concat(titles.Select((t, i) => At(72, 690 - 26 * i, t[0], 12) + At(120, 690 - 26 * i, t[1], 12)));
        var document = Strict.Read(OnePage(text + Lines(72, 600, 12, [.. Prose, .. Prose])));
        Assert.Empty(document.Blocks.OfType<Table>());
        Assert.All(titles, t => Assert.Contains(document.Blocks.OfType<TextBlock>(), b => b.Text.Contains(t[1], StringComparison.Ordinal)));
    }

    [Fact]
    public void An_index_that_names_sections_is_no_table()
    {
        string[] left = ["Access control 2.8", "Access for fire service 15.1", "Accessibility 0.8", "Access rooms 1.4", "Air changes 10.6", "Alarms 1.29", "Appliances 9.27", "Atria 2.7", "Balconies 2.21", "Bars 4.7", "Basements 2.6"];
        string[] right = ["Ceilings 6.3", "Chimneys 9.30", "Cinemas 5.6", "Compartments 8.11", "Corridors 2.23", "Dead ends 2.28", "Doors 5.6", "Ducts 9.2", "Escape lighting 5.25", "Exits 5.28", "Facades 12.6"];
        var document = Strict.Read(OnePage(string.Concat(left.Select((l, i) => At(72, 700 - 13 * i, l) + At(300, 700 - 13 * i, right[i])))));
        Assert.Empty(document.Blocks.OfType<Table>());
    }

    [Fact]
    public void Small_print_is_written_once()
    {
        string[] names = ["Alpha", "Beta", "Gamma", "Delta", "Epsilon", "Zeta"];
        var content = string.Concat(new[] { new[] { "Name", "Value", "Town" } }.Concat(names.Select((n, i) => new[] { n, $"{i + 1}3.5", names[^(i + 1)] })).SelectMany((r, i) => r.Select((c, k) => At(new[] { 76, 190, 300 }[k], 697.7 - 2.88 * i, c, 2.4)))) + Line(700) + Line(697.12) + Line(679.84);
        var words = Strict.Read(OnePage(content)).ToText().Split([' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["1 Name", "1 Town", "1 Value", "2 Alpha", "2 Zeta"], words.CountBy(w => w).Where(w => w.Key is "Name" or "Value" or "Town" or "Alpha" or "Zeta").Select(w => $"{w.Value} {w.Key}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Tables_under_each_other_stay_apart()
    {
        string One(double top, string name) => Line(top) + At(76, top - 12, "No.") + At(120, top - 12, "Search") + At(420, top - 12, "Results") + Line(top - 18)
            + string.Concat(Enumerable.Range(1, 5).Select(i => At(76, top - 18 - 13 * i, $"{i}") + At(120, top - 18 - 13 * i, $"{name} and {i} more words") + At(420, top - 18 - 13 * i, $"{i * 317}"))) + Line(top - 92);
        var document = Strict.Read(OnePage(One(720, "reading") + At(72, 585, "The second place (May 2026)") + One(576, "writing")));
        Assert.Equal([6, 6], document.Blocks.OfType<Table>().Select(t => t.RowCount));
        Assert.Contains(document.Blocks.OfType<TextBlock>(), b => b.Text.StartsWith("The second place", StringComparison.Ordinal));
    }

    [Fact]
    public void Tags_that_cut_the_drawn_cells_into_lines_are_not_believed()
    {
        // Seven rows of two lines each, drawn cell by cell; the tags make a row of every line.
        var text = "";
        var marks = 0;
        var rows = new List<string>();
        for (var i = 0; i < 7; i++)
        {
            var top = 720 - 32 * i;
            for (var c = 0; c <= 3; c++) text += $"0.5 w {72 + 120 * c} {top} m {72 + 120 * c} {top - 32} l S ";
            text += $"72 {top} m 432 {top} l S ";
            for (var line = 0; line < 2; line++)
            {
                var cells = "";
                for (var c = 0; c < 3; c++, marks++)
                {
                    text += $"/P <</MCID {marks}>> BDC " + At(78 + 120 * c, top - 13 - 12 * line, line == 0 ? $"{Names[i]} {c} that" : "is described") + "EMC ";
                    cells += $"<</S/TD/K {marks}>>";
                }
                rows.Add(cells);
            }
        }
        text += "72 496 m 432 496 l S ";
        var document = Strict.Read(With(b =>
        {
            var root = b.Add("");
            var page = b.Page(text);
            b.Set(root, $"<</Type/StructTreeRoot/K<</S/Table/Pg {page} 0 R/K[{string.Concat(rows.Select(r => $"<</S/TR/K[{r}]>>"))}]>>>>");
            b.Catalogue = $"/StructTreeRoot {root} 0 R/MarkInfo<</Marked true>>";
        }));
        var table = Assert.Single(document.Blocks.OfType<Table>());
        Assert.Equal((7, 3), (table.RowCount, table.ColumnCount));
        Assert.Equal("fourth 2 that is described", table[3, 2]!.Text);
    }

    [Fact]
    public void The_head_of_a_page_between_two_lines_is_no_table()
    {
        var document = Strict.Read(OnePage(Line(810, 72, 540) + At(72, 798, "Reports 2026;18:793-799") + At(260, 798, "DOI: 10.1000/182") + At(420, 798, "The Authors 2026") + Line(790, 72, 540) + Lines(72, 740, 12, [.. Prose, .. Prose, .. Prose])));
        Assert.Empty(document.Blocks.OfType<Table>());
        Assert.Contains("DOI: 10.1000/182", document.ToText(new() { PageHeadersAndFooters = true }));
    }

    [Fact]
    public void Two_columns_of_text_between_lines_are_no_table()
    {
        string[] left = ["The first column has a text that", "goes on for many lines, and all of", "them are nearly full, because this", "is how a book is set. Nothing in it", "is a cell, and it is read from the", "top to the bottom before the other", "column begins, whatever is drawn", "above and below. That is what the", "reader expects, and nothing else."];
        string[] right = ["When the second one begins, it", "says something new. Its lines are", "full too, though they do not have", "to be as many as those beside it,", "since the last page of a chapter", "may end anywhere. A line drawn at", "the top belongs to the page, and", "so does the one at the bottom of", "it, over the number of the page."];
        var document = Strict.Read(OnePage(Line(760, 72, 480) + Lines(72, 740, 12, left) + Lines(290, 740, 12, right) + Line(620, 72, 480)));
        Assert.Empty(document.Blocks.OfType<Table>());
        Assert.Contains("top to the bottom before the other column begins", document.ToText().Replace('\n', ' '));
    }

    [Fact]
    public void The_index_of_a_book_is_no_table()
    {
        string[] names = ["Abel", "Baker", "Cable", "Delta", "Easter", "Fable", "Gable", "Harbour", "Island", "Jungle", "Kettle", "Ladder", "Market", "Needle", "Orchard", "Palace"];
        var content = At(72, 780, "Index", 16) + string.Concat(names.Select((n, i) => At(72, 740 - 14 * i, $"{n}, {i * 3 + 4}, {i * 5 + 9}") + At(310, 740 - 14 * i, $"{names[^(i + 1)]} of the south, {i * 7 + 12}")));
        Assert.Empty(Strict.Read(OnePage(content)).Blocks.OfType<Table>());
    }
}
