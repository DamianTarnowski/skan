using Skan.Reading;

namespace Skan;

/// <summary>A number of a table that is the sum of others in its column or its row, or that is meant to be and is not. See <see cref="Document.SumsOf"/>.</summary>
/// <param name="Cell">The cell of the sum: its place in <see cref="Table.Cells"/>.</param>
/// <param name="Printed">The number that stands there.</param>
/// <param name="Sum">What its <see cref="Parts"/> give together.</param>
public sealed record TableSum(int Cell, decimal Printed, decimal Sum)
{
    /// <summary>The cells that are added up: their places in <see cref="Table.Cells"/>. Of a total of totals these are the totals. Cells that are empty or nought are left out.</summary>
    public IReadOnlyList<int> Parts { get; init => field = Listed<int>.Of(value); } = Listed<int>.Of([]);

    /// <summary>Whether the parts stand in the row of the sum, as net and tax beside the gross, and not in its column.</summary>
    public bool IsAcross { get; init; }

    /// <summary>Whether <see cref="Printed"/> is the sum, or as near to it as rounded numbers can be. When it is false, either the document is wrong or it was misread; other columns of the same table do add up.</summary>
    public bool AddsUp { get; init; }
}
