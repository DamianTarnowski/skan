namespace Skan.Output;

/// <summary>
/// The rows and columns of a table in which a cell begins. Only these are written: a sheet has sixteen thousand columns and a million rows, and a few cells far apart must not turn into gigabytes of nothing.
/// </summary>
internal sealed class TableShape
{
    private const long AlwaysFine = 10_000; // for each table, of which a document may have thousands
    private const int RoomPerCell = 64;

    private readonly int[] _rows, _columns;

    public TableShape(Table table)
    {
        var rows = new List<int>();
        var columns = new HashSet<int>();
        foreach (var cell in table.Cells)
        {
            if (rows.Count == 0 || rows[^1] != cell.Row) rows.Add(cell.Row);
            columns.Add(cell.Column);
        }
        _rows = [.. rows];
        _columns = [.. columns.Order()];
        IsScattered = table.IsScattered || (long)Rows * Columns > AlwaysFine + (long)RoomPerCell * table.Cells.Count;
    }

    public int Rows => _rows.Length;

    public int Columns => _columns.Length;

    /// <summary>Whether so much of it is empty that it cannot be written as a table at all.</summary>
    public bool IsScattered { get; }

    /// <summary>The place of a row among those that are written; for one that is not, the place of the next that is.</summary>
    public int Row(int row) => Place(_rows, row);

    public int Column(int column) => Place(_columns, column);

    private static int Place(int[] all, int one) => Array.BinarySearch(all, one) is >= 0 and var at ? at : ~Array.BinarySearch(all, one);
}
