using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

/// <summary>Files whose XML is still XML, but says things that make no sense.</summary>
public class DamageTests
{
    private static readonly string[] Odd = ["-1", "0", "2147483647", "-2147483648", "99999999999999999999", "1e308", "NaN", "", "x", "A1:XFD1048576", "ZZZZZZZ9999999999", "0.5", "%", "../../../a", "true"];

    public static TheoryData<string> Kinds => ["docx", "xlsx", "pptx", "odt", "ods"];

    private static byte[] Sample(string kind) => kind switch
    {
        "docx" => Docx(P("head", "<w:pStyle w:val=\"Heading1\"/>") + P("item", "<w:numPr><w:ilvl w:val=\"1\"/><w:numId w:val=\"1\"/></w:numPr>")
            + "<w:tbl><w:tblGrid><w:gridCol w:w=\"100\"/><w:gridCol w:w=\"100\"/></w:tblGrid><w:tr><w:trPr><w:gridBefore w:val=\"1\"/></w:trPr><w:tc><w:tcPr><w:gridSpan w:val=\"2\"/><w:vMerge w:val=\"restart\"/></w:tcPr>" + P("cell") + "</w:tc></w:tr><w:tr><w:tc><w:tcPr><w:gridSpan w:val=\"2\"/><w:vMerge/></w:tcPr>" + P("") + "</w:tc></w:tr></w:tbl>"
            + P("small", run: "<w:sz w:val=\"20\"/><w:color w:val=\"FF0000\"/>"),
            ("word/numbering.xml", Element("w:numbering", "<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"1\"><w:start w:val=\"3\"/><w:numFmt w:val=\"lowerRoman\"/><w:lvlText w:val=\"%1.%2\"/></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/><w:lvlOverride w:ilvl=\"1\"><w:startOverride w:val=\"2\"/></w:lvlOverride></w:num>"))),
        "xlsx" => Xlsx(["<sheetViews><sheetView><pane ySplit=\"1\" state=\"frozen\"/></sheetView></sheetViews><cols><col min=\"3\" max=\"4\" hidden=\"1\"/></cols><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" s=\"1\"><v>45000.5</v></c></row><row r=\"2\"><c r=\"A2\" s=\"2\"><f t=\"shared\" ref=\"A2:B3\" si=\"0\">B1+1</f><v>5</v></c><c r=\"B2\"><f t=\"shared\" si=\"0\"/><v>6</v></c><c r=\"C2\" t=\"d\"><v>2024-05-05</v></c></row></sheetData><mergeCells><mergeCell ref=\"A1:B1\"/></mergeCells>"],
            ("xl/sharedStrings.xml", Strings("text")), ("xl/styles.xml", "<styleSheet><numFmts><numFmt numFmtId=\"170\" formatCode=\"#,##0.00\"/></numFmts><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"22\"/><xf numFmtId=\"170\"/></cellXfs></styleSheet>")),
        "pptx" => Pptx([Shape(A("title"), "<p:ph type=\"title\" idx=\"1\"/>", "<a:xfrm rot=\"60\"><a:off x=\"127000\" y=\"254000\"/><a:ext cx=\"1270000\" cy=\"127000\"/></a:xfrm>") + Shape(A("item", "<a:pPr lvl=\"2\"><a:buAutoNum type=\"arabicPeriod\" startAt=\"4\"/></a:pPr>"))
            + "<p:graphicFrame><a:graphic><a:graphicData><a:tbl><a:tr><a:tc gridSpan=\"2\" rowSpan=\"2\"><a:txBody>" + A("x") + "</a:txBody></a:tc><a:tc hMerge=\"1\"/></a:tr></a:tbl></a:graphicData></a:graphic></p:graphicFrame>"]),
        "ods" => Ods("<table:table-column table:number-columns-repeated=\"2\" table:visibility=\"collapse\"/><table:table-row table:number-rows-repeated=\"2\"><table:table-cell office:value-type=\"float\" office:value=\"1.5\" table:number-columns-spanned=\"2\" table:number-rows-spanned=\"1\" table:formula=\"of:=SUM([.A1:.B2])\"><text:p>1.5</text:p></table:table-cell>"
            + "<table:covered-table-cell table:number-columns-repeated=\"1\"/><table:table-cell office:value-type=\"date\" office:date-value=\"2024-05-05\"/><table:table-cell office:value-type=\"time\" office:time-value=\"PT12H30M\"/></table:table-row>"),
        _ => Odt("<text:h text:outline-level=\"2\">head<text:s text:c=\"3\"/></text:h><text:list text:style-name=\"L\"><text:list-item text:start-value=\"4\"><text:p>item</text:p></text:list-item></text:list><table:table><table:table-column table:number-columns-repeated=\"2\"/><table:table-row table:number-rows-repeated=\"2\"><table:table-cell table:number-columns-spanned=\"2\" table:number-rows-spanned=\"2\"><text:p>x</text:p></table:table-cell><table:covered-table-cell table:number-columns-repeated=\"1\"/></table:table-row></table:table>",
            "<text:list-style style:name=\"L\"><text:list-level-style-number text:level=\"1\" style:num-format=\"1\" text:display-levels=\"1\" text:start-value=\"2\"/></text:list-style>"),
    };

    [Theory, MemberData(nameof(Kinds))]
    public void Senseless_values_end_in_an_answer(string kind)
    {
        var parts = new List<(string Name, string Text)>();
        using (var zip = new ZipArchive(new MemoryStream(Sample(kind))))
            foreach (var part in zip.Entries)
            {
                using var reader = new StreamReader(part.Open());
                parts.Add((part.FullName, reader.ReadToEnd()));
            }
        Assert.NotEmpty(Read(Zip([.. parts])).Blocks);

        // Each value of each attribute, and each number in the text, is changed in turn into each odd one.
        for (var i = 0; i < parts.Count; i++)
            foreach (Match place in Regex.Matches(parts[i].Text, "(?<==\")[^\"<>:/]*(?=\")|(?<=>)[0-9.]+(?=<)"))
                foreach (var odd in Odd)
                {
                    var changed = parts.ToArray();
                    changed[i].Text = parts[i].Text[..place.Index] + odd + parts[i].Text[(place.Index + place.Length)..];
                    if (Document.Read(Zip(changed)) is ReadResult.Done { Document: var document }) _ = document.ToMarkdown();
                }
    }

    [Theory, MemberData(nameof(Kinds))]
    public void Changed_bytes_end_in_an_answer(string kind)
    {
        var file = Sample(kind);
        var random = new Random(11);
        for (var i = 0; i < 3_000; i++)
        {
            var broken = (byte[])file.Clone();
            for (var j = 0; j <= i % 6; j++) broken[random.Next(broken.Length)] = (byte)random.Next(256);
            _ = Document.Read(broken);
            _ = Document.Read(file.AsMemory(0, random.Next(file.Length)));
        }
    }
}
