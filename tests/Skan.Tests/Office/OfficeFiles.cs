using System.IO.Compression;
using System.Text;

namespace Skan.Tests.Office;

/// <summary>Builds small Office files for the tests.</summary>
internal static class OfficeFiles
{
    // Here a mistake in a reader must show, and not turn into a refusal.
    static OfficeFiles() => Skan.Reading.Readers.Strict = true;

    private const string Head = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""";
    public const string Types = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string Names = $"xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" "
        + "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" "
        + "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"";

    public static byte[] Zip(params (string Name, string Text)[] parts)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (name, text) in parts)
            {
                using var part = zip.CreateEntry(name, name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Fastest).Open();
                part.Write(Encoding.UTF8.GetBytes(text));
            }
        return stream.ToArray();
    }

    public static string Element(string name, string inner, string attributes = "") => $"{Head}<{name} {Names} {attributes}>{inner}</{name}>";

    /// <summary>Relations as lines of "id type target"; those to the web are external.</summary>
    public static string Relations(params string[] lines) => Head + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + string.Concat(lines.Select(l => l.Split(' ')).Select(l =>
        $"<Relationship Id=\"{l[0]}\" Type=\"{Types}{l[1]}\" Target=\"{l[2]}\"{(l[2].Contains(':') ? " TargetMode=\"External\"" : "")}/>")) + "</Relationships>";

    public static byte[] Docx(string body, params (string Name, string Text)[] more) =>
        Zip([("_rels/.rels", Relations("r1 officeDocument word/document.xml")), ("word/document.xml", Element("w:document", "<w:body>" + body + "</w:body>")), .. more]);

    public static string P(string text, string properties = "", string run = "") =>
        $"<w:p>{(properties.Length > 0 ? $"<w:pPr>{properties}</w:pPr>" : "")}<w:r>{(run.Length > 0 ? $"<w:rPr>{run}</w:rPr>" : "")}<w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";

    /// <summary>A workbook of one or more sheets, each given by what stands in its worksheet element.</summary>
    public static byte[] Xlsx(string[] sheets, params (string Name, string Text)[] more) => Zip([
        ("_rels/.rels", Relations("r1 officeDocument xl/workbook.xml")),
        ("xl/workbook.xml", Workbook([.. sheets.Select((_, i) => $"<sheet name=\"Sheet{i + 1}\" sheetId=\"{i + 1}\" r:id=\"s{i + 1}\"/>")])),
        ("xl/_rels/workbook.xml.rels", Relations([.. sheets.Select((_, i) => $"s{i + 1} worksheet worksheets/sheet{i + 1}.xml"), "st styles styles.xml", "ss sharedStrings sharedStrings.xml"])),
        .. sheets.Select((s, i) => ($"xl/worksheets/sheet{i + 1}.xml", Sheet(s))), .. more]);

    public static string Workbook(params string[] sheets) => $"{Head}<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" {Names}><sheets>{string.Concat(sheets)}</sheets></workbook>";

    public static string Sheet(string inner) => $"{Head}<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" {Names}>{inner}</worksheet>";

    public static string Strings(params string[] items) => $"{Head}<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">{string.Concat(items.Select(i => i.StartsWith('<') ? $"<si>{i}</si>" : $"<si><t>{i}</t></si>"))}</sst>";

    /// <summary>A sheet of texts and numbers written at their addresses.</summary>
    public static string Cells(params (string Address, object Value)[] cells) => "<sheetData>" + string.Concat(cells.GroupBy(c => int.Parse(c.Address.TrimStart([.. "ABCDEFGHIJKLMNOPQRSTUVWXYZ"]))).Select(row =>
        $"<row r=\"{row.Key}\">" + string.Concat(row.Select(c => c.Value is string text ? $"<c r=\"{c.Address}\" t=\"str\"><v>{text}</v></c>" : FormattableString.Invariant($"<c r=\"{c.Address}\"><v>{c.Value}</v></c>"))) + "</row>")) + "</sheetData>";

    /// <summary>A presentation of slides, each given by its shapes.</summary>
    public static byte[] Pptx(string[] slides, params (string Name, string Text)[] more) => Zip([
        ("_rels/.rels", Relations("r1 officeDocument ppt/presentation.xml")),
        ("ppt/presentation.xml", Element("p:presentation", "<p:sldIdLst>" + string.Concat(slides.Select((_, i) => $"<p:sldId id=\"{256 + i}\" r:id=\"s{i + 1}\"/>")) + "</p:sldIdLst><p:sldSz cx=\"9144000\" cy=\"6858000\"/>")),
        ("ppt/_rels/presentation.xml.rels", Relations([.. slides.Select((_, i) => $"s{i + 1} slide slides/slide{i + 1}.xml")])),
        .. slides.Select((s, i) => ($"ppt/slides/slide{i + 1}.xml", s.StartsWith("<?") ? s : Slide(s))), .. more]);

    public static string Slide(string shapes, string attributes = "") => Element("p:sld", $"<p:cSld><p:spTree>{shapes}</p:spTree></p:cSld>", attributes);

    public static string Shape(string paragraphs, string placeholder = "", string properties = "") =>
        $"<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"x\"/><p:cNvSpPr/><p:nvPr>{placeholder}</p:nvPr></p:nvSpPr><p:spPr>{properties}</p:spPr><p:txBody><a:bodyPr/>{paragraphs}</p:txBody></p:sp>";

    public static string A(string text, string properties = "", string run = "") => $"<a:p>{properties}<a:r><a:rPr>{run}</a:rPr><a:t>{text}</a:t></a:r></a:p>";

    public static byte[] Odt(string body, string styles = "", params (string Name, string Text)[] more) => Open("text", body, styles, more);

    /// <summary>A spreadsheet of OpenDocument with one table, given by its rows and columns.</summary>
    public static byte[] Ods(string rows, string styles = "", params (string Name, string Text)[] more) => Open("spreadsheet", $"<table:table table:name=\"Data\">{rows}</table:table>", styles, more);

    /// <summary>A document of OpenDocument: a text, a spreadsheet or a presentation.</summary>
    public static byte[] Open(string kind, string body, string styles = "", params (string Name, string Text)[] more)
    {
        const string names = "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" "
            + "xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" "
            + "xmlns:presentation=\"urn:oasis:names:tc:opendocument:xmlns:presentation:1.0\" xmlns:config=\"urn:oasis:names:tc:opendocument:xmlns:config:1.0\" "
            + "xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"";
        return Zip([("mimetype", "application/vnd.oasis.opendocument." + kind),
            ("content.xml", $"{Head}<office:document-content {names}><office:automatic-styles>{styles}</office:automatic-styles><office:body><office:{kind}>{body}</office:{kind}></office:body></office:document-content>"),
            .. more.Select(m => (m.Name, m.Text.Replace("NAMES", names)))]);
    }

    public static Document Read(byte[] file, ReadOptions? options = null)
    {
        var result = Document.Read(file, options);
        return Assert.IsType<ReadResult.Done>(result, exactMatch: false).Document;
    }

    public static ReadResult.Rejected Refused(byte[] file) => Assert.IsType<ReadResult.Rejected>(Document.Read(file));
}
