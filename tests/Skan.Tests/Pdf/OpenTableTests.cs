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
        Assert.Contains("DOI: 10.1000/182", document.ToText(true));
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
