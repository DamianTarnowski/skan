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
            if (relative is not null) return new ReadResult.Rejected(ReadRejection.Unsupported, relative);
            if (found is not { } format) return new ReadResult.Rejected(ReadRejection.UnknownFormat, "Not a document Skan can read.");
            if (!limits.Formats.Contains(format)) return new ReadResult.Rejected(ReadRejection.FormatNotAllowed, $"{format} files are not accepted here.");
            var document = Read(format, data, context);
            return new ReadResult.Done(document with { Warnings = context.Warnings, Hidden = context.Hidden });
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

    private static Document Read(DocumentFormat format, ReadOnlyMemory<byte> data, ReadContext context) => format switch
    {
        DocumentFormat.Pdf => PdfReader.Read(data, context),
        DocumentFormat.Docx => DocxReader.Read(data, context),
        DocumentFormat.Xlsx => XlsxReader.Read(data, context),
        DocumentFormat.Pptx => PptxReader.Read(data, context),
        DocumentFormat.Odt => OdtReader.Read(data, context),
        DocumentFormat.Doc => DocReader.Read(data, context),
        DocumentFormat.Html => HtmlReader.Read(data, context),
        DocumentFormat.Csv => CsvReader.Read(data, context),
        DocumentFormat.Eml => EmlReader.Read(data, context),
        DocumentFormat.Msg => MsgReader.Read(data, context),
        _ => TextReader.Read(data, context),
    };
}
