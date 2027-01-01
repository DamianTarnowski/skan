using System.Runtime.CompilerServices;
using Skan.Quotes;

namespace Skan.Values;

/// <summary>All numbers and dates of a document. Made at the first question about one and kept as long as the document is.</summary>
internal sealed class ValueIndex
{
    public const int Name = -2, Whole = -1;
    private const int Times = 10;
    private static readonly ConditionalWeakTable<Document, ValueIndex> Known = [];

    public static ValueIndex Of(Document document) => Known.GetValue(document, d => new(d));

    /// <summary>A block, or one cell of a table.</summary>
    internal readonly record struct Place(int Block, int Cell);

    public IReadOnlyList<(Place Place, PrintedNumber Number)> Numbers => _numbers;

    private readonly Document _document;
    private readonly List<(Place Place, PrintedNumber Number)> _numbers = [];
    private readonly List<(Place Place, PrintedDate Date)> _dates = [];

    private readonly Dictionary<int, CellScale[]> _scales = [];
    private readonly Dictionary<Table, int> _tables = new(ReferenceEqualityComparer.Instance);

    /// <summary>Which of the blocks a table is; -1 when it is none.</summary>
    public int IndexOf(Table table) => _tables.GetValueOrDefault(table, -1);

    /// <summary>What the values of a table are to be multiplied by, which are those behind its cells where there are such. A cell that shows 1234567 as "1 235" in thousands holds the full amount already.</summary>
    /// <param name="block">Which block the table is.</param>
    /// <param name="asPrinted">Whether what the cells show is meant instead.</param>
    public IReadOnlyList<decimal?> ScalesOfValues(int block, bool asPrinted)
    {
        var (printed, table) = (_scales[block], (Table)_document.Blocks[block]);
        var (all, reader) = (new decimal?[printed.Length], new TextValues());
        for (var i = 0; i < all.Length; i++) all[i] = printed[i].Noughts == 0 || !asPrinted && ExactNumber.Of(table.Cells[i]) is { } exact && !IsShown(table.Cells[i], exact) ? 1 : printed[i].IsSure ? printed[i].Times : null;
        return all;

        bool IsShown(TableCell cell, decimal exact)
        {
            reader.Read(cell);
            return reader.Numbers is [var number] && number.ShowsInFull(exact);
        }
    }

    /// <summary>What the numbers of a table are to be multiplied by, cell by cell.</summary>
    public IReadOnlyList<CellScale> ScalesOf(int block) => _scales.TryGetValue(block, out var known) ? known : [];

    /// <summary>The mark of decimals in most of the document.</summary>
    public DecimalMark Mark { get; }

    private ValueIndex(Document document)
    {
        _document = document;
        var habit = new Habit();
        var tables = new Dictionary<int, TableHabit>();
        var reader = new TextValues();
        var scales = new DocumentScales(document);
        var (dayFirst, monthFirst) = (0, 0);
        for (var i = 0; i < document.Blocks.Count; i++)
        {
            if (document.Blocks[i] is not Table table)
            {
                reader.Read(QuoteIndex.TextOf(document.Blocks[i]), false);
                Keep(new(i, Whole), null);
                continue;
            }
            _tables.TryAdd(table, i);
            var own = new TableHabit();
            reader.Read(table.Name ?? "", false);
            Keep(new(i, Name), null);
            var (first, contents) = (_numbers.Count, new CellContent[table.Cells.Count]);
            for (var c = 0; c < table.Cells.Count; c++)
            {
                reader.Read(table.Cells[c]);
                contents[c] = reader.Content;
                foreach (var number in reader.Numbers) own.Add(table.Cells[c].Column, number);
                Keep(new(i, c), table.Cells[c].Number);
            }
            tables[i] = own;
            var under = _scales[i] = scales.Of(i, table, contents);
            for (var k = first; k < _numbers.Count; k++)
                if (_numbers[k] is { Number: { HasUnit: false, IsAll: true } number } at && under[at.Place.Cell] is { Noughts: > 0 } scale) _numbers[k] = (at.Place, number with { Under = scale });
            habit.Add(own.Habit);
        }
        Mark = habit.Mark;
        var (block, here) = (-1, Mark);
        for (var i = 0; i < _numbers.Count; i++)
        {
            var (place, number) = _numbers[i];
            if (number.Doubt == 0 && !number.InBrackets) continue;
            var isTable = tables.TryGetValue(place.Block, out var own);
            if (place.Block != block) (block, here) = (place.Block, isTable && own.Mark is var mark && mark != DecimalMark.Unknown ? mark : Mark);
            _numbers[i] = (place, isTable && place.Cell >= 0 ? own.Settle(((Table)document.Blocks[place.Block]).Cells[place.Cell].Column, number, here) : number.In(here));
        }
        bool isDayFirst = dayFirst > 0 && dayFirst >= Times * monthFirst, isMonthFirst = monthFirst > 0 && monthFirst >= Times * dayFirst;
        if (!isDayFirst && !isMonthFirst) return;
        for (var i = 0; i < _dates.Count; i++)
            if (_dates[i] is { Date.CanSwap: true } unsure) _dates[i] = (unsure.Place, Settled(unsure.Date, isMonthFirst));

        void Keep(Place place, double? behind)
        {
            foreach (var number in reader.Numbers)
            {
                if (place.Cell < 0) habit.Add(number); // those of cells are added when the whole table was seen
                _numbers.Add((place, number));
            }
            foreach (var printed in reader.Dates)
            {
                var date = printed;
                // A sheet counts days, and so knows which of the two it is.
                if (date.CanSwap && behind is > 61 and < 1_000_000 and var days && new DateOnly(1899, 12, 30).AddDays((int)days) is var known && known.Year == date.Year)
                {
                    if (known.Month == date.Month && known.Day == date.Day) date = Settled(date, false); else if (known.Month == date.Day && known.Day == date.Month) date = Settled(date, true);
                }
                if (date.Order > 0) dayFirst++; else if (date.Order < 0) monthFirst++;
                _dates.Add((place, date));
            }
        }
    }

    private static PrintedDate Settled(PrintedDate date, bool isMonthFirst) =>
        isMonthFirst ? date with { CanSwap = false, Month = date.Day, Day = date.Month, Order = -1 } : date with { CanSwap = false, Order = 1 };

    public QuoteMatches Locate(decimal value, int most)
    {
        var found = new Found(this, most);
        foreach (var (place, number) in _numbers)
        {
            var says = number.Says(value);
            if (says == 0 && number.Behind != value)
            {
                var inFull = number.SaysInFull(value);
                if (inFull != 0) found.Add(inFull == 1 ? QuoteMatchKind.Normalized : QuoteMatchKind.Uncertain, place, number);
                continue;
            }
            found.Add(says switch { 1 => QuoteMatchKind.Exact, 2 => QuoteMatchKind.Uncertain, _ => QuoteMatchKind.Normalized }, place, number);
        }
        foreach (var pair in SpelledIndex.Of(_document).Alone)
            if (pair.Words.Value == value || pair.Words.IsPercentage && pair.Words.Value / 100 == value) found.Add(QuoteMatchKind.Normalized, pair.Place, pair.Words.Start, pair.Words.End);
        return found.Matches;
    }

    /// <summary>The numbers in words that have digits beside them, a currency, or "in words" before them.</summary>
    public IReadOnlyList<NumberInWords> InWords()
    {
        var (all, found) = (new List<NumberInWords>(), new Found(this, 0));
        foreach (var pair in SpelledIndex.Of(_document).Pairs)
        {
            var words = found.At(QuoteMatchKind.Exact, pair.Place, pair.Words.Start, pair.Words.End);
            if (pair.Digits is not { } digits) { all.Add(new(pair.Words.Value, words)); continue; }
            all.Add(new(pair.Words.Value, words)
            {
                Digits = pair.Agrees == true ? pair.Words.Value : pair.Said,
                DigitsPlace = found.At(QuoteMatchKind.Exact, pair.DigitsPlace, digits.Start, digits.End + digits.Word, digits.Under),
            });
        }
        return all;
    }

    /// <summary>Account, tax, register and other numbers, in their order.</summary>
    public IReadOnlyList<DocumentIdentifier> Identifiers()
    {
        var (reader, places, found, all) = (new IdentifierReader(), new Found(this, 0), new List<PrintedIdentifier>(), new List<DocumentIdentifier>());
        var before = "";
        for (var i = 0; i < _document.Blocks.Count; i++)
        {
            if (_document.Blocks[i] is not Table table)
            {
                var text = QuoteIndex.TextOf(_document.Blocks[i]);
                reader.Heading(before);
                Read(new(i, Whole), before = text);
                continue;
            }
            Read(new(i, Name), table.Name ?? "");
            var headings = new Dictionary<int, string>();
            var (row, left) = (-1, "");
            for (var c = 0; c < table.Cells.Count; c++)
            {
                var cell = table.Cells[c];
                var text = QuoteIndex.Shown(cell.Text, cell.Spans);
                if (cell.Row != row) (row, left) = (cell.Row, "");
                if (headings.TryGetValue(cell.Column, out var heading)) reader.Heading(heading); else headings[cell.Column] = text;
                reader.Heading(left);
                Read(new(i, c), left = text);
            }
            before = "";
        }
        return all;

        void Read(Place place, string text)
        {
            found.Clear();
            reader.Read(text, found);
            foreach (var one in found) all.Add(new(one.Kind, one.Value, places.At(QuoteMatchKind.Exact, place, one.Start, one.End)) { IsValid = one.IsValid, IsNamed = one.IsNamed });
        }
    }

    public QuoteMatches LocatePercentage(decimal value, int most)
    {
        var found = new Found(this, most);
        decimal? behind = value / 100 * 100 == value ? value / 100 : null; // a very small one would become 0
        foreach (var (place, number) in _numbers)
        {
            if (number.Of != 100) continue;
            var says = (number with { Of = 1 }).Says(value);
            if (says == 0 && (behind is null || number.Behind != behind)) continue;
            found.Add(says switch { 1 => QuoteMatchKind.Exact, 2 => QuoteMatchKind.Uncertain, _ => QuoteMatchKind.Normalized }, place, number);
        }
        foreach (var pair in SpelledIndex.Of(_document).Alone)
            if (pair.Words.IsPercentage && pair.Words.Value == value) found.Add(QuoteMatchKind.Normalized, pair.Place, pair.Words.Start, pair.Words.End);
        return found.Matches;
    }

    public QuoteMatches Locate(DateOnly value, int most)
    {
        var found = new Found(this, most);
        foreach (var (place, date) in _dates)
        {
            if (date.ShortYear ? value.Year is < 1900 or >= 2100 || date.Year % 100 != value.Year % 100 : date.Year != value.Year) continue;
            if ((date.Month != value.Month || date.Day != value.Day) && !(date.CanSwap && date.Month == value.Day && date.Day == value.Month)) continue;
            found.Add(date.ShortYear || date.CanSwap ? QuoteMatchKind.Uncertain : QuoteMatchKind.Exact, place, date.Start, date.End);
        }
        return found.Matches;
    }

    /// <summary>The places found so far, those that are sure first.</summary>
    private sealed class Found(ValueIndex index, int most)
    {
        private readonly List<QuoteMatch> _sure = [], _behind = [], _unsure = [];
        private readonly AreaFinder _finder = new(index._document, wholeNumbers: true);

        private bool _isComplete = true;

        public QuoteMatches Matches => new([.. _sure.Concat(_behind).Concat(_unsure).Take(most)], _isComplete && _sure.Count + _behind.Count + _unsure.Count <= most);

        /// <summary>A text with formats is put together anew each time it is asked for, and a long one may hold many numbers.</summary>
        private readonly Dictionary<Place, string> _texts = [];

        public void Add(QuoteMatchKind kind, Place place, in PrintedNumber number) => Add(kind, place, number.Start, number.End + number.Word, number.Under);

        public void Add(QuoteMatchKind kind, Place place, int start, int end, CellScale? under = null)
        {
            var list = kind switch { QuoteMatchKind.Exact => _sure, QuoteMatchKind.Normalized => _behind, _ => _unsure };
            if (list.Count >= most || _sure.Count >= most)
            {
                _isComplete = false;
                return;
            }
            list.Add(At(kind, place, start, end, under));
        }

        public QuoteMatch At(QuoteMatchKind kind, Place place, int start, int end, CellScale? under = null)
        {
            var block = index._document.Blocks[place.Block];
            var cell = place.Cell >= 0 ? ((Table)block).Cells[place.Cell] : null;
            if (!_texts.TryGetValue(place, out var text)) _texts[place] = text = cell is not null ? QuoteIndex.Shown(cell.Text, cell.Spans) : place.Cell == Name ? ((Table)block).Name! : QuoteIndex.TextOf(block);
            var areas = new List<PageArea>();
            if (place.Cell != Name) _finder.Find(areas, place.Block, cell is null ? null : place.Cell, text, start, end);
            var here = cell?.Page ?? block.Page;
            return new(kind, text[start..end])
            {
                Ranges = [place.Cell == Name ? new(place.Block, 0, 0) : new(place.Block, start, end - start) { Cell = cell is null ? null : place.Cell }],
                Areas = areas,
                IsRecognized = block.IsRecognized,
                Page = areas.Count > 0 ? areas[0].Page : here,
                LastPage = areas.Count > 0 ? areas[^1].Page : here,
                Scale = under is not { Noughts: > 0 } scale ? 1 : scale.IsSure ? scale.Times : null,
            };
        }
    }
}
