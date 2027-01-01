using Skan.Pdf;
using Skan.Reading;

namespace Skan;

/// <summary>
/// Takes pages out of a PDF into a new, smaller one. Together with <see cref="DocumentPage.NeedsOcr"/> it sends only the pages that have no text to a vision model or an OCR program, and not the whole file.
/// </summary>
public static class PdfPages
{
    /// <summary>
    /// Makes a PDF of the chosen pages, in the order given. They look the same as before; what does not belong to their look stays behind: attachments, scripts, the outline, the tags and the password.
    /// </summary>
    /// <param name="pdf">The file.</param>
    /// <param name="pages">Numbers of the pages, from 1. A page may come more than once.</param>
    /// <param name="password">The password, when the file needs one.</param>
    /// <param name="limits">What the work may cost.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <exception cref="ArgumentException">There are no numbers, one of them is below 1, or the limits make no sense. A bad file never throws.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static PagesResult Take(ReadOnlyMemory<byte> pdf, IEnumerable<int> pages, string? password = null, ReadLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        limits ??= ReadLimits.Default;
        limits.Validate();
        int[] numbers = [.. pages.Take(Math.Min(limits.MaxPages, Array.MaxLength - 1) + 1)];
        if (numbers.Length == 0) throw new ArgumentException("No pages were chosen.", nameof(pages));
        if (numbers.Min() < 1) throw new ArgumentOutOfRangeException(nameof(pages), "Pages are counted from 1.");
        return Readers.Take(pdf, numbers, new() { Password = password }, limits, cancellationToken);
    }
}

/// <summary>The new PDF, <see cref="Done"/>, or the reason there is none, <see cref="Rejected"/>. There is no third kind.</summary>
public abstract class PagesResult
{
    private PagesResult() { }

    /// <summary>The pages were taken out.</summary>
    public sealed class Done : PagesResult
    {
        internal Done(ReadOnlyMemory<byte> data) => Data = data;

        /// <summary>The new PDF.</summary>
        public ReadOnlyMemory<byte> Data { get; }

        /// <summary>Size, for the log.</summary>
        public override string ToString() => $"PDF, {Data.Length} bytes";
    }

    /// <summary>The file was turned away.</summary>
    public sealed class Rejected : PagesResult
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
