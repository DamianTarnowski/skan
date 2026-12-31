using System.Diagnostics;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Pages on which a scan stands beside text: a program pays for OCR of each page that is named, so a photo must not be named, and a scan must not be missed.</summary>
public class ScannedPartsTests(ITestOutputHelper log)
{
    private static string Paragraph(double top, int lines) => Lines(60, top, 14, [.. Enumerable.Range(0, lines).Select(i => $"This is line {i} of the text that the office wrote itself and that is in the file as letters.")]);

    private static string Draw(double x, double y, double width, double height, string name = "I") => FormattableString.Invariant($"q {width} 0 0 {height} {x} {y} cm /{name} Do Q\n");

    /// <summary>A page with a picture of so many bytes; what is in them is never looked at.</summary>
    private static Document Read(string content, int pixelWidth, int pixelHeight, int bytes, bool isInk = false, string more = "") => Strict.Read(With(b =>
    {
        var kind = isInk ? "/ColorSpace/DeviceGray/BitsPerComponent 1/Filter/CCITTFaxDecode/DecodeParms<</K -1/Columns " + pixelWidth + ">>" : "/ColorSpace/DeviceGray/BitsPerComponent 8/Filter/DCTDecode";
        var picture = b.Stream($"/Type/XObject/Subtype/Image/Width {pixelWidth}/Height {pixelHeight}{kind}", new byte[bytes]);
        b.PageResources = $"/XObject<</I {picture} 0 R>>";
        b.Page(content + more);
    }));

    private static void IsAsked(Document document, bool isAsked)
    {
        var page = Assert.Single(document.Pages);
        Assert.Equal(isAsked, page.NeedsOcr);
        Assert.Equal(isAsked ? 1 : 0, page.ScannedParts.Count);
        Assert.Equal(isAsked ? 1 : 0, document.Warnings.Count(w => w.Kind == WarningKind.NeedsOcr));
    }

    [Fact]
    public void A_scanned_table_under_a_text_is_found()
    {
        var document = Read(Paragraph(780, 8) + Draw(50, 60, 495, 560), 4100, 4600, 60_000, isInk: true);
        IsAsked(document, true);
        Assert.Equal(PageContent.Text, document.Pages[0].Content);
        var part = document.Pages[0].ScannedParts[0];
        Assert.Equal((50, 222, 545, 782), (Math.Round(part.Left), Math.Round(part.Top), Math.Round(part.Right), Math.Round(part.Bottom)));
        Assert.Contains("This is line 7", document.ToMarkdown());
    }

    [Fact]
    public void A_scan_with_a_stamp_and_a_footer_is_found() =>
        IsAsked(Read(Draw(0, 0, 595, 842) + At(380, 800, "Received 2027-01-04, number 1234/27, registry of the court", 9) + At(60, 20, "Printed from the portal of the court by J. Example on 2027-01-05, page 1 of 7", 8), 1654, 2339, 300_000), true);

    [Fact]
    public void A_scan_with_nothing_but_a_word_or_two_is_a_scan()
    {
        var document = Read(Draw(20, 22, 555, 740) + At(60, 810, "ANNEX A", 14), 1540, 2055, 100_000);
        Assert.Equal((PageContent.Scan, true), (document.Pages[0].Content, document.Pages[0].NeedsOcr));
    }

    [Fact]
    public void A_scan_under_a_large_printed_head_is_found() =>
        IsAsked(Read(Draw(20, 22, 555, 740) + At(40, 800, "Annex A to the contract number 1234/27 of 4 January 2027", 14) + At(40, 785, "between the parties", 14), 1540, 2055, 100_000), true);

    [Fact]
    public void A_scan_under_a_watermark_is_found()
    {
        var slanted = "BT /F1 90 Tf 0.707 0.707 -0.707 0.707 120 200 Tm (CONFIDENTIAL) Tj ET\n";
        IsAsked(Read(Paragraph(780, 8) + Draw(50, 300, 495, 300) + At(100, 420, "DRAFT", 110), 4100, 2500, 30_000, isInk: true), true);
        IsAsked(Read(Paragraph(780, 8) + Draw(50, 60, 495, 560) + slanted, 4100, 4600, 60_000, isInk: true), true);
        IsAsked(Read(Draw(0, 0, 595, 842) + At(60, 20, "Printed from the portal of the court by J. Example on 2027-01-05, page 1 of 7", 8) + slanted, 1654, 2339, 300_000), true);
    }

    [Fact]
    public void A_cover_with_a_large_title_is_left_alone() =>
        IsAsked(Read(Draw(0, 0, 595, 842) + At(60, 600, "The atlas of quiet rivers", 26) + At(60, 560, "and of the towns that stand beside them, with forty new maps", 18), 1654, 2339, 300_000), false);

    [Fact]
    public void Strips_of_a_scan_are_one_part() =>
        IsAsked(Read(Paragraph(780, 8) + string.Concat(Enumerable.Range(0, 10).Select(i => Draw(50, 60 + i * 56, 495, 56))), 4100, 460, 6_000, isInk: true), true);

    [Fact]
    public void A_photo_in_a_text_is_left_alone() => IsAsked(Read(Paragraph(780, 12) + Draw(60, 250, 475, 330), 1400, 970, 250_000), false);

    [Fact]
    public void A_drawing_with_a_caption_is_left_alone() => IsAsked(Read(Paragraph(780, 12) + Draw(60, 250, 475, 330), 3950, 2750, 40_000, isInk: true, At(60, 236, "Figure 1. How the parts fit together")), false);

    [Fact]
    public void A_background_under_a_text_is_left_alone() => IsAsked(Read(Draw(0, 0, 595, 842) + Paragraph(780, 45), 1654, 2339, 300_000), false);

    [Fact]
    public void A_letterhead_is_left_alone() => IsAsked(Read(Draw(0, 742, 595, 100) + Paragraph(700, 30), 2480, 416, 60_000), false);

    [Fact]
    public void A_smooth_background_is_left_alone() => IsAsked(Read(Draw(0, 0, 595, 842) + At(60, 400, "A quiet page with a colour under it and one sentence that says what comes next in the book", 9), 1654, 2339, 9_000), false);

    [Fact]
    public void Many_pictures_do_not_take_long()
    {
        var time = Stopwatch.StartNew();
        var random = new Random(1);
        Read(Paragraph(780, 8) + string.Concat(Enumerable.Range(0, 100_000).Select(_ => Draw(random.Next(500), random.Next(700), 3 + random.Next(60), 3 + random.Next(60)))), 400, 400, 6_000, isInk: true);
        Read(Paragraph(780, 8) + string.Concat(Enumerable.Range(0, 100_000).Select(i => Draw(50, 60 + i * 0.005, 495, 0.005))), 4100, 4, 6_000, isInk: true);
        log.WriteLine($"{time.ElapsedMilliseconds} ms");
        Assert.True(time.Elapsed < Patience.Seconds(20), time.Elapsed.ToString());
    }
}
