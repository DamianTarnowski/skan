using System.Diagnostics;
using System.Text;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Numbers of pages that stand right under the text, at another height on each page.</summary>
public class PageNumberTests
{
    private static readonly string[] Words = ["lamp", "oil", "glass", "stairs", "boat", "book", "bell", "rope"];

    /// <summary>A page whose text ends in the middle of a sentence, and then the number.</summary>
    private static string Page(int page, string number, double at = 300, int? lines = null)
    {
        var (text, y) = (new StringBuilder(), 740.0);
        var count = lines ?? 9 + page * 5 % 17;
        for (var line = 0; line < count; line++, y -= 14)
            text.Append(At(72, y, $"{(line == 0 ? "and " : "")}the keeper of the {Words[(line + page) % 8]} went down to the {Words[(line * 3 + page) % 8]} and cleaned it once more that day so that it"));
        return text.Append(At(at, y - 14, number)).ToString();
    }

    private static Document Of(IEnumerable<string> pages) => Assert.IsType<ReadResult.Done>(Document.Read(With(b => { foreach (var page in pages) b.Page(page); }))).Document;

    private static string[] Footers(Document document) => [.. document.Blocks.OfType<TextBlock>().Where(b => b.Role == BlockRole.PageFooter).Select(b => b.Text)];

    [Theory]
    [InlineData("{0}", 300)]
    [InlineData("- {0} -", 290)]
    [InlineData("-{0}-", 290)]
    [InlineData("Page {0} of 6", 280)]
    [InlineData("A-{0}", 300)]
    [InlineData("{0}", 72)]
    public void A_number_under_the_text_is_none_of_it(string form, double at)
    {
        var document = Of(Enumerable.Range(1, 6).Select(i => Page(i, string.Format(form, i), at)));
        Assert.Equal(Enumerable.Range(1, 6).Select(i => string.Format(form, i)), Footers(document));
        // And the sentence goes on over all the pages.
        Assert.StartsWith("and the keeper", Assert.Single(document.Blocks.OfType<Paragraph>(), b => b.Role == BlockRole.Body).Text);
    }

    [Fact]
    public void Roman_numbers_count_too()
    {
        string[] numbers = ["i", "ii", "iii", "iv", "v", "vi"];
        Assert.Equal(numbers, Footers(Of(numbers.Select((n, i) => Page(i, n)))));
    }

    [Fact]
    public void They_may_start_again_and_some_may_be_missing()
    {
        int?[] numbers = [1, 2, 3, null, 5, 6, 1, 2, 3, 4];
        Assert.Equal(numbers.OfType<int>().Select(n => $"{n}"), Footers(Of(numbers.Select((n, i) => Page(i, n is null ? "" : $"{n}")))));
    }

    [Fact]
    public void A_page_of_paper_may_end_in_the_middle_of_one_of_the_file()
    {
        var number = 0;
        var pages = Enumerable.Range(0, 5).Select(i =>
        {
            var (text, y) = (new StringBuilder(), 760.0);
            for (var line = 0; line < 44; line++, y -= 14)
            {
                // Every 30 lines one of paper ends, and its number is drawn in the middle.
                if ((i * 44 + line) % 30 == 29) text.Append(At(300, y, $"{++number}"));
                else text.Append(At(72, y, $"the keeper of the {Words[line % 8]} went down to the {Words[(line * 3 + i) % 8]} and cleaned it once more that day so that it"));
            }
            return text.ToString();
        }).ToList();
        Assert.Equal(Enumerable.Range(1, number).Select(n => $"{n}"), Footers(Of(pages)));
    }

    [Fact]
    public void Numbers_that_do_not_count_on_stay_in_the_text()
    {
        int[] numbers = [17, 4, 23, 8, 15, 42];
        var document = Of(numbers.Select((n, i) => Page(i, $"{n}")));
        Assert.Empty(Footers(document));
        foreach (var number in numbers) Assert.Contains($"{number}", document.ToText());
    }

    [Fact]
    public void Numbers_that_count_on_one_page_stay_in_the_text()
    {
        // The scale of a chart.
        var page = new StringBuilder();
        for (var i = 1; i <= 12; i++) page.Append(At(300, 760 - i * 40, $"{i}"));
        Assert.Empty(Footers(Of([page.ToString(), Page(1, ""), Page(2, ""), Page(3, "")])));
    }

    [Fact]
    public void Numbers_of_clauses_at_the_left_stay_in_the_text()
    {
        // Each page has one clause, whose number stands over it.
        var pages = Enumerable.Range(1, 6).Select(i => At(72, 760, $"{i}") + Page(i, "").Replace("740", "736"));
        Assert.Empty(Footers(Of(pages)));
    }

    [Fact]
    public void Thousands_of_numbers_take_no_time()
    {
        var pages = Enumerable.Range(0, 200).Select(p =>
        {
            var page = new StringBuilder();
            for (var i = 0; i < 400; i++) page.Append(At(300, 800 - i * 1.9, $"{(p + i) % 50 + 1}", 1.5));
            return page.ToString();
        }).ToList();
        var file = With(b => { foreach (var page in pages) b.Page(page); });
        var clock = Stopwatch.StartNew();
        Document.Read(file);
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"took {clock.Elapsed}");
    }
}
