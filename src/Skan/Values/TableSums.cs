using System.Runtime.CompilerServices;
using Skan.Reading;

namespace Skan.Values;

/// <summary>
/// Finds the numbers of a table that are the sum of others. Nothing in a file says so, and "Total" is often left out, so the numbers themselves have to: a line is a total when it is the sum of the lines
/// over or under it in most of its columns, and the numbers are long enough that this is no accident. Only then a column in which it is not so is worth a word.
/// </summary>
internal sealed class TableSums
{
    private const int MostParts = 400, MostPartsUnnamed = 60, MostNames = 200;
    private const long MostWork = 10_000_000, MostPlaces = 2_000_000;
    private const int FewPlaces = 10_000, MostPlacesForOne = 40; // a table that is nearly empty is not worth its room
    private const decimal Largest = 1_000_000_000_000_000_000m;
    private const int MostOthers = 3; // somebody adds up wrongly once or twice; a line that differs in ten columns is no sum
    private const double Enough = 5, EnoughNamed = 3, ForDoubt = 6, ForDoubtNamed = 3.3;

    private static readonly string[] Names =
    [
        "razem", "suma", "sumy", "ogółem", "łącznie", "łączna", "łączny", "total", "totals", "sum", "subtotal", "sub-total", "aggregate", "overall", "gesamt", "summe", "zwischensumme", "insgesamt", "gesamtbetrag", "brutto", "gross", "totaux", "totale", "celkem", "spolu",
    ];

    /// <summary>A line of numbers: a row, or a column when the table is looked at from the side.</summary>
    private sealed class Line
    {
        /// <summary>The cell at each place; -1 where there is none.</summary>
        public required int[] Cells { get; init; }

        /// <summary>Their numbers, quick to add up; 0 where there is none.</summary>
        public required double[] Near { get; init; }
        public bool IsNamed { get; set; }

        /// <summary>The line after its last part, when it is known to be a total: a total of totals does not count their parts again.</summary>
        public int? Behind { get; set; }
    }

    private readonly Table _table;
    private readonly decimal?[] _values;
    private readonly sbyte[] _places; // decimals that are printed
    private readonly double[] _rooms; // how far rounding may have moved each
    private readonly bool _isSheet;
    private readonly Dictionary<(int Cell, bool IsAcross), TableSum> _found = [];
    private long _left = MostWork;

    private TableSums(Table table, DecimalMark mark)
    {
        (_table, _values) = (table, TableNumbers.Of(table, mark));
        _isSheet = table.Cells.Any(c => c.Number is not null);
        (_places, _rooms) = (new sbyte[_values.Length], new double[_values.Length]);
        for (var i = 0; i < _places.Length; i++)
        {
            if (_values[i] is not { } value) continue;
            _places[i] = table.Cells[i].Number is not null && value.Scale > 0 ? PlacesShown(value, table.Cells[i].Text) : (sbyte)Math.Min(value.Scale, (byte)MostPlacesShown);
            _rooms[i] = _isSheet && value.Scale <= _places[i] ? 0 : Units[_places[i]] / 2;
        }
    }

    /// <summary>How many decimals a cell of a sheet shows of a number that has more.</summary>
    private static sbyte PlacesShown(decimal value, string text)
    {
        if (Math.Abs(value) >= Largest) return 0;
        Span<char> digits = stackalloc char[MostDigits], rounded = stackalloc char[MostDigits];
        var count = 0;
        foreach (var letter in text)
        {
            if (!char.IsAsciiDigit(letter) || count == 0 && letter == '0') continue;
            if (count == MostDigits) return MostPlacesShown;
            digits[count++] = letter;
        }
        Span<char> written = stackalloc char[2 * MostDigits];
        for (sbyte places = 0; places <= MostPlacesShown; places++)
        {
            var round = Math.Round(Math.Abs(value), places, MidpointRounding.AwayFromZero);
            if (!round.TryFormat(written, out var length, "F" + places, System.Globalization.CultureInfo.InvariantCulture)) continue;
            var same = 0;
            foreach (var letter in written[..length]) if (char.IsAsciiDigit(letter) && !(same == 0 && letter == '0') && same < MostDigits) rounded[same++] = letter;
            if (rounded[..same].SequenceEqual(digits[..count])) return places;
        }
        return MostPlacesShown;
    }

    private const int MostDigits = 32, MostPlacesShown = 6;

    private sealed record Answer(DecimalMark Mark, IReadOnlyList<TableSum> Sums);

    private static readonly ConditionalWeakTable<Table, Answer> Known = [];

    public static IReadOnlyList<TableSum> Of(Table table, DecimalMark mark)
    {
        if (Known.TryGetValue(table, out var known) && known.Mark == mark) return known.Sums;
        var sums = new TableSums(table, mark);
        sums.Look(isAcross: false);
        sums.Look(isAcross: true);
        var found = Listed<TableSum>.Of([.. sums._found.Values.OrderBy(s => s.Cell).ThenBy(s => s.IsAcross)]);
        Known.AddOrUpdate(table, new(mark, found));
        return found;
    }

    private void Look(bool isAcross)
    {
        if (Lines(isAcross) is not { } lines) return;
        var places = lines.Count > 0 ? lines[0].Cells.Length : 0;
        (_sums, _counts, _room, _columns, _explained) = (new double[places], new int[places], new double[places], new Column[places], new double[places]);
        for (var t = 0; t < lines.Count && _left > 0; t++) Try(lines, t, -1, places, isAcross);
        for (var t = lines.Count - 1; t >= 0 && _left > 0; t--) if (lines[t].Behind is null) Try(lines, t, 1, places, isAcross);
    }

    // ---- The lines of a table

    private List<Line>? Lines(bool isAcross)
    {
        var cells = _table.Cells;
        // Only rows and columns that hold a number count, and a sheet with a few numbers far from each other has none of ours.
        var (rows, columns, ratios, numbers) = (new SortedSet<int>(), new SortedSet<int>(), new HashSet<int>(), 0L);
        for (var i = 0; i < cells.Count; i++)
        {
            if (_values[i] is not null) { rows.Add(cells[i].Row); columns.Add(cells[i].Column); numbers++; }
            if (cells[i].Text.Length < MostNames && cells[i].Text.Contains('%')) ratios.Add(cells[i].Column);
        }
        columns.ExceptWith(ratios);
        if (rows.Count == 0 || columns.Count == 0 || (long)rows.Count * columns.Count > Math.Min(MostPlaces, FewPlaces + MostPlacesForOne * numbers)) return null;
        var (rowAt, columnAt) = (Numbered(rows), Numbered(columns));
        var (lineAt, placeAt) = isAcross ? (columnAt, rowAt) : (rowAt, columnAt);
        var lines = new List<Line>(lineAt.Count);
        for (var i = 0; i < lineAt.Count; i++)
        {
            var line = new Line { Cells = new int[placeAt.Count], Near = new double[placeAt.Count] };
            Array.Fill(line.Cells, -1);
            lines.Add(line);
        }
        for (var i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var (own, other) = isAcross ? (cell.Column, cell.Row) : (cell.Row, cell.Column);
            if (!lineAt.TryGetValue(own, out var at)) continue;
            if (_values[i] is null && !lines[at].IsNamed && cell.Text.Length is > 0 and < MostNames) lines[at].IsNamed = IsTotal(cell.Text);
            if (!placeAt.TryGetValue(other, out var place)) continue;
            lines[at].Cells[place] = i;
            if (ValueAt(lines[at], place) is { } value) lines[at].Near[place] = (double)value;
        }
        return lines;
    }

    private decimal? ValueAt(Line line, int place) => line.Cells[place] is >= 0 and var cell && _values[cell] is { } value && Math.Abs(value) < Largest ? value : null;

    private static Dictionary<int, int> Numbered(SortedSet<int> from)
    {
        var numbers = new Dictionary<int, int>(from.Count);
        foreach (var one in from) numbers[one] = numbers.Count;
        return numbers;
    }

    private static bool IsTotal(string text)
    {
        for (var at = 0; at < text.Length;)
        {
            var from = at;
            while (at < text.Length && (char.IsLetter(text[at]) || text[at] == '-' && at > from)) at++;
            if (at > from)
                foreach (var name in Names) if (text.AsSpan(from, at - from).Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            if (at == from) at++;
        }
        return false;
    }

    // ---- One line that may be a total

    private readonly List<int> _parts = [], _best = [];

    /// <summary>What the parts of a total give in one of its columns.</summary>
    private struct Column
    {
        public decimal Sum, Least, Most;
        public int Count;
        private sbyte _places;
        private decimal _hidden;
        private bool _hasFraction;

        public void Add(decimal value, sbyte places)
        {
            if (value == 0) return;
            (Least, Most) = Count == 0 ? (value, value) : (Math.Min(Least, value), Math.Max(Most, value));
            Sum += value;
            Count++;
            _places = Math.Max(_places, places);
            _hidden += Hidden(value, places);
            _hasFraction |= value.Scale > 0;
        }

        /// <summary>The last digit that is printed, here or in the total: 0.1 where 1.5 and 2 are added.</summary>
        public readonly decimal Unit(sbyte places) => UnitOf(Math.Max(_places, places));

        /// <summary>
        /// How far a sum of rounded numbers may be from the rounded sum. A sheet holds the numbers behind what it shows, and one that it shows in full was not rounded. Elsewhere all that is known is how many
        /// decimals are printed: 120.4 and 30.4 may well give 151.
        /// </summary>
        public readonly decimal Room(decimal printed, sbyte places, bool isSheet) => isSheet
            ? _hidden + Hidden(printed, places) + (_hasFraction || printed.Scale > 0 ? Math.Abs(printed) / Exactness : 0) : (Unit(places) * Count + UnitOf(places)) / 2;

        private const decimal Exactness = 10_000_000_000_000m; // of a double with a fraction, after a few hundred have been added

        private static decimal Hidden(decimal value, sbyte places) => value.Scale <= places ? 0 : UnitOf(places) / 2;

        private static decimal UnitOf(sbyte places) => new(1, 0, 0, false, (byte)places);

        /// <summary>Whether a number may be meant as the sum and be wrong. An average or a share stands between its parts, and a sum of numbers of one sign does not.</summary>
        public readonly bool IsNear(decimal printed) => Sum != 0 && printed > 0 == Sum > 0 && Math.Abs(printed) * 5 > Math.Abs(Sum) * 3 && Math.Abs(printed) * 3 < Math.Abs(Sum) * 5 && !(Least > 0 && printed <= Most) && !(Most < 0 && printed >= Least);

        /// <summary>Whether a number has digits enough that it is worth a doubt: 5 under 4 and 4 may be anything.</summary>
        public readonly bool IsLong(decimal printed, sbyte places) => Math.Abs(printed) >= 100 * Unit(places);
    }

    private sbyte PlacesOf(Line line, int place) => _places[line.Cells[place]];

    // For each column: what the parts give so far, and how good the best group of parts is that explains its number.
    private double[] _sums = [], _room = [], _explained = [];
    private int[] _counts = [];
    private Column[] _columns = [];

    private void Try(List<Line> lines, int at, int step, int places, bool isAcross)
    {
        var total = lines[at];
        if ((_left -= places) < 0) return;
        var (sums, counts, rooms) = (_sums, _counts, _room);
        Array.Clear(sums);
        Array.Clear(counts);
        Array.Clear(rooms);
        Array.Clear(_explained);
        _parts.Clear();
        _best.Clear();
        var bestEvidence = 0d;
        var limit = total.IsNamed ? MostParts : MostPartsUnnamed;
        for (var i = at + step; i >= 0 && i < lines.Count && _parts.Count < limit;)
        {
            if ((_left -= places) < 0) return;
            var part = lines[i];
            _parts.Add(i);
            var mayBe = false;
            for (var p = 0; p < places; p++)
            {
                if (part.Near[p] != 0)
                {
                    sums[p] += part.Near[p];
                    rooms[p] += _rooms[part.Cells[p]];
                    counts[p]++;
                }
                // At least as much as rounding can do. The few that pass are added up exactly.
                if (counts[p] > 1 && total.Near[p] != 0) mayBe |= Math.Abs(total.Near[p] - sums[p]) <= rooms[p] + _rooms[total.Cells[p]] + Math.Abs(total.Near[p]) * 1e-8;
            }
            // A total whose parts stand on the same side stands for them.
            i = part.Behind is { } behind && (behind - i) * step > 0 ? behind : i + step;
            if (!mayBe) continue;
            if ((_left -= 8L * _parts.Count * places) < 0) return; // decimals take longer
            Exact(lines, _parts);
            var (matches, others, evidence) = Weigh(total);
            evidence -= Math.Log10(_parts.Count);
            if (matches == 0 || evidence <= bestEvidence || others > Math.Clamp(matches / 4, 1, MostOthers) || isAcross && matches < 3 && others > 0) { Explain(total, evidence); continue; }
            Explain(total, evidence);
            bestEvidence = evidence;
            _best.Clear();
            _best.AddRange(_parts);
            if (others == 0 && evidence >= (total.IsNamed ? EnoughNamed : Enough)) break;
        }
        if (_best.Count == 0 || bestEvidence < (total.IsNamed ? EnoughNamed : Enough)) return;
        Exact(lines, _best);
        // When other parts give the number of a column that these do not, one of the two columns is wrong, and nobody knows which.
        for (var p = 0; p < places; p++) if (_explained[p] >= bestEvidence - Comparable && Gap(total, p) is { } gap && !gap.Fits && gap.IsNear) return;
        total.Behind = Next(lines, _best[^1], step);
        Keep(lines, total, bestEvidence >= (total.IsNamed ? ForDoubtNamed : ForDoubt), isAcross);
    }

    private const double Comparable = 1;

    private (bool Fits, bool IsNear)? Gap(Line total, int place)
    {
        ref readonly var column = ref _columns[place];
        if (column.Count < 2 || ValueAt(total, place) is not { } printed) return null;
        return (Math.Abs(printed - column.Sum) <= column.Room(printed, PlacesOf(total, place), _isSheet), column.IsNear(printed));
    }

    private void Explain(Line total, double evidence)
    {
        for (var p = 0; p < _explained.Length; p++)
            if (evidence > _explained[p] && Gap(total, p) is { Fits: true }) _explained[p] = evidence;
    }

    private static readonly double[] Units = [1, 0.1, 0.01, 0.001, 0.0001, 0.00001, 0.000001];

    private void Exact(List<Line> lines, List<int> parts)
    {
        Array.Clear(_columns);
        foreach (var i in parts)
            for (var p = 0; p < _columns.Length; p++) if (ValueAt(lines[i], p) is { } value) _columns[p].Add(value, PlacesOf(lines[i], p));
    }

    private static int Next(List<Line> lines, int last, int step) => lines[last].Behind is { } behind && (behind - last) * step > 0 ? behind : last + step;

    private (int Matches, int Others, double Evidence) Weigh(Line total)
    {
        var (matches, others, evidence) = (0, 0, 0d);
        // A wrong number is wrong by the same in the column that adds up the others, so one mistake is counted once.
        Span<decimal> gaps = stackalloc decimal[MostOthers + 1];
        for (var p = 0; p < _columns.Length; p++)
        {
            ref readonly var column = ref _columns[p];
            if (column.Count < 2 || ValueAt(total, p) is not { } printed || printed == 0) continue;
            var places = PlacesOf(total, p);
            var (room, unit, gap) = (column.Room(printed, places, _isSheet), column.Unit(places), Math.Abs(printed - column.Sum));
            if (gap <= room)
            {
                matches++;
                // How many digits agree; those that rounding may change say nothing.
                evidence += Math.Max(0, Math.Log10((double)(Math.Abs(printed) / Math.Max(unit, gap < unit ? 0 : 2 * room))));
            }
            else if (column.IsNear(printed) && others <= MostOthers)
            {
                var isNew = true;
                foreach (var other in gaps[..others]) isNew &= Math.Abs(other - (printed - column.Sum)) > room;
                if (isNew) gaps[others++] = printed - column.Sum;
            }
        }
        return (matches, others, evidence);
    }

    private void Keep(List<Line> lines, Line total, bool mayDoubt, bool isAcross)
    {
        // Parts that are empty or nought in every column that adds up are not proven to be parts: a line of details under one of the others looks the same.
        _left -= (long)_best.Count * _columns.Length;
        var proven = new bool[_best.Count];
        for (var p = 0; p < _columns.Length; p++)
        {
            if (total.Near[p] == 0 || Gap(total, p) is not { Fits: true }) continue;
            for (var k = 0; k < proven.Length; k++) proven[k] |= lines[_best[k]].Near[p] != 0;
        }
        for (var p = 0; p < _columns.Length; p++)
        {
            ref readonly var column = ref _columns[p];
            if (column.Count < 2 || ValueAt(total, p) is not { } printed) continue;
            var (parts, isWhole) = (new List<int>(column.Count), true);
            for (var k = 0; k < _best.Count; k++)
            {
                var i = _best[k];
                var cell = lines[i].Cells[p];
                if (ValueAt(lines[i], p) is not { } value) { isWhole &= cell < 0 || IsEmpty(_table.Cells[cell].Text); continue; }
                if (value == 0) continue;
                parts.Add(cell);
                isWhole &= proven[k];
            }
            // What a sheet works out itself is no mistake of addition, whatever the formula adds up.
            if (_table.Cells[total.Cells[p]].Formula is not null) isWhole = false;
            var sum = column.Sum;
            var addsUp = Math.Abs(printed - sum) <= column.Room(printed, PlacesOf(total, p), _isSheet);
            if (!addsUp && Array.IndexOf(proven, false) >= 0)
            {
                // "of which in the tower", empty in the other years: without such lines it may add up.
                var (rest, surely) = (new Column(), new List<int>());
                for (var k = 0; k < _best.Count; k++)
                {
                    if (!proven[k] || ValueAt(lines[_best[k]], p) is not { } value || value == 0) continue;
                    rest.Add(value, PlacesOf(lines[_best[k]], p));
                    surely.Add(lines[_best[k]].Cells[p]);
                }
                if (rest.Count > 1 && Math.Abs(printed - rest.Sum) <= rest.Room(printed, PlacesOf(total, p), _isSheet)) (addsUp, sum, parts) = (true, rest.Sum, surely);
            }
            if (!addsUp && !(mayDoubt && isWhole && _explained[p] == 0 && column.IsLong(printed, PlacesOf(total, p)) && column.IsNear(printed))) continue;
            var found = new TableSum(total.Cells[p], printed, _isSheet ? Math.Round(sum, MostPlacesShown) : sum) { Parts = parts, AddsUp = addsUp, IsAcross = isAcross };
            // With the parts over it, or with those under it: one is enough.
            if (!_found.TryGetValue((found.Cell, isAcross), out var known) || !known.AddsUp && addsUp) _found[(found.Cell, isAcross)] = found;
        }
    }

    private static bool IsEmpty(string text)
    {
        foreach (var letter in text) if (!char.IsWhiteSpace(letter) && !DateReader.IsDash(letter)) return false;
        return true;
    }
}
