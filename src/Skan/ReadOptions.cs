using System.Collections.Frozen;

namespace Skan;

/// <summary>What to read and how. The defaults suit a program that passes the text on to a language model.</summary>
public sealed record ReadOptions
{
    /// <summary>The defaults.</summary>
    public static ReadOptions Default { get; } = new();

    /// <summary>
    /// Name of the file, when known. Most formats are recognised by their contents; the name decides only between those that are plain text (CSV, HTML, Markdown).
    /// </summary>
    public string? FileName { get; init; }

    /// <summary>Password of an encrypted file: a PDF, a file of Word, Excel or PowerPoint, or an OpenDocument file. Files that open without one need nothing here, even when they are encrypted.</summary>
    public string? Password { get; init; }

    /// <summary>
    /// First page (slide, sheet) to read, counted from 1. When the document ends before it, no page is read and <see cref="Document.PageCount"/> still says how many there are:
    /// <see cref="int.MaxValue"/> is the cheapest way to count them.
    /// </summary>
    public int FirstPage { get; init; } = 1;

    /// <summary>Last page (slide, sheet) to read; null reads to the end.</summary>
    public int? LastPage { get; init; }

    /// <summary>For our own measurements, which compare with programs that do not tell hidden text from the rest.</summary>
    internal HiddenTextMode HiddenText { get; init; }

    /// <summary>Whether pictures come with their bytes. Without it a <see cref="Picture"/> only says where it is.</summary>
    public bool PictureData { get; init; }

    /// <summary>Whether <see cref="DocumentPage.Words"/> are kept. <c>Document.Locate</c> needs them; leaving them out saves memory.</summary>
    public bool Words { get; init; } = true;

    /// <summary>Encoding of a text file (CSV, HTML, a mail without a declaration), such as "windows-1250"; null recognises it.</summary>
    public string? Charset { get; init; }

    /// <summary>What was asked for, for the log. Holds neither the password nor the name of the file.</summary>
    public override string ToString() =>
        $"pages {FirstPage}-{LastPage}{(Password is null ? "" : ", with a password")}{(PictureData ? ", with pictures" : "")}{(Words ? "" : ", without words")}{(Charset is null ? "" : ", with a charset")}";

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(FirstPage);
        if (LastPage is { } last) ArgumentOutOfRangeException.ThrowIfLessThan(last, FirstPage, nameof(LastPage));
        if (!Enum.IsDefined(HiddenText)) throw new ArgumentOutOfRangeException(nameof(HiddenText));
    }

    internal bool Wants(int page) => page >= FirstPage && page <= (LastPage ?? int.MaxValue);
}

/// <summary>What happens to text that is in the file but cannot be seen: white on white, too small to read, outside the page, marked as hidden.</summary>
internal enum HiddenTextMode
{
    /// <summary>
    /// It is left out of <see cref="Document.Blocks"/> and listed in <see cref="Document.Hidden"/>. Instructions meant for a language model and not for people are usually
    /// written this way. Text recognised on a scan is not hidden, although it is invisible: the picture shows the same.
    /// </summary>
    Separate,

    /// <summary>It stays among the blocks, and is listed in <see cref="Document.Hidden"/> as well.</summary>
    Keep,
}

/// <summary>How much one document may cost. Going over a limit is a refusal (<see cref="ReadRejection.TooLarge"/>), never a text that was cut without a word.</summary>
public sealed record ReadLimits
{
    // Written out, so that a format added one day is not let in by programs that never heard of it.
    private static readonly FrozenSet<DocumentFormat> All =
    [
        DocumentFormat.Pdf, DocumentFormat.Docx, DocumentFormat.Xlsx, DocumentFormat.Xls, DocumentFormat.Pptx, DocumentFormat.Odt, DocumentFormat.Ods, DocumentFormat.Odp, DocumentFormat.Doc,
        DocumentFormat.Rtf, DocumentFormat.Epub,
        DocumentFormat.Html, DocumentFormat.Csv, DocumentFormat.Eml, DocumentFormat.Msg, DocumentFormat.Text, DocumentFormat.Xml, DocumentFormat.Signed, DocumentFormat.Xlsb, DocumentFormat.Ppt,
    ];

    /// <summary>The defaults: a file of 100 MB, 5,000 pages, 512 MB unpacked, 20 million characters, every format.</summary>
    public static ReadLimits Default { get; } = new();

    /// <summary>Largest accepted file.</summary>
    public int MaxBytes { get; init; } = 100 * 1024 * 1024;

    /// <summary>Most pages, slides or sheets that are read.</summary>
    public int MaxPages { get; init; } = 5_000;

    /// <summary>Most bytes that everything packed in the file may take when unpacked. This is what stops a "bomb": a small file
    /// that unpacks to gigabytes. They are never in memory together; one part alone may take a quarter of it, and what is packed several times over no more than
    /// packing once could give, or 16 MB.
    /// The objects a file is made of, which are kept while it is read, may take as much again.</summary>
    public long MaxUnpackedBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>Most characters of the text.</summary>
    public int MaxCharacters { get; init; } = 20_000_000;

    /// <summary>
    /// Most steps of work, such as an operator on a page, a glyph or a cell. A full page takes about 40,000, so the default is enough for
    /// some 6,000 of them; give more for longer documents that you trust. Counted and not timed, so the same file always ends the same way.
    /// </summary>
    public long MaxWork { get; init; } = 250_000_000;

    /// <summary>Accepted formats.</summary>
    public IReadOnlySet<DocumentFormat> Formats { get; init; } = All;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxBytes, Array.MaxLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxPages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxUnpackedBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxCharacters);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxWork);
        ArgumentNullException.ThrowIfNull(Formats);
    }
}
