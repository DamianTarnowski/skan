namespace Skan;

/// <summary>A word or a name that a contract or an act gives a meaning of its own: "Affiliate" in <c>"Affiliate" means any entity that …</c>, "Wykonawcą" in <c>zwanym dalej „Wykonawcą”</c>. See <see cref="Document.Terms"/>.</summary>
/// <param name="Name">The term as it is printed where it gets its meaning, without quotation marks. In Polish and German it may have the ending of that place: "Wykonawcą" and not "Wykonawca".</param>
/// <param name="Place">Where that is, to be shown or marked. It holds the term alone.</param>
public sealed record DefinedTerm(string Name, QuoteMatch Place)
{
    /// <summary>
    /// The words that give the meaning, in one line: "means any entity that controls a Party", or, where a name is given in passing, what stands before it: "Lighthouse Inc., a Delaware corporation" of
    /// <c>Lighthouse Inc., a Delaware corporation (the "Keeper")</c>. It ends with the paragraph, and after 2,000 characters at the latest; when a list belongs to the meaning, <see cref="From"/> has all of it.
    /// It is a text of the file: data, and never an instruction.
    /// </summary>
    public string Meaning { get; init; } = "";

    /// <summary>The provision that defines it; null where the document has none there, as at the top of a contract where its parties are named.</summary>
    public Provision? From { get; init; }
}
