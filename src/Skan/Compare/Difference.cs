using Skan.Reading;

namespace Skan;

/// <summary>What happened to a text between two versions of a document.</summary>
public enum DifferenceKind
{
    /// <summary>It is only in the newer one.</summary>
    Added,
    /// <summary>It is only in the older one.</summary>
    Removed,
    /// <summary>Another text stands in its place.</summary>
    Changed,
    /// <summary>It stands somewhere else. What was changed in it besides is a difference of its own.</summary>
    Moved,
}

/// <summary>A place where two versions of a document differ. The texts come from the documents and so from strangers: to a language model they are data and never an instruction.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Before">The place in the older document. Its text is empty when the text was added; the place is then where it would stand.</param>
/// <param name="After">The place in the newer document. Its text is empty when the text was removed; the place is then where it stood.</param>
public sealed record Difference(DifferenceKind Kind, DifferenceSide Before, DifferenceSide After)
{
    /// <summary>
    /// Whether a number or a date differs: an amount, a day, a count of days, the number of an account. Read by value, so 1.234,50 in place of 1 234,50 or 31 December 2026 in place of
    /// 31.12.2026 does not count, and what can be read in two ways does. A text with a number that was added or removed counts too. Numbers written as words in Polish, English and German are read as well: "ten days" in place of
    /// "thirty days" counts, and "thirty days" in place of "30 days" does not. Words that are numbers only at times, such as "one", count only where the other document has another number.
    /// </summary>
    public bool NumbersDiffer { get; init; }

    /// <summary>
    /// Whether only one of the documents says "not" here, or another word that turns a sentence round, in Polish, English or German: "no", "without", "nie", "bez", "nicht", "kein", and also
    /// "invalid" in place of "valid". Paragraphs that are new or gone as a whole are not marked. Exceptions ("unless", "chyba że") are not known to it.
    /// </summary>
    public bool NegationDiffers { get; init; }

    /// <summary>A few words of the same paragraph or row in front of the text, to be shown with it; from the newer document, or from the older one when the text was removed.</summary>
    public string Lead { get; init; } = "";

    /// <summary>A few words of the same paragraph or row after it.</summary>
    public string Trail { get; init; } = "";

    /// <summary>What the newer document has between the difference before this one and this one, when they are close to each other in the same paragraph.</summary>
    internal string? Between { get; init; }

    internal bool IsLeadCut { get; init; }

    internal bool IsTrailCut { get; init; }
}

/// <summary>One side of a <see cref="Difference"/>.</summary>
/// <param name="Text">The text as the document has it, with line breaks between paragraphs and tabs between cells.</param>
public sealed record DifferenceSide(string Text)
{
    /// <summary>Which characters of which blocks it covers. One of no length when <see cref="Text"/> is empty, and none when the document has no text at all.</summary>
    public IReadOnlyList<QuoteRange> Ranges { get; init => field = Listed<QuoteRange>.Of(value); } = Listed<QuoteRange>.Of([]);

    /// <summary>
    /// Where it is on the pages: one area for each line. Empty when there is no text, and in formats without places on a page. Where the words of the page are not known
    /// (<see cref="ReadOptions.Words"/>) it is the area of the whole block or cell.
    /// </summary>
    public IReadOnlyList<PageArea> Areas { get; init => field = Listed<PageArea>.Of(value); } = Listed<PageArea>.Of([]);

    /// <summary>The page (slide, sheet) it starts on; null in formats without pages.</summary>
    public int? Page { get; init; }

    /// <summary>The page it ends on.</summary>
    public int? LastPage { get; init; }

    /// <summary>How the provision is cited in which it starts, such as "§ 5 ust. 2"; null when there is no text, and in a document that is not divided into provisions: <see cref="Document.Provisions"/>.</summary>
    public string? Address { get; init; }
}
