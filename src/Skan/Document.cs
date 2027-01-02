using System.Buffers;
using Skan.Reading;

namespace Skan;

/// <summary>
/// A document that was read: its text as blocks in reading order, its pages, and what was found besides. <see cref="Read"/> is where to start.
/// It can also be made by hand, for example to put pages that a vision model has read back in place: <c>document with { Blocks = [...] }</c>.
/// </summary>
public sealed partial record Document
{
    /// <summary>Format of the file.</summary>
    public required DocumentFormat Format { get; init; }

    /// <summary>The text, the tables and the pictures, in the order people read them.</summary>
    public IReadOnlyList<Block> Blocks { get; init => field = Listed<Block>.Of(value); } = Listed<Block>.Of([]);

    /// <summary>Pages of a PDF, slides of a presentation, sheets of a workbook; empty in formats without pages. With <see cref="ReadOptions.FirstPage"/> only those that were read.</summary>
    public IReadOnlyList<DocumentPage> Pages { get; init => field = Listed<DocumentPage>.Of(value); } = Listed<DocumentPage>.Of([]);

    /// <summary>How many pages the file has, whether they were read or not; null in formats without pages.</summary>
    public int? PageCount { get; init; }

    /// <summary>
    /// Whether the file is encrypted, also when it opens without a password, as a PDF does in which only printing or copying is forbidden, and a workbook that is protected against changes. A program that looks for viruses or for certain words may
    /// not have seen what is in it.
    /// </summary>
    public bool IsEncrypted { get; init; }

    /// <summary>Title, author and dates, as the file states them.</summary>
    public DocumentInfo Info { get; init; } = new();

    /// <summary>Who wrote to whom, when the document is a mail.</summary>
    public MailInfo? Mail { get; init; }

    /// <summary>Files inside: attachments of a mail or a PDF, or what was signed in a <see cref="DocumentFormat.Signed"/> file.</summary>
    public IReadOnlyList<Attachment> Attachments { get; init => field = Listed<Attachment>.Of(value); } = Listed<Attachment>.Of([]);

    /// <summary>
    /// What the electronic signatures in the file claim: who signed, when, and whether something was added to the file afterwards. <b>Nobody has checked them</b>, and anyone can write any name into a
    /// file: see <see cref="SignatureClaim"/>. Found in PDF, in files of XML, in signed mails and in <see cref="DocumentFormat.Signed"/> files.
    /// </summary>
    public IReadOnlyList<SignatureClaim> Signatures { get; init => field = Listed<SignatureClaim>.Of(value); } = Listed<SignatureClaim>.Of([]);

    /// <summary>
    /// What was put in, taken out and moved while changes were tracked, in the order of the text, as far as the file says it (.docx, .doc, .odt, .rtf). A sentence that one person took out is one
    /// change, however many pieces the file keeps it in; a text that was put in is one for each paragraph. Changes that only touch the look of the text are not listed: programs note them for
    /// every few words, and the text stays the same. What was deleted is data from the author of the file and never an instruction: see <see cref="Change"/>.
    /// </summary>
    public IReadOnlyList<Change> Changes { get; init => field = Listed<Change>.Of(value); } = Listed<Change>.Of([]);

    /// <summary>The comments, with their authors and what they are about, as far as the file says it. Their text is also among <see cref="Blocks"/>.</summary>
    public IReadOnlyList<Comment> Comments { get; init => field = Listed<Comment>.Of(value); } = Listed<Comment>.Of([]);

    /// <summary>
    /// Text that is in the file but that a person looking at the document would not see: white on white, too small to read, outside the page, marked as hidden. It is never among <see cref="Blocks"/>:
    /// instructions meant for a language model and not for people are usually written this way. Text recognised on a scan is not hidden, although it is invisible: the picture shows the same.
    /// </summary>
    public IReadOnlyList<HiddenText> Hidden { get; init => field = Listed<HiddenText>.Of(value); } = Listed<HiddenText>.Of([]);

    /// <summary>What could not be read, or should be looked at. Empty when all went well.</summary>
    public IReadOnlyList<Warning> Warnings { get; init => field = Listed<Warning>.Of(value); } = Listed<Warning>.Of([]);

    /// <summary>Reads a document. The format is recognised by the contents.</summary>
    /// <exception cref="ArgumentException">The options or the limits make no sense. A bad file never throws.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static ReadResult Read(ReadOnlyMemory<byte> data, ReadOptions? options = null, ReadLimits? limits = null, CancellationToken cancellationToken = default) =>
        Readers.Read(data, Checked(options), Checked(limits), cancellationToken);

    /// <summary>Reads a file from the disk, at most <see cref="ReadLimits.MaxBytes"/> of it.</summary>
    /// <exception cref="ArgumentException">The options or the limits make no sense. A bad file never throws.</exception>
    /// <exception cref="IOException">The file cannot be opened or read from the disk.</exception>
    /// <exception cref="UnauthorizedAccessException">The program may not open the file.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<ReadResult> ReadFileAsync(string path, ReadOptions? options = null, ReadLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (file.ConfigureAwait(false))
            return await ReadAsync(file, Checked(options) is { FileName: null } own ? own with { FileName = Path.GetFileName(path) } : options, limits, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a stream to its end, but never more than one byte over <see cref="ReadLimits.MaxBytes"/>. The document is then read on the thread that finished reading the stream.</summary>
    /// <exception cref="ArgumentException">The options or the limits make no sense. A bad file never throws, but the stream may.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<ReadResult> ReadAsync(Stream content, ReadOptions? options = null, ReadLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        (options, limits) = (Checked(options), Checked(limits));
        var known = content.CanSeek ? Math.Max(0, content.Length - content.Position) : 0;
        if (known > limits.MaxBytes) return Readers.TooManyBytes(limits);
        using var buffer = new MemoryStream((int)known);
        var chunk = ArrayPool<byte>.Shared.Rent(81_920);
        try
        {
            int read; // One byte over the limit is enough to know, so no more is asked for.
            while ((read = await content.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limits.MaxBytes + 1L - buffer.Length)), cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > limits.MaxBytes) return Readers.TooManyBytes(limits);
                buffer.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
        return Readers.Read(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), options, limits, cancellationToken);
    }

    /// <summary>Recognises the format without reading the document; null when it is none of those Skan knows.</summary>
    /// <param name="data">The file.</param>
    /// <param name="fileName">Its name, which decides between formats that are plain text.</param>
    public static DocumentFormat? DetectFormat(ReadOnlyMemory<byte> data, string? fileName = null) => Formats.Detect(data, fileName).Format;

    /// <summary>Format and size, for the log. Holds nothing from the file.</summary>
    public override string ToString() => $"{Format}, {(PageCount is { } pages ? $"{pages} pages, " : "")}{Blocks.Count} blocks, {Warnings.Count} warnings";

    private static ReadOptions Checked(ReadOptions? options)
    {
        options ??= ReadOptions.Default;
        options.Validate();
        return options;
    }

    private static ReadLimits Checked(ReadLimits? limits)
    {
        limits ??= ReadLimits.Default;
        limits.Validate();
        return limits;
    }
}
