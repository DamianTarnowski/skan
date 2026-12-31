using System.Text;
using Skan.Office;
using Skan.Output;

namespace Skan;

public sealed partial record Table
{
    /// <summary>Set for a part of a table that has hardly anything in it but room: it is written as the whole would be.</summary>
    internal bool IsScattered { get; init; }

    /// <summary>Only while the document is being read. Row by row, and in a row by columns.</summary>
    internal IReadOnlyList<CellMark> Marks { get; init; } = [];

    /// <summary>The text of the only cell, for a table that is but a frame around it.</summary>
    internal Paragraph Unframed() => new(Cells[0].Text) { Spans = Cells[0].Spans, Role = Role, Marks = [.. Marks.Select(m => m.Column < 0 && m.Row > 0 ? m.Mark with { At = Cells[0].Text.Length } : m.Mark)] };

    /// <summary>The cell that covers this place, a merged one included; null when there is nothing.</summary>
    public TableCell? this[int row, int column]
    {
        get
        {
            // The cells come row by row, so the search starts at the last one that is not after the place and goes back only as far as merged cells can reach.
            int low = 0, high = Cells.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (Cells[middle] is var cell && (cell.Row < row || cell.Row == row && cell.Column <= column)) low = middle + 1; else high = middle;
            }
            for (var i = low - 1; i >= 0; i--)
                if (Cells[i] is var cell && cell.Row + cell.RowSpan > row && cell.Column <= column && cell.Column + cell.ColumnSpan > column) return cell;
            return null;
        }
    }

    /// <summary>The table with <c>|</c> between columns. The text of a merged cell stands in its first column and row; <see cref="ToHtml"/> keeps it merged.</summary>
    public string ToMarkdown() => MarkdownWriter.Write([this], new() { Tables = TableStyle.Pipes }).TrimEnd('\n');

    /// <summary>The table as HTML, with merged cells kept.</summary>
    public string ToHtml()
    {
        var to = new StringBuilder();
        MarkdownWriter.Html(to, this);
        return to.ToString();
    }

    /// <summary>
    /// The table as CSV (RFC 4180). A text that a spreadsheet would run as a formula (it starts with =, +, -, @) gets an apostrophe in front, unless it is a number, because the
    /// table comes from a file of a stranger. Rows and columns in which nothing begins stay, so that numbers of columns mean the same as in the table, unless there is hardly
    /// anything else in it.
    /// </summary>
    public string ToCsv(char separator = ',')
    {
        var to = new StringBuilder();
        var shape = new TableShape(this);
        var isWide = (long)shape.Rows * ColumnCount + RowCount > 100_000_000 || shape.IsScattered;
        int row = 0, column = 0;
        foreach (var cell in Cells)
        {
            var (below, right) = isWide ? (shape.Row(cell.Row), shape.Column(cell.Column)) : (cell.Row, cell.Column);
            for (; row < below; row++, column = 0) to.Append("\r\n");
            if (!shape.IsScattered) for (; column < right; column++) to.Append(separator);
            else if (column > 0) to.Append(separator);
            if (shape.IsScattered) column = 1;
            var text = cell.Text;
            if (text.Length > 1 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && cell.Number is null && !IsNumber(text)) text = "'" + text;
            if (text.AsSpan().ContainsAny(separator, '"', '\n') || text.Contains('\r')) text = "\"" + text.Replace("\"", "\"\"") + "\"";
            to.Append(text);
        }
        return to.ToString();
    }

    private static bool IsNumber(string text) => !text.AsSpan(1).ContainsAnyExcept("0123456789.,   %");
}
