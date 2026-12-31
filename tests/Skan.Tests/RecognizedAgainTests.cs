using System.Diagnostics;
using Skan.Reading;
using Skan.Recognition;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests;

/// <summary>Recognised text on pages that have text already: nothing may be lost, come twice, or pass for the text of the file.</summary>
public class RecognizedAgainTests(ITestOutputHelper log)
{
    private static IEnumerable<Word> Line(double x, double foot, string text, double size = 10)
    {
        foreach (var word in text.Split(' '))
        {
            yield return new(word, new(x, foot - 0.8 * size, x + Width(word, size), foot + 0.2 * size));
            x += Width(word + " ", size);
        }
    }

    private static Document Of(PageContent content, int pages, params Block[] blocks) => new()
    {
        Format = DocumentFormat.Pdf, PageCount = pages, Blocks = blocks, Pages = [.. Enumerable.Range(1, pages).Select(n => new DocumentPage(n) { Width = 595, Height = 842, Content = content })],
        Warnings = content == PageContent.Unreadable ? [.. Enumerable.Range(1, pages).Select(n => new Warning(WarningKind.UnreadableText, "The letters cannot be read.") { Page = n })] : [],
    };

    private static TableCell Cell(int row, int column, string text, int page, double top) => new(row, column, text) { Page = page, Bounds = new(60 + 200 * column, top, 60 + 200 * column + 60, top + 10) };

    /// <summary>A table with one row on each page, near its top, and two more on the last.</summary>
    private static Table Long(int pages, bool isRecognized = false) => new(pages + 1, 2, [.. Enumerable.Range(0, pages).SelectMany(p => new[] { Cell(p, 0, $"Rent {p + 1}", p + 1, 100), Cell(p, 1, $"{p + 1}00.00", p + 1, 100) }), Cell(pages, 0, "Sum", pages, 120), Cell(pages, 1, "999.00", pages, 120)])
    {
        Page = 1, LastPage = pages, HeaderRows = 1, Bounds = new(60, 100, 320, 110), IsRecognized = isRecognized,
    };

    [Fact]
    public void What_is_left_of_a_recognised_table_is_still_recognised()
    {
        var after = Of(PageContent.ScanWithText, 2, Long(2, isRecognized: true)).WithRecognized([new(2) { Words = [.. Line(60, 300, "Better")] }]);
        var left = Assert.Single(after.Blocks.OfType<Table>());
        Assert.Equal(["Rent 1", "100.00"], left.Cells.Select(c => c.Text));
        Assert.True(left.IsRecognized);
    }

    [Fact]
    public void Rows_that_go_shorten_the_cells_beside_them_and_the_head()
    {
        var table = new Table(3, 2, [Cell(0, 0, "Lease", 1, 100) with { RowSpan = 2 }, Cell(0, 1, "a", 1, 100), Cell(1, 1, "b", 2, 100), Cell(2, 0, "Sale", 3, 100), Cell(2, 1, "c", 3, 100)]) { Page = 1, LastPage = 3, HeaderRows = 2, Bounds = new(60, 100, 320, 110) };
        var after = Of(PageContent.ScanWithText, 3, table).WithRecognized([new(2) { Words = [.. Line(260, 108, "bb")] }]);
        var left = Assert.Single(after.Blocks.OfType<Table>());
        Assert.Equal((2, 1), (left.RowCount, left.HeaderRows));
        Assert.All(left.Cells, c => Assert.Equal(1, c.RowSpan));
        Assert.Equal(["Lease", "a", "Sale", "c"], left.Cells.Select(c => c.Text));
    }

    [Fact]
    public void What_is_left_of_a_long_table_stands_on_its_own_page()
    {
        var picture = new Picture { Page = 1, Bounds = new(60, 600, 200, 700) };
        var after = Of(PageContent.ScanWithText, 2, Long(2), picture, new Paragraph("The end of the second page.") { Page = 2, Bounds = new(60, 700, 300, 710) })
            .WithRecognized([new(1) { Words = [.. Line(60, 108, "Rent 1"), .. Line(260, 108, "100.00")] }, new(2) { Words = [.. Line(60, 508, "Something new on the second page")] }]);
        Assert.Equal(after.Blocks.Select(b => b.Page).Order(), after.Blocks.Select(b => b.Page));
        Assert.Equal(["100.00", "200.00", "999.00"], new[] { "100.00", "200.00", "999.00" }.Where(t => after.ToText().Split(t).Length == 2));
        var table = after.Blocks.OfType<Table>().Single(t => t.Cells.Any(c => c.Text == "999.00"));
        Assert.Equal((2, 100), (table.Page, table.Bounds!.Value.Top));
        Assert.True(after.Blocks.ToList().IndexOf(table) < after.Blocks.ToList().FindIndex(b => b is TextBlock { Text: var t } && t.StartsWith("Something")));
    }

    [Theory]
    [InlineData(PageContent.Unreadable)] [InlineData(PageContent.ScanWithText)]
    public void A_reading_that_found_nothing_does_not_stand_in_the_way_of_the_next(PageContent content)
    {
        var before = Of(content, 1, new Paragraph("Tlre rcnt is l.2OO") { Page = 1, Bounds = new(60, 100, 150, 110) });
        var empty = before.WithRecognized([new(1)]);
        Assert.Equal(before.Blocks, empty.Blocks);
        Assert.Equal(before.Warnings, empty.Warnings); // nobody has read it yet
        var after = empty.WithRecognized([new(1) { Words = [.. Line(60, 108, "The rent is 1,200")] }]);
        Assert.Equal("The rent is 1,200", Assert.IsAssignableFrom<TextBlock>(Assert.Single(after.Blocks)).Text);
        Assert.Empty(after.Warnings);
    }

    [Fact]
    public void The_text_that_a_scan_has_of_its_own_stays_through_every_reading()
    {
        var before = Of(PageContent.Scan, 1, new Paragraph("Received 1234/27") { Page = 1, Bounds = new(300, 20, 400, 30) });
        var after = Document.FromJson(before.WithRecognized([new(1) { Words = [.. Line(300, 28, "Recelved 1284/27"), .. Line(60, 108, "The rent")] }]).ToJson()).WithRecognized([new(1) { Words = [.. Line(300, 28, "Recelved 1284/27"), .. Line(60, 108, "The new rent")] }]);
        Assert.Equal(["Received 1234/27", "The new rent"], after.Blocks.Select(b => ((TextBlock)b).Text));
        Assert.Equal([false, true], after.Blocks.Select(b => b.IsRecognized));
    }

    [Theory]
    [InlineData(6)] [InlineData(4)] [InlineData(-4)] [InlineData(0)]
    public void An_amount_that_is_read_a_little_lower_comes_once(double shift)
    {
        var before = Of(PageContent.ScanWithText, 1, new Paragraph("$1,250.00") { Page = 1, Bounds = new(450, 500, 520, 510) });
        var after = before.WithRecognized([new(1) { Words = [new("$1,250.00", new(450, 500 + shift, 520, 512 + shift))] }]);
        Assert.True(Assert.Single(after.Blocks).IsRecognized);
    }

    [Fact]
    public void A_line_next_to_the_new_one_stays()
    {
        var before = Of(PageContent.ScanWithText, 1, new Paragraph("Interest 14.20") { Page = 1, Bounds = new(60, 100, 160, 110) });
        var after = before.WithRecognized([new(1) { Words = [.. Line(60, 118, "Rent 1,200.00", 12)] }]);
        Assert.Equal(["Interest 14.20", "Rent 1,200.00"], after.Blocks.Select(b => ((TextBlock)b).Text));
    }

    [Fact]
    public void A_table_of_which_only_the_foot_was_read_again_keeps_the_rest()
    {
        var table = new Table(20, 2, [.. Enumerable.Range(0, 20).SelectMany(r => new[] { Cell(r, 0, $"Item {r}", 1, 100 + 20 * r), Cell(r, 1, $"{r}7.31", 1, 100 + 20 * r) })]) { Page = 1, Bounds = new(60, 100, 320, 490), HeaderRows = 1 };
        var after = Of(PageContent.ScanWithText, 1, table).WithRecognized([new(1) { Words = [.. Enumerable.Range(16, 4).SelectMany(r => Line(60, 108 + 20 * r, $"Item {r}").Concat(Line(260, 108 + 20 * r, $"{r}7.31")))] }]);
        var text = after.ToText();
        Assert.All(Enumerable.Range(0, 20), r => Assert.Equal(1, text.Split([' ', '\n', '\t', '|'], StringSplitOptions.RemoveEmptyEntries).Count(w => w == $"{r}7.31")));
    }

    [Fact]
    public void A_paragraph_of_which_one_line_was_read_again_is_neither_lost_nor_doubled()
    {
        var before = Of(PageContent.ScanWithText, 1, new Paragraph("The rent is 1,200.00 a month and is paid in advance. The deposit is 3,600.00 and is given back in 30 days.") { Page = 1, Bounds = new(60, 100, 300, 146) });
        var text = before.WithRecognized([new(1) { Words = [.. Line(60, 144, "is given back in 30 days.")] }]).ToText();
        Assert.Contains("1,200.00", text);
        Assert.Contains("3,600.00", text);
        Assert.Equal(2, text.Split("30 days").Length);
    }

    [Fact]
    public void A_row_that_was_not_read_a_second_time_is_not_lost()
    {
        var table = new Table(3, 2, [.. Enumerable.Range(0, 3).SelectMany(r => new[] { Cell(r, 0, $"Item {r}", 1, 100 + 20 * r), Cell(r, 1, $"{r}7.31", 1, 100 + 20 * r) })]) { Page = 1, Bounds = new(60, 100, 320, 150) };
        var after = Of(PageContent.ScanWithText, 1, table).WithRecognized([new(1) { Words = [.. new[] { 0, 2 }.SelectMany(r => Line(60, 108 + 20 * r, $"Item {r}").Concat(Line(260, 108 + 20 * r, $"{r}7.31")))] }]);
        foreach (var amount in new[] { "07.31", "17.31", "27.31" }) Assert.Equal(2, after.ToText().Split(amount).Length);
    }

    [Fact]
    public void Words_of_what_is_left_of_a_table_stay_on_their_page()
    {
        var before = Of(PageContent.ScanWithText, 2, Long(2));
        before = before with { Pages = [before.Pages[0], before.Pages[1] with { Words = [new("999.00", new(260, 120, 320, 130))] }] };
        var after = before.WithRecognized([new(1) { Words = [.. Line(60, 108, "Rent 1"), .. Line(260, 108, "100.00")] }, new(2) { Words = [.. Line(60, 508, "Something new")] }]);
        Assert.Contains(after.Pages[1].Words, w => w.Text == "999.00");
    }

    [Theory]
    [InlineData(1)] [InlineData(2)]
    public void A_table_of_the_file_is_not_read_a_second_time_from_the_picture(int pages)
    {
        var words = Line(60, 108, "Rent 1").Concat(Line(260, 108, "l00.00")).Concat(Line(60, 508, "Only on the picture"));
        var table = pages == 2 ? Long(2) : new Table(1, 2, [Cell(0, 0, "Rent 1", 1, 100), Cell(0, 1, "100.00", 1, 100)]) { Page = 1, Bounds = new(60, 100, 320, 110) };
        var after = Of(PageContent.Text, pages, table).WithRecognized([new(1) { Words = [.. words] }]);
        Assert.DoesNotContain("l00.00", after.ToText());
        Assert.Contains("Only on the picture", after.ToText());
        Assert.Contains(table, after.Blocks);
    }

    [Fact]
    public void A_word_that_goes_on_over_a_page_stays_whole()
    {
        const string text = "international law and more";
        Bounds place = new(60, 100, 200, 110);
        var before = Of(PageContent.ScanWithText, 4, new Paragraph(text) { Page = 1, Bounds = place, Spans = [new(5, 8, TextStyle.Bold)], Parts = [new(0, 5, new(1, place)), new(5, 8, new(2, place)), new(14, 3, new(3, place)), new(18, 8, new(4, place))] });
        string After(int page) => ((TextBlock)before.WithRecognized([new(page) { Words = [.. Line(60, 108, "Something else stands here")] }]).Blocks.First(b => !b.IsRecognized)).Text;
        Assert.Equal("international law", After(4));
        Assert.Equal("national law and more", After(1));
        Assert.Equal("inter law and more", After(2));
    }

    private static IReadOnlyList<Word> Tight(double x, double foot, string text, double size) => [.. Line(x, foot, text, size).Select(w =>
        w with { Bounds = new(w.Bounds.Left, foot - (w.Text.Any(c => char.IsUpper(c) || char.IsDigit(c) || "bdfhklt".Contains(c)) ? 0.72 : 0.48) * size, w.Bounds.Right, foot + (w.Text.Any("gjpqy".Contains) ? 0.2 : 0) * size) })];

    [Theory]
    [InlineData(PageContent.ScanWithText, "____")] [InlineData(PageContent.Unreadable, "-")] [InlineData(PageContent.ScanWithText, "")]
    public void What_was_written_into_an_empty_form_is_read(PageContent content, string blank)
    {
        var form = new Table(2, 2, [Cell(0, 0, blank, 1, 100), Cell(0, 1, blank, 1, 100), Cell(1, 0, blank, 1, 120), Cell(1, 1, blank, 1, 120)]) { Page = 1, Bounds = new(60, 100, 320, 130) };
        var text = Of(content, 1, form).WithRecognized([new(1) { Words = [.. Line(60, 108, "Rent"), .. Line(260, 108, "1,200.00"), .. Line(60, 128, "Paid")] }]).ToText();
        foreach (var word in new[] { "Rent", "1,200.00", "Paid" }) Assert.Equal(2, text.Split(word).Length);
    }

    [Fact]
    public void What_was_written_beside_the_rows_that_stay_is_read()
    {
        var form = new Table(4, 2, [.. Enumerable.Range(0, 4).SelectMany(r => new[] { Cell(r, 0, $"Item {r}", 1, 100 + 20 * r), Cell(r, 1, "____", 1, 100 + 20 * r) })]) { Page = 1, Bounds = new(60, 100, 320, 170) };
        var text = Of(PageContent.ScanWithText, 1, form).WithRecognized([new(1) { Words = [.. Line(260, 128, "7.31")] }]).ToText();
        Assert.Contains("7.31", text);
        Assert.Contains("Item 1", text);
    }

    [Fact]
    public void A_table_of_which_a_row_was_not_read_stays_with_its_dashes()
    {
        var table = new Table(3, 2, [Cell(0, 0, "Head", 1, 100), Cell(0, 1, "Rent", 1, 100), Cell(1, 0, "-", 1, 120), Cell(1, 1, "-", 1, 120), Cell(2, 0, "Sum", 1, 140), Cell(2, 1, "9.10", 1, 140)]) { Page = 1, Bounds = new(60, 100, 320, 150) };
        var after = Of(PageContent.ScanWithText, 1, table).WithRecognized([new(1) { Words = [.. Line(60, 108, "Head"), .. Line(260, 108, "Rent")] }]);
        Assert.Equal([table], after.Blocks);
    }

    [Theory]
    [InlineData(100)] [InlineData(120)]
    public void Rows_that_share_a_cell_stay_or_go_together(double top)
    {
        // Only one of the two rows was read again; the cell beside them belongs to both.
        var table = new Table(2, 2, [new(0, 0, "Utilities") { RowSpan = 2, Page = 1, Bounds = new(60, 100, 150, 140) }, Cell(0, 1, "Jan 100", 1, 100), Cell(1, 1, "Feb 200", 1, 120)]) { Page = 1, Bounds = new(60, 100, 320, 140) };
        var after = Of(PageContent.ScanWithText, 1, table).WithRecognized([new(1) { Words = [.. Line(60, top + 8, "Utilities"), .. Line(260, top + 8, top == 100 ? "Jan 100" : "Feb 200")] }]);
        var text = after.ToText();
        foreach (var word in new[] { "Utilities", "100", "200" }) Assert.Equal(2, text.Split(word).Length);
        Assert.Equal(2, Assert.Single(after.Blocks.OfType<Table>()).Cells[0].RowSpan);
    }

    [Theory]
    [InlineData(12, 24)] [InlineData(12, 28.8)] [InlineData(10, 12)]
    public void Small_signs_in_a_text_of_the_file_are_not_read_a_second_time(double size, double step)
    {
        const string line = "The rent for the whole year is to be paid in advance, one month after another";
        var text = string.Join(' ', Enumerable.Repeat(line, 8));
        var box = new Bounds(60, 100, 60 + Width(line, size), 100 + 7 * step + size);
        Word[] signs = [new(",", new(200, 108, 202, 110)), new(".", new(220, 100 + step + 7, 222, 100 + step + 9)), new("one", new(240, 100 + 2 * step + 4, 256, 100 + 2 * step + 4 + 0.46 * size))];
        var after = Of(PageContent.Text, 1, new Paragraph(text) { Page = 1, Bounds = box }).WithRecognized([new(1) { Words = [.. signs, .. Line(60, 700, "Only on the picture")] }]);
        Assert.Equal([text, "Only on the picture"], after.Blocks.Select(b => ((TextBlock)b).Text));
        // And a watermark over the page says nothing of what stands under it.
        after = Of(PageContent.Text, 1, new Paragraph("CONFIDENTIAL") { Page = 1, Bounds = new(100, 200, 500, 700) }).WithRecognized([new(1) { Words = [.. Line(150, 400, "The rent is paid")] }]);
        Assert.Contains("The rent is paid", after.ToText());
    }

    [Theory]
    [InlineData(12, 14.4, 0)] [InlineData(12, 18, 0)] [InlineData(12, 24, 0)] [InlineData(12, 28.8, 0)] [InlineData(12, 14.4, 2)] [InlineData(12, 24, 2)] [InlineData(12, 28.8, 3)]
    public void Lines_far_apart_are_one_text_and_a_line_that_is_missing_is_noticed(double size, double step, int missing)
    {
        string[] lines = ["was so near our own case as one can see on a map", "The costs 1,200.00 are borne by one of us in a year", "or more as soon as someone comes near our home", "Nobody knew 3,600.00 was too much for a room so near"];
        var old = new Paragraph(string.Join(' ', lines).Replace("near", "ncar")) { Page = 1, Bounds = new(60, 100, 60 + lines.Max(l => Width(l, size)), 100 + 3 * step + size) };
        var after = Of(PageContent.ScanWithText, 1, old).WithRecognized([new(1) { Words = [.. lines.SelectMany((l, i) => i + 1 == missing ? [] : Tight(60, 100 + i * step + 0.8 * size, l, size))] }]);
        Assert.Equal(missing == 0 ? string.Join(' ', lines) : old.Text, string.Join(' ', after.Blocks.Select(b => ((TextBlock)b).Text)));
        Assert.Equal(missing == 0, after.Blocks[0].IsRecognized);
    }

    [Theory]
    [InlineData(PageContent.ScanWithText)] [InlineData(PageContent.Unreadable)]
    public void The_words_of_a_reading_go_with_its_blocks(PageContent content)
    {
        var before = Of(content, 1, new Paragraph("old") { Page = 1, Bounds = new(60, 500, 80, 510) });
        before = before with { Pages = [before.Pages[0] with { Words = [new("old", new(60, 500, 80, 510))] }] };
        var once = before.WithRecognized([new(1) { Words = [.. Line(60, 108, "Hello")] }]);
        Assert.Equal(["Hello", "old"], once.Pages[0].Words.Select(w => w.Text));
        Assert.Equal(["old"], once.WithRecognized([new(1)]).Pages[0].Words.Select(w => w.Text));
        Assert.Equal(["old"], once.WithRecognized([new(1)]).Blocks.Select(b => ((TextBlock)b).Text));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_stamp_in_an_empty_cell_or_beside_a_short_line_is_read(bool hasWords)
    {
        var table = new Table(1, 2, [Cell(0, 0, "Decision", 1, 100), new(0, 1, "") { Page = 1, Bounds = new(200, 100, 400, 140) }]) { Page = 1, Bounds = new(60, 100, 400, 140) };
        var paragraph = new Paragraph("The rent for the whole year is to be paid at once by the tenant or not.") { Page = 1, Bounds = new(60, 300, 330, 322) };
        var before = Of(PageContent.Text, 1, table, paragraph);
        if (hasWords) before = before with { Pages = [before.Pages[0] with { Words = [.. Line(60, 108, "Decision"), .. Line(60, 308, "The rent for the whole year is to be paid at once by"), .. Line(60, 320, "the tenant or not.")] }] };
        RecognizedPage page = new(1) { Words = [.. Line(60, 108, "Decislon"), .. Line(230, 128, "APPROVED"), .. Line(60, 320, "the tenant or not."), .. hasWords ? Line(220, 320, "SIGNED") : []] };
        var once = before.WithRecognized([page]);
        foreach (var after in new[] { once, once.WithRecognized([page]) })
        {
            Assert.Equal(hasWords ? ["APPROVED", "SIGNED"] : ["APPROVED"], after.Blocks.Where(b => b.IsRecognized).Select(b => ((TextBlock)b).Text));
            Assert.Equal(before.Pages[0].Words.Count + (hasWords ? 2 : 1), after.Pages[0].Words.Count);
            Assert.Equal(before.Blocks, after.Blocks.Where(b => !b.IsRecognized));
        }
        if (hasWords) Assert.Equal(before.Pages[0].Words, once.WithRecognized([new(1)]).Pages[0].Words);
    }

    [Fact]
    public void A_page_without_a_size_gets_that_of_its_words()
    {
        var before = new Document { Format = DocumentFormat.Pdf, Pages = [new(1) { Content = PageContent.Scan }] };
        Assert.Equal(new Bounds(0, 0, 600, 800), Assert.Single(before.WithRecognized([new(1) { Words = [new("end", new(570, 788, 600, 800))] }]).Pages[0].ScannedParts));
    }

    private static Document With(Document document, params Word[] words) => document with { Pages = [document.Pages[0] with { Words = words }] };

    [Fact]
    public void What_was_written_on_a_dotted_line_is_read()
    {
        Word[] words = [.. Line(60, 110, "Name"), new("........", new(150, 100, 350, 112))];
        var form = new Table(1, 2, [Cell(0, 0, "Name", 1, 102), new(0, 1, "........") { Page = 1, Bounds = new(150, 100, 350, 112) }]) { Page = 1, Bounds = new(60, 100, 350, 112) };
        var after = With(Of(PageContent.Text, 1, form), words).WithRecognized([new(1) { Words = [.. Line(60, 110, "Name"), new("John", new(160, 99, 200, 113)), new("Smith", new(206, 99, 250, 113)), new("....", new(260, 100, 340, 112))] }]);
        Assert.Equal("John Smith", Assert.IsType<Paragraph>(Assert.Single(after.Blocks, b => b.IsRecognized)).Text);
        Assert.Equal(["John", "Smith", "Name", "........"], after.Pages[0].Words.Select(w => w.Text));
    }

    [Theory]
    [InlineData(10, "The rent for the whole of the year is to be paid at once in|thirty days: $9,500|by the tenant or by whoever has given his word for him in it", 2)]
    [InlineData(10, "The rent for the whole of the year is due: $9,500", 0)]
    [InlineData(24, "The rent for the whole of the year is to be paid at once in|thirty days: $9,500|by the tenant or by whoever has given his word for him in it", 2)]
    [InlineData(10, "The tenant pays the rent for the whole of the year at once and|without being asked to do so by the landlord or by whoever acts|for him, and the bank of the landlord has to have it by 9,500", 0)]
    public void When_new_words_may_not_be_all_the_old_text_stays_with_a_warning(double step, string text, int missing)
    {
        var lines = text.Split('|');
        var old = new Paragraph(string.Join(' ', lines)) { Page = 1, Bounds = new(60, 100, 60 + lines.Max(l => Width(l, 10)), 100 + (lines.Length - 1) * Math.Max(14, step) + 10) };
        var words = lines.SelectMany((l, i) => i + 1 == missing ? [] : Tight(60, 108 + i * Math.Max(14, step), l, 10)).ToList();
        if (missing == 0) words.RemoveAt(words.Count - 1);
        var after = Of(PageContent.ScanWithText, 1, old).WithRecognized([new(1) { Words = words }]);
        Assert.Equal([old], after.Blocks);
        Assert.Equal((WarningKind.LeftOut, 1), Assert.Single(after.Warnings) is var warning ? (warning.Kind, warning.Page!.Value) : default);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_table_that_does_not_say_where_its_cells_are_goes_as_a_whole_or_stays(bool isWhole)
    {
        var table = new Table(10, 2, [.. Enumerable.Range(0, 10).SelectMany(r => new TableCell[] { new(r, 0, $"Item {r}"), new(r, 1, $"{r}7.31") })]) { Page = 1, Bounds = new(60, 100, 320, 290) };
        Word[] words = [.. Enumerable.Range(0, 10).Where(r => isWhole || r is 0 or 9).SelectMany(r => Line(60, 108 + 20 * r, $"Item {r}").Concat(Line(260, 108 + 20 * r, $"{r}7.31")))];
        var after = Of(PageContent.ScanWithText, 1, table).WithRecognized([new(1) { Words = words }]);
        for (var r = 0; r < 10; r++) Assert.Equal(2, after.ToText().Split($"{r}7.31").Length);
        Assert.Equal(!isWhole, after.Blocks.Contains(table));
        // When it is of the file, nothing in it is read from the picture.
        Assert.Equal([table], Of(PageContent.Text, 1, table).WithRecognized([new(1) { Words = words }]).Blocks);
    }

    [Fact]
    public void A_table_with_a_cell_of_which_only_a_part_was_read_stays()
    {
        var table = new Table(6, 2, [.. Enumerable.Range(0, 6).SelectMany(r => new[] { Cell(r, 0, $"Item {r}", 1, 100 + 20 * r), Cell(r, 1, $"{r}7.31 or 9.50", 1, 100 + 20 * r) with { Bounds = new(260, 100 + 20 * r, 350, 110 + 20 * r) } })]) { Page = 1, Bounds = new(60, 100, 350, 210) };
        var after = Of(PageContent.ScanWithText, 1, table).WithRecognized([new(1) { Words = [.. Enumerable.Range(0, 6).SelectMany(r => Line(60, 108 + 20 * r, $"Item {r}").Concat(Line(260, 108 + 20 * r, r == 3 ? "37.31 or" : $"{r}7.31 or 9.50")))] }]);
        Assert.Equal([table], after.Blocks);
        Assert.Equal(WarningKind.LeftOut, Assert.Single(after.Warnings).Kind);
    }

    [Fact]
    public void A_row_under_zero_is_a_row()
    {
        var table = new Table(2, 1, [Cell(-1, 0, "Total", 1, 100), Cell(0, 0, "Sum", 1, 120)]) { Page = 1, Bounds = new(60, 100, 120, 130) };
        var text = Of(PageContent.ScanWithText, 1, table).WithRecognized([new(1) { Words = [.. Line(60, 108, "Total"), .. Line(60, 128, "Sum")] }]).ToText();
        foreach (var word in new[] { "Total", "Sum" }) Assert.Equal(2, text.Split(word).Length);
    }

    [Fact]
    public void Words_of_the_file_under_a_stamp_stay_its_own()
    {
        const string line = "The rent for the whole of the year is Total 500.00 and is to be paid at once";
        var text = string.Join(' ', Enumerable.Repeat(line, 9));
        Word[] own = [.. Enumerable.Range(0, 9).SelectMany(i => Line(60, 134 + 14 * i, line))];
        var before = With(Of(PageContent.Text, 1, new Paragraph(text) { Page = 1, Bounds = new(60, 126, 60 + Width(line, 10), 248) }), own);
        var total = own.Last(w => w.Text == "Total").Bounds;
        RecognizedPage stamp = new(1) { Words = [new("PAID", new(total.Left - 5, 220, total.Left + 85, 260))] };
        var once = Document.FromJson(before.WithRecognized([stamp]).ToJson(new JsonOptions { Words = true }));
        Assert.Equal(["PAID", .. own.Select(w => w.Text)], once.Pages[0].Words.Select(w => w.Text));
        var twice = once.WithRecognized([stamp with { Words = [.. stamp.Words, .. own] }]);
        Assert.Equal(["PAID", .. own.Select(w => w.Text)], twice.Pages[0].Words.Select(w => w.Text));
        Assert.Equal([text, "PAID"], twice.Blocks.Select(b => ((TextBlock)b).Text).OrderDescending());
    }

    [Fact]
    public void The_dash_of_a_large_heading_stays_its_own()
    {
        Word[] own = [new("INVOICE", new(50, 50, 200, 90)), new("-", new(212, 70, 222, 74)), new("2026", new(234, 50, 350, 90))];
        var before = With(Of(PageContent.Text, 1, new Heading("INVOICE - 2026", 1) { Page = 1, Bounds = new(50, 50, 350, 90) }), own);
        var twice = before.WithRecognized([new(1) { Words = own }]).WithRecognized([new(1) { Words = own }]);
        Assert.Equal(own, twice.Pages[0].Words);
        Assert.Equal(before.Blocks, twice.Blocks);
    }

    [Fact]
    public void Signs_of_their_own_height_are_no_lines_of_a_text()
    {
        var old = new Paragraph("Tota1 due, paid now") { Page = 1, Bounds = new(50, 99, 130, 133) };
        Word[] words = [new("Total", new(50, 100, 90, 108)), new("due", new(95, 100, 125, 108)), new(",", new(126, 108, 128, 110)), new("paid", new(50, 124, 85, 132)), new("now", new(90, 124, 120, 132))];
        var after = Of(PageContent.ScanWithText, 1, old).WithRecognized([new(1) { Words = words }]);
        Assert.DoesNotContain(old, after.Blocks);
        Assert.Contains("Total", after.ToText());
    }

    [Theory]
    [InlineData(1e160, 1e160)] [InlineData(1.5e308, 10)]
    public void A_place_that_is_far_too_large_still_holds_what_stands_in_it(double right, double bottom)
    {
        var table = new Table(1, 1, [new(0, 0, "Total") { Page = 1, Bounds = new(right > 1e200 ? -right : 0, 0, right, bottom) }]) { Page = 1 };
        Assert.Equal([table], Of(PageContent.Text, 1, table).WithRecognized([new(1) { Words = [new("Tota1", new(10, 2, 40, 9))] }]).Blocks);
    }

    // ---- lines and boxes ----

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Whole_lines_of_a_page_on_its_side_are_divided_along_the_line(bool isUp)
    {
        string[] lines = ["Total amount 1,250.00 to pay", "within thirty days of today", "to the account of the office"];
        var words = lines.Select((l, i) => isUp ? new Word(l, new(50 + 14 * i, 100, 60 + 14 * i, 100 + Width(l, 10))) : new Word(l, new(150 - 14 * i, 100, 160 - 14 * i, 100 + Width(l, 10))));
        var after = Of(PageContent.Scan, 1).WithRecognized([new(1) { Words = [.. words] }]);
        Assert.Equal(string.Join(' ', lines), after.ToText().ReplaceLineEndings(" ").Trim());
    }

    [Fact]
    public void A_stamp_that_stands_beside_a_text_is_read_upwards()
    {
        var after = Of(PageContent.Scan, 1).WithRecognized([new(1) { Words = [.. Line(100, 108, "The court has heard the case of the company"), .. Line(100, 122, "against the tenant and has decided so."), new("Received 2027 registry", new(20, 100, 30, 210))] }]);
        Assert.Contains("Received 2027 registry", after.ToText());
    }

    [Theory]
    [InlineData(true, " ")] [InlineData(false, " ")] [InlineData(true, "\u00A0")] [InlineData(false, "\t")]
    public void A_stamp_that_runs_down_is_read_downwards(bool isWhole, string space)
    {
        List<Word> words = [.. Line(60, 108, "The court has heard the case of the company"), .. Line(60, 122, "against the tenant and has decided so.")];
        string[] stamp = ["PAID IN FULL", "12 MAY 2026"];
        if (isWhole) words.AddRange(stamp.Select((l, i) => new Word(l.Replace(" ", space), new(570 - 20 * i, 100, 582 - 20 * i, 300))));
        else
            for (var i = 0; i < stamp.Length; i++)
            {
                double y = 100;
                foreach (var word in stamp[i].Split(' '))
                {
                    words.Add(new(word, new(570 - 20 * i, y, 582 - 20 * i, y + 8 * word.Length)));
                    y += 8 * word.Length + 5;
                }
            }
        var after = Of(PageContent.Scan, 1).WithRecognized([new(1) { Words = words }]);
        Assert.EndsWith("PAID IN FULL 12 MAY 2026", after.ToText().ReplaceLineEndings(" ").Replace("  ", " ").Trim());
        Assert.Equal(["PAID", "IN", "FULL", "12", "MAY", "2026"], after.Pages[0].Words.Skip(16).Select(w => w.Text));
    }

    /// <summary>Words that follow each other in one line that runs up or down, each letter 6 long.</summary>
    private static IEnumerable<Word> Standing(double left, double from, bool isDown, params string[] words)
    {
        foreach (var word in words)
        {
            var length = 6.0 * word.Length;
            yield return new(word, isDown ? new(left, from, left + 10, from + length) : new(left, from - length, left + 10, from));
            from += (length + 5) * (isDown ? 1 : -1);
        }
    }

    private static string After(IEnumerable<Word> words) => string.Join(' ', Of(PageContent.Scan, 1).WithRecognized([new(1) { Words = [.. Line(60, 108, "The court has heard the case of the company"), .. Line(60, 122, "against the tenant and has decided so."), .. words] }]).Pages[0].Words.Skip(16).Select(w => w.Text));

    [Fact]
    public void A_short_word_between_two_that_stand_is_of_their_line() => Assert.Equal("Copy of 2026", After(Standing(20, 500, false, "Copy", "of", "2026")));

    [Fact]
    public void Each_stamp_runs_its_own_way()
    {
        Assert.Equal("VOID COPY SECTION PART", After([.. Standing(20, 500, false, "VOID", "COPY"), .. Standing(560, 200, true, "SECTION", "ONE", "PART", "TWO")]).Replace(" ONE", "").Replace(" TWO", ""));
        // Numbers of lines stand over each other too.
        var numbers = Enumerable.Range(1, 9).Select(n => new Word($"{n}", new(45, 140 + 18 * n, 51, 152 + 18 * n)));
        Assert.EndsWith("FILED COURT CLERK", After([.. numbers, .. Standing(20, 700, false, "FILED", "COURT", "CLERK")]));
    }

    [Fact]
    public void A_line_of_one_word_says_too_which_way_a_stamp_runs() =>
        Assert.Equal("CONFIDENTIAL DO NOT COPY", After([new("CONFIDENTIAL", new(560, 200, 572, 350)), new("DO NOT COPY", new(540, 200, 552, 350))]));

    [Fact]
    public void A_number_with_a_hard_space_that_stands_is_divided_along_its_line()
    {
        var reader = new RecognizedWords(new(new(), new(), default));
        var parts = reader.Clean(new(1) { Words = [new("100\u00A0000", new(50, 100, 62, 220))] }, 1, 1, out _).ConvertAll(w => w.Word.Bounds);
        Assert.Equal(2, parts.Count);
        Assert.All(parts, b => Assert.Equal((50, 62), (b.Left, b.Right)));
    }

    [Fact]
    public void Two_signs_before_a_word_stay_on_its_line()
    {
        Word[] words = [new("•", new(50, 104, 53, 107)), new("\"", new(58, 101, 61, 104)), .. Line(62, 109.6, "Hello again and again", 12)];
        var after = Of(PageContent.Scan, 1).WithRecognized([new(1) { Words = words }]);
        Assert.Equal(words.Select(w => w.Text), after.Pages[0].Words.Select(w => w.Text));
        Assert.Single(after.Blocks);
    }

    [Fact]
    public void A_dash_with_a_tight_box_stays_between_its_words()
    {
        Word[] words = [new("100", new(100, 101.4, 120, 110)), new("-", new(124, 105.5, 128, 107)), new("200", new(132, 101.4, 152, 110)), new(",", new(153, 108, 155, 112)), new("300", new(160, 101.4, 180, 110)), new(".", new(181, 108.6, 182.4, 110)),
            new("•", new(100, 125, 103, 128)), new("400", new(110, 121.4, 130, 130))];
        var after = Of(PageContent.Scan, 1).WithRecognized([new(1) { Words = words }]);
        Assert.Equal(words.Select(w => w.Text), after.Pages[0].Words.Select(w => w.Text));
        Assert.Contains("100 - 200", after.ToText());
    }

    [Fact]
    public void Words_that_stand_have_a_size_and_a_line_of_their_own()
    {
        var reader = new RecognizedWords(new(new(), new(), default));
        var page = new RecognizedPage(1) { Words = [new("STAMP", new(20, 100, 20, 200)), new("STAMP", new(100, 50, 110, 150)), new("APPROVED", new(10, 200, 112, 450)), .. Line(200, 508, "The court has heard the case of the company")] };
        var sheet = Look(reader, reader.Clean(page, 1, 1, out _));
        reader.Settle([sheet]);
        var standing = reader.Laid(sheet).Words.Where(w => w.Angle != 0).ToList();
        Assert.Equal(3, standing.Count);
        Assert.All(standing, w => Assert.True(w.Size > 0 && w.Right > w.Left));
        Assert.Equal(91.6, standing.Single(w => w.Text == "APPROVED").Base, 6);
        Assert.Equal(108, standing.Single(w => w.Text == "STAMP" && w.Left == 100).Base, 6);
    }

    private static RecognizedWords.Sheet Look(RecognizedWords reader, List<(Word Word, short Angle)> words) => reader.Look(1, 595, 842, words.ConvertAll(w => w.Word), [], words.ConvertAll(w => w.Angle));

    // ---- work and memory ----

    [Theory]
    [InlineData("many pages over a table without end")] [InlineData("many pages over many blocks")] [InlineData("many parts and spans")]
    public void What_the_document_has_is_not_looked_through_for_every_page(string how)
    {
        const int Pages = 5_000;
        Bounds place = new(60, 100, 200, 110);
        var before = how switch
        {
            "many pages over a table without end" => Of(PageContent.ScanWithText, Pages, new Table(1_000_000, 1, [.. Enumerable.Range(0, 1_000_000).Select(i => new TableCell(i, 0, "a") { Page = 1 + i / 200, Bounds = place })]) { Page = 1, LastPage = Pages, Bounds = place }),
            "many pages over many blocks" => Of(PageContent.Text, Pages, [.. Enumerable.Range(0, 300_000).Select(i => new Paragraph("a") { Page = 1 + i / 60, Bounds = place })]),
            _ => Of(PageContent.ScanWithText, Pages, new Paragraph(new string('a', 100_000)) { Page = 1, Bounds = place, Parts = [.. Enumerable.Range(0, Pages).Select(i => new TextPart(i * 20, 20, new(1 + i, place)))], Spans = [.. Enumerable.Range(0, 100_000).Select(i => new TextSpan(i, 1, TextStyle.Bold))] }),
        };
        RecognizedPage[] pages = how.EndsWith("spans") ? [new(Pages) { Text = "b" }] : [.. Enumerable.Range(1, Pages).Select(n => new RecognizedPage(n) { Words = [new("b", new(400, 500, 410, 510))] })];
        var time = Stopwatch.StartNew();
        string answer;
        try { answer = $"{before.WithRecognized(pages).Blocks.Count} blocks"; }
        catch (ArgumentException e) { answer = e.Message; }
        log.WriteLine($"{time.Elapsed.TotalSeconds:0.0} s: {answer}");
        Assert.True(time.Elapsed < Patience.Seconds(20), time.Elapsed.ToString());
    }

    [Theory]
    [InlineData("spaces")] [InlineData("cells")] [InlineData("words")] [InlineData("blanks")]
    public void What_is_looked_through_is_counted(string what)
    {
        // The same list a hundred times over costs the caller nothing, and the reader the whole of it each time.
        var before = Of(what == "cells" ? PageContent.Text : PageContent.ScanWithText, 1);
        IReadOnlyList<Word> words = [new("a", new(10, 10, 20, 20))];
        if (what == "spaces") words = [.. Enumerable.Repeat(new Word(new string(' ', 500_000), new(10, 10, 10, 20)), 1_000)];
        if (what == "cells") before = before with { Blocks = [.. Enumerable.Repeat(new Table(100_000, 1, [.. Enumerable.Repeat(new TableCell(0, 0, "a"), 100_000)]), 50)] };
        if (what == "blanks") before = before with { Blocks = [new Table(1_000, 1, [.. Enumerable.Repeat(new TableCell(0, 0, new string('_', 500_000)) { Page = 1, Bounds = new(0, 0, 100, 30) }, 1_000)])] };
        if (what == "words") before = before with { Pages = [before.Pages[0] with { Words = [.. Enumerable.Repeat(new Word("a", new(10, 10, 20, 20)), 2_000_000)] }] };
        Assert.Contains("steps of work", Assert.Throws<ArgumentException>(() => before.WithRecognized([new(1) { Words = what == "words" ? [] : words }], new() { MaxWork = 1_000_000 })).Message);
    }

    [Fact]
    public void High_boxes_take_no_more_memory_than_others()
    {
        var before = Of(PageContent.ScanWithText, 10, [.. Enumerable.Range(1, 10).Select(n => new Paragraph("old") { Page = n, Bounds = new(300, 700, 320, 710) })]);
        RecognizedPage[] pages = [.. Enumerable.Range(1, 10).Select(n => new RecognizedPage(n) { Words = [.. Enumerable.Repeat(new Word("a", new(0, 0, 10, 4_000)), 10_000)] })];
        var from = GC.GetAllocatedBytesForCurrentThread();
        try { before.WithRecognized(pages); }
        catch (ArgumentException e) { log.WriteLine(e.Message); }
        var taken = (GC.GetAllocatedBytesForCurrentThread() - from) >> 20;
        log.WriteLine($"{taken} MB");
        Assert.True(taken < 500, $"{taken} MB");
    }
}
