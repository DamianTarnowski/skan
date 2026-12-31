using System.Diagnostics;
using Skan.Tests.Pdf;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests;

/// <summary>Text from a program for OCR, put into a document.</summary>
public class RecognizedTests(ITestOutputHelper log)
{
    private static Document Scans(int count) => new()
    {
        Format = DocumentFormat.Pdf, PageCount = count,
        Pages = [.. Enumerable.Range(1, count).Select(n => new DocumentPage(n) { Width = 595, Height = 842, Content = PageContent.Scan })],
        Warnings = [.. Enumerable.Range(1, count).Select(n => new Warning(WarningKind.NeedsOcr, "The page is a picture.") { Page = n })],
    };

    /// <summary>The words of a line, with boxes as high as the font.</summary>
    private static IEnumerable<Word> Line(double x, double foot, string text, double size = 10)
    {
        foreach (var word in text.Split(' '))
        {
            yield return new(word, new(x, foot - 0.8 * size, x + Width(word, size), foot + 0.2 * size));
            x += Width(word + " ", size);
        }
    }

    private static List<Word> Page() =>
    [
        .. Line(60, 80, "Judgment of the court", 20),
        .. Line(60, 120, "The court has heard the case of the company against the tenant and has"), .. Line(60, 134, "decided that the rent for the whole year is to be paid with interest."),
        .. Line(60, 170, "Month"), .. Line(200, 170, "Rent"), .. Line(320, 170, "Interest"),
        .. Line(60, 186, "January"), .. Line(200, 186, "1,200.00"), .. Line(320, 186, "14.20"),
        .. Line(60, 202, "February"), .. Line(200, 202, "1,250.00"), .. Line(320, 202, "11.80"),
        .. Line(60, 218, "March"), .. Line(200, 218, "1,300.00"), .. Line(320, 218, "9.10"),
        .. Line(60, 260, "The costs of the case are paid by the tenant who has lost it in full."),
    ];

    [Fact]
    public void A_page_drawn_from_shapes_is_filled_like_a_scan()
    {
        var drawn = Scans(1) with { Pages = [new DocumentPage(1) { Width = 595, Height = 842, Content = PageContent.Drawing }] };
        Assert.True(drawn.Pages[0].NeedsOcr);
        var read = drawn.WithRecognized([new(1) { Words = Page(), Lines = Grid }]);
        IsWhole(read);
        Assert.Equal((PageContent.ScanWithText, false), (read.Pages[0].Content, read.Pages[0].NeedsOcr));
        // The second reading takes the place of the first one and does not come beside it.
        IsWhole(read.WithRecognized([new(1) { Words = Page(), Lines = Grid }]));
    }

    private static readonly Bounds[] Grid = [.. Enumerable.Range(0, 5).Select(i => new Bounds(55, 158 + 16 * i, 420, 158.5 + 16 * i)), .. new[] { 55, 190, 310, 420 }.Select(x => new Bounds(x, 158, x + 0.5, 222))];

    private static void IsWhole(Document document)
    {
        Assert.Equal("Judgment of the court", Assert.IsType<Heading>(document.Blocks[0]).Text);
        Assert.Equal("The court has heard the case of the company against the tenant and has decided that the rent for the whole year is to be paid with interest.", Assert.IsType<Paragraph>(document.Blocks[1]).Text);
        var table = Assert.IsType<Table>(document.Blocks[2]);
        Assert.Equal((4, 3), (table.RowCount, table.ColumnCount));
        Assert.Equal("1,250.00", table.Cells.Single(c => (c.Row, c.Column) == (2, 1)).Text);
        Assert.StartsWith("The costs", Assert.IsType<Paragraph>(document.Blocks[3]).Text);
        Assert.Equal(4, document.Blocks.Count);
        Assert.All(document.Blocks, b => Assert.True(b.IsRecognized));
    }

    [Fact]
    public void Words_become_headings_paragraphs_and_tables()
    {
        var before = Scans(2);
        var after = before.WithRecognized([new(1) { Words = [.. Page().Select(w => w with { Confidence = 0.75 })], Lines = Grid }]);
        IsWhole(after);
        Assert.All(after.Blocks, b => Assert.Equal(0.75, b.Confidence));
        Assert.Equal((false, true, PageContent.ScanWithText), (after.Pages[0].NeedsOcr, after.Pages[0].IsRecognized, after.Pages[0].Content));
        Assert.True(after.Pages[1].NeedsOcr);
        Assert.Equal(2, Assert.Single(after.Warnings).Page);
        Assert.Empty(before.Blocks);
        var quote = Assert.Single(after.Locate("the rent for the whole year"));
        Assert.Equal((true, 1), (quote.IsRecognized, quote.Page));
        Assert.All(after.Chunks(), c => Assert.True(c.IsRecognized));
    }

    [Fact]
    public void Pixels_are_turned_into_points()
    {
        double x = 1654 / 595.0, y = 2339 / 842.0;
        Bounds Large(Bounds b) => new(b.Left * x, b.Top * y, b.Right * x, b.Bottom * y);
        var document = Scans(1).WithRecognized([new(1) { Width = 1654, Height = 2339, Words = [.. Page().Select(w => w with { Bounds = Large(w.Bounds) })], Lines = [.. Grid.Select(Large)] }]);
        IsWhole(document);
        Assert.Equal(60, document.Blocks[0].Bounds!.Value.Left, 1);
    }

    [Theory]
    [InlineData(1, 0)] [InlineData(-1, 0)] [InlineData(0.5, 1)] [InlineData(-0.7, 1.5)] [InlineData(3, 0)]
    public void Paper_that_lay_askew_reads_the_same(double degrees, double off)
    {
        var random = new Random(7);
        double cos = Math.Cos(degrees * Math.PI / 180), sin = Math.Sin(degrees * Math.PI / 180);
        double Off() => (2 * random.NextDouble() - 1) * off;
        Bounds Askew(Bounds b)
        {
            (double X, double Y)[] corners = [.. new[] { (b.Left, b.Top), (b.Right, b.Top), (b.Left, b.Bottom), (b.Right, b.Bottom) }.Select(p => (cos * (p.Item1 - 297) - sin * (p.Item2 - 421) + 297, sin * (p.Item1 - 297) + cos * (p.Item2 - 421) + 421))];
            return new(corners.Min(c => c.X) + Off(), corners.Min(c => c.Y) + Off(), corners.Max(c => c.X) + Off(), corners.Max(c => c.Y) + Off());
        }
        var words = Page().ConvertAll(w => w with { Bounds = Askew(w.Bounds) });
        var document = Scans(1).WithRecognized([new(1) { Words = words, Lines = [.. Grid.Select(Askew)] }]);
        IsWhole(document);
        // The places are those on the picture and not on the page that was put straight.
        var (first, place) = (words[0].Bounds, document.Blocks[0].Bounds!.Value);
        Assert.True(place.Left < first.Left + 4 && place.Top < first.Top + 4 && place.Bottom > first.Bottom - 4, $"{first} {place}");
    }

    [Theory]
    [InlineData(90)] [InlineData(270)]
    public void A_page_that_lies_on_its_side_is_read(int turn)
    {
        var words = Page().ConvertAll(w => w with { Bounds = turn == 90 ? new(595 - w.Bounds.Bottom, w.Bounds.Left, 595 - w.Bounds.Top, w.Bounds.Right) : new(w.Bounds.Top, 842 - w.Bounds.Right, w.Bounds.Bottom, 842 - w.Bounds.Left) });
        var document = Scans(1).WithRecognized([new(1) { Words = words }]);
        Assert.Equal("Judgment of the court", Assert.IsType<Heading>(document.Blocks[0]).Text);
        Assert.StartsWith("The court has heard", Assert.IsType<Paragraph>(document.Blocks[1]).Text);
    }

    [Fact]
    public void Text_alone_becomes_paragraphs()
    {
        var document = Scans(3).WithRecognized([new(2) { Text = "The first paragraph goes\r\non for two lines.\r\n\r\nThe second one does not." }, new(1) { Text = "  \n" }]);
        Assert.Equal(["The first paragraph goes on for two lines.", "The second one does not."], document.Blocks.Select(b => Assert.IsType<Paragraph>(b).Text));
        Assert.All(document.Blocks, b => Assert.Equal((true, 2, null, null), (b.IsRecognized, b.Page, b.Bounds, b.Confidence)));
        Assert.Equal([false, false, true], document.Pages.Select(p => p.NeedsOcr)); // nothing was found on the first, and that is an answer too
        Assert.Equal(3, Assert.Single(document.Warnings).Page);
    }

    /// <summary>Two pages of text with a scan under a stamp between them.</summary>
    private static Document Mixed() => Strict.Read(With(b =>
    {
        b.Page(Lines(60, 780, 14, "The text before the scan stands here.", "It has two lines."));
        var picture = b.Stream("/Type/XObject/Subtype/Image/Width 1654/Height 2339/ColorSpace/DeviceGray/BitsPerComponent 8/Filter/DCTDecode", new byte[300_000]);
        b.PageResources = $"/XObject<</I {picture} 0 R>>";
        b.Page("q 595 0 0 842 0 0 cm /I Do Q\n" + At(300, 812, "Received 2027-01-04, number 1234/27, registry of the court", 9) + At(60, 20, "Printed from the portal by J. Example on 2027-01-05", 8));
        b.Page(Lines(60, 780, 14, "The text after the scan stands here."));
    }), new() { Words = true });

    [Fact]
    public void Recognised_pages_go_between_the_others_and_take_no_word_twice()
    {
        var before = Mixed();
        Assert.Equal([false, true, false], before.Pages.Select(p => p.NeedsOcr));
        // The other program sees the stamp on the picture too, and reads it a little wrong.
        var after = before.WithRecognized([new(2) { Words = [.. Line(301, 31, "Recelved 2027-01-04, number 1234/27, registry of the court", 9), .. Page()], Lines = Grid }]);
        var text = after.ToText();
        Assert.DoesNotContain("Recelved", text);
        string[] order = ["The text before", "Received 2027", "Judgment of", "January", "The costs of", "Printed from", "The text after"];
        var places = order.Select(o => text.IndexOf(o, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
        Assert.Equal([false, true], after.Blocks.Where(b => b is TextBlock { Text: var t } && (t.StartsWith("Received") || t.StartsWith("Judgment"))).Select(b => b.IsRecognized));
        Assert.DoesNotContain(after.Warnings, w => w.Kind == WarningKind.NeedsOcr);
        Assert.Contains(after.Pages[1].Words, w => w.Text == "Received");
        Assert.Equal(before.Blocks.Where(b => b.Page != 2), after.Blocks.Where(b => b.Page != 2));
        // A second reading takes the place of the first one, and leaves what is of the file.
        var again = after.WithRecognized([new(2) { Text = "Only this." }]);
        Assert.DoesNotContain("Judgment", again.ToText());
        Assert.Contains("Only this.", again.ToText());
        Assert.Contains("Received 2027", again.ToText());
    }

    [Fact]
    public void Paragraphs_are_not_joined_over_a_page_that_is_missing()
    {
        RecognizedPage Half(int page, double foot, string text) => new(page) { Words = [.. Line(60, foot, "Something else stands here and fills the page with what it says to all"), .. Line(60, foot + 14, text)] };
        var apart = Scans(3).WithRecognized([Half(1, 780, "and this sentence does not come to its end before the page does and"), Half(3, 80, "goes on.")]);
        Assert.All(apart.Blocks, b => Assert.Empty(((TextBlock)b).Parts));
    }

    [Fact]
    public void What_is_recognised_goes_through_json()
    {
        var document = Mixed().WithRecognized([new(2) { Words = [.. Page().Select(w => w with { Confidence = 0.8123 })], Lines = Grid }]);
        var back = Document.FromJson(document.ToJson());
        Assert.Equal(document.ToJson(), back.ToJson());
        Assert.Equal(document.Blocks.Select(b => (b.IsRecognized, b.Confidence)), back.Blocks.Select(b => (b.IsRecognized, b.Confidence)));
        Assert.Equal(document.Pages.Select(p => (p.IsRecognized, p.NeedsOcr, p.ScannedParts.Count)), back.Pages.Select(p => (p.IsRecognized, p.NeedsOcr, p.ScannedParts.Count)));
        Assert.Single(back.Pages[1].ScannedParts);
        Assert.Equal(document.Pages[1].Words.Select(w => (w.Text, w.Confidence)), back.Pages[1].Words.Select(w => (w.Text, w.Confidence)));
        Assert.Equal(document.Pages[1].Words.Select(w => w.IsRecognized), back.Pages[1].Words.Select(w => w.IsRecognized));
        Assert.Equal(Mixed().Pages[1].Words, document.Pages[1].Words.Where(w => !w.IsRecognized)); // those of the stamps
        Assert.All(back.Pages[0].Words, w => Assert.False(w.IsRecognized));
        Assert.Contains(back.Pages[1].Words, w => w.Confidence == 0.8123);
    }

    [Theory]
    [InlineData("""[["x",1,2,3,4,1.5]]""")] [InlineData("""[["x",1,2,3,4,-1]]""")] [InlineData("""[["x",1,2,3,4,0.5,1]]""")] [InlineData("""[["x",1,2,3]]""")]
    public void A_confidence_in_json_that_is_none_is_refused(string words) =>
        Assert.ThrowsAny<Exception>(() => Document.FromJson($$"""{"skan":1,"format":"pdf","pages":[{"number":1,"words":{{words}}}],"blocks":[]}"""));

    [Fact]
    public void Wrong_calls_are_refused()
    {
        var document = Scans(2);
        Assert.Same(document, document.WithRecognized([]));
        Assert.Throws<ArgumentException>(() => document.WithRecognized([new(3) { Text = "x" }]));
        Assert.Throws<ArgumentException>(() => document.WithRecognized([new(0) { Text = "x" }]));
        Assert.Throws<ArgumentException>(() => document.WithRecognized([new(1), new(1)]));
        Assert.Throws<ArgumentException>(() => document.WithRecognized([new(1) { Width = double.NaN }]));
        Assert.Throws<ArgumentException>(() => document.WithRecognized([new(1) { Width = 100 }]));
        Assert.Throws<ArgumentException>(() => document.WithRecognized([new(1) { Text = new('x', 5_000) }], new() { MaxCharacters = 1_000 }));
        Assert.Throws<ArgumentNullException>(() => document.WithRecognized(null!));
        foreach (var wrong in new[] { double.NaN, -0.1, 1.1, double.PositiveInfinity }) Assert.Throws<ArgumentOutOfRangeException>(() => new Word("x", default) { Confidence = wrong });
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => document.WithRecognized([new(1) { Words = Page() }], cancellationToken: stop.Token));
    }

    [Fact]
    public void Places_that_make_no_sense_are_left_out_with_a_warning()
    {
        Bounds[] wrong = [new(double.NaN, 1, 2, 3), new(1, double.PositiveInfinity, 2, 3), new(double.NegativeInfinity, 1, 2, 3), new(1e300, 1, 1.1e300, 3), new(5, 5, 5, 5), default];
        var document = Scans(1).WithRecognized([new(1) { Words = [.. Page(), .. wrong.Select(b => new Word("lost", b)), new("   ", default), new(null!, default)], Lines = [.. Grid, .. wrong] }]);
        IsWhole(document);
        Assert.Equal((WarningKind.LeftOut, 1), Assert.Single(document.Warnings) is var warning ? (warning.Kind, warning.Page!.Value) : default);
        // Sides that are the wrong way round are no reason to lose a word.
        IsWhole(Scans(1).WithRecognized([new(1) { Words = [.. Page().Select(w => w with { Bounds = new(w.Bounds.Right, w.Bounds.Bottom, w.Bounds.Left, w.Bounds.Top) })], Lines = Grid }]));
    }

    [Fact]
    public void A_million_words_on_a_page_are_turned_away_at_once()
    {
        RecognizedPage page = new(1) { Words = [.. Enumerable.Range(0, 1_000_000).Select(i => new Word("word", new(i * 0.0002, i * 0.0002, 595 - i * 0.0002, 842 - i * 0.0002)))] };
        var time = Stopwatch.StartNew();
        Assert.Contains("steps of work", Assert.Throws<ArgumentException>(() => Scans(1).WithRecognized([page])).Message);
        Assert.True(time.Elapsed < Patience.Seconds(5), time.Elapsed.ToString());
    }

    [Theory]
    [InlineData("at one place")] [InlineData("anywhere")] [InlineData("in one line")] [InlineData("in one column")] [InlineData("one in another")] [InlineData("far away")] [InlineData("standing")] [InlineData("one long text")] [InlineData("lines")] [InlineData("over words of the file")]
    public void Words_without_end_come_to_one(string how)
    {
        const int Many = 400_000;
        var random = new Random(3);
        var time = Stopwatch.StartNew();
        IEnumerable<Word> All(Func<int, Bounds> place) => Enumerable.Range(0, Many).Select(i => new Word("word", place(i)));
        var page = how switch
        {
            "at one place" => new RecognizedPage(1) { Words = [.. All(_ => new(100, 100, 120, 110))] },
            "anywhere" => new(1) { Words = [.. All(_ => { double x = random.Next(560), y = random.Next(820); return new(x, y, x + random.Next(1, 40), y + random.Next(1, 20)); })] },
            "in one line" => new(1) { Words = [.. All(i => new(i * 0.05, 100, i * 0.05 + 0.04, 110))] },
            "in one column" => new(1) { Words = [.. All(i => new(100, i * 0.05, 120, i * 0.05 + 10))] },
            "one in another" => new(1) { Words = [.. All(i => new(i * 0.0002, i * 0.0002, 595 - i * 0.0002, 842 - i * 0.0002))] },
            "far away" => new(1) { Words = [.. All(i => new(i % 2 == 0 ? -9e4 : 9e4, random.Next(-90_000, 90_000), i % 2 == 0 ? -8e4 : 9.5e4, 9.9e4))] },
            "standing" => new(1) { Words = [.. All(i => i % 3 == 0 ? new(i * 0.0005, 100, i * 0.0005 + 5, 160) : new(i * 0.0005, 200, i * 0.0005 + 20, 210))] },
            "one long text" => new(1) { Words = [new(string.Concat(Enumerable.Repeat("a ", Many)), new(0, 0, 595, 842))] },
            "lines" => new(1) { Words = Page(), Lines = [.. Enumerable.Range(0, Many).Select(i => i % 2 == 0 ? new Bounds(0, i * 0.0008, 595, i * 0.0008) : new Bounds(i * 0.0005, 0, i * 0.0005, 842))] },
            _ => new(1) { Words = [.. All(i => new(i % 500, i % 800, i % 500 + 20, i % 800 + 10))] },
        };
        var document = Scans(1);
        if (how.StartsWith("over")) document = document with { Pages = [document.Pages[0] with { Content = PageContent.Text, Words = [.. Enumerable.Range(0, 100_000).Select(i => new Word("own", new(550, i % 800, 560, i % 800 + 10)))] }] };
        var made = time.Elapsed;
        string answer;
        try { answer = $"{document.WithRecognized([page]).Blocks.Count} blocks"; }
        catch (ArgumentException e) { answer = e.Message; }
        log.WriteLine($"{(time.Elapsed - made).TotalSeconds:0.0} s: {answer}");
        Assert.True(time.Elapsed - made < Patience.Seconds(30), time.Elapsed.ToString());
    }
}
