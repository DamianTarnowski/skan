using Skan.Reading;

namespace Skan.Office;

/// <summary>A row of a table with the edges of its cells, in twentieths of a point: one more of them than cells, or none when they are not known.</summary>
internal sealed record EdgeRow(List<(string Text, IReadOnlyList<TextSpan> Spans)> Cells, IReadOnlyList<int>? Edges, IReadOnlyList<int>? Merged, bool Header)
{
    /// <summary>In <see cref="Merged"/>: the cell only goes on with the one before it, or with the one above it. The numbers are those of [MS-DOC].</summary>
    public const int WithBefore = 1, WithAbove = 1 << 5;

    public bool Fits => Edges is { } e && e.Count == Cells.Count + 1;
}

/// <summary>Puts rows together by the edges of their cells, as old Word files and RTF keep them.</summary>
internal static class EdgeTable
{
    public static Table? Build(List<EdgeRow> rows, ReadContext context, BlockRole role)
    {
        var edges = new List<int>();
        IReadOnlyList<int>? before = null;
        var hair = 20; // edges differ that much from row to row
        foreach (var row in rows)
        {
            if (!row.Fits || ReferenceEquals(row.Edges, before)) continue;
            before = row.Edges!;
            context.Work(before.Count);
            edges.AddRange(before);
            // Files written by hand number the cells 1, 2, 3 instead of measuring them.
            if (before.Count > 2 && before[^1] - before[0] <= 20 * (before.Count - 1)) hair = 0;
        }
        edges.Sort();
        var kept = 0;
        for (var i = 0; i < edges.Count; i++) if (kept == 0 || edges[i] - edges[kept - 1] > hair) edges[kept++] = edges[i];
        edges.RemoveRange(kept, edges.Count - kept);
        var table = new TableBuilder(context);
        var headers = 0;
        foreach (var row in rows)
        {
            table.Row();
            if (row.Header && headers == table.Rows - 1) headers++;
            if (!row.Fits)
            {
                foreach (var (text, spans) in row.Cells) table.Add(text, spans);
                continue;
            }
            table.Skip(Column(row.Edges![0]));
            for (var i = 0; i < row.Cells.Count; i++)
            {
                int first = i, columns, merged = row.Merged?[i] ?? 0;
                var (text, spans) = row.Cells[i];
                while (i + 1 < row.Cells.Count && ((row.Merged?[i + 1] ?? 0) & 3) == EdgeRow.WithBefore) i++;
                columns = Column(row.Edges[i + 1]) - Column(row.Edges[first]);
                if ((merged & 3 << 5) == EdgeRow.WithAbove && text.Length == 0) table.Below(columns); else table.Add(text, spans, columns);
            }
        }
        return table.Build(headers: headers, role: role);

        int Column(int edge)
        {
            var at = edges.BinarySearch(edge);
            return at >= 0 ? at : Math.Max(0, ~at - 1);
        }
    }
}
