using Skan.Reading;
using Skan.Recognition;

namespace Skan;

public sealed partial record Document
{
    /// <summary>
    /// Puts text that another program read from the pictures of pages into the document, so that it can be searched, cut and quoted as any other. Meant for the pages that ask for it
    /// (<see cref="DocumentPage.NeedsOcr"/>), but any page will do. The answer is a new document; this one stays as it is.
    /// <para>What comes in is marked: <see cref="Block.IsRecognized"/>, <see cref="DocumentPage.IsRecognized"/>, <see cref="Word.IsRecognized"/>, <see cref="Chunk.IsRecognized"/> and <see cref="QuoteMatch.IsRecognized"/>. The pages no longer ask for OCR,
    /// even when nothing was found on them, and a <see cref="PageContent.Scan"/> becomes <see cref="PageContent.ScanWithText"/>.</para>
    /// <para>Text of the file wins over the same text on the picture: a word that stands where the page has a word of its own, such as that of a stamp, is not taken a second time. Only on pages whose text was
    /// recognised before (<see cref="PageContent.ScanWithText"/>, or an earlier call) or cannot be read (<see cref="PageContent.Unreadable"/>) the new text takes the place of the old one, and when the new words may not be
    /// the whole of a paragraph or of a table on that page, the old one stays there, with a warning. Of a page that has
    /// only <see cref="RecognizedPage.Text"/> nobody can tell what stands where, so a stamp may come twice.</para>
    /// </summary>
    /// <param name="pages">What was read, one for each page.</param>
    /// <param name="limits">How many characters and how much work it may take.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <exception cref="ArgumentException">
    /// The document has no such page, a page comes twice, the limits make no sense, or what was read goes over them. A word whose place makes no sense is no reason: it is left out, with a warning.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public Document WithRecognized(IEnumerable<RecognizedPage> pages, ReadLimits? limits = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        cancellationToken.ThrowIfCancellationRequested();
        limits = Checked(limits);
        var known = new HashSet<int>(Pages.Select(p => p.Number));
        var sorted = new SortedDictionary<int, RecognizedPage>();
        foreach (var page in pages) // ends at the first page that is not in the document or comes again, however many there are
        {
            ArgumentNullException.ThrowIfNull(page, nameof(pages));
            if (!known.Contains(page.Number)) throw new ArgumentException($"The document has no page {page.Number}, or it was not read.", nameof(pages));
            if (!sorted.TryAdd(page.Number, page)) throw new ArgumentException($"Page {page.Number} comes twice.", nameof(pages));
            if (!(double.IsFinite(page.Width) && double.IsFinite(page.Height) && page.Width >= 0 && page.Height >= 0 && page.Width > 0 == page.Height > 0))
                throw new ArgumentException($"The width and the height of page {page.Number} are both over 0, or both 0.", nameof(pages));
        }
        if (sorted.Count == 0) return this;
        var context = new ReadContext(ReadOptions.Default, limits, cancellationToken);
        try
        {
            return new Insertion(this, context).With(sorted.Values);
        }
        catch (ReadStopped stop)
        {
            throw new ArgumentException(stop.Message, nameof(pages));
        }
        // As for files: nothing should get here, and if it does, it is one kind of exception.
        catch (Exception e) when (!Readers.Strict && e is not (OperationCanceledException or OutOfMemoryException))
        {
            throw new ArgumentException($"The recognised text cannot be put in order ({e.GetType().Name}).", nameof(pages));
        }
    }
}
