using System.Globalization;
using System.Net;
using System.Text;

namespace Skan.Output;

/// <summary>Writes blocks as Markdown or as plain text.</summary>
internal static class MarkdownWriter
{
    public static string Write(IEnumerable<Block> blocks, MarkdownOptions options, Review? review = null)
    {
        var to = new StringBuilder();
        int? page = null;
        Block? previous = null;
        var part = BlockRole.Body;
        var index = -1;
        foreach (var block in blocks)
        {
            index++;
            if (options.LeavesOut(block)) continue;
            Comment? comment = null;
            if (review is not null && review.IsComment(index, out comment) && comment is null) continue;
            if (options.MailMarkers && block.Part() is var now && now != part && block is not Picture { Description: null or "" })
            {
                Gap(to);
                to.Append("<!-- ").Append(now switch { BlockRole.Quoted => "quoted", BlockRole.Forwarded => "forwarded", BlockRole.Signature => "signature", _ => "new text" }).Append(" -->");
                part = now;
                previous = null;
            }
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
            if (comment is not null) review!.Write(to, comment);
            else if (review is null || !Write(to, block, options, review, index)) Write(to, block, options);
            if (to.Length == body) to.Length = start; // a picture without a description leaves nothing behind
            else previous = block;
        }
        if (review is not null)
            foreach (var piece in review.Rest)
            {
                Gap(to);
                review.Write(to, piece, false, false);
            }
        if (to.Length > 0) to.Append('\n');
        return to.ToString();
    }

    /// <summary>Writes a block with the changes and comments in it; false when there are none.</summary>
    private static bool Write(StringBuilder to, Block block, MarkdownOptions options, Review review, int index)
    {
        if (block is Table table)
        {
            foreach (var piece in review.Beside(index, behind: false))
            {
                review.Write(to, piece, false, false);
                Gap(to);
            }
            if (review.Of(index, table) is var (whole, cells)) Write(to, whole, options, (review, cells)); else Write(to, block, options);
            foreach (var piece in review.Beside(index, behind: true))
            {
                Gap(to);
                review.Write(to, piece, false, false);
            }
            return true;
        }
        if (review.Of(index) is not { } pieces) return false;
        if (block is not TextBlock text || text is Code)
        {
            Write(to, block, options); // nothing can stand in it
            foreach (var piece in pieces)
            {
                Gap(to);
                review.Write(to, piece, false, false);
            }
            return true;
        }
        if (text is Heading heading) to.Append('#', Math.Clamp(heading.Level, 1, 6)).Append(' ');
        else if (text is ListItem item) to.Append(' ', Math.Clamp(item.Level, 0, 12) * 4).Append(Mark(item.Marker)).Append(' ');
        else if (pieces[0].Offset > 0 && StartsBlock(text.Text)) to.Append('\\');
        review.Write(to, text is Heading ? text.Text.Replace('\n', ' ') : text.Text, text.Spans, pieces, options.Styles);
        return true;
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
                var fence = Math.Max(3, Inline.LongestRun(code.Text, '`') + 1);
                to.Append('`', fence).Append('\n').Append(code.Text.TrimEnd('\n')).Append('\n').Append('`', fence);
                break;
            case TextBlock text:
                if (block.Role == BlockRole.Comment) to.Append("> ");
                else if (StartsBlock(text.Text)) to.Append('\\');
                Inline.Markdown(to, text.Text, text.Spans, options.Styles);
                break;
            case Table table: Write(to, table, options, null); break;
            case Picture { Description: { Length: > 0 } description }:
                to.Append("![");
                Inline.Markdown(to, description.ReplaceLineEndings(" ").Replace("]", "\\]"), [], false);
                to.Append("]()");
                break;
        }
    }

    private static void Write(StringBuilder to, Table table, MarkdownOptions options, (Review Review, Dictionary<int, List<Review.Piece>> Pieces)? review)
    {
        if (options.Tables == TableStyle.Html || options.Tables == TableStyle.HtmlWhenMerged && table.Cells.Any(c => c.RowSpan > 1 || c.ColumnSpan > 1)) Html(to, table, options.Styles, review);
        else Pipes(to, table, options, review);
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

    private static void Pipes(StringBuilder to, Table table, MarkdownOptions options, (Review Review, Dictionary<int, List<Review.Piece>> Pieces)? review)
    {
        if (table.Name is { Length: > 0 } name)
        {
            to.Append("**");
            Inline.Markdown(to, name.ReplaceLineEndings(" "), [], false);
            to.Append("**\n\n");
        }
        var shape = new TableShape(table);
        if (shape.IsScattered)
        {
            Scattered(to, table, options, review);
            return;
        }
        for (var cell = 0; cell < table.Cells.Count;)
        {
            var isFirst = cell == 0;
            if (!isFirst) to.Append('\n');
            cell = Row(to, table, shape, cell, options, review);
            if (!isFirst) continue;
            to.Append("\n|");
            for (var column = 0; column < shape.Columns; column++) to.Append("---|");
        }
    }

    /// <summary>The row whose first cell is at <paramref name="cell"/>. Gives the index of the first cell after it.</summary>
    public static int Row(StringBuilder to, Table table, TableShape shape, int cell, MarkdownOptions options, (Review Review, Dictionary<int, List<Review.Piece>> Pieces)? review = null)
    {
        to.Append('|');
        var row = table.Cells[cell].Row;
        for (var column = 0; column < shape.Columns; column++)
        {
            to.Append(' ');
            if (cell < table.Cells.Count && table.Cells[cell] is var c && c.Row == row && shape.Column(c.Column) == column)
            {
                if (review is var (writer, all) && all.TryGetValue(cell, out var pieces)) writer.Write(to, c.Text, c.Spans, pieces, options.Styles, cell: true);
                else
                {
                    var (text, spans) = Inline.Trimmed(c.Text, c.Spans);
                    Inline.Markdown(to, text, spans, options.Styles, cell: true);
                }
                cell++;
            }
            to.Append(" |");
        }
        while (cell < table.Cells.Count && table.Cells[cell].Row == row) cell++; // two cells in one place, which no reader makes
        return cell;
    }

    public static string Address(TableCell cell) => cell.Address ?? string.Create(CultureInfo.InvariantCulture, $"{cell.Row + 1}, {cell.Column + 1}");

    /// <summary>A cell on each line, with its address, when there is hardly anything in a table but room.</summary>
    private static void Scattered(StringBuilder to, Table table, MarkdownOptions options, (Review Review, Dictionary<int, List<Review.Piece>> Pieces)? review)
    {
        var isFirst = true;
        for (var i = 0; i < table.Cells.Count; i++)
        {
            var cell = table.Cells[i];
            List<Review.Piece>? pieces = null;
            review?.Pieces.TryGetValue(i, out pieces);
            if (cell.Text.Length == 0 && pieces is null) continue;
            to.Append(isFirst ? "- " : "\n- ").Append(Address(cell)).Append(": ");
            if (pieces is not null) review!.Value.Review.Write(to, cell.Text.Replace('\n', ' '), cell.Spans, pieces, options.Styles);
            else Inline.Markdown(to, cell.Text.Replace('\n', ' '), cell.Spans, options.Styles); // one sign for one, or the spans would point elsewhere
            isFirst = false;
        }
    }

    public static void Html(StringBuilder to, Table table, bool styles = true, (Review Review, Dictionary<int, List<Review.Piece>> Pieces)? review = null)
    {
        to.Append("<table>");
        if (table.Name is { Length: > 0 } name) to.Append("<caption>").Append(WebUtility.HtmlEncode(name)).Append("</caption>");
        var shape = new TableShape(table);
        // For each column, the row from which on no merged cell from above stands in it.
        var free = new int[shape.Columns];
        var row = -1;
        var column = 0;
        for (var index = 0; index < table.Cells.Count; index++)
        {
            var cell = table.Cells[index];
            if (shape.Row(cell.Row) != row)
            {
                to.Append(row >= 0 ? "</tr>\n<tr>" : "\n<tr>");
                (row, column) = (shape.Row(cell.Row), 0);
            }
            var tag = cell.Row < table.HeaderRows ? "th" : "td";
            // Cells that are not in the list have to be there, or those after them would move to the left. Where there is hardly anything but room, the address says it.
            var at = shape.Column(cell.Column);
            if (!shape.IsScattered) for (; column < at; column++) if (free[column] <= row) to.Append('<').Append(tag).Append("></").Append(tag).Append('>');
            int down = shape.Row(End(cell.Row, cell.RowSpan)) - row, across = shape.Column(End(cell.Column, cell.ColumnSpan)) - at;
            to.Append('<').Append(tag);
            if (shape.IsScattered) to.Append(" title=\"").Append(Address(cell)).Append('"');
            if (down > 1) to.Append(CultureInfo.InvariantCulture, $" rowspan=\"{down}\"");
            if (across > 1) to.Append(CultureInfo.InvariantCulture, $" colspan=\"{across}\"");
            to.Append('>');
            if (review is var (writer, all) && all.TryGetValue(index, out var pieces)) writer.Write(to, cell.Text, cell.Spans, pieces, styles, html: true);
            else Inline.Html(to, cell.Text, cell.Spans, styles);
            to.Append("</").Append(tag).Append('>');
            if (!shape.IsScattered) for (var i = at; i < at + across; i++) free[i] = row + down;
            column = Math.Max(column, at + across);
        }
        if (row >= 0) to.Append("</tr>");
        to.Append("\n</table>");

        static int End(int from, int span) => (int)Math.Min(int.MaxValue, (long)from + Math.Max(1, span));
    }

    public static string Plain(IEnumerable<Block> blocks, MarkdownOptions options)
    {
        var to = new StringBuilder();
        foreach (var block in blocks)
        {
            if (options.LeavesOut(block)) continue;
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
        var shape = new TableShape(table);
        // A million rows with a word in the last column of a sheet must not become gigabytes of tabs: then only columns in which something begins are counted.
        var isWide = (long)shape.Rows * table.ColumnCount > 10_000_000;
        int row = -1, column = 0;
        foreach (var cell in table.Cells)
        {
            if (cell.Row != row)
            {
                if (row >= 0) to.Append('\n');
                (row, column) = (cell.Row, 0);
            }
            else if (shape.IsScattered && isWide) to.Append('\t');
            if (!shape.IsScattered || !isWide) for (var place = isWide ? shape.Column(cell.Column) : cell.Column; column < place; column++) to.Append('\t');
            var from = to.Length;
            Inline.Plain(to, cell.Text, cell.Spans);
            to.Replace('\n', ' ', from, to.Length - from).Replace('\t', ' ', from, to.Length - from);
        }
    }
}
