using System.Globalization;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>What a program has to know before it trusts the text of a PDF: pages that are only drawn, forms that could not be read, files that were locked, and texts that were printed twice.</summary>
public class SignalsTests
{
    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Curves(int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"{N(72 + i % 40 * 11)} {N(700 - i / 40 * 11)} m {N(75 + i % 40 * 11)} {N(709 - i / 40 * 11)} {N(78 + i % 40 * 11)} {N(691 - i / 40 * 11)} {N(80 + i % 40 * 11)} {N(700 - i / 40 * 11)} c S\n"));

    [Fact]
    public void A_page_of_shapes_says_that_it_has_to_be_looked_at()
    {
        var document = Strict.Read(With(b =>
        {
            b.Page(Curves(30)); // letters turned into outlines, a plan
            b.Page(""); // nothing
            b.Page("72 72 451 698 re S 72 400 m 523 400 l S"); // a frame and a line around nothing
            b.Page("1 g " + Curves(30).Replace(" c S", " c f")); // white on white
            b.Page(At(72, 750, "Annual report") + Curves(30)); // a chart with a title
            b.Page(At(72, 750, "example.org") + Curves(600)); // a poster
            b.Page(string.Concat(Enumerable.Range(0, 12).Select(i => $"72 {700 - 20 * i} 200 20 re S "))); // a grid to be filled in by hand
        }));
        Assert.Equal([PageContent.Drawing, PageContent.Empty, PageContent.Empty, PageContent.Empty, PageContent.Text, PageContent.Drawing, PageContent.Empty], document.Pages.Select(p => p.Content));
        Assert.Equal([1, 6], document.Pages.Where(p => p.NeedsOcr).Select(p => p.Number));
        Assert.Equal([1, 6], document.Warnings.Where(w => w.Kind == WarningKind.NeedsOcr).Select(w => w.Page!.Value));
        Assert.Contains("\"content\":\"drawing\"", document.ToJson());
        Assert.Equal(document.Pages.Select(p => p.Content), Document.FromJson(document.ToJson()).Pages.Select(p => p.Content));
    }

    [Theory]
    [InlineData("0.4 0")]
    [InlineData("0.25 -0.25")]
    [InlineData("0.55 0.55")]
    public void Letters_that_are_printed_again_to_make_them_bold_are_read_once(string shift)
    {
        var lines = new[] { "Total to pay: 1100.55 EUR", "illegal wills still fulfil", "Shadow drawn 2211 mm" };
        foreach (var x in new[] { 72, 72.3, 72.7, 73.1 })
        {
            var document = Strict.Read(OnePage(string.Concat(lines.Select((l, i) => $"BT /F1 12 Tf {N(x)} {700 - 30 * i} Td ({l}) Tj {shift} Td ({l}) Tj {shift} Td ({l}) Tj ET\n"))));
            Assert.Equal(string.Join('\n', lines), document.ToText().Trim());
        }
        // Small and narrow letters stand as near to each other as a letter and its copy do in large print.
        Assert.Equal("illicit still 11.11", Strict.Read(OnePage("BT /F1 2 Tf 60 Tz 72 700 Td (illicit still 11.11) Tj ET")).ToText().Trim());
    }

    [Fact]
    public void A_field_whose_value_is_printed_as_well_gives_it_once()
    {
        static Document Form(string value, string printed, string colour = "") => Strict.Read(With(b =>
        {
            var look = b.Stream($"/Type/XObject/Subtype/Form/BBox[0 0 150 16]/Resources<</Font {b.Fonts()} 0 R>>", Bytes($"BT /F2 11 Tf 2 4 Td ({value}) Tj ET"));
            var field = b.Add($"<</Type/Annot/Subtype/Widget/FT/Tx/T(id)/V({value})/Rect[100 496 250 512]/AP<</N {look} 0 R>>>>");
            b.Page(At(72, 500, "ID:") + colour + At(101, 500, printed), $"/Annots[{field} 0 R]");
        }));
        Assert.Equal("ID: 5213456784", Form("5213456784", "5213456784").ToText().Trim());
        Assert.Equal("ID: Anna Maria Nowak", Form("Anna Maria Nowak", "Anna Maria Nowak").ToText().Trim());
        // Another value stays, and so does one that is printed where nobody sees it.
        Assert.Contains("5213456784", Form("5213456784", "9990001122").ToText());
        Assert.Contains("9990001122", Form("5213456784", "9990001122").ToText());
        Assert.Equal("ID: 5213456784", Form("5213456784", "5213456784", "1 g ").ToText().Trim());
    }

    [Theory]
    [InlineData("<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template><subform><strange>Name</strange></subform></template></xdp:xdp>")]
    [InlineData("this is no XML")]
    [InlineData("")]
    public void A_form_that_cannot_be_read_says_so(string xml)
    {
        var document = Strict.Read(With(b => { b.Page(At(72, 700, "Please wait...")); b.Catalogue = $"/NeedsRendering true/AcroForm<</XFA {b.Flate("", Bytes(xml))} 0 R>>"; }));
        Assert.Equal("Please wait...", document.ToText().Trim());
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut && w.Message.Contains("XFA"));
        document = Strict.Read(With(b => { b.Page(At(72, 700, "Please wait...")); b.Catalogue = "/NeedsRendering true"; }));
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut && w.Message.Contains("XFA"));
    }

    [Fact]
    public void A_form_that_is_damaged_keeps_its_beginning_and_says_so()
    {
        const string xml = "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template><subform><draw><value><text>Request for leave</text></value></draw><draw><value><te";
        var document = Strict.Read(With(b => { b.Page(At(72, 700, "Please wait...")); b.Catalogue = $"/NeedsRendering true/AcroForm<</XFA {b.Flate("", Bytes(xml))} 0 R>>"; }));
        Assert.Equal("Request for leave", document.ToText().Trim());
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.Damaged);
    }

    [Fact]
    public void Pages_are_counted_without_reading_one()
    {
        var data = With(b => { for (var i = 0; i < 30; i++) b.Page(At(72, 700, "page")); });
        var document = Strict.Read(data, new() { FirstPage = int.MaxValue });
        Assert.Equal((30, 0, 0), (document.PageCount, document.Pages.Count, document.Blocks.Count));
        Assert.Empty(document.Warnings);
        // Not one step of work for what is on the pages.
        Assert.IsType<ReadResult.Done>(Document.Read(data, new() { FirstPage = int.MaxValue }, new() { MaxWork = 2_000 }));
    }

    [Fact]
    public void A_small_file_packed_twice_is_refused_before_it_takes_much_memory()
    {
        var data = With(b =>
        {
            var stream = b.Stream("/Filter[/FlateDecode/FlateDecode]", Zip(Zip(new byte[120 << 20])));
            b.PageEntries = $"/Contents {stream} 0 R";
            b.Page("");
        });
        Assert.InRange(data.Length, 0, 20_000);
        Document.Read(data);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(Document.Read(data)).Reason);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 48 << 20);
        // Packed twice and honest.
        Assert.Equal("Two wrappings", Strict.Read(With(b => b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {b.Stream("/Filter[/FlateDecode/FlateDecode]", Zip(Zip(Bytes(At(72, 700, "Two wrappings")))))} 0 R/Resources<</Font {b.Fonts()} 0 R>>>>")))).ToText().Trim());
    }

    [Fact]
    public void Names_that_number_the_letters_are_decimal_until_something_says_otherwise()
    {
        // Codes from 1 up, as a program numbers the letters it uses; one of them happens to be the hexadecimal number in its own name.
        const string text = "The efficient flow of a specific fluid 1958-60";
        int[] own = [.. text.Where(c => c != ' ').Distinct().Select(c => (int)c)];
        static string Named(IEnumerable<int> letters, int first) => $"{first}{string.Concat(letters.Select(l => "/C" + l))}";
        var document = Strict.Read(With(b =>
        {
            var font = b.Add($"<</Type/Font/Subtype/Type1/BaseFont/ABCDEF+Plain/FirstChar 1/LastChar 99/Widths[{string.Join(' ', Enumerable.Repeat(500, 99))}]/Encoding<</Type/Encoding/Differences[{Named(own, 1)} 82/C52 32/space]>>>>");
            var fonts = b.Add($"<</F9 {font} 0 R>>");
            var codes = string.Concat(text.Select(c => (c == ' ' ? 32 : Array.IndexOf(own, c) + 1).ToString("X2", CultureInfo.InvariantCulture)));
            var stream = b.Flate("", Bytes($"BT /F9 10 Tf 72 700 Td <{codes}> Tj ET"));
            b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {stream} 0 R/Resources<</Font {fonts} 0 R>>>>"));
        }));
        Assert.Equal(text, document.ToText().Trim());
    }

    [Fact]
    public void Ligatures_and_dashes_of_a_family_that_puts_them_elsewhere()
    {
        int[] codes = ['e', 129, 'c', 'i', 'n', 't', 's', 'p', 174, 'r', 175, 'd', 128, '1', '9', 177, '6', 208, 'o', 'w'];
        // e ffi c i e n t, s p e c i fi c, r e fl e c t, d i ff e r, 1 9 – 6 — n o
        int[][] words = [['e', 129, 'c', 'i', 'e', 'n', 't'], ['s', 'p', 'e', 'c', 'i', 174, 'c'], ['r', 'e', 175, 'e', 'c', 't'], ['d', 'i', 128, 'e', 'r'], ['1', '9', 177, '6'], ['n', 'o', 208, 'w']];
        string Read(string name) => Strict.Read(With(b =>
        {
            var font = b.Add($"<</Type/Font/Subtype/Type1/BaseFont/ABCDEF+{name}/FirstChar 1/LastChar 40/Widths[{string.Join(' ', Enumerable.Repeat(500, 40))}]/Encoding<</Type/Encoding/Differences[1{string.Concat(codes.Select(c => "/C" + c))} 32/space]>>>>");
            var fonts = b.Add($"<</F9 {font} 0 R>>");
            var shown = string.Join("20", words.Select(w => string.Concat(w.Select(c => (Array.IndexOf(codes, c) + 1).ToString("X2", CultureInfo.InvariantCulture)))));
            var stream = b.Flate("", Bytes($"BT /F9 10 Tf 72 700 Td <{shown}> Tj ET"));
            b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {stream} 0 R/Resources<</Font {fonts} 0 R>>>>"));
        })).ToText().Trim();
        Assert.Equal("efficient specific reflect differ 19\u20136 no\u2014w", Read("AdvTimes"));
        Assert.Contains("speci\u00AEc", Read("Plain")); // elsewhere the number is that of Windows
    }
}
