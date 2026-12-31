using System.Text;
using System.Text.RegularExpressions;
using Skan.Tests.Envelopes;
using static Skan.Tests.Envelopes.SignedFiles;

namespace Skan.Tests.Pdf;

/// <summary>What signature fields say, and how much of the file they say they are over.</summary>
public class SignedPdfTests
{
    [Fact]
    public void Who_when_why_and_where_are_told()
    {
        var document = Strict.Read(Sign(SignedFiles.Page("Umowa"), Person()));
        Assert.Equal("Umowa", document.ToText().Trim());
        Assert.Empty(document.Warnings);
        var claim = Assert.Single(document.Signatures);
        Assert.Equal((SignatureKind.Pdf, "Anna Żółć", "Zielony Ogród sp. z o.o.", SignatureCoverage.WholeFile), (claim.Kind, claim.ClaimedSigner, claim.ClaimedOrganization, claim.Coverage));
        Assert.Equal(new DateTimeOffset(2026, 5, 4, 12, 20, 30, TimeSpan.FromHours(2)), claim.ClaimedDate);
        Assert.StartsWith("Zgadzam si", claim.Reason);
        Assert.StartsWith("Gda", claim.Location);
        Assert.Null(claim.Page); // no page has the field among what is drawn on it
        Assert.Empty(Strict.Read(SignedFiles.Page("Umowa")).Signatures);
    }

    [Fact]
    public void What_the_file_leaves_out_comes_from_the_signature()
    {
        var claim = Assert.Single(Strict.Read(Sign(SignedFiles.Page("Umowa"), Person(), "")).Signatures);
        Assert.Equal((Day, null, null), (claim.ClaimedDate!.Value, claim.Reason, claim.Location));
    }

    [Fact]
    public void Several_signatures_come_in_the_order_in_which_they_were_added()
    {
        var once = Sign(SignedFiles.Page("Umowa"), Person("CN=Jan Dębowy"));
        var twice = Sign(once, Person("CN=Ewa Klonowa"));
        var stamped = Sign(twice, Person("CN=Zegar"), "", isTimestamp: true);
        Assert.Equal([("Jan Dębowy", SignatureCoverage.EarlierVersion), ("Ewa Klonowa", SignatureCoverage.WholeFile)], Strict.Read(twice).Signatures.Select(s => (s.ClaimedSigner!, s.Coverage)));
        var last = Strict.Read(stamped).Signatures[^1];
        Assert.Equal((SignatureKind.Timestamp, "Zegar", Day.AddHours(1), SignatureCoverage.WholeFile), (last.Kind, last.ClaimedSigner, last.ClaimedDate, last.Coverage));
    }

    [Theory]
    [InlineData("\n", SignatureCoverage.WholeFile)]
    [InlineData("\0\0\0\0", SignatureCoverage.WholeFile)]
    [InlineData("% x", SignatureCoverage.EarlierVersion)]
    public void What_was_added_is_noticed(string more, SignatureCoverage coverage) => Assert.Equal(coverage, Strict.Read([.. Sign(SignedFiles.Page("Umowa"), Person()), .. Encoding.Latin1.GetBytes(more)]).Signatures[0].Coverage);

    private static byte[] Written(string signature, string widget = "/Rect[1 1 90 90]") => PdfBuilder.With(b =>
    {
        var field = b.Add($"<</Type/Annot/Subtype/Widget/FT/Sig/T(a){widget}/V {signature}>>");
        b.Page(PdfBuilder.At(72, 700, "x"));
        b.Page(PdfBuilder.At(72, 700, "y"), $"/Annots[{field} 0 R]");
        b.Catalogue = $"/AcroForm<</Fields[{field} 0 R]>>";
    });

    [Theory]
    [InlineData("[0 10 20 99999999]")]
    [InlineData("[0 99999999 999999999 5]")]
    [InlineData("[0 -5 20 30]")]
    [InlineData("[0 20 10 30]")]
    [InlineData("[0 1.5 20 30]")]
    [InlineData("[5 10 20 30]")]
    [InlineData("[0 10 60 30]")] // more than the signature is left out
    [InlineData("[0 1e30 2e30 3e30]")]
    [InlineData("[0 10]")]
    [InlineData("[(a) 1 2 3]")]
    [InlineData("null")]
    public void Ranges_that_make_no_sense_cover_nothing(string range)
    {
        var claim = Assert.Single(Strict.Read(Written($"<</Type/Sig/Name(Anna\\nNowak)/ByteRange {range}/Contents<3080>>>")).Signatures);
        Assert.Equal((SignatureCoverage.Unknown, "Anna Nowak", 2), (claim.Coverage, claim.ClaimedSigner, claim.Page));
    }

    /// <summary>A signature whose own place is inside of what it says it is over, and that leaves out another place instead.</summary>
    private static SignatureCoverage Leaving(string place, string contents = "<3130>", string more = "", bool isFirst = false)
    {
        var file = PdfBuilder.With(b =>
        {
            var words = b.Stream("", Encoding.ASCII.GetBytes("BT /F1 12 Tf 72 700 Td (Cena 100000) Tj <313030> Tj ET")); // not packed
            b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {words} 0 R/Resources<</Font {b.Fonts()} 0 R>>>>"));
            var signature = b.Add($"<</Type/Sig/Filter/F/ByteRange[0 1111111111 2222222222 3333333333]{more}/Contents{contents}>>");
            b.Catalogue = $"/AcroForm<</Fields[<</FT/Sig/V {signature} 0 R>>]>>";
        });
        var text = Encoding.Latin1.GetString(file);
        var from = isFirst ? text.IndexOf(place, StringComparison.Ordinal) : text.LastIndexOf(place, StringComparison.Ordinal);
        Assert.True(from > 0);
        var to = from + place.Length;
        return Strict.Read(Encoding.Latin1.GetBytes(text.Replace("1111111111", $"{from:D10}", StringComparison.Ordinal).Replace("2222222222", $"{to:D10}", StringComparison.Ordinal).Replace("3333333333", $"{text.Length - to:D10}", StringComparison.Ordinal))).Signatures.Single().Coverage;
    }

    [Fact]
    public void Only_the_bytes_of_the_signature_may_be_left_out()
    {
        Assert.Equal(SignatureCoverage.WholeFile, Leaving("<3130>"));
        Assert.Equal(SignatureCoverage.WholeFile, Leaving("3130")); // without the brackets
        Assert.Equal(SignatureCoverage.WholeFile, Leaving("<\n31 3\r\n0>", "<\n31 3\r\n0>"));
        Assert.Equal(SignatureCoverage.WholeFile, Leaving("<313>", " <313>"));
        Assert.Equal(SignatureCoverage.Unknown, Leaving("100000")); // a price
        Assert.Equal(SignatureCoverage.Unknown, Leaving("<313030>"));
        Assert.Equal(SignatureCoverage.Unknown, Leaving("<313030>", "<313030>", isFirst: true)); // the same letters, but on the page
        Assert.Equal(SignatureCoverage.Unknown, Leaving("<3131>", more: "/X<</Contents<3131>>>")); // the entry of something else
        Assert.Equal(SignatureCoverage.Unknown, Leaving("<>", "<>"));
    }

    [Fact]
    public void Kind_value_and_page_come_from_any_field_above()
    {
        var file = PdfBuilder.With(b =>
        {
            var signature = b.Add("<</Type/Sig/Name(Anna)/Contents<30>>>");
            int top = b.Add(""), middle = b.Add(""), widget = b.Add("");
            b.Set(top, $"<</FT/Sig/T(a)/Kids[{middle} 0 R]>>");
            b.Set(middle, $"<</Parent {top} 0 R/T(b)/V {signature} 0 R/Kids[{widget} 0 R]>>");
            b.Set(widget, $"<</Type/Annot/Subtype/Widget/Parent {middle} 0 R/Rect[10 10 200 50]>>");
            b.Page(PdfBuilder.At(72, 700, "x"), $"/Annots[{widget} 0 R]");
            b.Page(PdfBuilder.At(72, 700, "y"));
            b.Catalogue = $"/AcroForm<</Fields[{top} 0 R]>>";
        });
        var document = Strict.Read(file);
        Assert.Equal(("Anna", 1), (Assert.Single(document.Signatures).ClaimedSigner, document.Signatures[0].Page));
    }

    [Fact]
    public void A_page_has_the_signatures_shown_on_it_and_recognised_text_loses_none()
    {
        var document = Strict.Read(Written("<</Type/Sig/Name(Anna)/Contents<30>>>"));
        Assert.Equal([0, 1], document.ByPage().Select(p => p.Signatures.Count));
        var read = document.WithRecognized([new(1) { Text = "Umowa" }]);
        Assert.Contains("Umowa", read.ToText());
        Assert.Equal("Anna", Assert.Single(read.Signatures).ClaimedSigner);
        var unseen = Strict.Read(Sign(SignedFiles.Page("Umowa"), Person()));
        Assert.Single(unseen.Signatures);
        Assert.Empty(Assert.Single(unseen.ByPage()).Signatures);
    }

    [Theory]
    [InlineData("RC4-128")]
    [InlineData("AES-128")]
    public void The_signature_of_an_encrypted_file_is_not_encrypted(string name)
    {
        var text = Encoding.Latin1.GetString(EncryptedPdfTests.File(name));
        var end = text[text.LastIndexOf("trailer", StringComparison.Ordinal)..];
        var root = Regex.Match(end, @"/Root (\d+) 0 R").Groups[1].Value;
        var pages = Regex.Match(text, @"/Pages (\d+) 0 R").Groups[1].Value;
        var hex = Convert.ToHexString(Cms("x"u8.ToArray(), false, [Person()])) + "00";
        var signature = $"<\r\n{string.Join("\n", hex.Chunk(64).Select(c => new string(c)))}\n>"; // in lines, as some programs write it
        var at = text.Length;
        var catalogue = $"{root} 0 obj\n<</Type/Catalog/Pages {pages} 0 R/AcroForm<</Fields[<</FT/Sig/V 90 0 R>>]>>>>\nendobj\n";
        var made = $"{text}{catalogue}90 0 obj\n<</Type/Sig/Filter/F/ByteRange[0 1111111111 2222222222 3333333333]/Contents{signature}>>\nendobj\n";
        var table = made.Length;
        made += $"xref\n{root} 1\n{at:D10} 00000 n \n90 1\n{at + catalogue.Length:D10} 00000 n \ntrailer\n<</Size 91/Root {root} 0 R/Prev {Regex.Match(end, @"startxref\s+(\d+)").Groups[1].Value}{Regex.Match(end, @"/Encrypt \d+ 0 R")}{Regex.Match(end, @"/ID\s*\[[^\]]*\]")}>>\nstartxref\n{table}\n%%EOF\n";
        var from = made.LastIndexOf(signature, StringComparison.Ordinal);
        var to = from + signature.Length;
        made = made.Replace("1111111111", $"{from:D10}", StringComparison.Ordinal).Replace("2222222222", $"{to:D10}", StringComparison.Ordinal).Replace("3333333333", $"{made.Length - to:D10}", StringComparison.Ordinal);
        var claim = Assert.Single(Strict.Read(Encoding.Latin1.GetBytes(made), new() { Password = "user" }).Signatures);
        Assert.Equal(("Anna Żółć", SignatureCoverage.WholeFile), (claim.ClaimedSigner, claim.Coverage));
    }

    [Fact]
    public void A_damaged_signature_is_said_to_be_damaged()
    {
        var message = Cms("x"u8.ToArray(), false, [Person()]);
        var document = Strict.Read(Written($"<</Type/Sig/Contents<{Convert.ToHexString(message)[..200]}>>>"));
        Assert.Contains("could not be read", Assert.Single(document.Warnings).Message);
        Assert.Null(document.Signatures[0].ClaimedSigner);
    }

    [Fact]
    public void An_empty_field_is_no_signature()
    {
        Assert.Empty(Strict.Read(Written("null")).Signatures);
        Assert.Empty(Strict.Read(Written("<</Type/Sig>>")).Signatures);
        Assert.Null(Strict.Read(Written("<</Contents<00>>>", "/Rect[0 0 0 0]")).Signatures[0].Page);
    }
}
