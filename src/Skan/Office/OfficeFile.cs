using Skan.Reading;

namespace Skan.Office;

/// <summary>Tells the files of Word, Excel and PowerPoint apart by their main part. Names alone mislead: a presentation may carry workbooks, and a part may have any name.</summary>
internal static class OfficeFile
{
    /// <param name="data">The file.</param>
    /// <param name="context">What the reading may cost.</param>
    /// <param name="likely">What the file seemed to be, which counts when the file does not say.</param>
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context, DocumentFormat likely)
    {
        var package = Package.Open(data, context);
        var usual = likely switch { DocumentFormat.Docx => "word/document.xml", DocumentFormat.Xlsx => "xl/workbook.xml", DocumentFormat.Xlsb => "xl/workbook.bin", _ => "ppt/presentation.xml" };
        var main = package.MainPart(usual);
        var root = "";
        if (XlsxReader.IsBinaryBook(package.Start(main))) root = "workbook.bin";
        else using (var xml = package.Xml(main)) if (xml is not null && xml.Root()) root = xml.Name;
        // The names of the parts may have promised another format than the main part turns out to be.
        var format = root switch { "document" => DocumentFormat.Docx, "workbook" => DocumentFormat.Xlsx, "workbook.bin" => DocumentFormat.Xlsb, "presentation" => DocumentFormat.Pptx, _ => likely };
        if (!context.Limits.Formats.Contains(format)) throw new ReadStopped(ReadRejection.FormatNotAllowed, $"{format} files are not accepted here.");
        return root switch
        {
            "document" => DocxReader.Read(package, main, context),
            "workbook" or "workbook.bin" => XlsxReader.Read(package, main, context),
            "presentation" => PptxReader.Read(package, main, context),
            _ => throw ReadStopped.Damaged("The main part of the file is missing or damaged."),
        };
    }
}
