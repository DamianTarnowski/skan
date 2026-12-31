using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>What the end of a page or a column cuts in two: paragraphs, items of lists, notes.</summary>
public class OverThePageTests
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

    private static string Text(TextBlock block, TextPart part) => block.Text.Substring(part.Start, part.Length);

    [Fact]
    public void A_paragraph_says_where_the_page_cuts_it()
    {
        var document = Strict.Read(With(b =>
        {
            b.Page(Lines(72, 700, 12, Prose) + Lines(72, 100, 12, Cut) + At(290, 30, "1"));
            b.Page(Lines(72, 780, 12, "lord does not use it within a year. Then the tenant owes nothing more for that month, and the", "matter is closed.") + Lines(72, 700, 12, Prose) + At(290, 30, "2"));
        }));
        var block = Assert.Single(document.Blocks.OfType<Paragraph>(), p => p.Text.StartsWith("The tenant pays", StringComparison.Ordinal));
        Assert.Contains("when the landlord does not", block.Text);
        Assert.Equal([1, 2], block.Parts.Select(p => p.Area.Page));
        Assert.Equal((block.Page, block.Bounds), (block.Parts[0].Area.Page, block.Parts[0].Area.Bounds));
        // The word that was divided is cut where the hyphen stood.
        Assert.EndsWith("right ends when the land", Text(block, block.Parts[0]));
        Assert.StartsWith("lord does not use it", Text(block, block.Parts[1]));
        Assert.EndsWith("matter is closed.", Text(block, block.Parts[1]));
        Assert.InRange(block.Parts[1].Area.Bounds.Top, 0, 100);
        Assert.All(document.Blocks.OfType<TextBlock>().Where(b => b != block), b => Assert.Empty(b.Parts));

        // Chunks and quotations take the places from there.
        var chunk = document.Chunks(new() { MinTokens = 0, MaxTokens = 2_000 }).First(c => c.Text.Contains("The tenant pays"));
        Assert.Equal((1, 2), (chunk.Page, chunk.LastPage));
        Assert.Equal(2, Assert.Single(document.Locate("Then the tenant owes nothing more")).Page);
        Assert.Equal([1, 2], Assert.Single(document.Locate("right ends when the landlord does not use it")).Areas.Select(a => a.Page));
    }

    [Fact]
    public void The_parts_of_an_item_of_a_list_leave_out_its_mark()
    {
        var document = Strict.Read(With(b =>
        {
            b.Page(Lines(72, 700, 12, Prose) + At(72, 88, "2)") + Lines(86, 88, 12, "the tenant pays for the water and the heating by the meter, for the lift and the light of the", "stairs by the number of people who"));
            b.Page(At(86, 780, "live in the flat on the first day of the month.") + Lines(72, 700, 12, Prose));
        }));
        var item = Assert.Single(document.Blocks.OfType<ListItem>());
        Assert.Equal("2)", item.Marker);
        Assert.Equal(["the tenant pays for the water and the heating by the meter, for the lift and the light of the stairs by the number of people who", "live in the flat on the first day of the month."], item.Parts.Select(p => Text(item, p)));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_note_goes_on_at_the_foot_of_the_next_page(bool isLower)
    {
        const string line = "0.5 w 72 112 m 216 112 l S\n";
        var rest = isLower ? "which was announced in the journal of the year before and has been in force since then." : "Journal of Laws of the year before, which has been in force since then.";
        var document = Strict.Read(With(b =>
        {
            b.Page(Lines(72, 700, 12, Prose) + line + At(72, 103, "1)", 6) + At(82, 100, "As worded by the first article of the act of the fourth of July on the change of the act on rent", 8) + At(82, 90, isLower ? "and of some other acts," : "and of some other acts, item 12 of the", 8));
            b.Page(Lines(72, 700, 12, Prose) + line + At(82, 100, rest, 8) + At(72, 83, "2)", 6) + At(82, 80, "Added by the second article of the same act.", 8));
        }));
        var notes = document.Blocks.Where(b => b.Role == BlockRole.Footnote).Cast<TextBlock>().ToArray();
        Assert.Equal(2, notes.Length);
        Assert.EndsWith(rest, notes[0].Text);
        Assert.Equal([1, 2], notes[0].Parts.Select(p => p.Area.Page));
        Assert.StartsWith("2)", notes[1].Text);
        Assert.Equal(2, document.Blocks.OfType<Paragraph>().Count(p => p.Role == BlockRole.Body));
    }

    [Fact]
    public void Small_print_under_the_text_is_no_note_unless_it_stands_at_the_foot()
    {
        static BlockRole Of(double y, string line = "") => Strict.Read(OnePage(Lines(72, 700, 12, Prose) + line + At(72, y + 3, "1)", 6) + At(82, y, "This act carries out a directive on the rights of people who rent a flat.", 8))).Blocks[^1].Role;
        Assert.Equal(BlockRole.Body, Of(652));
        Assert.Equal(BlockRole.Footnote, Of(100));
        Assert.Equal(BlockRole.Footnote, Of(652, "0.5 w 72 661 m 216 661 l S\n")); // the last page of a book, with a line over the notes
    }

    [Fact]
    public void A_whole_page_of_small_print_is_no_foot_of_a_page()
    {
        // An index: numbers begin many of its lines, and one page ends in the middle of an entry.
        var entries = Enumerable.Range(0, 40).Select(i => i % 3 == 0 ? $"{100 + i} rent, paid late, {i + 3}, {i + 40}" : $"landlord, duties of, {i + 7}, {i + 90},").ToArray();
        var document = Strict.Read(With(b =>
        {
            for (var i = 0; i < 6; i++) b.Page(Lines(72, 700, 12, [.. Prose, .. Prose, .. Prose, .. Prose]));
            for (var i = 0; i < 2; i++) b.Page(string.Concat(entries.Select((e, k) => At(72, 740 - k * 10, e, 8))));
        }));
        Assert.DoesNotContain(document.Blocks, b => b.Role == BlockRole.Footnote);
    }
}
