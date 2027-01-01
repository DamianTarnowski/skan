using System.Text;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Numbers of sections that stand alone in the middle of a line, as Polish contracts have them, and numbers that stuck to their text.</summary>
public class SectionNumberTests
{
    private static Document Of(IEnumerable<string> pages) => Assert.IsType<ReadResult.Done>(Document.Read(With(b => { foreach (var page in pages) b.Page(page); }))).Document;

    /// <summary>Pages with this at their top, each with a few lines of text.</summary>
    private static Document Under(params string[] tops) => Of(tops.Select((top, page) =>
    {
        var text = new StringBuilder(At(285, 772, top));
        for (var line = 0; line < 9 + page; line++) text.Append(At(72, 744 - 14 * line, $"the keeper went down to the lamp {line * 7 + page} times and cleaned the glass of it once more"));
        return text.ToString();
    }));

    private static IEnumerable<string> Short(Document document, BlockRole role) => document.Blocks.OfType<TextBlock>().Where(b => b.Role == role && b.Text.Length < 20).Select(b => b.Text);

    [Theory]
    [InlineData("\u00A7 1", "\u00A7 2", "\u00A7 6", "\u00A7 7", "\u00A7 10")]
    [InlineData("Article 1", "Article 2", "Article 3", "Article 4")]
    [InlineData("\u00A7 1.", "\u00A7 2.", "\u00A7 2a.", "\u00A7 3.")]
    public void At_the_tops_of_pages_they_are_no_headers(params string[] tops) => Assert.Equal(tops, Short(Under(tops), BlockRole.Body));

    [Fact]
    public void A_header_that_names_the_section_of_its_page_is_one()
    {
        string[] tops = ["\u00A7 1", "\u00A7 1", "\u00A7 2", "\u00A7 2", "\u00A7 2", "\u00A7 3", "\u00A7 3"];
        Assert.Equal(tops, Short(Under(tops), BlockRole.PageHeader));
    }

    [Fact]
    public void Under_the_title_of_a_chapter_they_start_a_paragraph()
    {
        var document = Of([At(72, 760, "This paper is made between the harbour and the keeper of the lamp, who both sign it.") + At(190, 720, "V. WHAT THE KEEPER IS PAID FOR") + At(290, 706, "\u00A7 3")
            + At(72, 680, "The keeper is paid for each night on which the lamp was lit, as it is said in")
            + At(72, 666, "\u00A7 3.")]);
        Assert.Contains(document.Blocks.OfType<TextBlock>(), b => b.Text == "\u00A7 3");
        Assert.Contains(document.Blocks.OfType<TextBlock>(), b => b.Text.EndsWith("as it is said in \u00A7 3.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_number_that_stuck_to_its_text_goes_on_with_the_list()
    {
        var document = Of([At(72, 760, "9. The keeper pays the tax, whose number is 8971383551") + At(72, 746, "10.Keepers of other lamps pay nothing at all, and nobody asks them") + At(72, 732, "11.Nobody is paid before the first night on which the lamp was lit at number")
            + At(72, 718, "3.Nobody knows why this stands here.")]);
        Assert.Equal(3, document.Blocks.Count);
        Assert.StartsWith("11.", Assert.IsType<TextBlock>(document.Blocks[2], exactMatch: false).Text, StringComparison.Ordinal);
    }
}
