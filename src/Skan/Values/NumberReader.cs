using System.Collections.Frozen;
using System.Globalization;

namespace Skan.Values;

/// <summary>
/// Finds numbers in a text. What only looks like one is left out: a part of a date, of an account, of a tax or phone number, of "A4" or "FV/12/2026". The text is gone through once,
/// and what stands around a number is looked at no further than a few dozen characters.
/// </summary>
internal sealed class NumberReader
{
    private const int MostDigits = 28, MostGroups = 4, FarBack = 24, MostSpaces = 12;

    /// <summary>Digits with single marks between them: 1.234,56.</summary>
    private readonly record struct Atom(int Start, int End, bool IsPlain, bool AfterBreak)
    {
        public int Length => End - Start;
    }

    // The two letters that stand for a country may belong to an account, so only currencies are here. Case matters: "try" and "all" are words.
    private static readonly FrozenSet<string> Currencies = FrozenSet.Create(StringComparer.Ordinal,
        "PLN", "EUR", "USD", "GBP", "CHF", "CZK", "SEK", "NOK", "DKK", "ISK", "HUF", "RON", "BGN", "RSD", "UAH", "RUB", "TRY", "JPY", "CNY", "HKD", "SGD", "KRW", "INR", "AUD", "CAD", "NZD", "ZAR", "BRL",
        "MXN", "ILS", "AED", "SAR", "THB", "IDR", "MYR", "PHP", "VND", "XDR", "TL", "zł", "zl", "ZŁ", "Zł", "gr", "Kč", "kč", "kr", "Kr", "Fr", "SFr", "Ft", "lei", "Rs", "euro", "Euro", "EURO", "eur", "Eur", "pln", "usd");

    private static readonly FrozenSet<string> Units = FrozenSet.Create(StringComparer.Ordinal,
        "kg", "dag", "mg", "km", "cm", "mm", "ml", "ha", "min", "sek", "szt", "tys", "mln", "mld", "bn", "Mio", "Mrd", "Tsd", "GB", "MB", "TB", "KB", "kB", "kW", "MW", "GW", "kWh", "MWh", "GWh", "kWp", "Hz", "kHz", "MHz", "GHz",
        "kV", "mA", "Wh", "Ah", "mAh", "Nm", "kN", "kPa", "MPa", "hPa", "px", "pt", "dpi", "osób", "os", "dni", "pcs", "kcal", "kJ", "MJ", "GJ", "lm");

    /// <summary>
    /// Words that stand for noughts, and how many. Only those that mean the same in every language that writes them so: "Billion" with a capital is a thousand times more in German than in
    /// English, and "m" and "k" are metres and names of articles, unless there is a currency with them.
    /// </summary>
    private static readonly FrozenDictionary<string, byte> Scales = new Dictionary<string, byte>(StringComparer.Ordinal)
    {
        ["tys"] = 3, ["TYS"] = 3, ["tysiąc"] = 3, ["tysiące"] = 3, ["tysiąca"] = 3, ["tysięcy"] = 3, ["thousand"] = 3, ["Thousand"] = 3, ["Tsd"] = 3, ["Tausend"] = 3, ["tausend"] = 3, ["tisíc"] = 3,
        ["mln"] = 6, ["MLN"] = 6, ["milion"] = 6, ["miliony"] = 6, ["miliona"] = 6, ["milionów"] = 6, ["million"] = 6, ["millions"] = 6, ["Million"] = 6, ["Millionen"] = 6, ["Mio"] = 6, ["mio"] = 6,
        ["mld"] = 9, ["MLD"] = 9, ["miliard"] = 9, ["miliardy"] = 9, ["miliarda"] = 9, ["miliardów"] = 9, ["bn"] = 9, ["billion"] = 9, ["billions"] = 9, ["Mrd"] = 9, ["mrd"] = 9, ["Milliarde"] = 9, ["Milliarden"] = 9, ["milliard"] = 9, ["milliards"] = 9,
        ["bilion"] = 12, ["biliony"] = 12, ["biliona"] = 12, ["bilionów"] = 12, ["Billionen"] = 12, ["trillion"] = 12, ["trillions"] = 12,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private const int LongestScale = 10;

    /// <summary>More would not fit into a decimal together with the noughts.</summary>
    private const decimal MostScaled = 1_000_000_000_000_000m;

    private static readonly FrozenSet<string> Identifiers = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "NIP", "REGON", "PESEL", "KRS", "BDO", "IBAN", "NRB", "BIC", "SWIFT", "tel", "telefon", "phone", "fax", "faks", "mobile", "kom", "konto", "konta", "rachunek", "rachunku", "account", "ISBN", "ISSN", "EAN", "VAT", "IČO", "DIČ", "USt", "SIREN", "SIRET", "NIF", "CIF");

    /// <summary>Words that name an account as well as an amount: "VAT 1 500", "saldo konta 50 000". After them only what is too long for an amount without a currency is a number of something.</summary>
    private static readonly FrozenSet<string> AlsoOfAmounts = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "konto", "konta", "rachunek", "rachunku", "account", "VAT", "USt");

    /// <summary>Currencies that are short forms, which some write with a dot: "Fr. 20", "20 zł.".</summary>
    private static readonly FrozenSet<string> Shortened = FrozenSet.Create(StringComparer.Ordinal, "zł", "zl", "ZŁ", "Zł", "gr", "Kč", "kč", "kr", "Kr", "Fr", "SFr", "Rs");

    private readonly List<Atom> _atoms = [];
    private readonly HashSet<int> _identifying = [];
    private List<PrintedNumber> _to = [];
    private List<PrintedDate> _dates = [];
    private int _date, _first, _last;
    private bool _isCell;

    /// <param name="text">The text.</param>
    /// <param name="isCell">Whether it is a cell of a table, where a number mostly stands alone.</param>
    /// <param name="dates">The dates in it, in order.</param>
    /// <param name="to">Where the numbers go.</param>
    public void Read(ReadOnlySpan<char> text, bool isCell, List<PrintedDate> dates, List<PrintedNumber> to)
    {
        (_to, _dates, _date, _isCell) = (to, dates, 0, isCell);
        (_first, _last) = (0, text.Length);
        while (_first < _last && char.IsWhiteSpace(text[_first])) _first++;
        while (_last > _first && (char.IsWhiteSpace(text[_last - 1]) || text[_last - 1] is '*' or '†' or '‡' || IsRaised(text[_last - 1]))) _last--;
        for (var i = 0; i < text.Length;)
        {
            var step = text[i..].IndexOfAnyInRange('0', '9');
            if (step < 0) break;
            i = Gather(text, i + step);
            i = Math.Max(i, Take(text));
        }
        Join(text);
    }

    /// <summary>Puts "1 mln 200 tys." together, and gives the 1.2 of "1.2–1.5 million" the noughts of its range.</summary>
    private void Join(ReadOnlySpan<char> text)
    {
        var kept = 0;
        for (var i = 0; i < _to.Count; i++)
        {
            var number = _to[i];
            if (number.IsPart && number.Noughts > 0)
            {
                var (sum, last) = (number with { Value = number.Value * number.Power, Noughts = 0 }, number);
                var parts = 1;
                while (i + 1 < _to.Count && _to[i + 1] is var next && IsNextPart(text, last, next))
                {
                    if (parts++ == 1) sum = sum with { First = sum.Value };
                    // "1 mln 500 zł" is more often said for a million and a half.
                    sum = sum with { Value = sum.Value + next.Value * next.Power, End = next.End, Word = next.Word, LastDigit = (short)(next.LastDigit + next.Noughts), Proves = next.Proves, Proof = next.Proof, IsLoose = parts > 2 && sum.IsLoose || next.Noughts == 0 && last.Noughts > 3 };
                    last = next;
                    i++;
                }
                if (parts > 1) number = Whole(text, sum);
            }
            else if (i + 1 < _to.Count && number is { Noughts: 0, Of: 1, Doubt: '\0' } && _to[i + 1] is { Noughts: > 0, Of: 1, Doubt: '\0' } end && number.Value > 0 && number.Value < end.Value && !(IsYear(number.Value) && IsYear(end.Value)) && RangeBetween(text, number.End, end.Start) is var range and > 0)
                number = number with { Noughts = end.Noughts, HasUnit = true, IsLoose = number.IsLoose || range == 2 };
            _to[kept++] = number;
        }
        _to.RemoveRange(kept, _to.Count - kept);
    }

    /// <summary>Whether a number goes on with what another counts: each part is less than one of the part before.</summary>
    private static bool IsNextPart(ReadOnlySpan<char> text, in PrintedNumber before, in PrintedNumber next) =>
        next is { IsPart: true, Sign: Sign.Plus, Doubt: '\0', Of: 1, Value: > 0 } && before is { Doubt: '\0', Of: 1, Value: >= 1 } && before.Value == decimal.Truncate(before.Value) && next.Noughts < before.Noughts
        && (next.Noughts > 0 || IsBeforeMoney(text, next.End) && !IsSmallCoin(text, next.End)) && next.Value * next.Power < before.Power && next.Start == before.End + before.Word + 1 && text[next.Start - 1] is not ('\n' or '\r' or '\t');

    private static bool IsYear(decimal value) => value is >= 1900 and < 2100 && value == decimal.Truncate(value);

    /// <summary>"10 tys. 50 gr" are not 10,050 of anything.</summary>
    private static bool IsSmallCoin(ReadOnlySpan<char> text, int at) => On(text, at) is var near && text[near..CurrencyAfter(text, near)] is "gr" or "gr.";

    /// <summary>Whether a currency follows that is not the one of the next number: the 2019 of "$5 million 2019 $6 million" is no dollars.</summary>
    private static bool IsBeforeMoney(ReadOnlySpan<char> text, int at) => On(text, at) is var near && CurrencyAfter(text, near) is var after && after > near && !IsDigit(text, On(text, after));

    /// <summary>An amount in parts with what stands around the whole of it.</summary>
    private PrintedNumber Whole(ReadOnlySpan<char> text, PrintedNumber number)
    {
        int left = Back(text, number.Start), right = On(text, number.End + number.Word);
        left = Back(text, CurrencyBefore(text, left));
        right = On(text, CurrencyAfter(text, right));
        if (left > 0 && text[left - 1] == '(' && right < text.Length && text[right] == ')')
        {
            var hasMoney = left < number.Start && !IsSpace(text[left]) || right > number.End + number.Word;
            (left, right) = (left - 1, right + 1);
            // Alone in a cell it is a loss, as with one number.
            if (number.Sign != Sign.Minus) number = number with { Sign = !_isCell || left > _first || right < _last ? Sign.PlusInBrackets : hasMoney ? Sign.Minus : Sign.Unsure };
        }
        return number with { IsPart = false, HasUnit = true, IsAll = left <= _first && right >= _last };
    }

    /// <summary>What stands between two numbers of a range: 1 for a dash right between them, 2 for a dash with spaces or a word, which now and then part two things; otherwise 0.</summary>
    private static int RangeBetween(ReadOnlySpan<char> text, int from, int to)
    {
        if (to - from is < 1 or > 12) return 0;
        to = CurrencyBefore(text, to) is var money && money > from ? money : to;
        var between = text[from..to];
        if (between.Length == 1 && DateReader.IsDash(between[0])) return 1;
        if (!IsSpace(between[0]) || !IsSpace(between[^1])) return 0;
        between = between.Trim();
        return between.Length == 1 && (DateReader.IsDash(between[0]) || between[0] == '\u2014') || between is "do" or "to" or "bis" ? 2 : 0;
    }

    private static bool IsSpace(char c) => c is ' ' or '\u00A0' or '\u202F' or '\u2009' or '\u2007' or '\u2008' or '\u2006' or '\u2005' or '\t' or '\n' or '\r';

    private static bool IsRaised(char c) => c is '²' or '³' or '¹' or >= '⁰' and <= '⁹' and not ('ⁱ' or '\u2072' or '\u2073');

    private static bool IsDigit(ReadOnlySpan<char> text, int at) => (uint)at < (uint)text.Length && char.IsAsciiDigit(text[at]);

    private static bool IsLetter(ReadOnlySpan<char> text, int at) => (uint)at < (uint)text.Length && char.IsLetter(text[at]);

    /// <summary>Takes the pieces from here on that only one space parts from each other.</summary>
    private int Gather(ReadOnlySpan<char> text, int at)
    {
        _atoms.Clear();
        _identifying.Clear();
        for (var afterBreak = false; ;)
        {
            var start = at;
            var isPlain = true;
            while (true)
            {
                while (at < text.Length && char.IsAsciiDigit(text[at])) at++;
                if (at + 1 >= text.Length || text[at] is not ('.' or ',' or '\'' or '\u2019') || !char.IsAsciiDigit(text[at + 1])) break;
                isPlain = false;
                at++;
            }
            _atoms.Add(new(start, at, isPlain, afterBreak));
            // What a tab parts are columns, and never one number.
            if (at + 1 >= text.Length || !IsSpace(text[at]) || text[at] == '\t' || !char.IsAsciiDigit(text[at + 1])) return at;
            afterBreak = text[at] is '\n' or '\r';
            at++;
        }
    }

    private int Take(ReadOnlySpan<char> text)
    {
        FindIdentifiers(text);
        var end = 0;
        for (var i = 0; i < _atoms.Count;)
        {
            if (_identifying.Contains(i)) { i++; continue; }
            int next = i + 1, breaks = 0;
            var first = _atoms[i];
            if (first is { IsPlain: true, Length: <= 3 } && text[first.Start] != '0' && !IsAfterPoint(text, first.Start))
                while (next < _atoms.Count && _atoms[next] is var atom && !_identifying.Contains(next) && (atom.IsPlain ? atom.Length == 3 : IsLastGroup(text[atom.Start..atom.End])))
                {
                    if (atom.AfterBreak) breaks++;
                    next++;
                    if (!atom.IsPlain) break;
                }
            if (next == i + 1) end = Math.Max(end, One(text, first.Start, first.End, false, false));
            else
            {
                // Lines of a cell, a row of five numbers of three digits, or the 94 103 on the axis "73 83 94 103", are as likely numbers of their own.
                var isLoose = breaks > 0 || next - i > MostGroups || _atoms[next - 1].IsPlain && text[first.End] == ' ' && (i > 0 && _atoms[i - 1].IsPlain || next < _atoms.Count && _atoms[next].IsPlain);
                end = Math.Max(end, One(text, first.Start, _atoms[next - 1].End, true, isLoose));
                if (isLoose)
                {
                    // Each line by itself: the 1 234 above 567,89.
                    if (breaks > 0)
                        for (var line = i; line < next;)
                        {
                            var last = line + 1;
                            while (last < next && !_atoms[last].AfterBreak) last++;
                            if (last > line + 1) end = Math.Max(end, One(text, _atoms[line].Start, _atoms[last - 1].End, true, true));
                            line = last;
                        }
                    for (; i < next; i++) end = Math.Max(end, One(text, _atoms[i].Start, _atoms[i].End, false, true));
                }
            }
            i = next;
        }
        return end;
    }

    /// <summary>567,89 as the end of 1 234 567,89.</summary>
    private static bool IsLastGroup(ReadOnlySpan<char> text) => text.Length > 4 && text[3] is '.' or ',' && !text[..3].ContainsAnyExceptInRange('0', '9') && !text[4..].ContainsAnyExceptInRange('0', '9');

    /// <summary>Marks numbers of accounts, cards, taxes and phones, whose groups are not those of a quantity.</summary>
    private void FindIdentifiers(ReadOnlySpan<char> text)
    {
        if (_atoms.Count < 3) { if (_atoms.Count == 2 && _atoms.TrueForAll(a => a.IsPlain) && IsNamed(text, 2)) Mark(0, 1); return; }
        int fours = 0, years = 0, breaks = 0;
        for (var i = 0; i <= _atoms.Count; i++)
        {
            if (i < _atoms.Count && _atoms[i] is { IsPlain: true, Length: 4 } four)
            {
                fours++;
                if (four.AfterBreak && fours > 1) breaks++;
                if (text[four.Start..four.End] is ['1', '8' or '9', ..] or ['2', '0' or '1', ..]) years++;
                continue;
            }
            // Four of them make a card, and three with what stands before and after them the middle of an account. One line under the other they are a column of numbers.
            if (fours >= 3 && years < fours && breaks * 3 < fours)
            {
                var from = i - fours;
                if (from > 0 && _atoms[from - 1] is { IsPlain: true, Length: <= 4 }) from--;
                var to = i < _atoms.Count && _atoms[i] is { IsPlain: true, Length: <= 4 } ? i : i - 1;
                if (fours > 3 || from < i - fours && to == i) Mark(from, to);
            }
            fours = years = breaks = 0;
        }
        if (!_atoms[0].IsPlain || !_atoms[1].IsPlain || !_atoms[2].IsPlain) return;
        var count = 3;
        while (count < _atoms.Count && count < 12 && _atoms[count].IsPlain) count++;
        var isPhone = _atoms[0].Start > 0 && text[_atoms[0].Start - 1] == '+' && _atoms[0].Length <= 3 && _atoms[count - 1].End - _atoms[0].Start >= 10;
        if (isPhone || IsNamed(text, count)) Mark(0, count - 1);
        else if (_atoms.Count == 4 && count == 4 && (_atoms[0].Length, _atoms[1].Length, _atoms[2].Length, _atoms[3].Length) is (3, 3, 2, 2) or (3, 2, 2, 3) or (2, 3, 2, 2)) Mark(0, 3);    }

    private void Mark(int from, int to) { for (; from <= to; from++) _identifying.Add(from); }

    /// <summary>Whether a word such as NIP or tel. stands before the first pieces, so many of them, perhaps with "nr" between, and they do not say themselves that they are an amount.</summary>
    private bool IsNamed(ReadOnlySpan<char> text, int count)
    {
        var at = _atoms[0].Start;
        var isGrouped = _atoms[0].Length <= 3 && text[at] != '0';
        for (var i = 1; i < count; i++) isGrouped &= _atoms[i].Length == 3;
        if (isGrouped)
        {
            if (count < _atoms.Count && _atoms[count] is { IsPlain: false } last && IsLastGroup(text[last.Start..last.End])) return false;
            var after = _atoms[count - 1].End;
            if (after < text.Length && IsSpace(text[after])) after++;
            var before = at > 0 && IsSpace(text[at - 1]) ? at - 1 : at;
            if (CurrencyAfter(text, after) > after || CurrencyBefore(text, before) < before) return false;
        }
        var isShort = isGrouped && _atoms[0].Length + 3 * (count - 1) < 8;
        for (var words = 0; words < 3; words++)
        {
            for (var steps = 0; at > 0 && steps < 3 && (char.IsWhiteSpace(text[at - 1]) || text[at - 1] is '.' or ':' or '+' or '(' or '-'); steps++) at--;
            var end = at;
            while (at > 0 && end - at < 12 && char.IsLetter(text[at - 1])) at--;
            if (at == end) return false;
            if (Identifiers.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text[at..end])) return !isShort || !AlsoOfAmounts.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text[at..end]);
        }
        return false;
    }

    /// <summary>Reads one number and gives it when it is one. Gives the end of what was used.</summary>
    private int One(ReadOnlySpan<char> text, int start, int end, bool isSpaced, bool isLoose)
    {
        while (_date < _dates.Count && _dates[_date].End <= start) _date++;
        if (_date < _dates.Count && _dates[_date] is var date && date.Start < end)
        {
            if (date.IsDigits) return end;
            isLoose = true; // the 31 of "31 grudnia 2026" is a number, but nobody's amount
        }
        // What follows a point is read together with it: 05 is no number, .05 is.
        var number = new PrintedNumber(0, 0, 0, '\0');
        var digits = start;
        // "3 mln 092 tys." keeps the nought of its group.
        if (end - start == 3 && text[start] == '0' && IsAfterScale(text, start) && (Scale(text, end, out _) > 0 || IsBeforeMoney(text, end))) while (digits < end - 1 && text[digits] == '0') digits++;
        if (!IsAfterPoint(text, start) && !Value(text[digits..end], isSpaced, out number)) return end;
        var (from, to) = (start, end);
        if (!Before(text, ref from, ref number, ref isLoose)) return end;
        if (ScaleOfMoney(text, from, to, number.Value, out var letters, out var isVague) is var noughtsOfMoney and > 0 && number.Value < MostScaled)
        {
            Around(text, start, end, from, to, number with { Noughts = noughtsOfMoney, Word = letters, IsLoose = isLoose || isVague });
            return end + letters;
        }
        if (!After(text, ref to, ref number, ref isLoose)) return end;
        if (number is { Of: 1, Value: < MostScaled } && Scale(text, to, out var word) is var noughts and > 0)
        {
            // Of "1 mln 200 tys." neither part is the amount.
            var next = to + word;
            var isPart = next + 1 < text.Length && IsSpace(text[next]) && char.IsAsciiDigit(text[next + 1]) || IsAfterScale(text, from);
            number = number with { Noughts = noughts, Word = word, IsPart = isPart && !isLoose };
            isLoose |= isPart;
        }
        else if (IsAfterScale(text, from)) (number, isLoose) = (number with { IsPart = !isLoose }, true);
        Around(text, start, end, from, to, number with { IsLoose = isLoose });
        return Math.Max(end, to);
    }

    /// <summary>The noughts of a letter that means them only beside a currency: "£5m", "$300K", "$5-10bn", "300k zł". It is vague when the letter may as well stand for metres or months.</summary>
    private static byte ScaleOfMoney(ReadOnlySpan<char> text, int from, int to, decimal value, out byte length, out bool isVague)
    {
        (length, isVague) = (0, false);
        if (to >= text.Length || text[to] is not ('k' or 'K' or 'm' or 'M' or 'b' or 'B')) return 0;
        var end = to + 1;
        while (end < text.Length && end - to < 3 && char.IsLetter(text[end])) end++;
        byte noughts = text[to..end] switch { "k" or "K" => 3, "m" or "M" or "mm" or "MM" => 6, "b" or "B" or "bn" or "BN" or "Bn" => 9, _ => 0 };
        if (noughts == 0 || end < text.Length && !IsSpace(text[end]) && text[end] is not ('.' or ',' or ';' or ':' or ')' or ']' or '?' or '!' or '"' or '\u201D') && !(DateReader.IsDash(text[end]) && !IsLetter(text, end + 1)) && char.GetUnicodeCategory(text[end]) != UnicodeCategory.CurrencySymbol) return 0;
        // "10m EUR 25.00" is ten metres for 25 euros.
        var near = end < text.Length && IsSpace(text[end]) ? end + 1 : end;
        var before = MoneyBefore(text, from);
        var isBefore = !before.IsEmpty;
        if (!isBefore && !IsBeforeMoney(text, end)) return 0;
        var money = isBefore ? before : text[near..CurrencyAfter(text, near)];
        // "Styropian gr. 150mm": the short form of a hundredth is also that of a thickness and of a group, and nobody counts millions in it.
        if (money is "gr" or "gr." || money is "CAD" && text[to] == 'm') return 0;
        var isCode = char.GetUnicodeCategory(money[^1]) != UnicodeCategory.CurrencySymbol;
        if (text[to..end] is "mm" && (!isBefore || isCode && !(money.Length == 3 && char.IsAsciiLetterUpper(money[0]) && char.IsAsciiLetterUpper(money[2])))) return 0;
        // "Kabel 10m zł netto 25,00", and "WIBOR PLN 3M", the rate for three months.
        isVague = !isBefore && text[to] == 'm' || isCode && text[to] == 'M' && end - to == 1 && value is 1 or 2 or 3 or 6 or 9 or 12;
        // "EUR 3M EURIBOR" is the rate for three months.
        var last = near;
        while (last < text.Length && last - near < 8 && char.IsLetter(text[last])) last++;
        if (text[near..last] is var rate && (rate.EndsWith("IBOR") || rate is "SOFR" or "SONIA" or "SARON")) return 0;
        if (!isBefore && text[to] is 'b' or 'B' && end - to == 1) return 0;
        length = (byte)(end - to);
        return noughts;
    }

    /// <summary>The currency that stands before a number, or before the one from which a range goes to it; empty when there is none, or when it belongs to a number before it.</summary>
    private static ReadOnlySpan<char> MoneyBefore(ReadOnlySpan<char> text, int at)
    {
        for (var turn = 0; turn < 2; turn++)
        {
            var near = at > 0 && IsSpace(text[at - 1]) ? at - 1 : at;
            if (CurrencyBefore(text, near) is var money && money < near)
                return IsDigit(text, money - 1) || money > 1 && IsSpace(text[money - 1]) && IsDigit(text, money - 2) || IsAfterScale(text, money) ? default : text[money..near];
            if (at < 2 || !DateReader.IsDash(text[at - 1]) || !IsDigit(text, at - 2)) return default;
            for (var steps = 0; at > 0 && steps < FarBack && (steps == 0 || char.IsAsciiDigit(text[at - 1]) || text[at - 1] is '.' or ','); steps++) at--;
        }
        return default;
    }

    /// <summary>The noughts of the word that follows, and what it takes with the space before it and the dot of a short form.</summary>
    private static byte Scale(ReadOnlySpan<char> text, int at, out byte length)
    {
        length = 0;
        var start = at < text.Length && IsSpace(text[at]) ? at + 1 : at;
        var end = start;
        while (end < text.Length && end - start <= LongestScale && char.IsLetter(text[end])) end++;
        if (end == start || !Scales.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text[start..end], out var noughts)) return 0;
        if (IsDigit(text, end)) return 0;
        if (end < text.Length && text[end] == '.' && text[start..end] is "tys" or "TYS" or "Tsd" or "Mio" or "mio" or "Mrd" or "mrd") end++;
        length = (byte)(end - at);
        return noughts;
    }

    /// <summary>Whether such a word with a number of its own stands right before: the 200 of "1 mln 200 tys.".</summary>
    private static bool IsAfterScale(ReadOnlySpan<char> text, int at)
    {
        if (at < 4 || !IsSpace(text[at - 1])) return false;
        var end = text[at - 2] == '.' ? at - 2 : at - 1;
        var start = end;
        while (start > 0 && end - start <= LongestScale && char.IsLetter(text[start - 1])) start--;
        if (start == end || !Scales.GetAlternateLookup<ReadOnlySpan<char>>().ContainsKey(text[start..end])) return false;
        return IsDigit(text, start - 1) || start > 1 && IsSpace(text[start - 1]) && char.IsAsciiDigit(text[start - 2]);
    }

    /// <summary>Whether the digits from here on follow a point that begins a number: .5</summary>
    private static bool IsAfterPoint(ReadOnlySpan<char> text, int at) =>
        at > 0 && text[at - 1] == '.' && (at == 1 || IsSpace(text[at - 2]) || text[at - 2] is '(' or '-' or '+' or '\u2212' || char.GetUnicodeCategory(text[at - 2]) == UnicodeCategory.CurrencySymbol);

    /// <summary>Whether the number may begin here; takes ".5" to its mark.</summary>
    private bool Before(ReadOnlySpan<char> text, ref int from, ref PrintedNumber number, ref bool isLoose)
    {
        if (from == 0 || IsSpace(text[from - 1])) return true;
        var c = text[from - 1];
        if (char.IsLetter(c)) return CurrencyBefore(text, from) < from;
        switch (c)
        {
            case '_' or '@' or '\\': return false;
            case '/': return !IsDigit(text, from - 2) && !IsLetter(text, from - 2);
            case ':': return !IsDigit(text, from - 2);
            case '.' when IsAfterPoint(text, from):
                var rest = from;
                while (rest < text.Length && char.IsAsciiDigit(text[rest])) rest++;
                if (rest < text.Length && text[rest] is '.' or ',' && IsDigit(text, rest + 1) || rest - from > MostDigits) return false;
                // " .5" is a half; after the end of a sentence there would be a space.
                if (!decimal.TryParse(text[(from - 1)..rest], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var part)) return false;
                number = number with { Value = part, Doubt = '\0', Proves = DecimalMark.Point, Proof = 1, LastDigit = (short)(from - rest) };
                from--;
                return true;
        }
        if (DateReader.IsDash(c) && IsDigit(text, from - 2)) return IsRange(text, from - 1, ref isLoose);
        return !DateReader.IsDash(c) || !IsLetter(text, from - 2) || CurrencyBefore(text, from - 1) < from - 1; // A-12
    }

    /// <summary>Whether the number may end here; takes the percent mark, the exponent and ",-".</summary>
    private static bool After(ReadOnlySpan<char> text, ref int to, ref PrintedNumber number, ref bool isLoose)
    {
        if (to == text.Length) return true;
        var c = text[to];
        if (char.IsLetter(c))
        {
            if (c is 'e' or 'E' && Exponent(text, ref to, ref number, out var isNumber)) return isNumber;
            var end = to;
            while (end < text.Length && end - to < 6 && char.IsLetter(text[end])) end++;
            if (IsLetter(text, end)) return false;
            if (end - to == 1 && c is >= 'a' and <= 'z') { isLoose = true; return "gtmlhskx".Contains(c); } // 12g may be grams or an article
            var word = text[to..end];
            return Currencies.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word) || Units.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);
        }
        if (c is '_' or '@') return false;
        if (c is '/' or ':' && IsDigit(text, to + 1)) return false;
        if (c is '.' or ',' && to + 1 < text.Length && IsAnyDash(text[to + 1]))
        {
            var end = to + 1;
            while (end < text.Length && end < to + 4 && IsAnyDash(text[end])) end++;
            if (end < text.Length && char.IsLetterOrDigit(text[end])) return true;
            to = end; // 1 234,-
            // In 12.500,- the comma is where the decimals would begin, so the point is not.
            if (number.Doubt != 0) number = number.Doubt == c ? number with { Doubt = '\0' } : number with { Doubt = '\0', Proves = c == ',' ? DecimalMark.Comma : DecimalMark.Point, Proof = 3 };
            return true;
        }
        if (char.GetUnicodeCategory(c) == UnicodeCategory.OtherNumber)
        {
            // After 12,5 it is the number of a footnote, after 109 it may belong to the number of an article or be a power.
            if (number.Proves == DecimalMark.Unknown) isLoose = true;
            return IsRaised(c);
        }
        if (DateReader.IsDash(c))
        {
            if (IsLetter(text, to + 1)) isLoose |= CurrencyAfter(text, to + 1) == to + 1; // 12-miesięczny, 737-MAX
            return !IsDigit(text, to + 1) || IsRange(text, to, ref isLoose);
        }
        var mark = IsSpace(c) && to + 1 < text.Length ? to + 1 : to;
        if (text[mark] is '%' or '‰') (to, number) = (mark + 1, number with { Of = (short)(text[mark] == '%' ? 100 : 1000) });
        return true;
    }

    /// <summary>Two numbers with a dash between are a range, more are something else: a phone, an account, a date.</summary>
    private static bool IsRange(ReadOnlySpan<char> text, int dash, ref bool isLoose)
    {
        int left = dash, right = dash + 1;
        while (left > 0 && dash - left < FarBack && (char.IsAsciiDigit(text[left - 1]) || text[left - 1] is '.' or ',' && IsDigit(text, left - 2))) left--;
        while (right < text.Length && right - dash < FarBack && (char.IsAsciiDigit(text[right]) || text[right] is '.' or ',' && IsDigit(text, right + 1))) right++;
        if (left > 1 && (DateReader.IsDash(text[left - 1]) || text[left - 1] == '/') && char.IsLetterOrDigit(text[left - 2])) return false;
        if (right + 1 < text.Length && (DateReader.IsDash(text[right]) || text[right] == '/') && char.IsAsciiDigit(text[right + 1])) return false;
        if (left > 0 && char.IsLetter(text[left - 1]) && CurrencyBefore(text, left) == left) return false;
        // The 000 of 1 000-2 000 is the last group of a number.
        var isGroup = dash - left == 3 && left > 1 && (text[left - 1] is '\'' or '\u2019' || IsSpace(text[left - 1])) && char.IsAsciiDigit(text[left - 2]);
        if (text[left] == '0' && IsDigit(text, left + 1) && !isGroup || text[dash + 1] == '0' && IsDigit(text, dash + 2)) return false; // 00-950
        isLoose |= !isGroup && (dash - left, right - dash - 1) is (2, 3) or (3, 4); // 31-234 may be a postal code
        return true;
    }

    /// <summary>1.2E+05, 3e-7. Without a mark or a sign, as in 12E4, it is rather a name.</summary>
    private static bool Exponent(ReadOnlySpan<char> text, ref int to, ref PrintedNumber number, out bool isNumber)
    {
        isNumber = false;
        var at = to + 1;
        var isNegative = at < text.Length && text[at] is '-' or '\u2212';
        var isSigned = isNegative || at < text.Length && text[at] == '+';
        if (isSigned) at++;
        var digits = at;
        while (at < text.Length && at - digits < 4 && char.IsAsciiDigit(text[at])) at++;
        if (at == digits) return false;
        if (at - digits > 2 || !isSigned && text[to - 1] != '0' && number.Proof == 0 || at < text.Length && char.IsLetterOrDigit(text[at])) return true;
        var value = number.Doubt != 0 ? number.Other : number.Value;
        var power = int.Parse(text[digits..at], NumberStyles.None, CultureInfo.InvariantCulture);
        for (; power > 0 && value != 0; power--)
        {
            if (!isNegative && value > decimal.MaxValue / 10) return true;
            var next = isNegative ? value / 10 : value * 10;
            if (isNegative && next * 10 != value) return true; // more places than a decimal has
            value = next;
        }
        number = number with { Value = value, Doubt = '\0', LastDigit = (short)((number.Doubt != 0 ? -3 : number.LastDigit) + int.Parse(text[digits..at], NumberStyles.None, CultureInfo.InvariantCulture) * (isNegative ? -1 : 1)) };
        to = at;
        return isNumber = true;
    }

    private static bool IsAnyDash(char c) => DateReader.IsDash(c) || c is '\u2014' or '=';

    /// <summary>Looks for the sign, the currency and brackets around, and gives the number.</summary>
    private void Around(ReadOnlySpan<char> text, int start, int end, int from, int to, PrintedNumber number)
    {
        int left = from, right = to; // with the currency, which does not belong to the number
        var hasCurrency = false;
        var said = SignBefore(text, ref left);
        from = left;
        var near = left > 0 && IsSpace(text[left - 1]) ? left - 1 : left;
        if (CurrencyBefore(text, near) is var money && money < near)
        {
            (left, hasCurrency) = (money, true);
            if (said is null && (said = SignBefore(text, ref left)) is not null) from = left; // -$5
        }
        right += number.Word;
        near = right < text.Length && IsSpace(text[right]) ? right + 1 : right;
        if (CurrencyAfter(text, near) is var after && after > near) (right, hasCurrency) = (after, true);
        var isAmount = text[start..end].ContainsAnyExceptInRange('0', '9');
        // "100 zł- netto" has a dash of the sentence, unlike "100,00- zł".
        if (said is null && (right == to || left <= _first && right + 1 >= _last) && right < text.Length && DateReader.IsDash(text[right]) && !DateReader.IsDash(text[to - 1]) && (right + 1 == text.Length || !char.IsLetterOrDigit(text[right + 1])))
        {
            // 1 234,56- is how some programs of accountants write it; after a small whole number the dash is more often one of the sentence, or of a range that goes on in the next line.
            var next = right + 1;
            while (next < text.Length && next < right + 3 && IsSpace(text[next])) next++;
            var isAlone = left <= _first && right + 1 >= _last;
            // $5-$10 and EUR 5-EUR 10. In "1.234,56- EUR 99,00- EUR" the currency belongs to what stands before it.
            var isRange = next == right + 1 && CurrencyAfter(text, next) is var behind2 && behind2 > next && (IsDigit(text, behind2) || hasCurrency && left < from && IsDigit(text, On(text, behind2)));
            if (isAlone || !isRange && !IsDigit(text, next))
            {
                said = isAlone || isAmount ? Sign.Minus : Sign.Unsure;
                to = ++right;
                number = number with { Word = 0 }; // it lies within now
            }
        }
        var hasUnit = number.Of != 1 || hasCurrency || right - left > to - from;
        int open = Back(text, left), close = On(text, right);
        if (open > 0 && text[open - 1] == '(' && close < text.Length && text[close] == ')')
        {
            var hasMoney = right - left > to - from;
            (left, right) = (open - 1, close + 1);
            near = Back(text, left); // $(5), $  (5) and (5) zł
            if (CurrencyBefore(text, near) is var outside && outside < near) (left, hasMoney) = (outside, true);
            near = On(text, right);
            if (CurrencyAfter(text, near) is var behind && behind > near) (right, hasMoney) = (behind, true);
            var isAlone = left <= _first && right >= _last;
            // Alone in a cell it is a loss, but (12) may be the number of a column or of a note.
            if (said is null) said = !isAlone ? Sign.PlusInBrackets : _isCell && (isAmount || hasMoney) ? Sign.Minus : Sign.Unsure;
            if (isAlone) (from, to, number) = (left, right, number with { Word = 0 });
            if (isAlone && _isCell) number = number with { InBrackets = true };
            hasUnit |= hasMoney;
        }
        var isAll = left <= _first && right >= _last;
        if (number.Proof == 2) number = number with { Proof = hasUnit || isAll && _isCell ? (byte)3 : (byte)1 }; else if (number.Proof == 1 && hasUnit) number = number with { Proof = 3 };
        // "round(60,60),2" is a program, "[1,2]" a list, and neither has decimals.
        if (number.Proof == 1 && !isAll && !(from == 0 || IsSpace(text[from - 1])) | !(to == text.Length || IsSpace(text[to]) || to + 1 == text.Length || text[to] is '.' or ',' or ';' or ':' && IsSpace(text[to + 1]))) number = number with { Proof = 0 };
        _to.Add(number with { Start = from, End = to, Sign = number.Value == 0 ? Sign.Plus : said ?? Sign.Plus, IsAll = isAll, HasUnit = hasUnit });
    }

    /// <summary>Over the spaces before a place or after it. Sheets fill the room between a currency and its number with them.</summary>
    private static int Back(ReadOnlySpan<char> text, int at)
    {
        for (var steps = 0; steps < MostSpaces && at > 0 && IsSpace(text[at - 1]); steps++) at--;
        return at;
    }

    private static int On(ReadOnlySpan<char> text, int at)
    {
        for (var steps = 0; steps < MostSpaces && at < text.Length && IsSpace(text[at]); steps++) at++;
        return at;
    }

    /// <summary>The sign that stands before this place, which is moved over it; null when there is none, or when the dash is one between words or numbers.</summary>
    private Sign? SignBefore(ReadOnlySpan<char> text, ref int at)
    {
        if (at == 0) return null;
        var isApart = IsSpace(text[at - 1]);
        var place = isApart ? at - 2 : at - 1;
        if (place < 0 || !IsAnyDash(text[place]) && text[place] != '+' || text[place] == '=') return null;
        var mark = text[place];
        var before = place - 1;
        while (before >= 0 && before > place - 3 && IsSpace(text[before])) before--;
        // "10 - 20" and "word - 20" have no minus in them, "word -20" has.
        var isFirst = before < _first;
        var isOfMoney = !isFirst && CurrencyBefore(text, before + 1) is var money && money <= before && !IsDigit(text, money - 1) && !(money > 1 && IsSpace(text[money - 1]) && IsDigit(text, money - 2));
        if (!isApart && before == place - 1 && !isFirst && !isOfMoney && (char.IsLetterOrDigit(text[before]) || text[before] is '%' or '‰' or ')' or ']' or '.')) return null;
        if (!isApart && before == place - 1 && !isFirst && !isOfMoney && char.GetUnicodeCategory(text[before]) == UnicodeCategory.CurrencySymbol) return null;
        if (mark == '+')
        {
            if (isApart) return null;
            at = place;
            return Sign.Plus;
        }
        if (!isApart)
        {
            at = place;
            return mark == '\u2014' && !isFirst ? Sign.Unsure : Sign.Minus;
        }
        var isAfterMark = !isFirst && text[before] is ':' or '=' or '(';
        if (!isFirst && !isAfterMark && !(isOfMoney && _isCell) && (mark != '\u2212' || char.IsAsciiDigit(text[before]))) return null;
        at = place;
        return isFirst && !_isCell && mark != '\u2212' ? Sign.Unsure : Sign.Minus; // "- 12 pieces" is an item of a list
    }

    /// <summary>What the digits and the marks between them say.</summary>
    private static bool Value(ReadOnlySpan<char> text, bool isSpaced, out PrintedNumber number)
    {
        number = default;
        if (text.Length > 2 * MostDigits) return false;
        Span<char> digits = stackalloc char[2 * MostDigits];
        int count = 0, marks = 0, lastMark = -1;
        char last = '\0', group = '\0';
        var isGrouped = true; // whether everything before the last mark goes in groups of three
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsAsciiDigit(c)) { digits[count++] = c; continue; }
            if (IsSpace(c)) continue; // it was looked at before
            if (c == '\u2019') c = '\'';
            if (marks == 0) isGrouped = isSpaced || i <= 3 && text[0] != '0';
            else
            {
                isGrouped &= i - lastMark == 4 && (marks == 1 || last == group);
                group = last;
            }
            marks++;
            (last, lastMark) = (c, i);
        }
        if (count > MostDigits) return false;
        var places = marks == 0 ? 0 : text.Length - lastMark - 1;
        var startsWithZero = text[0] == '0' && count > 1;
        var proves = last == ',' ? DecimalMark.Comma : DecimalMark.Point;
        switch (marks)
        {
            case 0: return !startsWithZero && Made(digits[..count], 0, '\0', DecimalMark.Unknown, 0, out number);
            case 1 when isSpaced: return Made(digits[..count], places, '\0', proves, 3, out number);
            case 1 when last == '\'': return isGrouped && places == 3 && Made(digits[..count], 0, '\0', DecimalMark.Unknown, 0, out number);
            case 1:
                if (startsWithZero && lastMark != 1) return false; // 05.12
                return places == 3 && isGrouped
                    ? Made(digits[..count], 0, last, DecimalMark.Unknown, 0, out number)
                    : Made(digits[..count], places, '\0', proves, (byte)(places == 2 || places == 3 ? 2 : 1), out number) && (number = number with { IsSingleMark = true }).IsSingleMark;
            default:
                if (!isGrouped) return false;
                if (last == group) // 1.234.567
                    return places == 3 && Made(digits[..count], 0, '\0', last == '\'' ? DecimalMark.Unknown : last == ',' ? DecimalMark.Point : DecimalMark.Comma, 3, out number);
                return last != '\'' && Made(digits[..count], places, '\0', proves, 3, out number);
        }
    }

    private static bool Made(ReadOnlySpan<char> digits, int places, char doubt, DecimalMark proves, byte proof, out PrintedNumber number)
    {
        number = default;
        if (places > MostDigits || !decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) return false;
        if (places > 0)
        {
            var bits = decimal.GetBits(value);
            value = new(bits[0], bits[1], bits[2], false, (byte)places);
        }
        number = new(0, 0, value, doubt) { Proves = proves, Proof = proof, LastDigit = (short)-places };
        return true;
    }

    /// <summary>Whether a currency follows, perhaps after a space.</summary>
    public static bool HasCurrencyAfter(ReadOnlySpan<char> text, int at) => On(text, at) is var near && CurrencyAfter(text, near) > near;

    /// <summary>Where a currency that ends here begins; the same place when there is none.</summary>
    private static int CurrencyBefore(ReadOnlySpan<char> text, int at)
    {
        if (at <= 0) return at;
        var start = at;
        if (char.GetUnicodeCategory(text[at - 1]) == UnicodeCategory.CurrencySymbol)
        {
            start--;
            while (start > 0 && at - start < 4 && char.IsAsciiLetterUpper(text[start - 1])) start--; // US$
            return start > 0 && char.IsLetter(text[start - 1]) ? at - 1 : start;
        }
        var end = text[at - 1] == '.' ? --start : at;
        while (start > 0 && end - start < 5 && char.IsLetter(text[start - 1])) start--;
        return start < end && !IsLetter(text, start - 1) && (end == at ? Currencies : Shortened).GetAlternateLookup<ReadOnlySpan<char>>().Contains(text[start..end]) ? start : at;
    }

    /// <summary>Where a currency that starts here ends; the same place when there is none.</summary>
    private static int CurrencyAfter(ReadOnlySpan<char> text, int at)
    {
        if (at >= text.Length) return at;
        if (char.GetUnicodeCategory(text[at]) == UnicodeCategory.CurrencySymbol) return at + 1;
        var end = at;
        while (end < text.Length && end - at < 5 && char.IsLetter(text[end])) end++;
        if (end == at || IsLetter(text, end) || !Currencies.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text[at..end])) return at;
        // The dot of "20 zł." may also end the sentence, which does no harm: it does not belong to the number either way.
        return end < text.Length && text[end] == '.' && Shortened.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text[at..end]) ? end + 1 : end;
    }
}
