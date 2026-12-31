using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>What people read and the text of the file does not say: signs that are drawn, and tables that are written with bars.</summary>
public class DrawnTextTests
{
    // The figure 2 as two curves and a line, 3 wide and 5 high.
    private static string Two(double x, double y) => FormattableString.Invariant($"q 1 0 0 1 {x} {y} cm 0.45 w 0 3.4 m 0.1 5 2.7 5 2.7 3.2 c 2.7 2.6 1.5 1.5 0 0.4 c 2.8 0.4 l S Q ");

    [Theory]
    [InlineData(0.2)]
    [InlineData(-2)] // over the last digit
    public void A_raised_number_that_is_drawn_is_not_lost_quietly(double by)
    {
        var end = 72 + Width("See art. 109", 10) + by;
        var document = Strict.Read(OnePage(At(72, 700, "See art. 109") + Two(end, 703.5) + At(end + 3.4, 700, ". A clause under an upper index.")));
        var text = Assert.Single(document.Blocks.OfType<TextBlock>()).Text;
        Assert.StartsWith("See art. 109\uFFFD", text);
        Assert.EndsWith("A clause under an upper index.", text);
        Assert.Equal((WarningKind.UnreadableText, 1), Assert.Single(document.Warnings) is var warning ? (warning.Kind, warning.Page) : default);
    }

    [Theory]
    [InlineData("", "1 g {0} 702 3 9 re f 0 g ", 0)] // painted over
    [InlineData("0 g 60 690 400 25 re f 1 g ", "", 0)] // black on black
    [InlineData("0 g 60 690 400 25 re f 1 g 1 G ", "", 1)] // white on black
    [InlineData("", "{1}", 1)] // drawn twice
    public void Only_a_sign_that_people_see_leaves_a_mark(string before, string after, int marks)
    {
        var end = 72 + Width("See art. 109", 10) + 0.2;
        after = string.Format(System.Globalization.CultureInfo.InvariantCulture, after, end, Two(end, 703.5));
        var document = Strict.Read(OnePage(before + At(72, 700, "See art. 109") + Two(end, 703.5) + after + At(end + 3.4, 700, ". A clause.")));
        Assert.Equal(marks, document.ToText().Count(c => c == '\uFFFD'));
        Assert.StartsWith("See art. 109", document.ToText());
    }

    [Fact]
    public void A_sliver_of_a_figure_is_no_sign()
    {
        var end = 72 + Width("See art. 109", 10) + 0.2;
        var document = Strict.Read(OnePage(At(72, 700, "See art. 109") + FormattableString.Invariant($"q {end + 2.55} 690 10 30 re W n ") + Two(end, 703.5) + "Q " + At(end + 3.4, 700, ". A clause.")));
        Assert.DoesNotContain("\uFFFD", document.ToText());
    }

    [Fact]
    public void A_letter_that_is_drawn_within_a_word_leaves_a_mark()
    {
        var from = 72 + Width("Demog", 10);
        var document = Strict.Read(OnePage(At(72, 700, "Demog") + Two(from + 0.2, 700) + At(from + 3.4, 700, "aphical data of all the patients")));
        Assert.Equal("Demog\uFFFDaphical data of all the patients", Assert.Single(document.Blocks.OfType<TextBlock>()).Text);
    }

    [Theory]
    [InlineData(-20, 0)] // before the text, like the sign of an item
    [InlineData(60, -9)] // under it
    [InlineData(60, 14)] // over it
    [InlineData(30, 0)] // over a letter that is written there
    [InlineData(300, 0)] // far behind it
    public void A_figure_elsewhere_is_no_sign(double x, double y)
    {
        var document = Strict.Read(OnePage(At(72, 700, "A line of quite ordinary text") + Two(72 + x, 700 + y)));
        Assert.Equal("A line of quite ordinary text", Assert.Single(document.Blocks.OfType<TextBlock>()).Text);
        Assert.Empty(document.Warnings);
    }

    [Fact]
    public void Boxes_and_lines_between_words_are_no_signs()
    {
        var end = 72 + Width("The choice", 10);
        var document = Strict.Read(OnePage(At(72, 700, "The choice") + FormattableString.Invariant($"{end + 0.5} 700 2 6 re S {end + 1} 699 m {end + 1} 708 l S ") + At(end + 3, 700, "of the reader")));
        Assert.DoesNotContain("\uFFFD", document.ToText());
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("| ", " |")]
    public void Rows_written_with_bars_are_a_table(string before, string after)
    {
        string[] rows = ["Code | Price in 2026 | Price in 2024", "KLT | 42.50 PLN | 63.00 EUR", "ABC | | 7.10 USD"];
        var document = Strict.Read(OnePage(Lines(72, 740, 12, "The prices of both years are these:") + Lines(72, 700, 12, [.. rows.Select(r => before + r + after)]) + Lines(72, 640, 12, "They do not include the tax.")));
        var table = Assert.Single(document.Blocks.OfType<Table>());
        Assert.Equal((3, 3, 1), (table.RowCount, table.ColumnCount, table.HeaderRows));
        Assert.Equal(["Code", "Price in 2026", "Price in 2024", "KLT", "42.50 PLN", "63.00 EUR", "ABC", "", "7.10 USD"], table.Cells.OrderBy(c => c.Row).ThenBy(c => c.Column).Select(c => c.Text));
        Assert.Equal(["The prices of both years are these:", "They do not include the tax."], document.Blocks.OfType<TextBlock>().Select(b => b.Text));
    }

    [Fact]
    public void A_line_drawn_with_signs_under_the_heading_is_not_a_row()
    {
        var document = Strict.Read(OnePage(Lines(72, 700, 12, "Code | Price | Year", "-----+-------+------", "KLT | 42.50 | 2026", "ABC | 7.10 | 2024")));
        Assert.Equal((3, 3), Assert.Single(document.Blocks.OfType<Table>()) is var table ? (table.RowCount, table.ColumnCount) : default);
        Assert.DoesNotContain("---", document.ToText());
    }

    [Theory]
    [InlineData("-----+-------+------", false)]
    [InlineData("____________________", true)] // to sign on
    [InlineData("::: === :::", true)]
    public void What_stands_under_a_table_with_bars_is_lost_only_when_it_closes_the_table(string last, bool stays)
    {
        var document = Strict.Read(OnePage(Lines(72, 700, 12, "Code | Price | Year", "KLT | 42.50 | 2026", "ABC | 7.10 | 2024", last)));
        Assert.Equal((3, 3), Assert.Single(document.Blocks.OfType<Table>()) is var table ? (table.RowCount, table.ColumnCount) : default);
        Assert.Equal(stays ? last : "", string.Join("/", document.Blocks.OfType<TextBlock>().Select(b => b.Text)));
    }

    [Fact]
    public void A_row_that_stands_far_to_the_side_does_not_belong_to_the_headings()
    {
        var document = Strict.Read(OnePage(Lines(40, 700, 12, "Code | Price in 2026 | Price in 2024") + Lines(315, 680, 12, "KLT | 42.50 PLN | 63.00 EUR")));
        Assert.Empty(document.Blocks.OfType<Table>());
    }

    [Theory]
    [InlineData("so that we have | f(a) | = | f(b) | for all", "and also that | g(a) | = | g(b) | holds")] // mathematics
    [InlineData("Neurology | Volume 103 | July 2024", "The text of the page begins under this line.")] // the foot of a page
    [InlineData("one | two and some text", "three | and some more of it")]
    public void Bars_in_a_text_make_no_table(params string[] lines)
    {
        var document = Strict.Read(OnePage(Lines(72, 700, 12, lines)));
        Assert.Empty(document.Blocks.OfType<Table>());
    }
}
