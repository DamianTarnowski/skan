using Skan.Crypt;
using Skan.Envelopes;
using Skan.Mail;
using Skan.Office;
using Skan.Pdf;
using Skan.Web;
using TextReader = Skan.Web.TextReader;

namespace Skan.Reading;

/// <summary>Picks the reader for a file and turns whatever happens into an answer.</summary>
internal static class Readers
{
    /// <summary>Tests set this, so that a mistake in a reader shows up instead of passing for a damaged file.</summary>
    internal static bool Strict { get; set; }

    public static ReadResult.Rejected TooManyBytes(ReadLimits limits) => new(ReadRejection.TooManyBytes, $"The file is over {limits.MaxBytes} bytes.");

    public static ReadResult Read(ReadOnlyMemory<byte> data, ReadOptions options, ReadLimits limits, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (data.IsEmpty) return new ReadResult.Rejected(ReadRejection.Empty, "The file is empty.");
        if (data.Length > limits.MaxBytes) return TooManyBytes(limits);
        var context = new ReadContext(options, limits, cancellation);
        try
        {
            var (found, relative) = Formats.Detect(data, options.FileName);
            if (relative == Formats.Encrypted)
            {
                data = OfficeCrypt.Package(data, context);
                if (data.IsEmpty) return new ReadResult.Rejected(ReadRejection.Empty, "The file is empty.");
                (found, relative) = Formats.Detect(data, null);
                if (relative == Formats.Encrypted) relative = "The file is encrypted twice.";
                context.WasEncrypted = true;
            }
            if (relative is not null) return new ReadResult.Rejected(ReadRejection.Unsupported, relative);
            if (found is not { } format) return new ReadResult.Rejected(ReadRejection.UnknownFormat, "Not a document Skan can read.");
            if (!limits.Formats.Contains(format)) return new ReadResult.Rejected(ReadRejection.FormatNotAllowed, $"{format} files are not accepted here.");
            var document = Read(format, data, context);
            if (!limits.Formats.Contains(document.Format)) return new ReadResult.Rejected(ReadRejection.FormatNotAllowed, $"{document.Format} files are not accepted here."); // the name of a file may say another than what is in it
            return new ReadResult.Done(document with { Warnings = context.Warnings, Hidden = context.Hidden, IsEncrypted = document.IsEncrypted || context.WasEncrypted });
        }
        catch (ReadStopped stop)
        {
            return new ReadResult.Rejected(stop.Reason, stop.Message);
        }
        // The readers check what they read, so nothing should get here. If something does, one bad file still must not bring a server down.
        catch (Exception e) when (!Strict && e is not (OperationCanceledException or OutOfMemoryException))
        {
            return new ReadResult.Rejected(ReadRejection.Damaged, $"The document cannot be read ({e.GetType().Name}).");
        }
    }

    public static PagesResult Take(ReadOnlyMemory<byte> pdf, int[] pages, ReadOptions options, ReadLimits limits, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (pdf.IsEmpty) return new PagesResult.Rejected(ReadRejection.Empty, "The file is empty.");
        if (pdf.Length > limits.MaxBytes) return new PagesResult.Rejected(ReadRejection.TooManyBytes, $"The file is over {limits.MaxBytes} bytes.");
        var context = new ReadContext(options, limits, cancellation);
        try
        {
            if (!limits.Formats.Contains(DocumentFormat.Pdf)) return new PagesResult.Rejected(ReadRejection.FormatNotAllowed, "Pdf files are not accepted here.");
            if (Formats.Detect(pdf, null).Format != DocumentFormat.Pdf) return new PagesResult.Rejected(ReadRejection.UnknownFormat, "Pages can only be taken out of a PDF.");
            if (pages.Length > limits.MaxPages) return new PagesResult.Rejected(ReadRejection.TooLarge, $"More pages were chosen than the limit of {limits.MaxPages}.");
            var file = new PdfFile(pdf, context);
            var all = file.Pages();
            if (all.Count == 0) return new PagesResult.Rejected(ReadRejection.Damaged, "The PDF has no pages that can be read.");
            if (pages.Max() > all.Count) return new PagesResult.Rejected(ReadRejection.NoSuchPage, $"The PDF has {all.Count} pages, and a page after the last one was chosen.");
            return new PagesResult.Done(new PageTaker(file, context).Take(all, pages));
        }
        catch (ReadStopped stop)
        {
            return new PagesResult.Rejected(stop.Reason, stop.Message);
        }
        catch (Exception e) when (!Strict && e is not (OperationCanceledException or OutOfMemoryException))
        {
            return new PagesResult.Rejected(ReadRejection.Damaged, $"The document cannot be read ({e.GetType().Name}).");
        }
    }

    private static Document Read(DocumentFormat format, ReadOnlyMemory<byte> data, ReadContext context) => format switch
    {
        DocumentFormat.Pdf => PdfReader.Read(data, context),
        DocumentFormat.Docx => DocxReader.Read(data, context),
        DocumentFormat.Xlsx => XlsxReader.Read(data, context),
        DocumentFormat.Xlsb => OfficeFile.Read(data, context, DocumentFormat.Xlsb),
        DocumentFormat.Xls => XlsReader.Read(data, context),
        DocumentFormat.Pptx => PptxReader.Read(data, context),
        DocumentFormat.Ppt => PptReader.Read(data, context),
        DocumentFormat.Odt or DocumentFormat.Ods or DocumentFormat.Odp => OdtReader.Read(data, context),
        DocumentFormat.Doc => DocReader.Read(data, context),
        DocumentFormat.Rtf => RtfReader.Read(data, context),
        DocumentFormat.Epub => EpubReader.Read(data, context),
        DocumentFormat.Html => HtmlReader.Read(data, context),
        DocumentFormat.Csv => CsvReader.Read(Formats.WithoutEnd(data), context),
        DocumentFormat.Eml => EmlReader.Read(data, context),
        DocumentFormat.Msg => MsgReader.Read(data, context),
        DocumentFormat.Xml => XmlFileReader.Read(data, context),
        DocumentFormat.Signed => SignedReader.Read(data, context),
        _ => TextReader.Read(Formats.WithoutEnd(data), context),
    };
}
