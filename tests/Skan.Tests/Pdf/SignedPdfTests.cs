using System.Text;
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

    [Fact]
    public void An_empty_field_is_no_signature()
    {
        Assert.Empty(Strict.Read(Written("null")).Signatures);
        Assert.Empty(Strict.Read(Written("<</Type/Sig>>")).Signatures);
        Assert.Null(Strict.Read(Written("<</Contents<00>>>", "/Rect[0 0 0 0]")).Signatures[0].Page);
    }
}
