using System.Diagnostics;
using System.Text;

namespace Skan.Tests.Office;

public class RtfTests
{
    static RtfTests() => Skan.Reading.Readers.Strict = true;

    private const string Fonts = @"{\fonttbl{\f0\fswiss\fcharset238 Arial;}{\f1\ftech\fcharset2 Symbol;}{\f2\fcharset204 Arial Cyr;}{\f3\fcharset128 MS Mincho;}}";
    private const string Styles = @"{\stylesheet{\ql Normal;}{\s1\b\outlinelevel0 heading 1;}{\s2\sbasedon1 naglowek;}{\*\cs3 Emphasis;}{\s4 heading 2;}}";

    private static byte[] Rtf(string body, string head = Fonts + Styles) => Encoding.Latin1.GetBytes(@"{\rtf1\ansi\ansicpg1250\deff0" + head + "\n" + body + "}");

    private static Document Read(string body, ReadOptions? options = null)
    {
        var document = Assert.IsType<ReadResult.Done>(Document.Read(Rtf(body), options ?? new())).Document;
        Assert.Equal(DocumentFormat.Rtf, document.Format);
        return document;
    }

    private static string Markdown(string body) => Read(body).ToMarkdown();

    [Fact]
    public void Letters_of_all_character_sets()
    {
        Assert.Equal("Zażółć gęślą jaźń\n", Markdown(@"Za\'bf\'f3\'b3\'e6 g\'ea\'9cl\'b9 ja\'9f\'f1"));
        Assert.Equal("Привет\n", Markdown(@"{\f2 \'cf\'f0\'e8\'e2\'e5\'f2}"));
        Assert.Equal("こんにちは\n", Markdown(@"{\f3 \'82\'b1\'82\'f1\'82\'c9\'82\'bf\'82\'cd}"));
        Assert.Equal("α\n", Markdown(@"{\f1 a}"));
        Assert.Equal("ł–😀x\n", Markdown(@"\u322l\endash\uc2\u-10179??\u-8704??x"));
        Assert.Equal("aąb\n", Markdown(@"a{\uc1\u261\'b9}b"));
        Assert.Equal("aśb\n", Markdown(@"a{\upr{s}{\*\ud{\u347s}}}b"));
    }

    [Fact]
    public void Headings_and_looks()
    {
        Assert.Equal("# Tytuł\n\n# Drugi\n\n## Trzeci\n\nplain **bold** ***both*** ~~gone~~ x²\n", Markdown(
            @"\pard\s1\b Tytu\'b3\par\pard\s2\b0 Drugi\par\pard\s4 Trzeci\par\pard\plain plain {\b bold {\i both}} {\strike gone} x{\super 2}\par"));
        Assert.Equal(3, Assert.IsType<Heading>(Assert.Single(Read(@"\pard\outlinelevel2 Third\par").Blocks)).Level);
    }

    [Fact]
    public void Links_and_other_fields()
    {
        Assert.Equal("see [here](https://example.org/a) and page 7\n", Markdown(
            @"see {\field{\*\fldinst{HYPERLINK ""https://example.org/a""}}{\fldrslt{\ul here}}} and page {\field{\*\fldinst PAGE}{\fldrslt 7}}\par"));
        Assert.Equal("bad\n", Markdown(@"{\field{\*\fldinst{HYPERLINK ""javascript:alert(1)""}}{\fldrslt bad}}\par"));
        // Signs that somebody inserted are fields too, and Word leaves their result empty.
        Assert.Equal("a•b→c☑d©e\n", Markdown(@"a{\field{\*\fldinst SYMBOL 183 \\f ""Symbol"" \\s 10}{\fldrslt\f1\fs20}}b{\field{\*\fldinst {SYMBOL 0xE0 \\f Wingdings}}{\fldrslt\'e0}}c{\field{\*\fldinst SYMBOL 254 \\f ""Wingdings"" \\h}}d{\field{\*\fldinst SYMBOL 169}{\fldrslt }}e\par"));
    }

    [Fact]
    public void Lists_with_the_markers_people_see()
    {
        var items = Read(@"{\listtext\pard 3.\tab}\pard\ls1\fi-360\li720 three\par{\listtext\pard\f1\'b7\tab}\pard\ls2\ilvl1 dot\par{\pntext a)\tab}\pard{\*\pn\pnlvlbody\pnlcltr}old\par").Blocks.Cast<ListItem>().ToArray();
        Assert.Equal(["3.", null, "a)"], items.Select(i => i.Marker));
        Assert.Equal(["three", "dot", "old"], items.Select(i => i.Text));
        Assert.Equal(1, items[1].Level - items[0].Level);
    }

    [Fact]
    public void Tables_with_merged_cells()
    {
        var table = Assert.IsType<Table>(Assert.Single(Read(@"\trowd\clvmgf\cellx1000\clmgf\cellx2000\clmrg\cellx3000\pard\intbl A\cell B\cell\cell\row"
            + @"\trowd\clvmrg\cellx1000\cellx2000\cellx3000\pard\intbl\cell C\cell D\cell\row").Blocks));
        Assert.Equal((2, 3), (table.RowCount, table.ColumnCount));
        Assert.Equal(["A", "B", "C", "D"], table.Cells.Select(c => c.Text));
        Assert.Equal((2, 1), (table.Cells[0].RowSpan, table.Cells[0].ColumnSpan));
        Assert.Equal((1, 2), (table.Cells[1].RowSpan, table.Cells[1].ColumnSpan));
    }

    [Fact]
    public void A_table_inside_a_cell_keeps_its_text()
    {
        var text = Read(@"\pard\intbl before\par\pard\intbl\itap2 x\nestcell y\nestcell{\*\nesttableprops\trowd\cellx500\cellx900\nestrow}{\nonesttables\par}\pard\intbl after\cell z\cell\trowd\cellx1000\cellx2000\row").ToText();
        Assert.All(["before", "x", "y", "after", "z"], word => Assert.Contains(word, text));
    }

    [Fact]
    public void Notes_headers_comments_and_hidden_text()
    {
        var document = Read(@"{\header top\par}{\footer bottom\par}text{\super\chftn}{\footnote{\super\chftn} the note\par} more{\v secret}{\deleted\revised old}{\*\atnid AB}{\*\atnauthor Anna}{\*\annotation a remark\par}\par");
        Assert.Equal("top", Assert.Single(document.Blocks, b => b.Role == BlockRole.PageHeader) is TextBlock top ? top.Text : null);
        Assert.Equal("bottom", Assert.Single(document.Blocks, b => b.Role == BlockRole.PageFooter) is TextBlock bottom ? bottom.Text : null);
        Assert.Equal("1 the note", Assert.Single(document.Blocks, b => b.Role == BlockRole.Footnote) is TextBlock note ? note.Text : null);
        Assert.Contains("a remark", Assert.IsAssignableFrom<TextBlock>(Assert.Single(document.Blocks, b => b.Role == BlockRole.Comment)).Text);
        Assert.Equal("text1 more", Assert.IsType<Paragraph>(Assert.Single(document.Blocks, b => b.Role == BlockRole.Body)).Text);
        Assert.Equal("secret", Assert.Single(document.Hidden).Text);
        Assert.Equal((ChangeKind.Deleted, "old"), (Assert.Single(document.Changes).Kind, document.Changes[0].Text));
        Assert.Equal("Anna", Assert.Single(document.Comments).Author);
    }

    [Fact]
    public void Pictures_come_with_their_bytes_when_asked_for()
    {
        const string png = "89504e470d0a1a0a0000000d4948445200000002000000030806000000";
        const string body = @"a\par{\*\shppict{\pict\pngblip " + png + @"}}{\nonshppict{\pict\wmetafile8 0102}}\par";
        Assert.Equal(0, Assert.Single(Read(body).Blocks.OfType<Picture>()).Data.Length);
        var picture = Assert.Single(Read(body, new() { PictureData = true }).Blocks.OfType<Picture>());
        Assert.Equal(("image/png", 2, 3, 29), (picture.ContentType, picture.PixelWidth, picture.PixelHeight, picture.Data.Length));
        var raw = Rtf(@"{\pict\jpegblip\bin5 ").AsSpan(..^1).ToArray();
        var document = Assert.IsType<ReadResult.Done>(Document.Read((byte[])[.. raw, 0xFF, 0xD8, 0xFF, (byte)'}', (byte)'{', .. "} after}"u8], new() { PictureData = true })).Document;
        Assert.Equal(5, Assert.Single(document.Blocks.OfType<Picture>()).Data.Length);
        Assert.Contains("after", document.ToText());
    }

    [Fact]
    public void What_the_document_says_about_itself()
    {
        var info = Read(@"{\info{\title Um\'f3w\'b9}{\author Jan Przyk\'b3ad}{\creatim\yr2024\mo5\dy6\hr7\min8}}\deflang1045 x\par").Info;
        Assert.Equal(("Umówą", "Jan Przykład"), (info.Title, info.Author));
        Assert.Equal((2024, 5, 6), (info.Created!.Value.Year, info.Created.Value.Month, info.Created.Value.Day));
    }

    [Fact]
    public void Equations_in_one_line() => Assert.Equal("a/2+√(x+1)", Read(@"{\mmath{\*\moMath{\mf{\mnum{\mr a}}{\mden{\mr 2}}}{\mr +}{\mrad{\mdeg}{\me{\mr x+1}}}}}\par").ToText().Trim());

    [Theory, InlineData("shp"), InlineData("pict"), InlineData("header"), InlineData("footnote"), InlineData("info"), InlineData("fonttbl"), InlineData("field"), InlineData("*\\zzz"), InlineData("xe"), InlineData("object"), InlineData("listtext"), InlineData("mnum")]
    public void A_word_that_lost_its_braces_does_not_take_the_document_with_it(string word) => Assert.Contains("after", Read($@"before\par\{word} after\par").ToText());

    [Fact]
    public void Damage_is_said()
    {
        Assert.Contains(Assert.IsType<ReadResult.Done>(Document.Read(Encoding.ASCII.GetBytes(@"{\rtf1 {\b text"))).Document.Warnings, w => w.Kind == WarningKind.Damaged);
        Assert.Contains(Assert.IsType<ReadResult.Done>(Document.Read(Encoding.ASCII.GetBytes(@"{\rtf1 text\par} more text"))).Document.Warnings, w => w.Kind == WarningKind.Damaged);
        Assert.Equal(ReadRejection.Damaged, Assert.IsType<ReadResult.Rejected>(Document.Read(Encoding.ASCII.GetBytes(@"{\rtf1" + new string('{', 1_000_000)))).Reason);
        Assert.IsType<ReadResult.Done>(Document.Read(Encoding.ASCII.GetBytes(@"{\rtf1 text\par{\pict\pngblip\bin2147483647 abc}}"), new() { PictureData = true }));
    }

    public static TheoryData<string, string, string> Hostile => new()
    {
        { "groups", "{", "" }, { "groups with text", "{x", "" }, { "pairs", "{}", "" }, { "bold", @"\b x", "" }, { "par", @"\par ", "" }, { "text par", @"x\par ", "" }, { "row", @"\trowd\cellx1\intbl x\cell\row ", "" },
        { "cells", @"\cell ", @"\trowd\cellx1\intbl " }, { "edges", @"\cellx9", @"\trowd" }, { "edges and rows", @"\intbl\cell\row ", @"\trowd" + string.Concat(Enumerable.Range(1, 1000).Select(i => $@"\cellx{i * 50}")) }, { "too few edges", @"\intbl\cell\cell\cell\row ", @"\trowd\cellx9" },
        { "merged", @"\trowd\clvmrg\cellx1\clvmrg\cellx9\intbl\cell\cell\row ", "" }, { "deeper", @"\itap9999999\intbl x\nestcell{\*\nesttableprops\nestrow}", "" }, { "unicode", @"\u260?", "" }, { "uc", @"\uc99999999\u260 ", "" },
        { "bytes", @"\'b9", "" }, { "fonts", @"{\f1\fcharset238 A;}", @"{\fonttbl" }, { "styles", @"{\s1\sbasedon1\b heading 1;}", @"{\stylesheet" }, { "style chain", @"{\s7\sbasedon6 a;}", @"{\stylesheet" }, { "colours", ";", @"{\colortbl" },
        { "lists", @"{\list{\listlevel\levelnfc0{\leveltext\'02\'00.;}}\listid1}", @"{\*\listtable" }, { "levels", @"{\listlevel\levelnfc0{\leveltext\'02\'00.;}}", @"{\*\listtable{\list" }, { "items", @"{\listtext 1.\tab}\ls1 x\par ", "" },
        { "items without text", @"\par ", @"{\*\listtable{\list{\listlevel\levelnfc4\levelstartat2000000{\leveltext\'64" + string.Concat(Enumerable.Repeat(@"\'00", 100)) + @";}}\listid5}}{\*\listoverridetable{\listoverride\listid5\ls1}}\ls1 " },
        { "footnotes", @"\chftn{\footnote\chftn x}", "" }, { "headers", @"{\header x\par}", "" }, { "fields", @"{\field{\*\fldinst HYPERLINK ""http://x.example""}{\fldrslt x}}", "" }, { "nested fields", @"{\field{\fldrslt x", "" },
        { "pictures", @"{\pict\pngblip 89504e47}", "" }, { "hex", "8950", @"{\pict\pngblip " }, { "bin", @"\bin1 a", @"{\pict\pngblip " }, { "objects", @"{\object{\*\objdata 0105000002000000}}", "" }, { "shapes", @"{\shp{\*\shpinst{\sp{\sn a}{\sv b}}{\shptxt x\par}}}", "" },
        { "equations", @"{\mf{\mnum x}{\mden y}}", @"{\mmath" }, { "info", @"{\title x}", @"{\info" }, { "upr", @"{\upr{a}{\*\ud b}}", "" }, { "unknown", @"{\*\zzz x}", "" }, { "hidden", @"{\v x}y", "" }, { "tabs", @"\tab ", "" }, { "blanks", @"\b" + new string(' ', 17), "" }, { "stars", @"\*", "" },
        { "bookmarks", @"{\*\bkmkstart a}{\*\bkmkend a}", "" }, { "html", @"{\*\htmltag <b>}x", @"\fromhtml1 " },
    };

    [Theory, MemberData(nameof(Hostile))]
    public void A_million_of_anything_ends_quickly(string name, string piece, string before)
    {
        var bytes = Rtf(before + string.Concat(Enumerable.Repeat(piece, Math.Min(1_000_000, 20_000_000 / piece.Length))), "");
        var clock = Stopwatch.StartNew();
        var result = Document.Read(bytes, new() { PictureData = true });
        TestContext.Current.SendDiagnosticMessage($"{name}: {clock.ElapsedMilliseconds} ms, {result}");
        Assert.True(clock.Elapsed < Patience.Seconds(30), $"{name} took {clock.Elapsed}");
        Assert.True(result is ReadResult.Done or ReadResult.Rejected { Reason: ReadRejection.TooLarge or ReadRejection.Damaged });
    }

    [Fact]
    public void Broken_files_never_throw()
    {
        var good = Rtf(@"{\info{\title T}{\creatim\yr2024\mo5\dy6}}{\*\listtable{\list{\listlevel\levelnfc0{\leveltext\'02\'00.;}{\levelnumbers\'01;}}\listid5}}{\*\listoverridetable{\listoverride\listid5\ls1}}{\header top\par}\pard\s1\b Head\par"
            + @"\pard\ls1\ilvl0 item\par{\pntext\'b7\tab}x\par\trowd\clvmgf\cellx1000\clmgf\cellx2000\clmrg\cellx3000\pard\intbl A\cell B\cell\cell\row\pard\intbl\itap2 x\nestcell{\*\nesttableprops\trowd\cellx500\nestrow}\pard\intbl z\cell\row"
            + @"\pard a{\super\chftn}{\footnote\chftn note}{\field{\*\fldinst HYPERLINK ""http://a.example""}{\fldrslt l}}\uc2\u261\'b9\'b9{\v h}{\*\shppict{\pict\pngblip\bin4 {}{}8950}}{\object{\*\objdata 01050000020000000800000057}}{\shp{\*\shpinst{\sp{\sn wzDescription}{\sv d}}{\shptxt box\par}}}"
            + @"{\mmath{\mf{\mnum x}{\mden y}}{\mnary{\mnaryPr{\mchr\u8721?}}{\msub i}{\me x}}}{\*\annotation c}\par");
        for (var seed = 0; seed < 20_000; seed++)
            if (Document.Read(Damage.Do(good, seed), new() { PictureData = seed % 2 == 0 }) is ReadResult.Done { Document: var document }) _ = document.ToMarkdown();
    }
}
