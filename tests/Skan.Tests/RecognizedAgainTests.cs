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

    private static RecognizedWords.Sheet Look(RecognizedWords reader, List<(Word Word, bool IsStanding)> words) => reader.Look(1, 595, 842, words.ConvertAll(w => w.Word), [], words.ConvertAll(w => w.IsStanding));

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
