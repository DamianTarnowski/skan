using System.Text;
using Skan.Pdf;
using Skan.Reading;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Whoever gets some pages must not find the others in the file.</summary>
public class PageTakerTests
{
    private static string Take(byte[] data, params int[] pages) => Encoding.Latin1.GetString(Assert.IsType<PagesResult.Done>(PdfPages.Take(data, pages, cancellationToken: TestContext.Current.CancellationToken)).Data.Span);

    private static string Texts(string data) => Strict.Read(Bytes(data)).ToText().Trim();

    [Fact]
    public void Resources_that_only_other_pages_use_stay_behind()
    {
        var data = With(b =>
        {
            string Form(string text, string entries = "") => $"{b.Stream($"/Type/XObject/Subtype/Form/BBox[0 0 600 800]{entries}", Bytes(At(72, 600, text) + (text == "mine" ? "/Inner Do" : "")))} 0 R";
            int inner = b.Stream("/Type/XObject/Subtype/Form/BBox[0 0 600 800]", Bytes(At(72, 500, "inner"))), shared = b.Add("");
            b.PageResources = $"/XObject {shared} 0 R";
            var others = Form("SECRET");
            b.Set(shared, $"<</Mine {Form("mine")}/Inner {inner} 0 R/Own {Form("own", $"/Resources<</Font {b.Fonts()} 0 R/XObject<</Other {others}>>>>")}/Other {others}>>");
            b.Page(At(72, 700, "one") + "/Mine Do /Own Do");
            b.Page(At(72, 700, "two") + "/Other Do");
        });
        var taken = Take(data, 1);
        Assert.DoesNotContain("SECRET", taken);
        Assert.Equal(Texts(Encoding.Latin1.GetString(data)).Split("two")[0].Trim(), Texts(taken));
        Assert.Contains("inner", Texts(taken)); // drawn by a form without resources of its own
        Assert.Contains("SECRET", Take(data, 2));
    }

    [Fact]
    public void A_field_comes_with_what_it_inherits_and_without_the_other_fields()
    {
        var data = With(b =>
        {
            int form = b.Add(""), mine = b.Add(""), other = b.Add("");
            b.Page(At(72, 700, "one"), $"/Annots[{mine} 0 R]");
            b.Page(At(72, 700, "two"), $"/Annots[{other} 0 R]");
            b.Set(form, $"<</T(form)/FT/Tx/DA(/Helv 10 Tf)/Kids[{mine} 0 R {other} 0 R]>>");
            b.Set(mine, $"<</Type/Annot/Subtype/Widget/Rect[72 600 200 620]/Parent {form} 0 R/T(name)/V(Mine)/A<</S/Hide/T {other} 0 R>>>>");
            b.Set(other, $"<</Type/Annot/Subtype/Widget/Rect[72 600 200 620]/Parent {form} 0 R/T(name)/V(SECRET)>>");
            b.Catalogue = $"/AcroForm<</Fields[{form} 0 R]>>";
        });
        var taken = Take(data, 1);
        Assert.DoesNotContain(Convert.ToHexString("SECRET"u8), taken);
        Assert.Contains(Convert.ToHexString("Mine"u8), taken);
        Assert.Contains("/FT/Tx", taken);
        Assert.Contains("Mine", Texts(taken));
    }

    [Fact]
    public void Links_to_pages_that_are_not_taken_lead_nowhere_even_when_the_page_does_not_say_what_it_is()
    {
        var data = With(b =>
        {
            int other = b.Add(""), content = b.Stream("", Bytes(At(72, 700, "SECRET")));
            b.Page(At(72, 700, "one"), $"/Annots[<</Type/Annot/Subtype/Link/Rect[0 0 9 9]/Dest[{other} 0 R/Fit]>>]");
            b.Set(other, $"<</Parent 2 0 R/MediaBox[0 0 595 842]/Contents {content} 0 R/Resources<</Font {b.Fonts()} 0 R>>>>");
            b.Adopt(other);
        });
        Assert.DoesNotContain("SECRET", Take(data, 1));
        Assert.Contains("SECRET", Take(data, 2, 1));
    }
}
