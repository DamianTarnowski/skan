using Skan.Reading;

namespace Skan;

/// <summary>What an OCR program or a vision model read on a page, to be put into the document by <see cref="Document.WithRecognized"/>.</summary>
/// <param name="Number">The page, from 1, as in <see cref="DocumentPage.Number"/>. A PDF made by <see cref="PdfPages.Take"/> counts its own pages: the first one is the first that was chosen.</param>
public sealed record RecognizedPage(int Number)
{
    /// <summary>
    /// The words with their places, in any order. Out of them come lines, columns, headings, lists and tables, as out of the words of a PDF. A text of several words, such as a whole line, is divided,
    /// and its place with it, but then tables come out worse.
    /// </summary>
    public IReadOnlyList<Word> Words { get; init => field = Listed<Word>.Of(value); } = Listed<Word>.Of([]);

    /// <summary>
    /// The text, when nobody knows where its words stand. An empty line parts two paragraphs, and other line ends are only those of the print. It is not looked at when there are <see cref="Words"/>.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>
    /// Lines that are drawn on the page, when they are known: those that lie are wider than high. They show where the cells of a table are. Given in the same units as the words.
    /// </summary>
    public IReadOnlyList<Bounds> Lines { get; init => field = Listed<Bounds>.Of(value); } = Listed<Bounds>.Of([]);

    /// <summary>
    /// How wide the page is in the units of <see cref="Words"/> and <see cref="Lines"/>, for example in pixels of the picture that was recognised; 0 when they are in points already, as everything in a document
    /// is. Whatever it is, places count from the upper left corner of the page as people see it.
    /// </summary>
    public double Width { get; init; }

    /// <summary>How high it is in these units.</summary>
    public double Height { get; init; }
}
