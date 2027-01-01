using Skan.Reading;

namespace Skan;

/// <summary>Where a reference leads.</summary>
public enum ReferenceState
{
    /// <summary>It cannot be told: more than one provision has this number, a part of the document was not understood, or the reference may be to another act.</summary>
    Unclear,
    /// <summary>To a provision of this document.</summary>
    Found,
    /// <summary>To nothing: this document has no such provision, although it should be here. The numbers that are here go on without a gap and end before it. Often a mistake that came with a later change of the text.</summary>
    Missing,
    /// <summary>To another act, contract or paper, or to an annex that is not in this file.</summary>
    Elsewhere,
}

/// <summary>A place where a document refers to a provision: "art. 5 ust. 2 pkt 3", "§ 7 umowy", "Section 5.2(b) hereof". Given by <see cref="Document.References"/>.</summary>
/// <param name="Address">
/// The whole address, with what the text leaves out: "ust. 2" in art. 5 is given as "art. 5 ust. 2". <see cref="ProvisionTree.Find"/> understands it, unless it leads elsewhere or is a range such as "art. 5–7": what that leads to is in
/// <see cref="To"/>.
/// </param>
/// <param name="Place">Where the reference stands, and how it is written there. In "art. 5 ust. 1 i 2" there are two, and the second one is "2".</param>
public sealed record ProvisionReference(string Address, QuoteMatch Place)
{
    /// <summary>Where it leads.</summary>
    public ReferenceState State { get; init; }

    /// <summary>The provision that the reference stands in; null outside of all, as in a preamble.</summary>
    public Provision? From { get; init; }

    /// <summary>
    /// What it leads to: one provision, or all of a range such as "pkt 1–3". When <see cref="State"/> is <see cref="ReferenceState.Unclear"/>, those it may mean, if there are such. Empty for the other states.
    /// </summary>
    public IReadOnlyList<Provision> To { get; init => field = Listed<Provision>.Of(value); } = [];

    /// <summary>
    /// The words that say which other act or paper it is of, as printed: "ustawy z dnia 11 marca 2004 r. o podatku od towarów i usług", "k.c.", "the Securities Exchange Act of 1934". A long name may be cut short. Null when
    /// nothing says so.
    /// </summary>
    public string? Act { get; init; }
}
