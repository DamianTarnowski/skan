namespace Skan;

/// <summary>Formats that can be read.</summary>
public enum DocumentFormat
{
    /// <summary>PDF.</summary>
    Pdf,
    /// <summary>Word (.docx, .docm, .dotx).</summary>
    Docx,
    /// <summary>Excel (.xlsx, .xlsm, .xltx).</summary>
    Xlsx,
    /// <summary>Excel 5 to 2003 (.xls).</summary>
    Xls,
    /// <summary>PowerPoint (.pptx, .pptm, .ppsx). The older .ppt is <see cref="Ppt"/>.</summary>
    Pptx,
    /// <summary>OpenDocument text (.odt).</summary>
    Odt,
    /// <summary>OpenDocument spreadsheet (.ods).</summary>
    Ods,
    /// <summary>OpenDocument presentation (.odp).</summary>
    Odp,
    /// <summary>Word 97–2003 (.doc).</summary>
    Doc,
    /// <summary>Rich Text Format (.rtf).</summary>
    Rtf,
    /// <summary>An electronic book (.epub).</summary>
    Epub,
    /// <summary>A web page.</summary>
    Html,
    /// <summary>Values separated by commas, semicolons or tabs.</summary>
    Csv,
    /// <summary>A mail as it was sent (.eml).</summary>
    Eml,
    /// <summary>A mail saved by Outlook (.msg).</summary>
    Msg,
    /// <summary>Plain text and Markdown.</summary>
    Text,
    /// <summary>XML of any kind, such as an electronic invoice.</summary>
    Xml,
    /// <summary>
    /// Files packed together with their electronic signatures (.p7m, .p7s, .asice, .asics, .sce). It has no text of its own: the files are <see cref="Document.Attachments"/>, and what the signatures claim is
    /// in <see cref="Document.Signatures"/>.
    /// </summary>
    Signed,
    /// <summary>A binary workbook of Excel (.xlsb).</summary>
    Xlsb,
    /// <summary>A presentation of PowerPoint 97–2003 (.ppt).</summary>
    Ppt,
}

/// <summary>Why a file was turned away.</summary>
public enum ReadRejection
{
    /// <summary>No bytes.</summary>
    Empty,
    /// <summary>More bytes than <see cref="ReadLimits.MaxBytes"/>.</summary>
    TooManyBytes,
    /// <summary>Not one of the formats Skan knows.</summary>
    UnknownFormat,
    /// <summary>A known format that <see cref="ReadLimits.Formats"/> leaves out.</summary>
    FormatNotAllowed,
    /// <summary>A known relative of a format Skan reads, such as Word 95 or PowerPoint 95. The message says what to save it as.</summary>
    Unsupported,
    /// <summary>Encrypted, and the password is missing or wrong.</summary>
    Password,
    /// <summary>One of the <see cref="ReadLimits"/> was reached; the message says which.</summary>
    TooLarge,
    /// <summary>The right signature, but the contents cannot be read.</summary>
    Damaged,
    /// <summary>A page was chosen that the document does not have.</summary>
    NoSuchPage,
}

/// <summary>
/// The document that was read, <see cref="Done"/>, or the reason there is none, <see cref="Rejected"/>. There is no third kind. A bad file is an ordinary outcome here, not an exception.
/// </summary>
public abstract class ReadResult
{
    private ReadResult() { }

    /// <summary>The document was read. What could not be read in it is in <see cref="Document.Warnings"/>.</summary>
    public sealed class Done : ReadResult
    {
        internal Done(Document document) => Document = document;

        /// <summary>What was read.</summary>
        public Document Document { get; }

        /// <summary>Format and size, for the log.</summary>
        public override string ToString() => Document.ToString();
    }

    /// <summary>The file was turned away.</summary>
    public sealed class Rejected : ReadResult
    {
        internal Rejected(ReadRejection reason, string message) => (Reason, Message) = (reason, message);

        /// <summary>Why, for the program.</summary>
        public ReadRejection Reason { get; }

        /// <summary>Why, for the log and for a person. Holds nothing from the file.</summary>
        public string Message { get; }

        /// <summary>The reason and the message, for the log.</summary>
        public override string ToString() => $"{Reason}: {Message}";
    }
}
