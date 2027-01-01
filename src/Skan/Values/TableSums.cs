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
    private const long MostWork = 10_000_000, ForNamed = MostWork / 4, MostPlaces = 2_000_000;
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
        /// <summary>Which row or column of the table it is.</summary>
        public required int Place { get; init; }

        /// <summary>The cell at each place; -1 where there is none.</summary>
        public required int[] Cells { get; init; }

        /// <summary>Their numbers, quick to add up; 0 where there is none.</summary>
        public required double[] Near { get; init; }
        public bool IsNamed { get; set; }

        /// <summary>Whether its name says that it is taken away: "Less: refunds".</summary>
        public bool IsTakenAway { get; set; }

        /// <summary>The line after its last part, when it is known to be a total: a total of totals does not count their parts again.</summary>
        public int? Behind { get; set; }

        /// <summary>The total that it is a part of. One that comes from below meets the parts of "A. Aktywa trwałe" before it gets to their total.</summary>
        public int? Owner { get; set; }
    }

    private readonly Table _table;
    private readonly decimal?[] _values;
    private readonly sbyte[] _places; // decimals that are printed
    private readonly double[] _rooms; // how far rounding may have moved each
    private readonly double _finest; // how many decimals the table has at most: a number says no more than its digits and these
    private readonly Dictionary<(int Cell, bool IsAcross), TableSum> _found = [];
    private readonly HashSet<int> _texts = [], _dashes = []; // rows without an amount: with some text, and with a dash where others have a number
    private long _left = MostWork;

    private TableSums(Table table, DecimalMark mark)
    {
        (_table, _values) = (table, TableNumbers.Of(table, mark));
        (_places, _rooms) = (new sbyte[_values.Length], new double[_values.Length]);
        for (var i = 0; i < _places.Length; i++)
        {
            if (_values[i] is not { } value) continue;
            _places[i] = IsExact(i) ? PlacesShown(value, table.Cells[i].Text) : (sbyte)Math.Min(value.Scale, (byte)MostPlacesShown);
            _finest = Math.Max(_finest, _places[i]);
            _rooms[i] = IsExact(i) && value.Scale <= _places[i] ? 0 : Units[_places[i]] / 2;
        }
    }

    /// <summary>Whether the number behind what is shown is known, as in a sheet. One that was typed there as text is as good as printed.</summary>
    private bool IsExact(int cell) => _table.Cells[cell].Number is not null;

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
        if (count == 0) return PlacesOfNought(text);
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

    /// <summary>"0.00" has two.</summary>
    private static sbyte PlacesOfNought(string text)
    {
        var digits = 0;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            if (text[i] == '0') digits++;
            else if (text[i] is '.' or ',' && digits > 0) return (sbyte)Math.Min(digits, MostPlacesShown);
        }
        return 0;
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
        if (Lines(isAcross) is not { Count: > 2 } lines) return;
        _left = MostWork;
        var places = lines[0].Cells.Length;
        (_sums, _sizes, _counts, _room, _columns, _explained) = (new double[places], new double[places], new int[places], new double[places], new Column[places], new double[places]);
        for (var t = 0; t < lines.Count; t++) Try(lines, t, -1, isAcross);
        var isOver = false;
        for (var t = lines.Count - 1; t >= 0; t--)
        {
            if (lines[t].Behind is not null) continue;
            Try(lines, t, 1, isAcross);
            isOver |= lines[t].Behind is not null;
        }
        // "AKTYWA RAZEM" at the end of a balance whose other totals stand over their parts.
        for (var t = 0; t < lines.Count && isOver; t++) if (lines[t].Behind is null) Try(lines, t, -1, isAcross);
    }

    // ---- The lines of a table

    private List<Line>? Lines(bool isAcross)
    {
        var cells = _table.Cells;
        // Shares are no amounts: "Udział %" over a column or "Marża (%)" before a row. "VAT 23%" is the name of an amount.
        var (ratioRows, ratioColumns) = (new HashSet<int>(), new HashSet<int>());
        for (var i = 0; i < cells.Count; i++)
            if (_values[i] is null && IsShare(cells[i].Text)) (cells[i].Column == 0 && cells[i].Row > 0 ? ratioRows : ratioColumns).Add(cells[i].Column == 0 && cells[i].Row > 0 ? cells[i].Row : cells[i].Column);
        // Only rows and columns that hold a number count, and a sheet with a few numbers far from each other has none of ours.
        var (rows, columns, numbers) = (new SortedSet<int>(), new SortedSet<int>(), 0L);
        for (var i = 0; i < cells.Count; i++)
        {
            if (!IsAmount(i)) continue;
            rows.Add(cells[i].Row);
            columns.Add(cells[i].Column);
            numbers++;
        }
        if ((long)rows.Count * columns.Count > Math.Min(MostPlaces, FewPlaces + MostPlacesForOne * numbers)) return null;
        var (rowAt, columnAt) = (Numbered(rows), Numbered(columns));
        var (lineAt, placeAt) = isAcross ? (columnAt, rowAt) : (rowAt, columnAt);
        if (lineAt.Count < 3) return null;
        var lines = new List<Line>(lineAt.Count);
        foreach (var at in isAcross ? columns : rows)
        {
            var line = new Line { Place = at, Cells = new int[placeAt.Count], Near = new double[placeAt.Count] };
            Array.Fill(line.Cells, -1);
            lines.Add(line);
        }
        for (var i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var (own, other) = isAcross ? (cell.Column, cell.Row) : (cell.Row, cell.Column);
            if (!lineAt.TryGetValue(own, out var at))
            {
                if (!isAcross && !string.IsNullOrWhiteSpace(cell.Text)) (IsEmpty(cell.Text) ? _dashes : _texts).Add(own);
                continue;
            }
            if (_values[i] is null && cell.Text.Length is > 0 and < MostNames)
            {
                if (!lines[at].IsNamed) lines[at].IsNamed = IsTotal(cell.Text);
                if (!lines[at].IsTakenAway) lines[at].IsTakenAway = IsTakenAway(cell.Text);
            }
            if (!placeAt.TryGetValue(other, out var place) || _values[i] is not null && !IsAmount(i)) continue;
            lines[at].Cells[place] = i;
            if (ValueAt(lines[at], place) is { } value) lines[at].Near[place] = (double)value;
        }
        return lines;

        bool IsAmount(int cell) => _values[cell] is not null && !ratioRows.Contains(cells[cell].Row) && !ratioColumns.Contains(cells[cell].Column) && !(cells[cell].Text.Length < MostNames && cells[cell].Text.Contains('%'));
    }

    private static bool IsShare(string text)
    {
        if (text.Length >= MostNames) return false;
        for (var at = text.IndexOf('%'); at >= 0; at = text.IndexOf('%', at + 1))
        {
            var before = at - 1;
            while (before >= 0 && char.IsWhiteSpace(text[before])) before--;
            if (before < 0 || !char.IsAsciiDigit(text[before])) return true;
        }
        return false;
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

    private static bool IsTakenAway(string text)
    {
        var name = text.AsSpan().TrimStart(" \t\u00A0-\u2013(");
        foreach (var word in (ReadOnlySpan<string>)["less", "minus", "deduct", "pomniejsz", "abzüglich", "abzgl", "./."])
            if (name.StartsWith(word, StringComparison.OrdinalIgnoreCase) && (word.Length > 5 || name.Length == word.Length || !char.IsLetter(name[word.Length]))) return true;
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
        private int _printed;
        private decimal _hidden, _wide;
        private bool _hasFraction;

        public void Add(decimal value, sbyte places, bool isExact)
        {
            var hidden = isExact && value.Scale <= places ? 0 : UnitOf(places) / 2;
            _wide += hidden;
            if (value == 0) return;
            (Least, Most) = Count == 0 ? (value, value) : (Math.Min(Least, value), Math.Max(Most, value));
            Sum += value;
            Count++;
            _places = Math.Max(_places, places);
            if (isExact) _hidden += hidden; else _printed++;
            _hasFraction |= value.Scale > 0;
        }

        /// <summary>The last digit that is printed, here or in the total: 0.1 where 1.5 and 2 are added.</summary>
        public readonly decimal Unit(sbyte places) => UnitOf(Math.Max(_places, places));

        /// <summary>
        /// How far a sum of rounded numbers may be from the rounded sum. A sheet holds the numbers behind what it shows, and one that it shows in full was not rounded. Elsewhere all that is known is how many
        /// decimals are printed: 120.4 and 30.4 may well give 151.
        /// </summary>
        public readonly decimal Room(decimal printed, sbyte places, bool isExact) => _hidden + Unit(places) * _printed / 2 + OfTotal(printed, places, isExact);

        /// <summary>The same when nothing is taken for granted: 2 000 beside 150.5 may be 2 000.4, and a nought 0.4. What is farther away than this was not rounded.</summary>
        public readonly decimal Wide(decimal printed, sbyte places, bool isExact) => _wide + OfTotal(printed, places, isExact);

        private readonly decimal OfTotal(decimal printed, sbyte places, bool isExact) =>
            (isExact && printed.Scale <= places ? 0 : UnitOf(places) / 2) + (_hasFraction || printed.Scale > 0 ? Math.Abs(printed) / Exactness : 0);

        private const decimal Exactness = 10_000_000_000_000m; // of a double with a fraction, after a few hundred have been added

        private static decimal UnitOf(sbyte places) => new(1, 0, 0, false, (byte)places);

        /// <summary>Whether a number may be meant as the sum and be wrong. An average or a share stands between its parts, and a sum of numbers of one sign does not.</summary>
        public readonly bool IsNear(decimal printed) => Sum != 0 && printed > 0 == Sum > 0 && Math.Abs(printed) * 5 > Math.Abs(Sum) * 3 && Math.Abs(printed) * 3 < Math.Abs(Sum) * 5 && !IsBetween(printed);

        /// <summary>Whether all parts have one sign and a number is not beyond the largest of them.</summary>
        public readonly bool IsBetween(decimal printed) => Least > 0 && printed <= Most || Most < 0 && printed >= Least;

        /// <summary>Whether a number lies among the parts and nought.</summary>
        public readonly bool MayBeAverage(decimal printed) => printed <= Math.Max(0, Most) && printed >= Math.Min(0, Least);

        /// <summary>Whether a number has digits enough that it is worth a doubt: 5 under 4 and 4 may be anything.</summary>
        public readonly bool IsLong(decimal printed, sbyte places) => Math.Abs(printed) >= 100 * Unit(places);
    }

    // For each column: what the parts give so far, and how good the best group of parts is that explains its number.
    private double[] _sums = [], _sizes = [], _room = [], _explained = [];
    private int[] _counts = [];
    private Column[] _columns = [];

    private void Try(List<Line> lines, int at, int step, bool isAcross)
    {
        var (total, places) = (lines[at], _columns.Length);
        // What is called a total is looked at in the largest table.
        if (_left < (total.IsNamed ? 0 : ForNamed)) return;
        _left -= places;
        var (sums, sizes, counts, rooms) = (_sums, _sizes, _counts, _room);
        Array.Clear(sums);
        Array.Clear(sizes);
        Array.Clear(counts);
        Array.Clear(rooms);
        Array.Clear(_explained);
        Array.Clear(_columns);
        _parts.Clear();
        _best.Clear();
        var (bestEvidence, added, populated, tries, enough) = (0d, 0, 0, 0, total.IsNamed ? EnoughNamed : Enough);
        foreach (var number in total.Near) if (number != 0) populated++;
        var (isWhole, matches) = (false, 0);
        var limit = total.IsNamed ? MostParts : MostPartsUnnamed;
        for (var i = at + step; i >= 0 && i < lines.Count && _parts.Count < limit;)
        {
            if ((_left -= places) < 0) break;
            while (lines[i].Owner is { } owner && (owner - i) * step > 0 && owner != total.Owner) i = owner;
            var part = lines[i];
            _parts.Add(i);
            var hope = -Math.Log10(_parts.Count);
            for (var p = 0; p < places; p++)
            {
                if (part.Near[p] != 0)
                {
                    sums[p] += part.Near[p];
                    sizes[p] += Math.Abs(part.Near[p]);
                    rooms[p] += _rooms[part.Cells[p]];
                    counts[p]++;
                }
                // At least as much as rounding can do, also that of a double. The few that pass are added up exactly.
                if (counts[p] > 1 && total.Near[p] != 0 && Math.Abs(total.Near[p] - sums[p]) <= rooms[p] + _rooms[total.Cells[p]] + Math.Abs(total.Near[p]) * 1e-8 + sizes[p] * 1e-12)
                    hope += Math.Max(0, Math.Log10(Math.Abs(total.Near[p])) + _finest);
            }
            var last = part.Behind is { } under && (under - i) * step > 0 ? under - step : i;
            // A total whose parts stand on the same side stands for them.
            i = part.Behind is { } behind && (behind - i) * step > 0 ? behind : i + step;
            if (hope < enough / 2) continue; // not even worth a doubt about another group
            if (++tries > MostTries) break;
            if ((_left -= 4L * (_parts.Count - added + 1) * places) < 0) break; // decimals take longer
            for (; added < _parts.Count; added++) Add(lines[_parts[added]]);
            var found = Weigh(total);
            // The more groups are tried, the sooner one fits by chance; the one that goes up to the last total or heading is no guess.
            var evidence = found.Evidence - Math.Min(Math.Log10(_parts.Count), total.IsNamed && IsWhole(lines, at, last, i, isAcross) ? Whole : double.MaxValue);
            Explain(total, evidence);
            if (evidence <= bestEvidence || !IsTotal(found, total.IsNamed, isAcross)) continue;
            // Lines beyond a heading are parts when all of it adds up, and no reason for a doubt.
            if (found.Differing > 0 && !isAcross && IsParted(total.Place, lines[_parts[0]].Place)) continue;
            bestEvidence = evidence;
            isWhole = !isAcross && total.IsNamed && IsWhole(lines, at, last, i, isAcross);
            matches = found.Matches;
            _best.Clear();
            _best.AddRange(_parts);
            if (found.Matches == populated) break;
        }
        if (_best.Count == 0 || bestEvidence < enough) return;
        Array.Clear(_columns);
        foreach (var i in _best) Add(lines[i]);
        // When other parts give the number of a column that these do not, one of the two columns is wrong, and nobody knows which.
        for (var p = 0; p < places; p++) if (_explained[p] >= bestEvidence - Comparable && Gap(total, p).Differs) return;
        total.Behind = lines[_best[^1]].Behind is { } end && (end - _best[^1]) * step > 0 ? end : _best[^1] + step;
        foreach (var i in _best) lines[i].Owner ??= at;
        Keep(lines, total, bestEvidence, isAcross, isWhole, matches);
    }

    /// <summary>Whether a group of lines ends where one would end it who reads the table: at its edge, at another total or at a heading.</summary>
    private bool IsWhole(List<Line> lines, int at, int last, int next, bool isAcross) => (isAcross || !IsParted(lines[at].Place, lines[_parts[0]].Place)) &&
        (next < 0 || next >= lines.Count || lines[next].IsNamed || lines[next].Behind is not null || Math.Abs(lines[next].Place - lines[last].Place) > 1 || !isAcross && lines[next].Place < _table.HeaderRows);

    /// <summary>Whether a heading stands between a total and the line next to it: then that line is of another group.</summary>
    private bool IsParted(int total, int part)
    {
        var (from, to) = (Math.Min(total, part), Math.Max(total, part));
        if (to - from > MostBetween) return true;
        for (var row = from + 1; row < to; row++) if (_texts.Contains(row) && !_dashes.Contains(row)) return true;
        return false;
    }

    private const int MostBetween = 20;

    private const double Whole = 0.3; // as if two groups had been tried
    private const double Comparable = 1;
    private const int MostTries = 24; // groups of parts for one total that are added up exactly

    private static readonly double[] Units = [1, 0.1, 0.01, 0.001, 0.0001, 0.00001, 0.000001];

    private void Add(Line part)
    {
        for (var p = 0; p < _columns.Length; p++) if (ValueAt(part, p) is { } value) _columns[p].Add(value, _places[part.Cells[p]], IsExact(part.Cells[p]));
    }

    /// <summary>Whether the number of a column is the sum, or is meant to be and differs. Neither, when it is another thing or nobody can tell.</summary>
    private (bool Fits, bool Differs) Gap(Line total, int place, bool isSure = false)
    {
        ref readonly var column = ref _columns[place];
        if (column.Count < 2 || ValueAt(total, place) is not { } printed) return default;
        var (cell, gap) = (total.Cells[place], Math.Abs(printed - column.Sum));
        if (gap <= column.Room(printed, _places[cell], IsExact(cell))) return (true, false);
        return (false, gap > column.Wide(printed, _places[cell], IsExact(cell)) && (column.IsNear(printed) || isSure && gap * 100 < Math.Abs(column.Sum)));
    }

    /// <summary>Whether a total is another number than its only part, and still near to it.</summary>
    private bool IsOther(in Column column, Line total, int place)
    {
        var (cell, printed) = (total.Cells[place], ValueAt(total, place) ?? 0);
        var gap = Math.Abs(printed - column.Sum);
        return gap > column.Wide(printed, _places[cell], IsExact(cell)) && gap * 5 < Math.Abs(column.Sum);
    }

    /// <summary>Whether a number is one total of its line by another, as an average price is: that stands between its parts, and near to their sum when one of them is much the largest.</summary>
    private bool IsRatio(Line total, int place)
    {
        var (places, printed) = (Math.Min(total.Near.Length, MostForRatio), Math.Abs(total.Near[place]));
        if ((_left -= places * places) < 0) return true;
        var room = Units[_places[total.Cells[place]]];
        for (var a = 0; a < places; a++)
            for (var b = 0; b < places; b++)
            {
                if (a == place || b == place || a == b || total.Near[a] == 0 || total.Near[b] == 0) continue;
                var ratio = Math.Abs(total.Near[a] / total.Near[b]);
                if (Math.Abs(ratio - printed) <= room || Math.Abs(ratio * 100 - printed) <= room || Math.Abs(ratio * 1000 - printed) <= room) return true;
            }
        return false;
    }

    private const int MostForRatio = 64;

    /// <summary>Whether the gap is gone when the lines that say so are taken away.</summary>
    private bool IsLessSome(List<Line> lines, int place, decimal gap, decimal room)
    {
        var less = 0m;
        foreach (var i in _best) if (lines[i].IsTakenAway && ValueAt(lines[i], place) is { } value and > 0) less += value;
        return less > 0 && Math.Abs(gap + 2 * less) <= room;
    }

    /// <summary>Whether the gap is that of one line, or of two or three that are not proven to be parts, left out or taken away. With more of them nobody can tell.</summary>
    private bool MayBeWithout(List<Line> lines, bool[] proven, int place, decimal gap, decimal room)
    {
        Span<decimal> unsure = stackalloc decimal[MostUnsure];
        var count = 0;
        for (var k = 0; k < proven.Length; k++)
        {
            if (ValueAt(lines[_best[k]], place) is not { } value || value == 0) continue;
            if (Math.Abs(gap + value) <= room) return true;
            if (proven[k]) continue;
            if (count == unsure.Length) return true;
            unsure[count++] = value;
        }
        for (int which = 1, all = (int)Math.Pow(3, count); which < all; which++)
        {
            var left = gap;
            for (int i = 0, how = which; i < count; i++, how /= 3) left += how % 3 * unsure[i];
            if (Math.Abs(left) <= room) return true;
        }
        return false;
    }

    private const int MostUnsure = 3;

    private void Explain(Line total, double evidence)
    {
        for (var p = 0; p < _explained.Length; p++)
            if (evidence > _explained[p] && Gap(total, p).Fits) _explained[p] = evidence;
    }

    /// <param name="Matches">Columns in which the number is the sum.</param>
    /// <param name="Differing">Those in which it is not, but near.</param>
    /// <param name="Mistakes">How many mistakes that takes. A wrong number is wrong by the same in the column that adds up the others.</param>
    /// <param name="All">All columns with a number here and two in the parts.</param>
    /// <param name="Evidence">How many digits agree.</param>
    private readonly record struct Found(int Matches, int Differing, int Mistakes, int All, double Evidence);

    /// <summary>Whether so many columns agree, and so few do not, that the line is a total.</summary>
    private static bool IsTotal(Found found, bool isNamed, bool isAcross)
    {
        if (found.Matches == 0 || found.Mistakes > Math.Clamp(found.Matches / 4, 1, MostOthers) || found.Differing > Math.Max(1, found.Matches)) return false;
        if (isAcross && found.Matches < 3 && found.Mistakes > 0) return false;
        // Without a name most columns have to be sums: a year in which one number is that of the two before is no total of them.
        return isNamed || found.Matches * 2 >= found.All && (found.Mistakes == 0 || found.Matches > 1);
    }

    private Found Weigh(Line total)
    {
        var (matches, differing, mistakes, all, evidence) = (0, 0, 0, 0, 0d);
        Span<decimal> gaps = stackalloc decimal[MostOthers + 1];
        for (var p = 0; p < _columns.Length; p++)
        {
            ref readonly var column = ref _columns[p];
            if (column.Count < 2 || ValueAt(total, p) is not { } printed || printed == 0) continue;
            all++;
            var (cell, gap, kind) = (total.Cells[p], printed - column.Sum, Gap(total, p));
            var (room, unit) = (column.Room(printed, _places[cell], IsExact(cell)), column.Unit(_places[cell]));
            if (kind.Fits)
            {
                matches++;
                // Digits that rounding may change say nothing.
                evidence += Math.Max(0, Math.Log10((double)(Math.Abs(printed) / Math.Max(unit, Math.Abs(gap) < unit ? 0 : 2 * room))));
            }
            else if (kind.Differs)
            {
                differing++;
                var isNew = mistakes <= MostOthers;
                foreach (var other in gaps[..Math.Min(mistakes, gaps.Length)]) isNew &= Math.Abs(other - gap) > room;
                if (isNew) gaps[mistakes++] = gap;
            }
        }
        return new(matches, differing, mistakes, all, evidence);
    }

    private void Keep(List<Line> lines, Line total, double evidence, bool isAcross, bool isWholeGroup, int matches)
    {
        // Parts that are empty or nought in every column that adds up are not proven to be parts: a line of details under one of the others looks the same.
        _left -= (long)_best.Count * _columns.Length;
        var (proven, dashed) = (new bool[_best.Count], new bool[_best.Count]);
        for (var p = 0; p < _columns.Length; p++)
        {
            if (total.Near[p] == 0 || !Gap(total, p).Fits) continue;
            for (var k = 0; k < proven.Length; k++)
            {
                proven[k] |= lines[_best[k]].Near[p] != 0;
                dashed[k] |= lines[_best[k]].Cells[p] is >= 0 and var at && _table.Cells[at].Text is var text && !string.IsNullOrWhiteSpace(text) && (_values[at] is not null || IsEmpty(text)); // and not "n/a"
            }
        }
        var mayDoubt = evidence >= (isWholeGroup ? EnoughNamed : total.IsNamed ? ForDoubtNamed : ForDoubt);
        for (var p = 0; p < _columns.Length; p++)
        {
            ref readonly var column = ref _columns[p];
            if (column.Count == 0 || ValueAt(total, p) is not { } printed) continue;
            // Where there is one part, its total is the same number: worth a word only when it is not, and when other columns leave no doubt that this is a total.
            if (column.Count == 1 && !(isWholeGroup && matches > 1 && IsOther(column, total, p))) continue;
            var cell = total.Cells[p];
            var (parts, isWhole, isDashed, hasNought) = (new List<int>(column.Count), true, false, false);
            for (var k = 0; k < _best.Count; k++)
            {
                var (i, part) = (_best[k], lines[_best[k]].Cells[p]);
                if (ValueAt(lines[i], p) is not { } value) { isWhole &= part < 0 || IsEmpty(_table.Cells[part].Text); continue; }
                if (value == 0) { hasNought = true; continue; }
                parts.Add(part);
                isWhole &= proven[k] || dashed[k] && isWholeGroup;
                isDashed |= !proven[k];
            }
            var (sum, kind) = (column.Sum, column.Count == 1 ? (Fits: false, Differs: true) : Gap(total, p, isWholeGroup));
            var addsUp = kind.Fits;
            if (!addsUp && Array.IndexOf(proven, false) >= 0)
            {
                // "of which in the tower", empty in the other years: without such lines it may add up.
                var (rest, surely) = (new Column(), new List<int>());
                for (var k = 0; k < _best.Count; k++)
                {
                    if (!proven[k] || ValueAt(lines[_best[k]], p) is not { } value || value == 0) continue;
                    var part = lines[_best[k]].Cells[p];
                    rest.Add(value, _places[part], IsExact(part));
                    surely.Add(part);
                }
                if (rest.Count > 1 && Math.Abs(printed - rest.Sum) <= rest.Room(printed, _places[cell], IsExact(cell))) (addsUp, sum, parts) = (true, rest.Sum, surely);
            }
            // A line with a dash where the others add up may be a part or "of which": the number is wrong when it is neither the sum with it nor that without it.
            if (!addsUp && isWhole && isDashed) isWhole = !MayBeWithout(lines, proven, p, printed - sum, column.Wide(printed, _places[cell], IsExact(cell)));
            // An average counts the noughts too, and stands between the least and the most.
            if (!addsUp && column.MayBeAverage(printed) && (column.Count == 1 && hasNought || IsRatio(total, p))) continue;
            if (!addsUp && IsLessSome(lines, p, printed - sum, column.Wide(printed, _places[cell], IsExact(cell)))) continue;
            // What a sheet works out itself is no mistake of addition, whatever the formula adds up; nor is what other parts explain nearly as well.
            if (!addsUp && !(mayDoubt && kind.Differs && isWhole && _table.Cells[cell].Formula is null && _explained[p] * 2 < evidence && column.IsLong(printed, _places[cell]))) continue;
            var found = new TableSum(cell, printed, IsExact(cell) ? Math.Round(sum, MostPlacesShown) : sum) { Parts = parts, AddsUp = addsUp, IsAcross = isAcross };
            // With the parts over it, or with those under it: one is enough.
            if (!_found.TryGetValue((cell, isAcross), out var known) || !known.AddsUp && addsUp) _found[(cell, isAcross)] = found;
        }
    }

    private static bool IsEmpty(string text)
    {
        foreach (var letter in text) if (!char.IsWhiteSpace(letter) && !DateReader.IsDash(letter)) return false;
        return true;
    }
}
