using System.Globalization;
using Skan.Quotes;

namespace Skan.Values;

/// <summary>Reads the numbers and dates in the texts of cells and blocks.</summary>
internal sealed class TextValues
{
    private readonly NumberReader _reader = new();

    public List<PrintedNumber> Numbers { get; } = [];
    public List<PrintedDate> Dates { get; } = [];

    /// <summary>Whether the cell that was read last holds an amount and nothing else. A year and a date are none.</summary>
    public CellContent Content
    {
        get
        {
            if (Dates.Count > 0) return CellContent.Other;
            foreach (var number in Numbers)
            {
                if (!number.IsAll) continue;
                var isYear = number is { Of: 1, Doubt: '\0', LastDigit: 0, Noughts: 0, Value: >= 1900 and < 2100 } && number.End - number.Start == 4;
                if (isYear && !number.HasUnit) return CellContent.Year;
                return isYear ? CellContent.YearWithUnit : number.HasUnit || number.Noughts != 0 ? CellContent.WithUnit : CellContent.Amount;
            }
            return CellContent.Other;
        }
    }

    public void Read(string text, bool isCell)
    {
        Numbers.Clear();
        Dates.Clear();
        if (!text.AsSpan().ContainsAnyInRange('0', '9')) return;
        DateReader.Read(text, Dates);
        _reader.Read(text, isCell, Dates, Numbers);
    }

    /// <summary>Reads a cell. When a sheet says which number is behind it, that decides what the text means.</summary>
    public string Read(TableCell cell)
    {
        var text = QuoteIndex.Shown(cell.Text, cell.Spans);
        Read(text, true);
        if (cell.Number is not null && Numbers.Count == 1 && ExactNumber.Of(cell) is { } exact && Numbers[0].Showing(exact) is { } shown) Numbers[0] = shown;
        return text;
    }
}

/// <summary>How numbers are written in one table.</summary>
internal struct TableHabit()
{
    private record struct Column(int Commas, int Points, int Small, int Large, int OddCommas, int OddPoints, int Comma, int Point);

    private Habit _habit;
    private readonly Dictionary<int, Column> _columns = [];
    private readonly HashSet<int> _losses = []; // columns in which brackets surely mean a minus

    public void Add(int column, in PrintedNumber number)
    {
        if (number is { InBrackets: true, Sign: Sign.Minus }) _losses.Add(column);
        var known = _columns.GetValueOrDefault(column);
        if (number is { IsAll: true, IsSingleMark: true, LastDigit: not -3, Behind: null })
        {
            // Counted by column, because a column of 6,125 and 79,500 with one 41,27 has a digit left out and no decimals.
            if (number.Proves == DecimalMark.Comma) (known.OddCommas, known.Comma) = (known.OddCommas + 1, known.Comma + number.Proof);
            else (known.OddPoints, known.Point) = (known.OddPoints + 1, known.Point + number.Proof);
        }
        else _habit.Add(number);
        if (number.IsAll && number.Doubt == ',') known.Commas++;
        else if (number.IsAll && number.Doubt == '.') known.Points++;
        else if (!number.IsAll || number.Proves != DecimalMark.Unknown || number.Noughts != 0) { }
        else if (number.Value is >= 100 and < 1000) known.Small++;
        else if (number.Value is >= 1000 and not (>= 1900 and < 2100) && number.End - number.Start < 9 && number.Value == Math.Truncate(number.Value)) known.Large++;
        _columns[column] = known;
    }

    /// <summary>The number once the whole table was seen: (300) under (1,234) is a loss and not the number of a note.</summary>
    public readonly PrintedNumber Settle(int column, PrintedNumber number, DecimalMark mark) =>
        (number is { InBrackets: true, Sign: Sign.Unsure } && _losses.Contains(column) ? number with { Sign = Sign.Minus } : number).In(mark);

    /// <summary>
    /// The mark of decimals. A column of 1,234, 987 and 12,345 has no number that proves anything alone, but together they do: with three decimals each, 987 would be 987,000, and
    /// without marks between thousands there would be 1234.
    /// </summary>
    public readonly DecimalMark Mark => Habit.Mark;

    /// <summary>All that the table proves.</summary>
    public readonly Habit Habit
    {
        get
        {
            var habit = _habit;
            foreach (var column in _columns.Values)
            {
                if (column.OddCommas >= column.Commas) habit.Add(DecimalMark.Comma, column.Comma);
                if (column.OddPoints >= column.Points) habit.Add(DecimalMark.Point, column.Point);
            }
            if (habit.Mark != DecimalMark.Unknown) return habit;
            foreach (var column in _columns.Values)
            {
                if (column.Small < 2 || column.Large > 0) continue;
                if (column is { Commas: >= 3, Points: 0 }) habit.Add(DecimalMark.Point, 3);
                else if (column is { Points: >= 3, Commas: 0 }) habit.Add(DecimalMark.Comma, 3);
            }
            return habit;
        }
    }
}

/// <summary>The value of every cell of a table.</summary>
internal static class TableNumbers
{
    public static decimal?[] Of(Table table, DecimalMark otherwise)
    {
        var values = new decimal?[table.Cells.Count];
        var printed = new List<(int Cell, PrintedNumber Number)>();
        var habit = new TableHabit();
        var reader = new TextValues();
        for (var i = 0; i < values.Length; i++)
        {
            var cell = table.Cells[i];
            var text = reader.Read(cell);
            foreach (var number in reader.Numbers) habit.Add(cell.Column, number);
            if (cell.Number is not null) values[i] = OfSheet(cell, text, reader);
            else if (reader.Numbers.Count == 1 && reader.Numbers[0] is { IsAll: true } only) printed.Add((i, only));
        }
        var mark = habit.Mark is var own && own != DecimalMark.Unknown ? own : otherwise;
        foreach (var (cell, number) in printed) values[cell] = habit.Settle(table.Cells[cell].Column, number, mark).Settled;
        return values;
    }

    /// <summary>The number of a cell of a sheet, unless the cell shows something else than a number, such as a date.</summary>
    private static decimal? OfSheet(TableCell cell, string text, TextValues read)
    {
        if (ExactNumber.Of(cell) is not { } exact || read.Dates.Count > 0) return null;
        if (read.Numbers.Count == 1) return read.Numbers[0].Behind;
        if (read.Numbers.Count > 1) return null;
        var isZero = true; // a sheet of an accountant shows "-" for it
        foreach (var c in text) isZero &= DateReader.IsDash(c) || char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol;
        if (isZero) return exact == 0 ? 0m : null;
        return Fraction(text) is { } shown && Math.Abs(shown.Value - Math.Abs((double)exact)) <= shown.Room ? exact : null;
    }

    /// <summary>1 3/8, and how far from it the number may be.</summary>
    private static (double Value, double Room)? Fraction(string text)
    {
        var rest = text.AsSpan().Trim().TrimStart('-');
        var slash = rest.IndexOf('/');
        if (slash < 1 || rest.Length > 24) return null;
        var before = rest[..slash].Trim();
        var space = before.IndexOf(' ');
        double whole = 0;
        if (space > 0 && !double.TryParse(before[..space], NumberStyles.None, CultureInfo.InvariantCulture, out whole)) return null;
        if (!double.TryParse(before[(space + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var top) || !double.TryParse(rest[(slash + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bottom) || bottom < 1) return null;
        return (whole + top / bottom, 0.51 / bottom);
    }
}
