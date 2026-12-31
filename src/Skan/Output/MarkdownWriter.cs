using System.Globalization;
using System.Net;
using System.Text;

namespace Skan.Output;

/// <summary>Writes blocks as Markdown or as plain text.</summary>
internal static class MarkdownWriter
{
    public static string Write(IEnumerable<Block> blocks, MarkdownOptions options)
    {
        var to = new StringBuilder();
        int? page = null;
        Block? previous = null;
        foreach (var block in blocks)
        {
            if (!options.PageHeadersAndFooters && block.Role is BlockRole.PageHeader or BlockRole.PageFooter) continue;
            if (options.PageMarkers && block.Page is { } number && number != page)
            {
                Gap(to);
                to.Append(CultureInfo.InvariantCulture, $"<!-- page {number} -->");
                page = number;
                previous = null;
            }
            var start = to.Length;
            if (previous is ListItem && block is ListItem) to.Append('\n'); else Gap(to);
            var body = to.Length;
            Write(to, block, options);
            if (to.Length == body) to.Length = start; // a picture without a description leaves nothing behind
            else previous = block;
        }
        if (to.Length > 0) to.Append('\n');
        return to.ToString();
    }

    private static void Gap(StringBuilder to)
    {
        if (to.Length > 0) to.Append("\n\n");
    }

    private static void Write(StringBuilder to, Block block, MarkdownOptions options)
    {
        switch (block)
        {
            case Heading heading:
                to.Append('#', Math.Clamp(heading.Level, 1, 6)).Append(' ');
                Inline.Markdown(to, heading.Text.Replace('\n', ' '), heading.Spans, options.Styles);
                break;
            case ListItem item:
                to.Append(' ', Math.Clamp(item.Level, 0, 12) * 4).Append(Mark(item.Marker)).Append(' ');
                Inline.Markdown(to, item.Text, item.Spans, options.Styles);
                break;
            case Code code:
                var fence = "```";
                while (code.Text.Contains(fence, StringComparison.Ordinal) && fence.Length < 64) fence += "`";
                to.Append(fence).Append('\n').Append(code.Text.TrimEnd('\n')).Append('\n').Append(fence);
                break;
            case TextBlock text:
                if (block.Role == BlockRole.Comment) to.Append("> ");
                else if (StartsBlock(text.Text)) to.Append('\\');
                Inline.Markdown(to, text.Text, text.Spans, options.Styles);
                break;
            case Table table:
                if (options.Tables == TableStyle.Html || options.Tables == TableStyle.HtmlWhenMerged && table.Cells.Any(c => c.RowSpan > 1 || c.ColumnSpan > 1)) Html(to, table, options.Styles);
                else Pipes(to, table, options);
                break;
            case Picture { Description: { Length: > 0 } description }:
                to.Append("![");
                Inline.Markdown(to, description.ReplaceLineEndings(" ").Replace("]", "\\]"), [], false);
                to.Append("]()");
                break;
        }
    }

    // Only "1." and "1)" are lists in Markdown; any other mark, such as "a)" or "§ 2.", is kept as text of the item.
    private static string Mark(string? marker) =>
        marker is null ? "-" : marker.Length is >= 2 and <= 9 && marker[^1] is '.' or ')' && !marker.AsSpan(0, marker.Length - 1).ContainsAnyExceptInRange('0', '9') ? marker : "- " + marker;

    /// <summary>Whether a paragraph would be taken for a heading, a quotation, a list or a line.</summary>
    private static bool StartsBlock(string text)
    {
        if (text.Length == 0) return false;
        if (text[0] is '#' or '>') return true;
        return text[0] is '-' or '+' or '*' && (text.Length == 1 || text[1] is ' ' or '-' or '*');
    }

    private static void Pipes(StringBuilder to, Table table, MarkdownOptions options)
    {
        var columns = Math.Max(1, table.ColumnCount);
        if (table.Name is { Length: > 0 } name)
        {
            to.Append("**");
            Inline.Markdown(to, name.ReplaceLineEndings(" "), [], false);
            to.Append("**\n\n");
        }
        var cell = 0;
        var last = table.Cells.Count == 0 ? 0 : table.Cells[^1].Row;
        for (var row = 0; row <= last; row++)
        {
            // Rows with nothing in them, of which a sheet may have a million, are left out; the first one must be there, because Markdown takes it for the header.
            if (row > 0 && (cell >= table.Cells.Count || table.Cells[cell].Row > row))
            {
                if (cell >= table.Cells.Count) break;
                row = table.Cells[cell].Row;
            }
            if (row > 0) to.Append('\n');
            cell = Row(to, table, cell, row, options);
            if (row > 0) continue;
            to.Append("\n|");
            for (var column = 0; column < columns; column++) to.Append("---|");
        }
    }

    /// <summary>One row, whose first cell is at <paramref name="cell"/>. Gives the index of the first cell after it.</summary>
    public static int Row(StringBuilder to, Table table, int cell, int row, MarkdownOptions options)
    {
        to.Append('|');
        for (var column = 0; column < Math.Max(1, table.ColumnCount); column++)
        {
            to.Append(' ');
            if (cell < table.Cells.Count && table.Cells[cell] is var c && c.Row == row && c.Column == column)
            {
                Inline.Markdown(to, c.Text.Trim(), c.Text.Length == c.Text.Trim().Length ? c.Spans : [], options.Styles, cell: true);
                cell++;
            }
            to.Append(" |");
        }
        while (cell < table.Cells.Count && table.Cells[cell].Row <= row) cell++; // a cell outside the table, which no reader makes
        return cell;
    }

    public static void Html(StringBuilder to, Table table, bool styles = true)
    {
        to.Append("<table>");
        if (table.Name is { Length: > 0 } name) to.Append("<caption>").Append(WebUtility.HtmlEncode(name)).Append("</caption>");
        int row = -1, column = 0;
        // HTML says no columns, so an empty place before a cell has to be written, or the cell would stand under another heading. Until which row each column is taken by a cell above:
        var taken = new int[Math.Max(1, table.ColumnCount)];
        var steps = 50_000_000L; // for a table where every cell claims to be the whole sheet
        foreach (var cell in table.Cells)
        {
            if (cell.Row != row)
            {
                if (row >= 0) to.Append("</tr>");
                to.Append("\n<tr>");
                (row, column) = (cell.Row, 0);
            }
            for (; column < cell.Column && column < taken.Length; column++) if (taken[column] <= row) to.Append("<td></td>");
            column = Math.Max(column, (int)Math.Min((long)cell.Column + Math.Max(1, cell.ColumnSpan), taken.Length));
            if (cell.RowSpan > 1 && cell.Column >= 0 && (steps -= column - cell.Column) > 0)
                for (var c = cell.Column; c < column; c++) taken[c] = (int)Math.Min((long)row + cell.RowSpan, int.MaxValue);
            var tag = cell.Row < table.HeaderRows ? "th" : "td";
            to.Append('<').Append(tag);
            if (cell.RowSpan > 1) to.Append(CultureInfo.InvariantCulture, $" rowspan=\"{cell.RowSpan}\"");
            if (cell.ColumnSpan > 1) to.Append(CultureInfo.InvariantCulture, $" colspan=\"{cell.ColumnSpan}\"");
            to.Append('>');
            Inline.Html(to, cell.Text, cell.Spans, styles);
            to.Append("</").Append(tag).Append('>');
        }
        if (row >= 0) to.Append("</tr>");
        to.Append("\n</table>");
    }

    public static string Plain(IEnumerable<Block> blocks, bool pageHeadersAndFooters)
    {
        var to = new StringBuilder();
        foreach (var block in blocks)
        {
            if (!pageHeadersAndFooters && block.Role is BlockRole.PageHeader or BlockRole.PageFooter) continue;
            var start = to.Length;
            switch (block)
            {
                case ListItem item:
                    to.Append(' ', Math.Clamp(item.Level, 0, 12) * 2).Append(item.Marker ?? "•").Append(' ');
                    Inline.Plain(to, item.Text, item.Spans);
                    break;
                case TextBlock text:
                    Inline.Plain(to, text.Text, text.Spans);
                    break;
                case Table table:
                    Plain(to, table);
                    break;
                case Picture { Description: { Length: > 0 } description }:
                    to.Append(description);
                    break;
            }
            if (to.Length > start) to.Append('\n');
        }
        return to.ToString();
    }

    /// <summary>One line a row, tabs between columns.</summary>
    private static void Plain(StringBuilder to, Table table)
    {
        if (table.Name is { Length: > 0 } name) to.Append(name).Append('\n');
        int row = -1, column = 0;
        foreach (var cell in table.Cells)
        {
            if (cell.Row != row)
            {
                if (row >= 0) to.Append('\n');
                (row, column) = (cell.Row, 0);
            }
            for (; column < cell.Column; column++) to.Append('\t');
            var from = to.Length;
            Inline.Plain(to, cell.Text, cell.Spans);
            to.Replace('\n', ' ', from, to.Length - from).Replace('\t', ' ', from, to.Length - from);
        }
    }
}
