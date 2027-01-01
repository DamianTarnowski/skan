using System.Collections;
using Skan.Reading;

namespace Skan;

/// <summary>How a quotation agrees with the document. The smaller, the better.</summary>
public enum QuoteMatchKind
{
    /// <summary>The same characters in the same order as <see cref="Document.ToText"/> gives them. Only the kind and the amount of white space may differ, since in a PDF it is not even written down.</summary>
    Exact,

    /// <summary>
    /// The same text written differently: other quotation marks or dashes, a word divided at the end of a line, ﬁ and fi, ² and 2, an accent apart from its letter,
    /// a space before a punctuation mark, marks of Markdown. Every word and every number is the same.
    /// </summary>
    Normalized,

    /// <summary>As <see cref="Normalized"/>, but some letters are large in one and small in the other. Only with <see cref="LocateOptions.IgnoreCase"/>.</summary>
    IgnoringCase,

    /// <summary>
    /// Only from <see cref="Document.LocateNumber"/> and <see cref="Document.LocateDate"/>: what stands here may say the value that was asked for and may say another, as "1,234" or
    /// "03/04/2026" do where nothing in the document tells how they are meant. Not a confirmation, but a place to show to a person.
    /// </summary>
    Uncertain,
}

/// <summary>How <see cref="Document.Locate"/> searches.</summary>
public sealed record LocateOptions
{
    /// <summary>The defaults.</summary>
    public static LocateOptions Default { get; } = new();

    /// <summary>Whether to give also places where only the size of letters differs. They are marked as <see cref="QuoteMatchKind.IgnoringCase"/>.</summary>
    public bool IgnoreCase { get; init; }

    /// <summary>
    /// Whether the quotation may start or end inside a word or a number. Without it "art. 10" is not found in "art. 109", nor "5 EUR" in "2,5 EUR", because a document that
    /// says 109 does not confirm 10.
    /// </summary>
    public bool PartsOfWords { get; init; }

    /// <summary>Most places to give, the best first. When there are more, <see cref="QuoteMatches.IsComplete"/> is false.</summary>
    public int MaxMatches { get; init; } = 100;

    internal void Validate() => ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMatches);
}

/// <summary>The places where something was found, the best first, and whether these are all.</summary>
public sealed class QuoteMatches : IReadOnlyList<QuoteMatch>
{
    private readonly IReadOnlyList<QuoteMatch> _matches;

    internal QuoteMatches(IReadOnlyList<QuoteMatch> matches, bool isComplete) => (_matches, IsComplete) = (matches, isComplete);

    /// <summary>
    /// Whether the whole document was searched and every place is here. False when there are more than were asked for, and when a document made to keep a search busy for hours was given up: then an
    /// empty list does not mean that the text is not there.
    /// </summary>
    public bool IsComplete { get; }

    /// <summary>How many places there are.</summary>
    public int Count => _matches.Count;

    /// <summary>One of the places.</summary>
    public QuoteMatch this[int index] => _matches[index];

    /// <summary>Goes through the places.</summary>
    public IEnumerator<QuoteMatch> GetEnumerator() => _matches.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>How many were found, for the log. Holds nothing from the file.</summary>
    public override string ToString() => $"{Count} matches{(IsComplete ? "" : ", not all")}";
}

/// <summary>A place in a document where a quotation stands.</summary>
/// <param name="Kind">How it agrees with the quotation.</param>
/// <param name="Text">The text of the document in this place, to be shown instead of what a model claims it says.</param>
public sealed record QuoteMatch(QuoteMatchKind Kind, string Text)
{
    /// <summary>
    /// Where it is on the pages: one area for each line. Empty in formats without places on a page. Where the words of the page are not known (<see cref="ReadOptions.Words"/>)
    /// it is the area of the whole block or cell.
    /// </summary>
    public IReadOnlyList<PageArea> Areas { get; init => field = Listed<PageArea>.Of(value); } = Listed<PageArea>.Of([]);

    /// <summary>Which characters of which blocks it covers, in every format. Never empty.</summary>
    public IReadOnlyList<QuoteRange> Ranges { get; init => field = Listed<QuoteRange>.Of(value); } = Listed<QuoteRange>.Of([]);

    /// <summary>
    /// Whether any of it was recognised on a picture and not taken from the file: <see cref="Block.IsRecognized"/>. That the words are there means then that the other program read them so, not that they
    /// are written so, and whoever relies on them should look at the original.
    /// </summary>
    public bool IsRecognized { get; init; }

    /// <summary>
    /// What the number in <see cref="Text"/> is to be multiplied by, because the table, its heading or the document says "in thousands", "w mln zł", "TEUR" or the like: 1000, 1000000 or 1000000000.
    /// 1 when nothing says so, and null when it is likely but not sure, as when only a sentence elsewhere in the document says that its amounts are in thousands: see <see cref="Document.ScalesOf"/>. Whoever takes
    /// 1 234 from such a table for an amount is wrong by as many times. A word that stands with the number itself, as in "1.2 million", is part of the text.
    /// </summary>
    public decimal? Scale { get; init; } = 1;

    /// <summary>The page (slide, sheet) it starts on; null in formats without pages.</summary>
    public int? Page { get; init; }

    /// <summary>The page it ends on, the same as <see cref="Page"/> unless it goes on over the end of the page.</summary>
    public int? LastPage { get; init; }
}

/// <summary>Characters of one block that belong to a quotation.</summary>
/// <param name="Block">Index in <see cref="Document.Blocks"/>.</param>
/// <param name="Start">First character of the text of the block (or cell).</param>
/// <param name="Length">How many characters (UTF-16); 0 when only the name of the table or the mark in front of an item of a list belongs to the quotation.</param>
public readonly record struct QuoteRange(int Block, int Start, int Length)
{
    /// <summary>Index in <see cref="Table.Cells"/>, when the block is a table and the text is that of a cell; otherwise null.</summary>
    public int? Cell { get; init; }
}
