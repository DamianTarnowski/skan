using System.Text;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

public class DamagedPdfTests
{
    /// <summary>A file with a bit of everything. Its streams are not packed, so that the damage gets into them.</summary>
    private static byte[] Rich()
    {
        var b = new PdfBuilder();
        var picture = b.Stream("/Type/XObject/Subtype/Image/Width 8/Height 8/BitsPerComponent 1/ColorSpace[/Indexed/DeviceRGB 1<FF00000000FF>]/Decode[0 1]", new byte[8]);
        var form = b.Stream("/Type/XObject/Subtype/Form/BBox[0 0 200 50]/Matrix[1 0 0 1 10 10]", Bytes("0 0 100 20 re S"));
        var map = b.Stream("", Bytes("/CIDInit begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 2 beginbfchar <0001> <0041> <0002> <00420043> endbfchar 1 beginbfrange <0003> <0009> <0061> endbfrange endcmap"));
        var font = b.Add($"<</Type/Font/Subtype/Type0/BaseFont/X/Encoding/Identity-H/ToUnicode {map} 0 R/DescendantFonts[<</Type/Font/Subtype/CIDFontType2/BaseFont/X/DW 600/W[1[500 600]3 9 550]>>]>>");
        var kind3 = b.Add($"<</Type/Font/Subtype/Type3/FontBBox[0 0 9 9]/FontMatrix[0.1 0 0 0.1 0 0]/CharProcs<</a {form} 0 R>>/Encoding<</Differences[97/a/b 99/uni0063]>>/FirstChar 97/LastChar 99/Widths[5 5 5]>>");
        b.PageResources = $"/XObject<</Im {picture} 0 R/Fm {form} 0 R>>/ExtGState<</G<</ca 0.5>>>>/ColorSpace<</Cs[/Separation/Red/DeviceRGB<</FunctionType 2/Domain[0 1]/C0[1 1 1]/C1[1 0 0]/N 1>>]>>";
        var note = b.Add("<</Type/Annot/Subtype/Widget/FT/Tx/V(filled in)/Rect[72 100 300 120]>>");
        var link = b.Add("<</Type/Annot/Subtype/Link/Rect[70 690 200 715]/A<</S/URI/URI(https://example.com/a)>>>>");
        for (var i = 0; i < 3; i++)
        {
            var content = b.Stream("", Bytes($"/H1 <</MCID 0>> BDC BT /F2 16 Tf 72 740 Td (Heading {i}) Tj ET EMC\nBT /F1 10 Tf 72 700 Td 12 TL [(Some ) -20 (text)] TJ T* (and the next line of it) Tj (and one more) ' ET\n"
                + "/Cs cs 1 scn 72 500 200 60 re f 0 g 0.5 w 72 400 m 300 400 l 72 380 m 300 380 l 72 360 m 300 360 l 72 400 m 72 360 l 180 400 m 180 360 l 300 400 m 300 360 l S\n"
                + "BT /F1 9 Tf 1 0 0 1 76 386 Tm (one) Tj 1 0 0 1 184 386 Tm (two) Tj 1 0 0 1 76 366 Tm (three) Tj 1 0 0 1 184 366 Tm (four) Tj ET\n"
                + "q 50 0 0 50 400 700 cm /Im Do Q /Fm Do /G gs BT /T0 10 Tf 72 300 Td <000100020003> Tj /T3 10 Tf 0 -20 Td (abc) Tj ET BI /W 4 /H 4 /BPC 8 /CS /G ID 0123456789abcdef EI"));
            var page = b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {content} 0 R/Annots[{note} 0 R {link} 0 R]/Resources<</Font<</F1 {b.Fonts() - 2} 0 R/F2 {b.Fonts() - 1} 0 R/T0 {font} 0 R/T3 {kind3} 0 R>>{b.PageResources}>>>>");
            b.Adopt(page);
        }
        var file = b.Stream("/Type/EmbeddedFile", Bytes("<a/>"));
        b.Catalogue = $"/Names<</EmbeddedFiles<</Names[(a.xml)<</F(a.xml)/EF<</F {file} 0 R>>>>]>>>>/PageLabels<</Nums[0<</S/r>>]>>/Outlines<</First<</Title(Heading 1)>>>>";
        b.Trailer = "/Info<</Title(A title)/CreationDate(D:20260131)>>";
        return b.Build();
    }

    [Fact]
    public void The_file_is_good_before_it_is_damaged()
    {
        var document = Strict.Read(Rich(), new() { PictureData = true });
        Assert.Contains("| three | four |", document.ToMarkdown());
        Assert.Contains("ABCa", document.ToText());
        Assert.Equal(3, document.Blocks.OfType<Heading>().Count());
        Assert.Contains("filled", document.Pages[0].Words.Select(w => w.Text));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Damage_never_gets_out_as_an_exception(int part)
    {
        var good = Rich();
        for (var seed = part * 1000; seed < part * 1000 + 600; seed++)
        {
            var bad = Damage.Do(good, seed);
            try
            {
                Document.Read(bad, new() { PictureData = true }, cancellationToken: TestContext.Current.CancellationToken);
                if (seed % 5 == 0) PdfPages.Take(bad, [1], cancellationToken: TestContext.Current.CancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Assert.Fail($"seed {seed}: {e}");
            }
        }
    }
}
