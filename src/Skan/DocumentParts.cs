using Skan.Reading;

namespace Skan;

/// <summary>What the file says about itself. It may be wrong or missing.</summary>
public sealed record DocumentInfo
{
    /// <summary>Title.</summary>
    public string? Title { get; init; }
    /// <summary>Author.</summary>
    public string? Author { get; init; }
    /// <summary>Subject or description.</summary>
    public string? Subject { get; init; }
    /// <summary>Keywords, as one text.</summary>
    public string? Keywords { get; init; }
    /// <summary>Language, such as "pl-PL".</summary>
    public string? Language { get; init; }
    /// <summary>Program that made the file.</summary>
    public string? Producer { get; init; }
    /// <summary>When it was made.</summary>
    public DateTimeOffset? Created { get; init; }
    /// <summary>When it was last changed.</summary>
    public DateTimeOffset? Modified { get; init; }
}

/// <summary>The envelope of a mail.</summary>
public sealed record MailInfo
{
    /// <summary>Subject.</summary>
    public string? Subject { get; init; }
    /// <summary>Who sent it, such as "Anna Nowak &lt;anna@example.com&gt;". Anyone can write anything here.</summary>
    public string? From { get; init; }
    /// <summary>To whom.</summary>
    public string? To { get; init; }
    /// <summary>Who got a copy.</summary>
    public string? Cc { get; init; }
    /// <summary>When it was sent, by the clock of the sender.</summary>
    public DateTimeOffset? Date { get; init; }
}

/// <summary>What a page is made of.</summary>
public enum PageContent
{
    /// <summary>Text, perhaps with pictures.</summary>
    Text,
    /// <summary>A picture of a page, with nothing to read but perhaps a stamp or a footer added later. It takes OCR or a vision model.</summary>
    Scan,
    /// <summary>A picture of a page with recognised text laid under it. How good the text is depends on the program that recognised it.</summary>
    ScanWithText,
    /// <summary>Text whose letters cannot be told: the file draws them, but does not say what they mean. It takes OCR or a vision model.</summary>
    Unreadable,
    /// <summary>Nothing, or no more than a few lines.</summary>
    Empty,
    /// <summary>
    /// Only shapes, with hardly a letter: a plan, a chart, or a text whose letters were turned into outlines. What it says is not in the file as text; it takes a program that draws the
    /// page and a vision model.
    /// </summary>
    Drawing,
}

/// <summary>A page, a slide or a sheet.</summary>
/// <param name="Number">Its number, from 1.</param>
public sealed record DocumentPage(int Number)
{
    /// <summary>Name of the sheet, title of the slide, or the number printed on a page when it differs from <see cref="Number"/> ("iv").</summary>
    public string? Name { get; init; }

    /// <summary>Width in points, as people see it (after rotation); 0 when the format does not say.</summary>
    public double Width { get; init; }

    /// <summary>Height in points.</summary>
    public double Height { get; init; }

    /// <summary>What it is made of.</summary>
    public PageContent Content { get; init; }

    /// <summary>
    /// Whether the page must be looked at, by OCR or a vision model, because its text, or a part of it, is not in the file. <see cref="Document.WithRecognized"/> takes what was found there, and then it is false.
    /// </summary>
    public bool NeedsOcr => !IsRecognized && (Content is PageContent.Scan or PageContent.Unreadable or PageContent.Drawing || ScannedParts.Count > 0);

    /// <summary>
    /// Where pictures that look like scanned writing stand on a page that also has text, such as a scanned letter with a footer or a stamp added by a program. <see cref="Content"/> stays
    /// <see cref="PageContent.Text"/>, and <see cref="NeedsOcr"/> is true. Empty on all other pages, also on those that are a <see cref="PageContent.Scan"/> as a whole; once such a page was given text
    /// by <see cref="Document.WithRecognized"/>, it is all of the page.
    /// </summary>
    public IReadOnlyList<Bounds> ScannedParts { get; init => field = Listed<Bounds>.Of(value); } = Listed<Bounds>.Of([]);

    /// <summary>Whether text that was read from the picture of the page was put in by <see cref="Document.WithRecognized"/>. Its blocks say so one by one: <see cref="Block.IsRecognized"/>.</summary>
    public bool IsRecognized { get; init; }

    /// <summary>The words with their places, in reading order. Only in a PDF, and only with <see cref="ReadOptions.Words"/>.</summary>
    public IReadOnlyList<Word> Words { get; init => field = Listed<Word>.Of(value); } = Listed<Word>.Of([]);
}

/// <summary>A word on a page.</summary>
/// <param name="Text">The word, with the punctuation that touches it.</param>
/// <param name="Bounds">Where it is.</param>
public readonly record struct Word(string Text, Bounds Bounds)
{
    /// <summary>The word, with the punctuation that touches it.</summary>
    public string Text { get => field ?? ""; init => field = OrNothing(value); } = OrNothing(Text);

    // A word that nobody made, default(Word), is the same as one with an empty text.
    private static string OrNothing(string? text) => string.IsNullOrEmpty(text) ? null! : text;

    private readonly ushort _confidence; // in ten-thousandths and one more, so that a page of words stays small and 0 stands for none

    /// <summary>
    /// How sure the program that recognised the word on a picture is of it, from 0 to 1, kept to four places; null when it did not say, or the word comes from the file itself.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">It is not from 0 to 1. Some programs count to 100.</exception>
    public double? Confidence
    {
        get => _confidence == 0 ? null : (_confidence - 1) / 10_000.0;
        init
        {
            if (value is not (null or >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(value), "The confidence is from 0 to 1.");
            _confidence = value is { } sure ? (ushort)(Math.Round(sure * 10_000) + 1) : (ushort)0;
        }
    }

    /// <summary>Whether the word was put in by <see cref="Document.WithRecognized"/> and does not come from the file itself.</summary>
    public bool IsRecognized { get; init; }
}

/// <summary>Why a text cannot be seen.</summary>
public enum HiddenReason
{
    /// <summary>Drawn as invisible.</summary>
    Invisible,
    /// <summary>Of the colour of what is behind it.</summary>
    SameColour,
    /// <summary>Too small for anyone to read.</summary>
    TooSmall,
    /// <summary>Outside the page.</summary>
    OutsidePage,
    /// <summary>Marked as hidden in the document: hidden text, a hidden row, sheet, slide or element of a web page.</summary>
    Marked,
    /// <summary>Something was drawn over it, as when a name is blacked out but still there.</summary>
    Covered,
    /// <summary>Cut away: outside of the part of the page through which it is drawn.</summary>
    Clipped,
    /// <summary>Given by the file as the meaning of a drawing that shows far less.</summary>
    NotDrawn,
}

/// <summary>Text that is in the file but that a person looking at the document would not see.</summary>
/// <param name="Text">The text.</param>
/// <param name="Reason">Why it cannot be seen.</param>
public sealed record HiddenText(string Text, HiddenReason Reason)
{
    /// <summary>The page it is on, when the format has pages.</summary>
    public int? Page { get; init; }

    /// <summary>Where it is on the page.</summary>
    public Bounds? Bounds { get; init; }
}

/// <summary>What a <see cref="Warning"/> is about.</summary>
public enum WarningKind
{
    /// <summary>Pages with no text in them that need OCR or a vision model.</summary>
    NeedsOcr,
    /// <summary>Letters that the file draws without saying what they mean are missing from the text.</summary>
    UnreadableText,
    /// <summary>A part of the file is damaged and missing from the text.</summary>
    Damaged,
    /// <summary>A part was left out because it is of a kind Skan does not read, or lies too deep.</summary>
    LeftOut,
    /// <summary>There is text people would not see. It may be meant to steer a language model.</summary>
    HiddenText,
    /// <summary>The text is all there, but the file does not say where on its pages it stands, so there are no places.</summary>
    NoPlaces,
}

/// <summary>Something to know about the document that was read.</summary>
/// <param name="Kind">What it is about, for the program.</param>
/// <param name="Message">The same for the log and for a person. Holds nothing from the file. Of a document made by <see cref="Document.FromJson"/> it is what the JSON says.</param>
public sealed record Warning(WarningKind Kind, string Message)
{
    /// <summary>The page, when it is about one.</summary>
    public int? Page { get; init; }
}

/// <summary>A file inside a document.</summary>
/// <param name="Name">Its name without any folders; never empty. Do not save under it without checking: it comes from a stranger.</param>
/// <param name="Data">Its bytes; empty when it is a mail inside an Outlook mail, which is not kept as a file. <see cref="Read"/> works for both.</param>
public sealed record Attachment(string Name, ReadOnlyMemory<byte> Data)
{
    private readonly Bytes _data = new(Data, 0);

    // Names under which Factur-X, ZUGFeRD, XRechnung and Order-X keep the data of an invoice in its PDF.
    private static readonly string[] Invoices = ["factur-x.xml", "zugferd-invoice.xml", "xrechnung.xml", "order-x.xml"];

    /// <summary>Its bytes; empty when it is a mail inside an Outlook mail, which is not kept as a file, and when they were left out of the JSON that the document was made from.</summary>
    public ReadOnlyMemory<byte> Data { get => _data.Memory; init => _data = new(value, _data.Size); }

    /// <summary>How many bytes it has, also when <see cref="Data"/> was left out of the JSON that the document was made from.</summary>
    public long Size { get => _data.Size; init => _data = new(_data.Memory, value); }

    /// <summary>Type the file claims to have.</summary>
    public string? ContentType { get; init; }

    /// <summary>Description.</summary>
    public string? Description { get; init; }

    /// <summary>What it is to the document, in the words of PDF: "Alternative", "Source", "Data", "Supplement".</summary>
    public string? Relationship { get; init; }

    /// <summary>Whether it is shown inside the text of a mail rather than listed as an attachment.</summary>
    public bool IsInline { get; init; }

    /// <summary>Whether it holds the data of an electronic invoice (Factur-X, ZUGFeRD, XRechnung).</summary>
    public bool IsElectronicInvoice => Invoices.Contains(Name, StringComparer.OrdinalIgnoreCase);

    internal Document? Inner { get; init; }

    /// <summary>
    /// Reads the attachment as a document. Attachments may have attachments, so a program that follows them should stop at some depth: each call has the whole of <paramref name="limits"/> for itself.
    /// A mail inside an Outlook mail was read together with it, so of the options and the limits only <see cref="ReadLimits.Formats"/> matters there.
    /// </summary>
    /// <inheritdoc cref="Document.Read" path="/exception"/>
    public ReadResult Read(ReadOptions? options = null, ReadLimits? limits = null, CancellationToken cancellationToken = default)
    {
        if (Inner is null) return Document.Read(Data, (options ?? ReadOptions.Default) with { FileName = Name }, limits, cancellationToken);
        options?.Validate();
        limits?.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        return limits is null || limits.Formats.Contains(Inner.Format) ? new ReadResult.Done(Inner) : new ReadResult.Rejected(ReadRejection.FormatNotAllowed, $"{Inner.Format} files are not accepted here.");
    }

    /// <summary>Type and size, for the log. Holds nothing from the file.</summary>
    public override string ToString() => $"attachment, {Size} bytes";
}
