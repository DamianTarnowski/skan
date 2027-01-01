namespace Skan;

/// <summary>A number that is written in words, such as "thirty (30) days" or "1 230,00 zł (słownie: jeden tysiąc dwieście trzydzieści złotych)". Given by <see cref="Document.NumbersInWords"/>.</summary>
/// <param name="Value">What the words say.</param>
/// <param name="Words">Where the words stand.</param>
public sealed record NumberInWords(decimal Value, QuoteMatch Words)
{
    /// <summary>
    /// What the digits beside the words say; 5 for 5%. For a sum with "in words" on a line of its own these are the digits elsewhere in the document that say the same.
    /// Null when there are none: an amount in words that the document nowhere gives in digits is worth a look too.
    /// </summary>
    public decimal? Digits { get; init; }

    /// <summary>Where the digits stand; null when there are none.</summary>
    public QuoteMatch? DigitsPlace { get; init; }

    /// <summary>Whether the words and the digits say the same; null when there are no digits. A minus is compared only when the words say it, because a dash before an amount is mostly one of a list.</summary>
    public bool? Agrees => Digits is { } digits ? digits == Value : null;
}
