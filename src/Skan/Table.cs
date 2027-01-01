using System.Text;
using Skan.Office;
using Skan.Output;
using Skan.Values;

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
    /// The table as CSV (RFC 4180). A text that a spreadsheet would run as a formula (it starts with =, +, -, @) gets an apostrophe in front, unless it is a number with its sign, because the
    /// table comes from a file of a stranger. Every row has all the columns. Rows and columns in which nothing begins stay, so that their numbers mean the same as in the table, unless there are ten million
    /// empty places. Then they are left out, and where that is not enough, the cells of a row stand one after another without the empty ones between them.
    /// </summary>
    public string ToCsv(char separator = ',')
    {
        if (ColumnCount < 1) return "";
        var to = new StringBuilder();
        var shape = new TableShape(this);
        // A sheet with a value in its last corner would fill the memory with commas.
        var room = 10_000_000 + 64L * Cells.Count;
        bool isWide = (long)RowCount * ColumnCount > room, isScattered = isWide && (long)shape.Rows * shape.Columns > room;
        int row = 0, column = 0, start = 0;
        foreach (var cell in Cells)
        {
            var (below, right) = isWide ? (shape.Row(cell.Row), shape.Column(cell.Column)) : (cell.Row, cell.Column);
            for (; row < below; row++, column = 0) End();
            if (!isScattered) for (; column < right; column++) to.Append(separator);
            else if (column++ > 0) to.Append(separator);
            var text = cell.Text;
            if (text.Length > 1 && MayRun(text, cell.Number is not null)) text = "'" + text;
            if (text.AsSpan().ContainsAny(separator, '"', '\n') || text.Contains('\r')) text = "\"" + text.Replace("\"", "\"\"") + "\"";
            to.Append(text);
        }
        var rows = isWide ? shape.Rows : RowCount;
        for (; row < rows - 1; row++, column = 0) End();
        if (row < rows) End(last: true);
        return to.ToString();

        // Every row has all the columns, or a program would take a row without its last values for a damaged one.
        void End(bool last = false)
        {
            if (!isScattered) for (var all = isWide ? shape.Columns : ColumnCount; column < all - 1; column++) to.Append(separator);
            // A line with nothing in it would be the end of the file, or none at all.
            if (ColumnCount == 1 && to.Length == start) to.Append("\"\"");
            if (!last) to.Append("\r\n");
            start = to.Length;
        }
    }

    /// <summary>
    /// The value of each of the <see cref="Cells"/>, in their order: of a sheet the number that the file holds, without the noise a double brings, and of any other table what the text says,
    /// read as numbers are written in this table. 12% is 0.12, (5,00) alone in a cell is -5, 1.2 million is 1200000, and a currency may stand beside the number. Null where the text is not simply a number (a date,
    /// a time, "12 kg", the number of an account), and where it can be read in two ways: "1,234" when no other number tells.
    /// </summary>
    /// <param name="otherwise">How to read the numbers when the table itself does not tell: best what <see cref="Document.FindDecimalMark"/> gives.</param>
    public IReadOnlyList<decimal?> Values(DecimalMark otherwise = DecimalMark.Unknown) => TableNumbers.Of(this, otherwise);

    /// <summary>
    /// The rows under the header as records: what the row is about, and its cells with the names of their columns. A header of several rows becomes a path, "2026 / change %". Without a
    /// header the columns are called by their numbers, from 1.
    /// </summary>
    /// <param name="otherwise">See <see cref="Values"/>.</param>
    public IReadOnlyList<TableRecord> Records(DecimalMark otherwise = DecimalMark.Unknown) => TableRecords.Of(this, otherwise);

    /// <summary>
    /// The <see cref="Records"/> as JSON for a language model: an array with an object for each row, <c>{"Item":"Rent","2026 / amount":1234.5,"2026 / change %":"5,2%"}</c>. A number
    /// that stands alone is a number; one with a percent mark, a currency or a doubt is the text as printed. Empty cells are left out.
    /// </summary>
    /// <param name="otherwise">See <see cref="Values"/>.</param>
    public string ToRecordsJson(DecimalMark otherwise = DecimalMark.Unknown) => TableRecords.Json(this, otherwise);

    /// <summary>Whether a spreadsheet would work the text out instead of showing it. The text is what counts: how a cell shows its number is also in the hands of whoever made the file.</summary>
    private static bool MayRun(string text, bool isOfNumber) => text[0] switch
    {
        '=' or '@' or '\t' or '\r' => true,
        '+' or '-' => !IsNumber(text) && !(isOfNumber && IsAmount(text.AsSpan(1))),
        _ => false,
    };

    /// <summary>Whether nothing here could be worked out: no sign of a sum, and no letters with a digit right behind them, as in "B2" and "B$2", which would be the name of a cell.</summary>
    private static bool IsAmount(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsDigit(c))
            {
                var before = i > 0 && text[i - 1] == '$' ? i - 2 : i - 1;
                if (before >= 0 && char.IsLetter(text[before])) return false;
            }
            else if (!char.IsLetter(c) && c is not ('.' or ',' or ' ' or '\u00A0' or '\u202F' or '%' or '\u2030') && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.CurrencySymbol) return false;
        }
        return true;
    }

    /// <summary>A number behind its sign, also one such as "-1.23E-05".</summary>
    private static bool IsNumber(string text)
    {
        var rest = text.AsSpan(1);
        if (rest.LastIndexOfAny('E', 'e') is > 0 and var at && char.IsAsciiDigit(rest[at - 1]) && rest[(at + 1)..] is { Length: > 0 and < 5 } power && power[(power[0] is '+' or '-' ? 1 : 0)..] is { Length: > 0 } digits && !digits.ContainsAnyExceptInRange('0', '9')) rest = rest[..at];
        return !rest.ContainsAnyExcept("0123456789.,   %");
    }

    /// <summary>The table with some of its cells: rows of which none stays are gone, and those under them move up.</summary>
    internal Table Only(List<TableCell> stay)
    {
        var rows = stay.Select(c => c.Row).Distinct().Order().ToArray();
        // How many rows that stay come before an old one.
        int Before(long row) => Array.BinarySearch(rows, (int)Math.Min(row, int.MaxValue)) is var at && at < 0 ? ~at : at;
        var pages = stay.Select(c => c.Page ?? Page).OfType<int>().ToList();
        int? first = pages.Count > 0 ? pages.Min() : Page, last = pages.Count > 0 ? pages.Max() : null;
        var places = stay.Where(c => (c.Page ?? Page) == first).Select(c => c.Bounds).OfType<Bounds>().ToList();
        return this with
        {
            RowCount = rows.Length, HeaderRows = Before(HeaderRows), Cells = [.. stay.Select(c => c with { Row = Before(c.Row), RowSpan = Math.Max(1, Before((long)c.Row + c.RowSpan) - Before(c.Row)) })],
            Page = first, LastPage = last == first ? null : last, Bounds = places.Count > 0 ? places.Aggregate((a, b) => a.Union(b)) : null, Marks = [],
        };
    }
}
