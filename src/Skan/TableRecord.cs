using Skan.Reading;

namespace Skan;

/// <summary>A row of a table with the names of its columns, as <see cref="Table.Records"/> gives it.</summary>
/// <param name="Row">The row, from 0, as in <see cref="TableCell.Row"/>.</param>
/// <param name="Label">What the row is about: the text of its first cell, when that is not a number; otherwise null.</param>
/// <param name="Fields">The cells of the row that have something in them, from left to right, that of the label among them. A merged cell belongs to every row it covers.</param>
public sealed record TableRecord(int Row, string? Label, IReadOnlyList<TableField> Fields)
{
    /// <summary>The cells of the row that have something in them, from left to right, that of the label among them. A merged cell belongs to every row it covers.</summary>
    public IReadOnlyList<TableField> Fields { get; init => field = Listed<TableField>.Of(value); } = Listed<TableField>.Of(Fields);

    /// <summary>The field of a column by its <see cref="TableField.Name"/>; null when this row has nothing there.</summary>
    public TableField? this[string name]
    {
        get
        {
            foreach (var field in Fields) if (string.Equals(field.Name, name, StringComparison.Ordinal)) return field;
            return null;
        }
    }
}

/// <summary>A cell of a row together with what its column is called.</summary>
/// <param name="Cell">Index in <see cref="Table.Cells"/>.</param>
/// <param name="Column">The column, from 0.</param>
/// <param name="Name">
/// The header in one line, such as "2026 / change %"; the number of the column, from 1, when it has none. When columns have the same header, those after the first get " (2)", " (3)", so
/// that a name means one column. A header longer than a hundred characters is cut.
/// </param>
/// <param name="Text">The text as printed.</param>
public sealed record TableField(int Cell, int Column, string Name, string Text)
{
    /// <summary>The header from its top row down, whole; empty when the column has none.</summary>
    public IReadOnlyList<string> Header { get; init => field = Listed<string>.Of(value); } = Listed<string>.Of([]);

    /// <summary>The value, as <see cref="Table.Values"/> gives it; null when the text is not simply a number or can be read as two.</summary>
    public decimal? Value { get; init; }
}
