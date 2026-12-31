using System.Text;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Files with one fault each: what can be read is read, and what is missing is said.</summary>
public class BrokenPdfTests
{
    private static Document Read(string objects, string rest = "") => Strict.Read(Bytes("%PDF-1.5\n" + objects + rest));

    private const string Font = "5 0 obj<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>endobj\n";
    private const string Tree = "1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Count 1/Kids[3 0 R]>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 100]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>endobj\n";

    private static string Content(string text) => $"4 0 obj<</Length {text.Length + 34}>>stream\nBT /F1 12 Tf 20 50 Td ({text}) Tj ET\nendstream endobj\n";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_part_before_the_damage_in_a_packed_page_is_kept_and_the_loss_is_said(bool isCut)
    {
        var lines = Lines(72, 760, 12, [.. Enumerable.Range(1, 60).Select(i => $"line {i} of {i * 7919 % 1000} and {i * 104729 % 1000}")]);
        var packed = Zip(Bytes(lines));
        var first = Bytes(lines[..2000]);
        packed = isCut ? packed[..(packed.Length / 2)] : [0x78, 0x01, 0, 0xD0, 0x07, 0x2F, 0xF8, .. first, 0x07, 1, 2, 3, 4, 5, 6, 7, 8]; // 2,000 bytes as they are, then a block of a kind that does not exist
        var document = Strict.Read(With(b =>
        {
            var stream = b.Stream("/Filter/FlateDecode", packed);
            b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {stream} 0 R/Resources<</Font {b.Fonts()} 0 R>>>>"));
        }));
        Assert.Contains("line 1 of", document.ToText());
        Assert.DoesNotContain("line 60 of", document.ToText());
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.Damaged);
    }

    [Theory]
    [InlineData("FlateDecode")]
    [InlineData("LZWDecode")]
    [InlineData("ASCII85Decode")]
    [InlineData("ASCIIHexDecode")]
    [InlineData("RunLengthDecode")]
    [InlineData("CCITTFaxDecode")]
    [InlineData("JBIG2Decode")]
    [InlineData("DCTDecode")]
    [InlineData("JPXDecode")]
    [InlineData("Crypt")]
    public void Packed_data_may_end_anywhere(string filter)
    {
        var packed = Zip(Bytes(At(72, 700, "short")));
        for (var length = 0; length <= packed.Length; length++)
        {
            var part = packed[..length];
            var document = Strict.Read(With(b =>
            {
                var stream = b.Stream($"/Filter/{filter}", part);
                var picture = b.Stream($"/Type/XObject/Subtype/Image/Width 20/Height 20/BitsPerComponent 1/ColorSpace/DeviceGray/Filter/{filter}", part);
                b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents[{b.Stream("", Bytes("q 200 0 0 200 72 72 cm /Im Do Q "))} 0 R {stream} 0 R]/Resources<</Font {b.Fonts()} 0 R/XObject<</Im {picture} 0 R>>>>>>"));
            }), new() { PictureData = true });
            Assert.Equal(1, document.PageCount);
            if (filter == "FlateDecode" && length == packed.Length) Assert.Contains("short", document.ToText());
        }
    }

    [Fact]
    public void A_packed_page_without_its_checksum_is_whole()
    {
        var packed = Zip(Bytes(At(72, 700, "whole")));
        Assert.Empty(Strict.Read(With(b =>
        {
            var stream = b.Stream("/Filter/FlateDecode", packed[..^4]);
            b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {stream} 0 R/Resources<</Font {b.Fonts()} 0 R>>>>"));
        })).Warnings);
    }

    [Fact]
    public void Of_two_objects_with_one_number_the_later_one_counts_when_the_table_is_lost() =>
        Assert.Equal("new text", Read(Content("old text") + Tree + Font + Content("new text"), "trailer<</Root 1 0 R>>").ToText().Trim());

    [Fact]
    public void A_missing_page_and_missing_contents_are_said()
    {
        var document = Strict.Read(With(b =>
        {
            b.Page(At(72, 700, "one"));
            b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 99 0 R/Resources<</Font {b.Fonts()} 0 R>>>>"));
            b.Adopt(98);
        }));
        Assert.Equal(2, document.PageCount);
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut && w.Page == 2);
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.Damaged);
    }

    [Fact]
    public void A_form_that_is_not_there_is_said() => Assert.Contains(Strict.Read(With(b =>
    {
        b.PageResources = "/XObject<</F 97 0 R>>";
        b.Page(At(72, 700, "one") + "/F Do");
    })).Warnings, w => w.Page == 1);

    [Fact]
    public void A_file_for_old_and_new_readers_gives_what_only_the_new_ones_find()
    {
        // The table calls 4 and 5 free; the stream named in the trailer knows better (7.5.8.4).
        var text = "%PDF-1.5\n" + Tree;
        int[] places = [text.IndexOf("1 0 obj", StringComparison.Ordinal), text.IndexOf("2 0 obj", StringComparison.Ordinal), text.IndexOf("3 0 obj", StringComparison.Ordinal), text.Length, text.Length + Content("both").Length];
        text += Content("both") + Font;
        var stream = text.Length;
        var entries = string.Concat(places[3..].Select(p => $"01{p:X4}00"));
        text += $"6 0 obj<</Type/XRef/Size 7/W[1 2 1]/Index[4 2]/Filter/ASCIIHexDecode/Length {entries.Length + 1}>>stream\n{entries}>\nendstream endobj\n";
        var table = text.Length;
        text += "xref\n0 6\n0000000000 65535 f \n" + string.Concat(places[..3].Select(p => $"{p:0000000000} 00000 n \n")) + "0000000000 65535 f \n0000000000 65535 f \n"
            + $"trailer\n<</Size 7/Root 1 0 R/XRefStm {stream}>>\nstartxref\n{table}\n%%EOF\n";
        Assert.Equal("both", Strict.Read(Bytes(text)).ToText().Trim());
    }

    [Fact]
    public void A_file_that_lost_its_mark_is_still_a_pdf_and_one_that_is_only_called_so_is_refused()
    {
        var data = Encoding.Latin1.GetString(OnePage(At(72, 700, "no mark")));
        Assert.Equal("no mark", Strict.Read(Bytes("%\u00E2\u00E3\n" + data[9..])).ToText().Trim());
        Assert.Equal(ReadRejection.Damaged, Assert.IsType<ReadResult.Rejected>(Document.Read(Bytes("nothing of the kind"), new() { FileName = "a.pdf" })).Reason);
    }

    // ---- fonts ----

    private static string Text(Func<PdfBuilder, string> font, string shown) => Strict.Read(With(b =>
    {
        b.PageResources = $"/Font<</F1 {b.Add(font(b))} 0 R>>";
        var content = b.Stream("", Bytes($"BT /F1 12 Tf 72 700 Td {shown} Tj ET"));
        b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {content} 0 R/Resources<<{b.PageResources}>>>>"));
    })).ToText().Trim();

    private const string Descendant = "/DescendantFonts[<</Type/Font/Subtype/CIDFontType2/BaseFont/X/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>>>]";

    [Theory]
    [InlineData("/Encoding/H", "<24222424>", "\u3042\u3044")]
    [InlineData("/Encoding/KSC-H", "<30213022>", "\uAC00\uAC01")]
    [InlineData("/Encoding/GB-H", "<56504E44>", "\u4E2D\u6587")]
    [InlineData("/Encoding/UniJIS-UTF16-H", "<30423044>", "\u3042\u3044")]
    [InlineData("/Encoding/Identity-H/ToUnicode/Identity-H", "<00410062>", "Ab")]
    [InlineData("/Encoding/Identity-H/ToUnicode/Identity-H", "<004100920042009600800034>", "A\u2019B\u2013\u20AC4")] // the numbers of Windows, said to be Unicode
    public void Codes_without_a_map_are_read_by_the_name_of_their_encoding(string encoding, string shown, string text) =>
        Assert.Equal(text, Text(_ => $"<</Type/Font/Subtype/Type0/BaseFont/X{encoding}{Descendant}>>", shown));

    [Fact]
    public void Drawn_letters_with_names_that_say_nothing_are_what_their_codes_are() =>
        Assert.Equal("ab", Text(b => $"<</Type/Font/Subtype/Type3/FontBBox[0 0 750 750]/FontMatrix[0.001 0 0 0.001 0 0]/FirstChar 97/LastChar 98/Widths[1000 1000]/Encoding<</Differences[97/square/heap]>>/CharProcs<</square {b.Stream("", Bytes("1000 0 0 0 750 750 d1 0 0 750 750 re f"))} 0 R>>>>", "(ab)"));

    [Fact]
    public void Of_ranges_that_lie_in_each_other_the_narrowest_counts() =>
        Assert.Equal("Xb", Text(b => $"<</Type/Font/Subtype/Type0/BaseFont/X/Encoding/Identity-H/ToUnicode {b.Stream("", Bytes("begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 2 beginbfrange <0000> <00FF> <0000> <0041> <0041> <0058> endbfrange endcmap"))} 0 R{Descendant}>>", "<00410062>"));

    [Fact]
    public void What_a_drawing_means_may_lie_beyond_the_first_plane() =>
        Assert.Contains("\U0001F600", Strict.Read(OnePage(At(72, 700, "smile") + "/Span<</ActualText<FEFFD83DDE00>>> BDC " + At(72, 680, "x") + "EMC")).ToText());

    [Fact]
    public void Dots_that_lead_to_a_number_do_not_close_the_gaps_between_words() =>
        Assert.Contains("Research question", Strict.Read(OnePage(string.Concat(Enumerable.Range(0, 6).Select(i => $"BT /F1 10 Tf 72 {700 - i * 14} Td [(Research)-250(question)-168{string.Concat(Enumerable.Repeat("(.)-190", 60))}({i + 11})] TJ ET\n")))).ToText());
}
