using Skan.Tests.Pdf;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests;

/// <summary>A document cut into its pages: nothing is lost, and what goes on over a page stands on both.</summary>
public class ByPageTests
{
    private static readonly string[] Prose =
    [
        "The seller hands over the goods within fourteen days of the day on which the payment was", "credited to the bank account given in the order, and the buyer checks at once whether what",
        "was delivered is complete and undamaged, because later claims about visible faults are not", "considered unless the parties agreed otherwise in writing.",
    ];

    private static readonly string[] Cut =
    [
        "The tenant pays the rent by the tenth day of each month to the account of the landlord, and", "when the payment is late the landlord may ask for the interest that the law allows, but this", "right ends when the land-",
    ];

    private static readonly string[] Rest = ["lord does not use it within a year. Then the tenant owes nothing more for that month, and the", "matter is closed."];

    [Fact]
    public void A_paragraph_stands_on_both_of_its_pages()
    {
        var document = Strict.Read(With(b =>
        {
            b.Page(Lines(72, 700, 12, Prose) + Lines(72, 100, 12, Cut) + At(290, 30, "1"));
            b.Page(Lines(72, 780, 12, Rest) + Lines(72, 700, 12, Prose) + At(290, 30, "2"));
        }));
        var pages = document.ByPage();
        Assert.Equal([1, 2], pages.Select(p => Assert.Single(p.Pages).Number));
        Assert.EndsWith("right ends when the land", pages[0].ToText().Trim());
        Assert.StartsWith("lord does not use it", pages[1].ToText());
        Assert.Contains("The seller hands over", pages[1].ToText());
        Assert.All(pages, p => Assert.All(p.Blocks.OfType<TextBlock>(), t => Assert.Empty(t.Parts)));
        // A page can be searched as the whole document can.
        Assert.Equal(2, Assert.Single(pages[1].Locate("Then the tenant owes nothing more")).Page);
        Assert.Empty(pages[0].Locate("Then the tenant owes nothing more"));
        Assert.Equal(2, Assert.Single(document.Blocks.OfType<Paragraph>(), p => p.Text.StartsWith("The tenant", StringComparison.Ordinal)).Parts.Count); // the document itself is as it was
    }

    [Fact]
    public void What_goes_on_stands_under_the_head_of_the_page_and_a_note_at_its_foot()
    {
        static Paragraph Over(string text, int cut, BlockRole role) => new(text)
        {
            Page = 1, Bounds = new(1, 1, 2, 2), Role = role, Spans = [new(2, cut, TextStyle.Bold)],
            Parts = [new(0, cut, new(1, new(1, 1, 2, 2))), new(cut + 1, text.Length - cut - 1, new(2, new(3, 3, 4, 4)))],
        };
        var document = new Document
        {
            Format = DocumentFormat.Pdf, Pages = [new(1), new(2)],
            Blocks =
            [
                Over("a paragraph over pages", 11, BlockRole.Body), Over("1) a note over pages", 9, BlockRole.Footnote),
                new Paragraph("head") { Page = 2, Role = BlockRole.PageHeader }, new Paragraph("body") { Page = 2 }, new Paragraph("without a page"),
                new Paragraph("2) note") { Page = 2, Role = BlockRole.Footnote }, new Paragraph("foot") { Page = 2, Role = BlockRole.PageFooter },
            ],
            Hidden = [new("secret", HiddenReason.Invisible) { Page = 2 }],
            Warnings = [new(WarningKind.LeftOut, "one") { Page = 1 }, new(WarningKind.LeftOut, "all")],
        };
        var pages = document.ByPage();
        Assert.Equal(["a paragraph", "1) a note"], pages[0].Blocks.Select(b => ((TextBlock)b).Text));
        Assert.Equal(["head", "over pages", "body", "without a page", "over pages", "2) note", "foot"], pages[1].Blocks.Select(b => ((TextBlock)b).Text));
        Assert.Equal((2, new Bounds(3, 3, 4, 4)), (pages[1].Blocks[1].Page, pages[1].Blocks[1].Bounds));
        // Bold from the third letter of the first page to the first of the second one, the space between them left out.
        Assert.Equal(new TextSpan(2, 9, TextStyle.Bold), Assert.Single(((TextBlock)pages[0].Blocks[0]).Spans));
        Assert.Equal(new TextSpan(0, 1, TextStyle.Bold), Assert.Single(((TextBlock)pages[1].Blocks[1]).Spans));
        Assert.Equal((0, 1), (pages[0].Hidden.Count, pages[1].Hidden.Count));
        Assert.Equal(["one", ""], pages.Select(p => string.Concat(p.Warnings.Select(w => w.Message))));
    }

    [Fact]
    public void The_number_of_an_item_is_not_repeated_where_it_goes_on()
    {
        var item = new ListItem("first half second half") { Marker = "2)", Page = 1, Parts = [new(0, 10, new(1, default)), new(11, 11, new(2, default))] };
        var pages = new Document { Format = DocumentFormat.Pdf, Pages = [new(1), new(2)], Blocks = [item] }.ByPage();
        Assert.Equal(["2) first half", "second half"], pages.Select(p => p.ToMarkdown().Trim()));
    }

    [Fact]
    public void Each_page_has_the_rows_of_a_table_that_are_on_it_under_the_header()
    {
        TableCell Cell(int row, int column, string text, int page) => new(row, column, text) { Page = page == 1 ? null : page, Bounds = new(column, row, column + 1, row + 1) };
        var table = new Table(5, 2,
        [
            Cell(0, 0, "Item", 1), Cell(0, 1, "Price", 1), Cell(1, 0, "Rent", 1), Cell(1, 1, "10", 1), Cell(2, 0, "Water", 2), Cell(2, 1, "20", 2), Cell(3, 1, "30", 2), Cell(4, 0, "Light", 3), Cell(4, 1, "40", 3),
        ]) { HeaderRows = 1, Page = 1, LastPage = 3 };
        var document = new Document { Format = DocumentFormat.Pdf, Pages = [new(1), new(2), new(3)], Blocks = [table] };
        var pages = document.ByPage();
        Assert.Equal(["Item\tPrice\nRent\t10", "Item\tPrice\nWater\t20\n\t30", "Item\tPrice\nLight\t40"], pages.Select(p => p.ToText().TrimEnd('\n')));
        var second = Assert.IsType<Table>(Assert.Single(pages[1].Blocks));
        Assert.Equal((3, 1, 2, (int?)null, new Bounds(0, 2, 2, 4)), (second.RowCount, second.HeaderRows, second.Page, second.LastPage, second.Bounds));
        Assert.Equal(["Item", "Price"], second.Records()[0].Fields.Select(f => f.Name));
        Assert.Equal((1, 2), (Assert.Single(pages[1].Locate("Price")).Page, Assert.Single(pages[1].Locate("Water")).Page)); // the header is printed on the first page only
    }

    [Fact]
    public void A_long_header_is_not_repeated_on_a_thousand_pages()
    {
        const int pages = 1_000, wide = 5_000;
        var table = new Table(pages, wide, [.. Enumerable.Range(0, wide).Select(i => new TableCell(0, i, "h") { Page = 1 }), .. Enumerable.Range(1, pages - 1).Select(i => new TableCell(i, 0, "x") { Page = i + 1 })])
            { HeaderRows = 1, Page = 1, LastPage = pages };
        var split = new Document { Format = DocumentFormat.Pdf, Pages = [.. Enumerable.Range(1, pages).Select(i => new DocumentPage(i))], Blocks = [table] }.ByPage();
        Assert.Equal(wide + pages - 1, split.Sum(p => p.Blocks.OfType<Table>().Sum(t => t.Cells.Count)));
    }

    [Fact]
    public void Comments_go_with_what_they_are_about()
    {
        var document = new Document
        {
            Format = DocumentFormat.Pptx, Pages = [new(1), new(2)],
            Blocks = [new Paragraph("one") { Page = 1 }, new Paragraph("two") { Page = 2 }, new Paragraph("three") { Page = 2 }],
            Comments =
            [
                new("about one") { From = new(0, 1), To = new(0, 2), Blocks = [0] }, new("about three") { From = new(2, 0), To = new(2, 5), Blocks = [2] }, new("answer") { ReplyTo = 1, Page = 2 }, new("of the slide") { Page = 1 },
            ],
            Changes = [new(ChangeKind.Inserted, "three") { At = new(2, 0) }],
        };
        var pages = document.ByPage();
        Assert.Equal(["about one", "of the slide"], pages[0].Comments.Select(c => c.Text));
        Assert.Equal(["about three", "answer"], pages[1].Comments.Select(c => c.Text));
        Assert.Equal((new TextPosition(1, 0), 0), (pages[1].Comments[0].From!.Value, pages[1].Comments[1].ReplyTo!.Value));
        Assert.Equal([1], pages[1].Comments[0].Blocks);
        Assert.Equal(new TextPosition(1, 0), Assert.Single(pages[1].Changes).At);
        Assert.Empty(pages[0].Changes);
    }

    [Fact]
    public void A_format_without_pages_is_one()
    {
        var document = Strict.Read("Only text."u8.ToArray(), new() { FileName = "a.txt" });
        Assert.Same(document, Assert.Single(document.ByPage()));
    }
}
