using System.Diagnostics;
using System.Text;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Files made by hand to keep a reader busy for ever, or to fill its memory: at least one for every loop whose length a file decides. Each has to end soon, with a document or a refusal.</summary>
public class HostilePdfTests(ITestOutputHelper log)
{
    private const int Many = 200_000;

    private static string Repeat(int count, Func<int, string> make)
    {
        var to = new StringBuilder();
        for (var i = 0; i < count; i++) to.Append(make(i));
        return to.ToString();
    }

    /// <summary>Objects in packed streams that are all looked for, because the table of the file is wrong and the attachments name them.</summary>
    private static byte[] Packed(int count, string value)
    {
        var builder = new PdfBuilder();
        builder.Page(At(72, 700, "end"));
        for (var i = 0; i < count; i++) builder.Flate("/Type/ObjStm/N 1/First 6", Bytes($"{900 + i} 0 " + value));
        builder.Catalogue = $"/Names<</EmbeddedFiles<</Names[{Repeat(count, i => $"(a){900 + i} 0 R")}]>>>>";
        return builder.Build(brokenTable: true);
    }

    /// <summary>A page with tables that tags describe.</summary>
    private static byte[] Tagged(int tables, int cells, int columns, string attributes, Func<int, (double X, double Y)> place, string drawn = "") => With(b =>
    {
        var page = b.Page(drawn + "BT /F1 1 Tf " + Repeat(tables * cells, i => $"/TD <</MCID {i}>> BDC 1 0 0 1 {place(i).X:0.0} {place(i).Y:0.0} Tm (a) Tj EMC ".Replace(',', '.')) + "ET");
        var root = b.Add("");
        var mark = 0;
        var all = new System.Text.StringBuilder();
        for (var t = 0; t < tables; t++)
        {
            all.Append("<</S/Table/K[");
            for (var c = 0; c < cells; c += columns) all.Append("<</S/TR/K[").Append(string.Concat(Enumerable.Range(0, Math.Min(columns, cells - c)).Select(_ => $"<</S/TD{attributes}/K {mark++}>>"))).Append("]>>");
            all.Append("]>>");
        }
        b.Set(root, $"<</Type/StructTreeRoot/K<</S/Document/Pg {page} 0 R/K[{all}]>>>>");
        b.Catalogue = $"/StructTreeRoot {root} 0 R/MarkInfo<</Marked true>>";
    });

    private static byte[] ManyPages(int count, Func<int, string> content) => With(b =>
    {
        for (var p = 0; p < count; p++) b.Page(content(p));
    });

    private static readonly Dictionary<string, Func<byte[]>> Files = new()
    {
        ["forms that draw each other twice"] = () => With(b =>
        {
            var forms = Enumerable.Range(0, 40).Select(_ => b.Add("")).ToArray();
            for (var i = 0; i < forms.Length; i++)
            {
                var content = i + 1 < forms.Length ? "/F Do /F Do" : At(72, 700, "end");
                b.Set(forms[i], $"<</Type/XObject/Subtype/Form/BBox[0 0 600 800]/Resources<</XObject<</F {(i + 1 < forms.Length ? forms[i + 1] : forms[0])} 0 R>>>>/Length {content.Length}>>\nstream\n{content}\nendstream");
            }
            b.PageResources = $"/XObject<</F {forms[0]} 0 R>>";
            b.Page(At(72, 700, "start") + "/F Do");
        }),
        ["a million words at one place"] = () => OnePage("BT /F1 10 Tf " + Repeat(1_000_000, _ => "1 0 0 1 72 700 Tm (ab) Tj ") + "ET"),
        ["a long line of a million letters"] = () => OnePage("BT /F1 0.6 Tf 1 0 0 1 2 700 Tm " + Repeat(10_000, _ => "(" + new string('a', 100) + ") Tj ") + "ET"),
        ["words strewn over the page"] = () => OnePage("BT /F1 2 Tf " + Repeat(Many, i => $"1 0 0 1 {i * 7919L % 59000 / 100.0:0.00} {i * 104729L % 84000 / 100.0:0.00} Tm (ab) Tj ".Replace(',', '.')) + "ET"),
        ["lines of every size"] = () => OnePage(Repeat(50_000, i => At(20 + i % 500, i * 31 % 840, "ab", 1.5 + i % 97 / 10.0))),
        ["a grid of rules"] = () => OnePage("0.1 w " + Repeat(30_000, i => $"0 {i * 842.0 / 30_000:0.000} m 595 {i * 842.0 / 30_000:0.000} l S {i * 595.0 / 30_000:0.000} 0 m {i * 595.0 / 30_000:0.000} 842 l S ".Replace(',', '.')) + Lines(72, 700, 10, [.. Enumerable.Range(0, 60).Select(i => $"cell {i} and cell {i}")])),
        ["a grid of cells with text"] = () => OnePage("0.1 w " + Repeat(290, i => $"0 {i * 2.9:0.0} m 595 {i * 2.9:0.0} l S {i * 2.05:0.00} 0 m {i * 2.05:0.00} 842 l S ".Replace(',', '.')) + "BT /F1 1.6 Tf " + Repeat(83_000, i => $"1 0 0 1 {i % 289 * 2.05 + 0.3:0.00} {i / 289 * 2.9 + 0.5:0.00} Tm (a) Tj ".Replace(',', '.')) + "ET"),
        ["boxes over boxes"] = () => OnePage(Repeat(Many, i => $"0.{i % 9} g {i % 500} {i % 700} 90 90 re f ") + Lines(72, 700, 3, [.. Enumerable.Range(0, 200).Select(i => $"line {i} of text over boxes")])),
        ["one path of a million points"] = () => OnePage("0 0 m " + Repeat(1_000_000, i => $"{i % 595} {i % 842} l ") + "f"),
        ["states saved and never restored"] = () => OnePage(Repeat(1_000_000, _ => "q ") + At(72, 700, "end")),
        ["marks opened and never closed"] = () => OnePage(Repeat(Many, i => $"/P <</MCID {i}>> BDC ") + At(72, 700, "end")),
        ["pictures without end"] = () => With(b =>
        {
            var picture = b.Flate("/Type/XObject/Subtype/Image/Width 4000/Height 4000/BitsPerComponent 8/ColorSpace/DeviceCMYK", new byte[4000]);
            b.PageResources = $"/XObject<</Im {picture} 0 R>>";
            b.Page(Repeat(Many, i => $"q {20 + i % 50} 0 0 30 {i % 500} {i % 800} cm /Im Do Q "));
        }),
        ["a picture that says it is huge"] = () => With(b =>
        {
            var picture = b.Flate("/Type/XObject/Subtype/Image/Width 65000/Height 65000/BitsPerComponent 16/ColorSpace/DeviceRGB", new byte[100]);
            b.PageResources = $"/XObject<</Im {picture} 0 R>>";
            b.Page("q 500 0 0 500 0 0 cm /Im Do Q");
        }),
        ["links under every word"] = () => With(b =>
        {
            var link = b.Add("<</Type/Annot/Subtype/Link/Rect[0 0 1 1]/A<</S/URI/URI(https://example.com)>>>>");
            b.Page("BT /F1 2 Tf " + Repeat(100_000, i => $"1 0 0 1 {i % 590} {i / 590 * 4} Tm (ab) Tj ") + "ET", "/Annots[" + Repeat(20_000, _ => $"{link} 0 R ") + "]");
        }),
        ["a map that gives a meaning to everything"] = () => With(b =>
        {
            var map = b.Flate("", Bytes("begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange " + Repeat(20_000, _ => "100 beginbfrange " + "<0000> <FFFF> <0041> " + "endbfrange ") + "endcmap"));
            var font = b.Add($"<</Type/Font/Subtype/Type0/BaseFont/X/Encoding/Identity-H/ToUnicode {map} 0 R/DescendantFonts[<</Type/Font/Subtype/CIDFontType2/BaseFont/X/W[{Repeat(50_000, _ => "0 65535 500 ")}]>>]>>");
            b.PageResources = $"/Font<</F9 {font} 0 R>>";
            b.Page("BT /F9 10 Tf 72 700 Td <00410042> Tj ET");
        }),
        ["a font for every letter"] = () => With(b =>
        {
            var program = b.Flate("/Length1 300000", new byte[300_000]);
            var fonts = Enumerable.Range(0, 5_000).Select(i => b.Add($"<</Type/Font/Subtype/TrueType/BaseFont/F{i}/FontDescriptor<</Flags 4/FontFile2 {program} 0 R>>>>")).ToArray();
            b.PageResources = "/Font<<" + string.Concat(fonts.Select((f, i) => $"/X{i} {f} 0 R")) + ">>";
            b.Page("BT " + Repeat(fonts.Length, i => $"/X{i} 10 Tf 1 0 0 1 {i % 500} {i / 10} Tm (a) Tj ") + "ET");
        }),
        ["trees that bite their tails"] = () => With(b =>
        {
            var page = b.Page(At(72, 700, "end"));
            int names = b.Add(""), outline = b.Add(""), item = b.Add(""), tags = b.Add(""), element = b.Add(""), labels = b.Add("");
            b.Set(names, $"<</Kids[{names} 0 R {names} 0 R]/Names[(a) {names} 0 R]>>");
            b.Set(labels, $"<</Kids[{labels} 0 R]/Nums[0 {labels} 0 R 0 {labels} 0 R]>>");
            b.Set(outline, $"<</First {item} 0 R>>");
            b.Set(item, $"<</Title(x)/Next {item} 0 R/First {item} 0 R/Parent {item} 0 R>>");
            b.Set(tags, $"<</K {element} 0 R/RoleMap<</A/B/B/A>>>>");
            b.Set(element, $"<</S/A/Pg {page} 0 R/K[{element} 0 R {element} 0 R 0]>>");
            b.Catalogue = $"/Names<</EmbeddedFiles {names} 0 R>>/Outlines {outline} 0 R/StructTreeRoot {tags} 0 R/PageLabels {labels} 0 R";
        }),
        ["a form that draws itself"] = () => With(b =>
        {
            var form = b.Add("");
            b.Set(form, $"<</Type/XObject/Subtype/Form/BBox[0 0 600 800]/Resources<</XObject<</F {form} 0 R>>>>/Length 5>>\nstream\n/F Do\nendstream");
            b.PageResources = $"/XObject<</F {form} 0 R>>";
            b.Page(At(72, 700, "end") + "/F Do");
        }),
        ["a stream packed many times over"] = () => With(b =>
        {
            var data = new byte[64 << 20];
            for (var i = 0; i < 3; i++) data = Zip(data);
            var stream = b.Stream("/Filter[/FlateDecode/FlateDecode/FlateDecode]", data);
            b.PageEntries = $"/Contents[{Repeat(200, _ => $"{stream} 0 R ")}]";
            b.Page("");
        }),
        ["a tree of pages with one leaf many times"] = () => With(b =>
        {
            var page = b.Page(At(72, 700, "end"));
            b.PageEntries = "";
            b.Catalogue = $"/Pages<</Type/Pages/Kids[{Repeat(Many, _ => $"{page} 0 R ")}]>>";
        }),
        ["paragraphs without end"] = () => OnePage("BT /F1 1 Tf " + Repeat(40_000, i => $"1 0 0 1 {i % 7 * 80 + 10} {840 - i / 7 * 0.14:0.00} Tm (word and word and word.) Tj ".Replace(',', '.')) + "ET"),
        ["words that turn a little each time"] = () => OnePage("BT /F1 5 Tf " + Repeat(50_000, i => $"{Math.Cos(i):0.0000} {Math.Sin(i):0.0000} {-Math.Sin(i):0.0000} {Math.Cos(i):0.0000} {i % 590} {i % 839} Tm (ab) Tj ".Replace(',', '.')) + "ET"),
        ["fifty thousand pieces in one cell"] = () => OnePage(At(20, 700, "Name") + At(80, 700, new string('m', 100), 9) + At(20, 688, "One") + "BT /F1 0.02 Tf " + Repeat(50_000, i => FormattableString.Invariant($"1 0 0 1 {80 + i * 0.01:0.000} 688 Tm (ii) Tj ")) + "ET " + Repeat(20, i => At(20, 676 - 12 * i, "More") + At(80, 676 - 12 * i, "and more"))),
        ["a page full of points"] = () => OnePage(Repeat(200_000, i => FormattableString.Invariant($"{i % 1000 * 0.58:0.00} {840 - i / 1000 * 4} 0.4 0.4 re ")) + "f " + Lines(72, 700, 4, [.. Enumerable.Range(0, 150).Select(i => $"word {i} and more")])),
        ["thousands of lines written with full stops"] = () => OnePage("BT /F1 2 Tf " + Repeat(60_000, i => FormattableString.Invariant($"1 0 0 1 {i % 10 * 58} {840 - i / 10 * 0.14:0.00} Tm ({(i % 11 == 0 ? "a word" : "............")}) Tj ")) + "ET"),
        ["thousands of short lines beside tagged rows"] = () => Tagged(1, 12_000, 3, "", i => (40 + i % 3 * 150, 830 - i / 3 * 0.2), Repeat(50_000, i => FormattableString.Invariant($"{40 + i % 40 * 11} {830 - i / 40 * 0.6:0.00} m {40 + i % 40 * 11} {824 - i / 40 * 0.6:0.00} l S "))),
        ["an inline picture that never ends"] = () => OnePage(Repeat(50_000, _ => "BI /W 9 /H 9 ID ") + "EI " + At(72, 700, "end")),
        ["arrays in arrays"] = () => OnePage(new string('[', 1_000_000) + " " + At(72, 700, "end")),
        ["ten million empty names in one object"] = () => Packed(1, "[" + new string('/', 10_000_000) + "]"),
        ["thirty packed objects of three million numbers"] = () => Packed(30, "[" + Repeat(3_000_000, _ => "1 ") + "]"),
        ["dictionaries in packed objects"] = () => Packed(20, "[" + Repeat(500_000, _ => "<</A()>>") + "]"),
        ["spaces and comments without end"] = () => OnePage(new string(' ', 50_000_000) + Repeat(100_000, _ => "%\n") + At(72, 700, "end")),
        ["a string in hexadecimal that never ends"] = () => OnePage(At(72, 700, "end") + Repeat(2_000, _ => "<" + new string(' ', 20_000))),
        ["streams whose length is a lie"] = () => [.. Bytes("%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n"), .. Bytes(Repeat(60_000, i => $"{i + 3} 0 obj<</Length 9999999>>stream\nx\n")), .. Bytes("trailer<</Root 1 0 R>>")],
        ["lists of pages in lists of pages"] = () => With(b =>
        {
            b.Page(At(72, 700, "end"));
            var lists = Enumerable.Range(0, 60).Select(_ => b.Add("")).ToArray();
            for (var i = 0; i < lists.Length; i++) b.Set(lists[i], $"<</Type/Pages/Kids[{Repeat(3_000, k => $"{(i + 1 < lists.Length ? lists[i + 1] : 2)} 0 R ")}]>>");
            b.Catalogue = $"/Pages {lists[0]} 0 R";
        }),
        ["files attached a thousand times"] = () => With(b =>
        {
            b.Page(At(72, 700, "end"));
            var streams = Enumerable.Range(0, 300).Select(i => b.Stream($"/Type/EmbeddedFile/N {i}", new byte[1 << 18])).ToArray();
            b.Catalogue = $"/Names<</EmbeddedFiles<</Names[{string.Concat(streams.Select(s => $"(a)<</F(a)/EF<</F {s} 0 R>>>>"))}]>>>>";
        }),
        ["functions of functions"] = () => With(b =>
        {
            var functions = Enumerable.Range(0, 30).Select(_ => b.Add("")).ToArray();
            for (var i = 0; i < functions.Length; i++)
            {
                var next = $"{functions[Math.Min(i + 1, functions.Length - 1)]} 0 R ";
                b.Set(functions[i], i + 1 < functions.Length ? $"<</FunctionType 3/Domain[0 1]/Functions[{next}{next}]/Bounds[0.5]/Encode[0 1 0 1]>>" : "<</FunctionType 2/Domain[0 1]/N 1/C0[0]/C1[1]>>");
            }
            b.PageResources = $"/ColorSpace<</C[/Separation/X/DeviceGray {functions[0]} 0 R]>>";
            b.Page("/C cs " + Repeat(Many, i => $"0.{i % 1000:000} sc ") + At(72, 700, "end"));
        }),
        ["ranges in ranges"] = () => With(b =>
        {
            var map = b.Flate("", Bytes("begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange " + Repeat(200, k => "100 beginbfrange " + Repeat(100, i => $"<{k * 100 + i:X4}> <{65535 - k * 100 - i:X4}> <0041> ") + "endbfrange ") + "endcmap"));
            var font = b.Add($"<</Type/Font/Subtype/Type0/BaseFont/X/Encoding/Identity-H/ToUnicode {map} 0 R/DescendantFonts[<</Type/Font/Subtype/CIDFontType2/BaseFont/X>>]>>");
            b.PageResources = $"/Font<</F9 {font} 0 R>>";
            b.Page("BT /F9 1 Tf 72 700 Td <" + Repeat(60_000, i => $"{i:X4}") + "> Tj ET");
        }),
        ["one row of a hundred thousand pieces"] = () => OnePage("BT /F1 1.2 Tf " + Repeat(100_000, i => $"1 0 0 1 {i * 7919L % 100_000 * 0.0059:0.0000} 700 Tm (i) Tj ".Replace(',', '.')) + "ET"),
        ["lanes on lanes"] = () => OnePage("BT /F1 2 Tf " + Repeat(120_000, i => $"1 0 0 1 {i % 100 * 5.9 + i / 1000 % 3:0.0} {i / 100 * 0.7:0.0} Tm (a) Tj ".Replace(',', '.')) + "ET"),
        ["one word of a million letters over many lines"] = () => OnePage("BT /F1 3 Tf " + Repeat(8_000, i => $"1 0 0 1 10 {840 - i * 0.1:0.0} Tm ({new string('x', 120)}-) Tj ".Replace(',', '.')) + "ET"),
        ["headings of every size"] = () => With(b =>
        {
            for (var p = 0; p < 50; p++) b.Page(Lines(72, 100, 1, "A line of ordinary text that is set in the size of the text.", "And one more of them.") + Repeat(200, i => At(20 + i % 4 * 140, 830 - i / 4 * 14, $"Heading {i}", 6 + (p * 200 + i) % 3000 / 500.0, "F2")));
        }),
        ["pictures among paragraphs"] = () => With(b =>
        {
            b.PageResources = $"/XObject<</Im {b.Flate("/Type/XObject/Subtype/Image/Width 40/Height 40/BitsPerComponent 8/ColorSpace/DeviceGray", new byte[1600])} 0 R>>";
            b.Page(Repeat(5_000, i => $"q 12 0 0 12 {i % 45 * 13} {i / 45 * 7} cm /Im Do Q ") + "BT /F1 1 Tf " + Repeat(30_000, i => $"1 0 0 1 {i % 7 * 80 + 10} {840 - i / 7 * 0.19:0.00} Tm (Words.) Tj ".Replace(',', '.')) + "ET");
        }),
        ["a paragraph over two thousand pages"] = () => ManyPages(2_000, p => Lines(72, 770, 12, [.. Enumerable.Range(0, 58).Select(i => $"and {string.Join(' ', Enumerable.Range(0, 12).Select(k => Convert.ToString(97_561L * (p * 58 + i) * (k + 3) % 99_991, 8).Replace('0', 'a').Replace('1', 'b').Replace('2', 'c').Replace('3', 'd').Replace('4', 'e').Replace('5', 'f').Replace('6', 'g').Replace('7', 'h')))}")])),
        ["ten thousand tagged tables on a page"] = () => Tagged(10_000, 4, 2, "", i => (20 + i % 200 * 2.8, 830 - i / 200 * 4)),
        ["a tagged table of a hundred thousand cells"] = () => Tagged(1, 100_000, 100, "", i => (20 + i % 100 * 5.6, 830 - i / 100 * 0.8)),
        ["tagged cells over a thousand rows and columns"] = () => Tagged(1, 60_000, 3, "/A<</RowSpan 10000/ColSpan 1000>>", i => (20 + i % 100 * 5.6, 830 - i / 100 * 0.8)),
        ["lines in pieces around small tables"] = () => OnePage(Repeat(5_900, i => $"{20 + i % 10 * 50} {830 - i / 10 * 1.3:0.0} m {70 + i % 10 * 50} {830 - i / 10 * 1.3:0.0} l S ".Replace(',', '.')) + "BT /F1 1 Tf " + Repeat(60_000, i => $"1 0 0 1 {21 + i % 100 * 5:0.0} {829.2 - i / 100 * 1.3:0.0} Tm (a) Tj ".Replace(',', '.')) + "ET"),
        ["painted cells around small grids"] = () => OnePage("0.9 g " + Repeat(4_900, i => $"{20 + i % 70 * 8} {830 - i / 70 * 11} 7.9 10.5 re f ".Replace(',', '.')) + "0 g " + Repeat(1_400, i => $"{20 + i % 35 * 16} {830 - i / 35 * 19} 14 15 re S ") + "BT /F1 1 Tf " + Repeat(90_000, i => $"1 0 0 1 {21 + i % 300 * 1.8:0.0} {839 - i / 300 * 2.6:0.0} Tm (a) Tj ".Replace(',', '.')) + "ET"),
        ["headings cut off from two hundred tables"] = () => OnePage(Repeat(400, i => $"20 {835 - i * 2} m 580 {835 - i * 2} l S " + (i % 2 == 0 ? "" : Repeat(8, k => $"{80 + k * 60} {835 - i * 2} m {80 + k * 60} {833 - i * 2} l S "))) + "BT /F1 1 Tf " + Repeat(400 * 27, i => $"1 0 0 1 {25 + i % 27 * 20} {833.6 - i / 27 * 2:0.0} Tm ({(i / 27 % 2 == 0 ? "ab" : "12")}) Tj ".Replace(',', '.')) + "ET"),
        ["lines with white between them"] = () => OnePage(Repeat(5_900, i => $"{20 + i % 20 * 28 + i / 200 % 3 * 3} {835 - i / 20 * 2.8:0.0} m {40 + i % 20 * 28} {835 - i / 20 * 2.8:0.0} l S ".Replace(',', '.')) + "BT /F1 1 Tf " + Repeat(80_000, i => $"1 0 0 1 {21 + i % 200 * 2.8:0.0} {833.4 - i / 200 * 2:0.0} Tm (a) Tj ".Replace(',', '.')) + "ET"),
        ["two thousand figures among the letters of one line"] = () => OnePage(Repeat(2_000, i => $"{20 + i * 0.27:0.00} 700 m {20.2 + i * 0.27:0.00} 701 {20.4 + i * 0.27:0.00} 703 {20.5 + i * 0.27:0.00} 702 c S ".Replace(',', '.')) + "BT /F1 3 Tf " + Repeat(200_000, i => $"1 0 0 1 {i * 7919L % 200_000 * 0.0028:0.0000} 700 Tm (i) Tj ".Replace(',', '.')) + "ET"),
        ["figures as large as numbers get"] = () => OnePage(At(72, 700, "end") + Repeat(34, i => "q " + Repeat(i + 1, _ => "1000000000 0 0 1000000000 0 0 cm ") + "0 1 m 1 1 l 1 1.5 l 0 1.5 l -1 1.5 l -1 1 l h -1 1.5 m 1 1.5 l -1 1.5 l h f 0 0 m 1 0 -1 0 1 1 c 1 0 1 0 1 0 c h f 0 0 1 1 re W n 0 0 1 1 re 0 0 1 1 re f* 0 0 m 1 1 l S Q ")),
        ["fifty thousand openings that every letter asks for"] = () => OnePage("BT /F1 2 Tf " + Repeat(60_000, i => $"1 0 0 1 {i % 200 * 2.9 + 5:0.0} {838 - i / 200 * 2.7:0.0} Tm (a) Tj ".Replace(',', '.')) + "ET 0 g 0 0 595 842 re " + Repeat(50_000, i => $"{i % 200 * 2.9 + 4:0.0} {i / 200 * 3.3:0.0} m {i % 200 * 2.9 + 4:0.0} {i / 200 * 3.3 + 2.6:0.0} l {i % 200 * 2.9 + 6.5:0.0} {i / 200 * 3.3 + 2.6:0.0} l {i % 200 * 2.9 + 6.5:0.0} {i / 200 * 3.3:0.0} l h ".Replace(',', '.')) + "f"),
        ["a page full of bars"] = () => OnePage("BT /F1 2 Tf " + Repeat(100_000, i => $"1 0 0 1 {i % 100 * 5.6 + 10:0.0} {835 - i / 100 * 0.8:0.0} Tm ({(i % 2 == 0 ? "a" : i / 100 % 7 == 0 ? "b" : "|")}) Tj ".Replace(',', '.')) + "ET"),
        ["rows of amounts that never stand under each other"] = () => OnePage("BT /F1 1 Tf " + Repeat(200_000, i => FormattableString.Invariant($"1 0 0 1 {i % 5 * 100 + i / 5 * 37 % 90} {840 - i / 5 * 0.02:0.00} Tm ({i % 97},{i % 90 + 10}) Tj ")) + "ET"),
        ["rows of amounts that go on for ever"] = () => OnePage("BT /F1 1 Tf " + Repeat(240_000, i => FormattableString.Invariant($"1 0 0 1 {i % 6 * 90 + 10} {840 - i / 6 * 0.02:0.00} Tm ({i % 97},{i % 90 + 10}) Tj ")) + "ET"),
        ["amounts of a hundred thousand digits"] = () => OnePage("BT /F1 0.001 Tf " + Repeat(800, i => FormattableString.Invariant($"1 0 0 1 {i % 4 * 140 + 10} {840 - i / 4 * 4} Tm ({new string('7', 20_000)},50) Tj ")) + "ET"),
        ["rows of amounts among lines of ten thousand pieces"] = () => OnePage("BT /F1 1 Tf " + Repeat(40, r => Repeat(4, i => FormattableString.Invariant($"1 0 0 1 {i * 130 + 10 + r * 41 % 50} {840 - r * 6} Tm ({i}2,50) Tj "))
            + Repeat(10_000, i => FormattableString.Invariant($"1 0 0 1 {i * 0.058 + 5:0.000} {837 - r * 6} Tm (a) Tj "))) + "ET"),
        ["rows of amounts beside thousands of lines"] = () => OnePage("0.1 w " + Repeat(6_000, i => FormattableString.Invariant($"5 {840 - i * 0.13:0.00} m 590 {840 - i * 0.13:0.00} l S ")) + "BT /F1 1 Tf "
            + Repeat(40_000, i => FormattableString.Invariant($"1 0 0 1 {i % 4 * 130 + 10 + i / 4 * 41 % 50} {840 - i / 4 * 0.08:0.00} Tm ({i % 97},50) Tj ")) + "ET"),
        ["rows of amounts with a small table in each"] = () => OnePage("0.1 w " + Repeat(700, i => FormattableString.Invariant($"500 {838 - i * 1.15:0.00} 20 1 re S 520 {838 - i * 1.15:0.00} 20 1 re S 540 {838 - i * 1.15:0.00} 20 1 re S ")) + "BT /F1 0.8 Tf "
            + Repeat(4_900, i => FormattableString.Invariant($"1 0 0 1 {(i % 7 < 4 ? i % 7 * 110 + 10 : 502 + (i % 7 - 4) * 20)} {838.2 - i / 7 * 1.15:0.00} Tm ({i % 97},50) Tj ")) + "ET"),
        ["thousands of pieces in one row over rows of two"] = () => OnePage("BT /F1 0.02 Tf " + Repeat(20_000, i => FormattableString.Invariant($"1 0 0 1 {5 + i * 0.029:0.000} 800 Tm (a) Tj "))
            + Repeat(40_000, i => FormattableString.Invariant($"1 0 0 1 {5 + i % 2 * 290} {799.97 - i / 2 * 0.03:0.000} Tm (a) Tj ")) + "ET"),
        ["thousands of tagged tables over thousands of lines"] = () => Tagged(4_000, 4, 2, "", i => (20 + i % 160 * 3.5, 830 - i / 160 * 2), Repeat(5_000, i => At(20 + i % 4 * 140, 600 - i / 4 * 0.45, "abc def", 1))),
        ["a table over two thousand pages"] = () => ManyPages(2_000, p => Repeat(41, i => $"72 {770 - i * 18} m 500 {770 - i * 18} l S ") + Repeat(4, i => $"{72 + i * 142.6:0.0} 50 m {72 + i * 142.6:0.0} 770 l S ".Replace(',', '.')) + Repeat(40, i => At(80, 757 - i * 18, $"cell {p}") + At(222, 757 - i * 18, $"{i}") + At(365, 757 - i * 18, "x"))),
    };

    public static TheoryData<string> Names => [.. Files.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public void It_ends_soon(string name)
    {
        var data = Files[name]();
        foreach (var options in (ReadOptions[])[new(), new() { HiddenText = HiddenTextMode.Keep, PictureData = true }])
        {
            var clock = Stopwatch.StartNew();
            var result = Document.Read(data, options, cancellationToken: TestContext.Current.CancellationToken);
            log.WriteLine($"{clock.Elapsed.TotalSeconds:0.00} s  {result}");
            Assert.True(clock.Elapsed < Patience.Seconds(60), $"{clock.Elapsed.TotalSeconds:0} s"); // far too much, but the machine may be busy
        }
        _ = PdfPages.Take(data, [1], cancellationToken: TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("one long description and thousands of values", 1, 1_000_000, 20_000)]
    [InlineData("a deep form with thousands of values", 150, 10, 20_000)]
    [InlineData("deeper than anyone looks", 5_000, 10, 1_000)]
    [InlineData("a million lists in one field", 1, 10, 10, 1_000_000)]
    public void A_form_in_xml_in_which_little_stands_for_much(string what, int depth, int description, int values, int lists = 0)
    {
        string open = Repeat(depth, i => $"<s{i % 50}>"), close = Repeat(depth, i => $"</s{(depth - 1 - i) % 50}>"), caption = $"<caption><value><text>{new string('d', description)}</text></value></caption>";
        var xml = $"<xdp><template>{open}<field name=\"a\">{caption}{Repeat(lists, _ => "<items save=\"1\"><text>x</text></items>")}</field>{Repeat(values, _ => "<field name=\"a\"/>")}{close}</template><datasets>{open}{Repeat(values, i => $"<a>{i}</a>")}{close}</datasets></xdp>";
        var clock = Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = Document.Read(With(b => { b.Page(At(72, 700, "Please wait...")); b.Catalogue = $"/NeedsRendering true/AcroForm<</XFA {b.Flate("", Bytes(xml))} 0 R>>"; }));
        log.WriteLine($"{what}: {clock.ElapsedMilliseconds} ms, {(GC.GetAllocatedBytesForCurrentThread() - before) >> 20} MB, {(result is ReadResult.Rejected no ? no.Reason : "read")}");
        if (result is ReadResult.Done { Document: var document }) Assert.InRange(document.ToText().Length, 0, description + 20 * values);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1L << 30);
    }
}
