using System.Buffers;
using System.Collections.Frozen;

namespace Skan.Values;

/// <summary>How many noughts belong to the number of a cell besides those that are printed, and whether that is sure.</summary>
internal readonly record struct CellScale(byte Noughts, bool IsSure)
{
    public static CellScale None => new(0, true);

    /// <summary>Whether the cell holds a number that a heading may speak of.</summary>
    public bool IsOfAmount { get; init; }

    public decimal Times => Noughts switch { 3 => 1_000m, 6 => 1_000_000m, 9 => 1_000_000_000m, _ => 1m };
}

/// <summary>What a cell holds, as far as it matters here.</summary>
internal enum CellContent : byte
{
    /// <summary>Words, a year, a date or nothing.</summary>
    Other,
    Amount,
    /// <summary>A number with a unit of its own: 12%, 5 EUR.</summary>
    WithUnit,
    /// <summary>2026 EUR, which over a column is a year and otherwise an amount.</summary>
    YearWithUnit,
    /// <summary>2026 alone, which may be either as well.</summary>
    Year,
}

/// <summary>
/// Finds for each cell of a table by what its number is to be multiplied. What is nearest decides: the name of the row, then that of the column, a line between the rows, the corner of the table, its
/// name or the line over it, and last a sentence for the whole document.
/// </summary>
internal sealed class TableScales(ScaleReader reader)
{
    private const int FreeCopies = 1_000_000;

    /// <summary>First words of a heading over numbers that count something else than money, however long it is.</summary>
    private static readonly FrozenSet<string> Counts = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "anzahl", "liczba", "number", "szt", "ilość", "quantity", "qty", "menge", "kurs", "stawka", "stopa", "rate",
        "founded", "established", "założona", "założono", "gegründet", "gründungsjahr");

    /// <summary>The same of a short one. "Notes payable" are an amount, and so is what is due in "30 days".</summary>
    private static readonly FrozenSet<string> Short = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "nota", "noty", "nocie", "note", "notes", "anhang", "ziffer", "tz", "lp", "nr", "no", "poz", "pos", "strona", "str", "page", "seite");

    private const int LongestShort = 12, LongestNumber = 4;

    /// <summary>Words in the name of a row whose number is rather none of money.</summary>
    private static readonly FrozenSet<string> Doubtful = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "akcję", "stopa", "oprocentowanie", "zinssatz", "współczynnik", "liczba", "number", "anzahl", "nombre", "kurs", "zatrudnienie", "zatrudnionych", "employees", "headcount", "mitarbeiter", "wskaźnik", "ratio", "quote", "eps");

    private static readonly SearchValues<char> Numeric = SearchValues.Create("0123456789.,-()\u2212\u2013 \u00A0\u202F");

    /// <summary>What the heading of a table says, which a table that goes on with its rows goes on with too.</summary>
    public sealed class Headings
    {
        internal CellScale Whole;
        private readonly Dictionary<int, Scale> _columns = [];
        private readonly Dictionary<string, int> _scaled = []; // how many columns leave out noughts, by currency

        internal IReadOnlyDictionary<int, Scale> Columns => _columns;

        internal int Size => _columns.Count + Without.Count;

        internal void Set(int place, Scale scale)
        {
            if (_columns.TryGetValue(place, out var known)) Count(known, -1);
            _columns[place] = scale;
            Count(scale, 1);

            void Count(Scale one, int by)
            {
                if (one.Noughts > 0) _scaled[one.Money ?? ""] = _scaled.GetValueOrDefault(one.Money ?? "") + by;
            }
        }

        /// <summary>Whether some column has noughts left out of the same currency, or of one that is not told.</summary>
        internal bool HasScaled(string? money) => _scaled.GetValueOrDefault("") > 0 || _scaled.GetValueOrDefault(money ?? "") > 0;

        internal readonly HashSet<int> Without = []; // columns of notes, numbers and percentages
        internal bool HasAmounts;
    }

    /// <param name="table">The table.</param>
    /// <param name="contents">What each of its cells holds.</param>
    /// <param name="over">What the table before says, when this one has the rest of its rows, and otherwise what the line over the table or the document says.</param>
    /// <param name="units">The units that stand in a line right over the table, one for each column with amounts; otherwise null.</param>
    /// <param name="headings">What the next table may go on with.</param>
    public CellScale[] Of(Table table, CellContent[] contents, Headings over, List<Scale>? units, out Headings headings)
    {
        var cells = table.Cells;
        var scales = new CellScale[cells.Count];
        Array.Fill(scales, CellScale.None);
        if (cells.Count == 0) { headings = over; return scales; }
        var own = headings = new Headings { Whole = over.Whole };
        foreach (var (place, scale) in over.Columns) own.Set(place, scale);
        own.Without.UnionWith(over.Without);
        TellYears(cells, contents);
        if (table.Name is { } name && reader.Read(name, ScalePlace.Caption) is { } named) own.Whole = new(named.Noughts, true);
        int[] places = [.. new SortedSet<int>(cells.Select(c => c.Column))];
        if (units is not null)
        {
            var filled = new SortedSet<int>();
            for (var c = 0; c < contents.Length; c++) if (contents[c] != CellContent.Other) filled.Add(cells[c].Column);
            if (filled.Count != units.Count) own.Whole = CellScale.None; // it cannot be told which is of which
            else foreach (var (place, unit) in filled.Zip(units)) own.Set(place, unit);
        }
        var section = own.Whole;
        var isFirstOfAmounts = false; // no names of rows before them
        for (var c = 0; c < contents.Length; c++) isFirstOfAmounts |= contents[c] == CellContent.Amount && cells[c].Column == places[0];
        long copies = (long)FreeCopies + cells.Count;
        for (var i = 0; i < cells.Count;)
        {
            var from = i;
            bool isPlain = true, isCounting = true;
            for (; i < cells.Count && cells[i].Row == cells[from].Row; i++)
            {
                if (contents[i] == CellContent.Other) continue;
                isPlain = false;
                isCounting &= cells[i].Text.Length <= 2 || contents[i] == CellContent.YearWithUnit;
            }
            // Columns may be numbered 1, 2, 3. But the rest of a table that was cut in two has a first row like any other, whatever it is taken for.
            if (isPlain || cells[from].Row < table.HeaderRows && isCounting)
            {
                if (own.HasAmounts) Section(from, i); else Header(from, i);
                continue;
            }
            own.HasAmounts = true;
            var (row, isDoubtful, isPercentage) = NameOf(from, i);
            if (isPercentage) continue;
            for (var c = from; c < i; c++)
            {
                var column = cells[c].Column;
                if (contents[c] != CellContent.Amount || own.Without.Contains(column)) continue;
                scales[c] = CellScale.None with { IsOfAmount = true };
                var scale = row is { Noughts: > 0 } ? new(row.Value.Noughts, true)
                    : !own.Columns.TryGetValue(column, out var unit) ? section
                    : unit.Noughts > 0 ? new(unit.Noughts, true)
                    // EUR beside TEUR is meant as it stands. EUR, USD and CHF side by side under "in thousands" only tell the currencies.
                    : own.HasScaled(unit.Money) ? CellScale.None : section with { IsSure = false };
                if (scale.Noughts > 0) scales[c] = scale with { IsSure = scale.IsSure && row is not { Noughts: 0 } && !isDoubtful, IsOfAmount = true };
            }
        }
        return scales;

        void Header(int from, int to)
        {
            for (var c = from; c < to; c++)
            {
                var cell = cells[c];
                if (string.IsNullOrWhiteSpace(cell.Text)) continue;
                var isWhole = places.Length > 1 && (cell.Column == places[0] || cell.Column == places[1] && cell.Column + (long)cell.ColumnSpan > places[^1] && places.Length > 2);
                if (reader.Read(cell.Text, ScalePlace.Heading) is { } scale)
                {
                    // A table of amounts alone has no corner: TEUR, TEUR, TEUR.
                    if (isWhole && scale.Noughts > 0) own.Whole = section = new(scale.Noughts, true);
                    if (!isWhole || cell.ColumnSpan == 1 && isFirstOfAmounts) Each(cell, place =>
                    {
                        if (!own.Columns.TryGetValue(place, out var known) || scale.Noughts > 0 || known.Noughts == 0) own.Set(place, scale);
                        own.Without.Remove(place);
                    });
                }
                else if ((!isWhole || cell.ColumnSpan == 1) && HasNoAmounts(cell.Text)) Each(cell, place => own.Without.Add(place));
            }
        }

        void Each(TableCell cell, Action<int> what)
        {
            var at = Array.BinarySearch(places, cell.Column);
            for (; at < places.Length && places[at] < cell.Column + (long)cell.ColumnSpan && copies-- > 0; at++) what(places[at]);
        }

        // A line between the rows speaks for those under it, until the next one.
        void Section(int from, int to)
        {
            section = own.Whole;
            for (var c = from; c < to; c++)
            {
                if (string.IsNullOrWhiteSpace(cells[c].Text)) continue;
                var scale = reader.Read(cells[c].Text, ScalePlace.Heading);
                if (cells[c].Column == places[0] || to - from == 1)
                {
                    if (scale is { } said) section = said.Noughts > 0 ? new(said.Noughts, true) : section with { IsSure = section.Noughts == 0 };
                }
                else if (scale is { } other) Each(cells[c], place => { own.Set(place, other); own.Without.Remove(place); });
                else if (HasNoAmounts(cells[c].Text)) Each(cells[c], place => own.Without.Add(place));
            }
        }

        // What the name of a row says, and whether it speaks of something else than money.
        (Scale? Scale, bool IsDoubtful, bool IsPercentage) NameOf(int from, int to)
        {
            for (var c = from; c < to; c++)
            {
                var text = cells[c].Text;
                if (contents[c] == CellContent.Amount && !text.AsSpan().ContainsAnyExcept(Numeric))
                {
                    // The number of the row, with its name after it.
                    if (c == from && c + 1 < to && text.Length <= LongestNumber && contents[c + 1] == CellContent.Other && text.AsSpan().IndexOfAny('-', '(') < 0 && cells[c + 1].Text.AsSpan().ContainsAnyExcept(Numeric)) continue;
                    return (null, false, false);
                }
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (reader.Read(text, ScalePlace.Label) is { } scale) return (scale, false, false);
                if (IsOfPercents(text)) return (null, false, true);
                if (text.Contains("%)", StringComparison.Ordinal) || text.Contains("%]", StringComparison.Ordinal) || text.Contains("per share", StringComparison.OrdinalIgnoreCase) || text.Contains("je Aktie", StringComparison.OrdinalIgnoreCase)) return (null, true, false);
                foreach (var word in text.AsSpan().EnumerateWords()) if (Doubtful.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text.AsSpan(word))) return (null, true, false);
                return (null, false, false);
            }
            return (null, false, false);
        }
    }

    /// <summary>"Margin %" and "Margin (%)", but not "Loan at 5%".</summary>
    private static bool IsOfPercents(ReadOnlySpan<char> text)
    {
        text = text.TrimEnd(" )]:\u00A0");
        return text is [.., '%'] && text[..^1].TrimEnd() is var before && (before.IsEmpty || !char.IsAsciiDigit(before[^1]));
    }

    /// <summary>
    /// Tells years from amounts such as 2000. In a column that has amounts it is one too, when the rest of its row has amounts, or when the headings speak of quite other years. What is left is a year.
    /// </summary>
    private static void TellYears(IReadOnlyList<TableCell> cells, CellContent[] contents)
    {
        if (!contents.Contains(CellContent.Year)) return;
        var (columns, years, hasAmounts) = (new HashSet<int>(), new HashSet<int>(), false);
        for (var c = 0; c < contents.Length; c++) if (contents[c] == CellContent.Amount) columns.Add(cells[c].Column);
        for (var i = 0; i < contents.Length;)
        {
            var (from, isOfAmounts, hasName) = (i, false, false);
            for (; i < contents.Length && cells[i].Row == cells[from].Row; i++)
            {
                isOfAmounts |= contents[i] is CellContent.Amount or CellContent.WithUnit;
                hasName |= contents[i] == CellContent.Other && cells[i].Text.AsSpan().ContainsAnyExcept(Numeric);
            }
            for (var c = from; c < i; c++)
            {
                if (contents[c] != CellContent.Year) continue;
                var year = YearOf(cells[c].Text);
                if (!hasAmounts && !isOfAmounts) years.Add(year);
                contents[c] = columns.Contains(cells[c].Column) && (isOfAmounts || hasAmounts && hasName && years.Count > 0 && !years.Contains(year) && !years.Contains(year - 1) && !years.Contains(year + 1)) ? CellContent.Amount : CellContent.Other;
            }
            hasAmounts |= isOfAmounts;
        }

        static int YearOf(string text)
        {
            var at = text.AsSpan().IndexOfAnyInRange('0', '9');
            return at >= 0 && at + 4 <= text.Length && int.TryParse(text.AsSpan(at, 4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var year) ? year : 0;
        }
    }

    private static bool HasNoAmounts(string text)
    {
        if (text.Contains('%')) return true;
        foreach (var word in text.AsSpan().EnumerateWords())
            return Counts.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text.AsSpan(word)) || text.Length <= LongestShort && Short.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text.AsSpan(word));
        return false;
    }
}

internal static class WordsOfText
{
    public static WordEnumerator EnumerateWords(this ReadOnlySpan<char> text) => new(text);
}

/// <summary>Goes through the words of a text, which are letters without anything between.</summary>
internal ref struct WordEnumerator(ReadOnlySpan<char> text)
{
    private readonly ReadOnlySpan<char> _text = text;
    private int _start, _end;

    public readonly Range Current => _start.._end;

    public readonly WordEnumerator GetEnumerator() => this;

    public bool MoveNext()
    {
        _start = _end;
        while (_start < _text.Length && !char.IsLetter(_text[_start])) _start++;
        _end = _start;
        while (_end < _text.Length && char.IsLetter(_text[_end])) _end++;
        return _end > _start;
    }
}
