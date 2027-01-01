namespace Skan;

/// <summary>How <see cref="DocumentComparison.Compare"/> works.</summary>
public sealed record CompareOptions
{
    /// <summary>The defaults: what a person would call a change of the text.</summary>
    public static CompareOptions Default { get; } = new();

    /// <summary>
    /// Whether to give also what is only written differently: other quotation marks and dashes, ligatures, divided words, numbers and dates of the same value, other numbers in front of
    /// paragraphs. The amount of white space, line and page breaks and where one paragraph ends are never a difference.
    /// </summary>
    public bool Exact { get; init; }

    /// <summary>Whether to compare also what is printed at the top and bottom of every page.</summary>
    public bool PageHeadersAndFooters { get; init; }

    /// <summary>Whether to compare also the comments that people left beside the text.</summary>
    public bool Comments { get; init; }

    /// <summary>How many characters of <see cref="Difference.Lead"/> and <see cref="Difference.Trail"/> to give at most.</summary>
    public int Context { get; init; } = 80;

    /// <summary>Most differences to describe. The others are counted in <see cref="DocumentComparison.Omitted"/>; those in which numbers differ are left out last.</summary>
    public int MaxDifferences { get; init; } = 10_000;

    /// <summary>
    /// How many steps of work the comparison may take beyond going through both documents a few times; a step is about the comparison of two words. When they are used up,
    /// the rest is compared roughly and <see cref="DocumentComparison.IsRough"/> says so.
    /// </summary>
    public long MaxWork { get; init; } = 300_000_000;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Context);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxDifferences);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxWork);
    }
}

/// <summary>How <see cref="DocumentComparison.ToMarkdown"/> writes.</summary>
public sealed record ComparisonMarkdownOptions
{
    /// <summary>The defaults.</summary>
    public static ComparisonMarkdownOptions Default { get; } = new();

    /// <summary>
    /// How long the whole may be, in characters. When there is more, the differences in which numbers differ are written first of all, then the others in the order of the document, and
    /// the last line says how many are missing. At least 1,000.
    /// </summary>
    public int MaxCharacters { get; init; } = 40_000;

    /// <summary>How much of one text to write. Of a longer one the beginning and the end are given, and between them how much is missing.</summary>
    public int MaxCharactersOfText { get; init; } = 1_500;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxCharacters, 1_000);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxCharactersOfText, 50);
    }
}
