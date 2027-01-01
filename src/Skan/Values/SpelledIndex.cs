using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using Skan.Quotes;

namespace Skan.Values;

/// <summary>A number in words, the one in digits that goes with it, when there is one, and whether both say the same.</summary>
internal readonly record struct SpelledPair(ValueIndex.Place Place, SpelledNumber Words, ValueIndex.Place DigitsPlace, PrintedNumber? Digits, bool? Agrees, bool IsTold)
{
    /// <summary>What the digits say in the unit of the words: 0.6 for "60 cents" beside "fifty cents", which is 0.5.</summary>
    public decimal Said { get; init; }
}

/// <summary>All numbers of a document that are written in words. Made at the first question about a number.</summary>
internal sealed class SpelledIndex
{
    private static readonly ConditionalWeakTable<Document, SpelledIndex> Known = [];

    public static SpelledIndex Of(Document document) => Known.GetValue(document, d => new(d));

    /// <summary>Those with digits beside them, with a currency or announced by "in words", in their order.</summary>
    public IReadOnlyList<SpelledPair> Pairs { get; }

    /// <summary>Those that are found by their value: without the ones that only repeat the digits beside them, and without "one" and "ten" where they are no numbers.</summary>
    public IReadOnlyList<SpelledPair> Alone { get; }

    /// <summary>How far the digits may be from the words, in characters, and how far a sentence is gone back when those beside them say something else.</summary>
    private const int Near = 40, Far = 200, LongestBracket = 50, LongestCurrency = 12;

    /// <summary>What a number counts.</summary>
    private enum Kind : byte { None, Money, Percent, Share, Minute, Hour, Day, Week, Month, Year }

    private readonly ValueIndex _values;
    /// <summary>The currency beside each number in digits.</summary>
    private readonly Currency[] _currencies;

    private SpelledIndex(Document document)
    {
        _values = ValueIndex.Of(document);
        _currencies = new Currency[_values.Numbers.Count];
        var reader = new SpelledReader();
        var (found, all, next) = (new List<SpelledNumber>(), new List<SpelledPair>(), 0);
        for (var i = 0; i < document.Blocks.Count; i++)
        {
            if (document.Blocks[i] is not Table table)
            {
                Read(new(i, ValueIndex.Whole), QuoteIndex.TextOf(document.Blocks[i]));
                continue;
            }
            Read(new(i, ValueIndex.Name), table.Name ?? "");
            for (var c = 0; c < table.Cells.Count; c++) Read(new(i, c), QuoteIndex.Shown(table.Cells[c].Text, table.Cells[c].Spans));
        }

        (decimal Size, int At)[]? digits = null;
        List<SpelledPair> pairs = [], alone = [];
        foreach (var one in all)
        {
            var (pair, words) = (one, one.Words);
            // An invoice says its sum in words on a line of its own. The digits are then those nearest before it that say the same.
            if (pair.Digits is null && (pair.IsTold || words is { HasMoney: true, Words: > 1 }) && Elsewhere(pair, digits ??= Sizes()) is { } at)
                pair = pair with { DigitsPlace = _values.Numbers[at].Place, Digits = _values.Numbers[at].Number, Agrees = true };
            var isNumber = !words.IsAmbiguous || (Math.Abs(words.Value) == 10 ? reader.IsTenNumber : reader.IsElfNumber);
            if (pair.Digits is not null || pair.IsTold || words.HasMoney && isNumber) pairs.Add(pair);
            if (one is { Agrees: true, Digits: { } same } && same.Says(words.Value) != 0 && (!words.IsPercentage || same.Of == 100)) continue;
            if (isNumber && (words.Value is not (0 or 1) || words.HasMoney || words.IsPercentage || one.Digits is not null)) alone.Add(pair);
        }
        (Pairs, Alone) = (pairs, alone);

        void Read(ValueIndex.Place place, string text)
        {
            var first = next;
            while (next < _values.Numbers.Count && _values.Numbers[next].Place == place) next++;
            if (text.Length < 3) return;
            found.Clear();
            reader.Read(text, found);
            for (var i = first; i < next; i++) _currencies[i] = CurrencyOf(reader, text, _values.Numbers[i].Number);
            foreach (var words in found)
            {
                var isTold = false;
                var number = After(text, words, first, next) ?? Before(text, words, first, next, out isTold);
                if (number is not { } at) { all.Add(new(place, words, place, null, null, isTold)); continue; }
                var digits = _values.Numbers[at].Number;
                all.Add(new(place, words, place, digits, Agree(text, words, digits), isTold) { Said = Said(text, words, digits) });
            }
        }
    }

    /// <summary>thirty (30) days, five percent (5%), one hundred thousand US dollars ($100,000)</summary>
    private int? After(string text, SpelledNumber words, int from, int to)
    {
        var at = Passed(text, words.End, false, out var isSure, out var kind);
        if (at >= text.Length || text[at] is not ('(' or '[')) return null;
        var first = First(from, to, at);
        if (first == to || _values.Numbers[first].Number.Start > at + LongestCurrency) return null;
        var end = text.AsSpan(at + 1, Math.Min(LongestBracket, text.Length - at - 1)).IndexOfAny(')', ']');
        if (end < 0) return null;
        end += at + 1;
        // "from three to ten (3-10) days" has two, and the one that says the same is meant.
        var last = first;
        for (; last < to && _values.Numbers[last].Number.Start < end; last++) if (Agree(text, words, _values.Numbers[last].Number) && !IsOther(text, words, last)) return last;
        // "for two reasons (1)", "three years (Article 5)", "one and one-half (1 ½)" and "one year (12 months)" are no mistakes: what stands in the brackets must be the same said again.
        var number = _values.Numbers[first].Number;
        if (Agree(text, words, number)) return null; // as many of something else
        if (!isSure || last != first + 1 || Passed(text, at + 1, false, out var isBare, out var before) < number.Start || !isBare) return null;
        if (Passed(text, number.End + number.Word, false, out isBare, out var after) != end || !isBare) return null;
        var (behind, stop) = (end + 1, end + 1);
        while (behind < text.Length && behind - end < LongestCurrency && char.IsWhiteSpace(text[behind])) behind++;
        for (stop = behind; stop < text.Length && stop - behind < LongestCurrency && char.IsLetter(text[stop]); stop++) { }
        // "Six (6,000,000) Million" is the same said twice, "two (3) million" is not.
        if (SpelledReader.IsScale(text.AsSpan(behind, stop - behind)) && IsTimesAScale(Size(number), words.Value)) return null;
        return IsSameKind(KindOf(words, kind), KindOf(number, before != Kind.None ? before : after)) && !(IsYear(number) && !number.HasUnit && Math.Abs(words.Value) < 1900) ? first : null;

        static bool IsTimesAScale(decimal number, decimal words)
        {
            foreach (var scale in (ReadOnlySpan<decimal>)[100, 1_000, 1_000_000, 1_000_000_000]) if (words > 0 && number / words == scale) return true;
            return false;
        }
    }

    /// <summary>30 (thirty) days, 1 230,00 zł (słownie: jeden tysiąc dwieście trzydzieści złotych), EUR 500, in words: five hundred</summary>
    private int? Before(string text, SpelledNumber words, int from, int to, out bool isTold)
    {
        var at = Opening(text, words.Start, out isTold);
        if (at < 0) return null;
        var last = First(from, to, at) - 1;
        if (last < from) return null;
        var number = _values.Numbers[last].Number;
        var end = Math.Min(number.End + number.Word, at);
        if (at - end > Near) return null;
        if (Agree(text, words, number)) return IsOther(text, words, last) ? null : last;
        var isBeside = Passed(text.AsSpan(0, at), end, false, out var isOfUnits, out _) >= at && isOfUnits;
        // "1 230 zł, in it 230 zł of VAT, in words: one thousand two hundred and thirty" means the first one, as long as it is one sentence.
        // But "USD 600 deposit, balance USD 500 (in words: six hundred dollars)" is a mistake, since the bracket stands right after its number.
        if (isTold)
            for (var i = last - 1; i >= from && at - _values.Numbers[i].Number.End <= Far && !HasEnd(text.AsSpan(_values.Numbers[i].Number.End, at - _values.Numbers[i].Number.End)); i--)
                if (Agree(text, words, _values.Numbers[i].Number) && !IsOther(text, words, i) && (!isBeside || IsPartOfIt(text.AsSpan(_values.Numbers[i].Number.End, at - _values.Numbers[i].Number.End)))) return i;
        if (Passed(text.AsSpan(0, at), end, isTold, out var isSure, out var kind) < at || !isSure) return null;
        Passed(text, words.End, false, out _, out var after);
        return IsSameKind(KindOf(words, after), KindOf(number, kind)) && !(IsYear(number) && !number.HasUnit && !isTold && Math.Abs(words.Value) < 1900) ? last : null;

        static bool HasEnd(ReadOnlySpan<char> text)
        {
            for (var i = 0; i + 1 < text.Length; i++) if (text[i] is '.' or ';' && char.IsWhiteSpace(text[i + 1])) return true;
            return false;
        }

        // What is said between two numbers of which the second is a part of the first.
        static bool IsPartOfIt(ReadOnlySpan<char> text)
        {
            foreach (var word in (ReadOnlySpan<string>)["w tym", "VAT", "incl", "inkl", "davon", "darin", "MwSt", "USt", " tax"]) if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    /// <summary>The first number that starts at this place or after it.</summary>
    private int First(int from, int to, int at)
    {
        while (from < to)
        {
            var middle = (from + to) >>> 1;
            if (_values.Numbers[middle].Number.Start < at) from = middle + 1; else to = middle;
        }
        return from;
    }

    /// <summary>All numbers in digits by what they say, and those that say the same in their order.</summary>
    private (decimal Size, int At)[] Sizes()
    {
        var sizes = new List<(decimal Size, int At)>(_values.Numbers.Count);
        for (var i = 0; i < _values.Numbers.Count; i++)
        {
            var number = _values.Numbers[i].Number;
            sizes.Add((Size(number), i));
            if (number.Doubt != 0 && number.Value != 0) sizes.Add((Size(number with { Value = number.Other }), i));
        }
        sizes.Sort();
        return [.. sizes];
    }

    /// <summary>The nearest one before the words that says the same, or the first one after them.</summary>
    private int? Elsewhere(in SpelledPair pair, (decimal Size, int At)[] sizes)
    {
        const int most = 8;
        var (size, place) = (Math.Abs(pair.Words.Value), pair.Place);
        int from = 0, to = sizes.Length;
        while (from < to)
        {
            var middle = (from + to) >>> 1;
            var at = _values.Numbers[sizes[middle].At].Place;
            if (sizes[middle].Size < size || sizes[middle].Size == size && (at.Block < place.Block || at.Block == place.Block && at.Cell <= place.Cell)) from = middle + 1; else to = middle;
        }
        for (var i = from - 1; i >= Math.Max(0, from - most) && sizes[i].Size == size; i--) if (Fits(pair, sizes[i].At)) return sizes[i].At;
        for (var i = from; i < Math.Min(sizes.Length, from + most) && sizes[i].Size == size; i++) if (Fits(pair, sizes[i].At)) return sizes[i].At;
        return null;

        bool Fits(in SpelledPair pair, int at) => _values.Numbers[at].Number is { Of: 1 } number && Says(pair.Words.Value, number) && !(pair.Words.Currency != Currency.None && _currencies[at] != Currency.None && _currencies[at] != pair.Words.Currency);
    }

    /// <summary>What the digits say without their sign.</summary>
    private static decimal Size(in PrintedNumber number) => number.Value * (number.Noughts switch { 3 => 1_000m, 6 => 1_000_000m, 9 => 1_000_000_000m, 12 => 1_000_000_000_000m, _ => 1m });

    /// <summary>What the digits say beside some words, in the unit of these.</summary>
    private static decimal Said(string text, in SpelledNumber words, in PrintedNumber number)
    {
        var size = Size(number);
        if (IsInCents(text, number) || words.IsInCents && !number.HasUnit && size >= 1) size *= 0.01m;
        return words.Value < 0 && number.Sign == Sign.Minus ? -size : size;
    }

    /// <summary>50 cents, 50 gr</summary>
    private static bool IsInCents(string text, in PrintedNumber digits)
    {
        var at = digits.End;
        while (at < text.Length && at - digits.End < SpelledReader.MostBetween && char.IsWhiteSpace(text[at])) at++;
        var end = at;
        while (end < text.Length && end - at <= LongestCurrency && char.IsLetter(text[end])) end++;
        return end > at && SpelledReader.IsHundredth(text.AsSpan(at, end - at));
    }

    private static bool Agree(string text, in SpelledNumber words, in PrintedNumber digits)
    {
        if (words.HasMoney && IsInCents(text, digits)) return Says(words.Value, digits with { Value = digits.Value * 0.01m });
        // "fifty cents (50)", but not "fifty cents ($50)"
        return words.IsInCents && !digits.HasUnit && Says(words.Value * 100, digits) || Says(words.Value, digits);
    }

    /// <summary>Whether both count something, and not the same: "5% (five dollars)", "five days (5 years)", "100 USD (one hundred euros)".</summary>
    private bool IsOther(string text, in SpelledNumber words, int at)
    {
        var number = _values.Numbers[at].Number;
        Passed(text, words.End, false, out var isSure, out var kind);
        var said = KindOf(words, isSure ? kind : Kind.None);
        Passed(text, number.End + number.Word, false, out isSure, out kind);
        var printed = number.Of != 1 ? Kind.Percent : number.HasUnit && number.Word == 0 ? Kind.Money : isSure ? kind : Kind.None;
        return !IsSameKind(said, printed) || words.Currency != Currency.None && _currencies[at] != Currency.None && _currencies[at] != words.Currency;
    }

    /// <summary>The currency right before a number or right after it.</summary>
    private static Currency CurrencyOf(SpelledReader reader, string text, in PrintedNumber number)
    {
        var start = number.Start;
        while (start > 0 && number.Start - start < 3 && char.IsWhiteSpace(text[start - 1])) start--;
        var from = start;
        if (from > 0 && char.GetUnicodeCategory(text[from - 1]) == UnicodeCategory.CurrencySymbol) from--; else while (from > 0 && start - from < 5 && char.IsLetter(text[from - 1])) from--;
        if (reader.CurrencyOf(text.AsSpan(from, start - from)) is var before and not Currency.None) return before;
        var at = number.End + number.Word;
        while (at < text.Length && at - number.End - number.Word < SpelledReader.MostBetween && char.IsWhiteSpace(text[at])) at++;
        var end = at;
        if (end < text.Length && char.GetUnicodeCategory(text[end]) == UnicodeCategory.CurrencySymbol) end++; else while (end < text.Length && end - at <= LongestCurrency && char.IsLetter(text[end])) end++;
        return reader.CurrencyOf(text.AsSpan(at, end - at));
    }

    private static bool Says(decimal words, in PrintedNumber digits)
    {
        // A dash before an amount is more often one of a list, so a minus counts only when the words say it too.
        if (words < 0 && digits.Sign is not (Sign.Minus or Sign.Unsure)) return false;
        var (size, printed) = (Math.Abs(words), Size(digits));
        return printed == size || digits.Doubt != 0 && Size(digits with { Value = digits.Other }) == size || digits.Under.Noughts > 0 && printed * digits.Under.Times == size;
    }

    private static bool IsYear(in PrintedNumber number) => number is { Of: 1, Noughts: 0, LastDigit: 0, Doubt: '\0', Value: >= 1900 and < 2100 } && number.End - number.Start == 4;

    private static Kind KindOf(in SpelledNumber words, Kind after) => words.HasMoney ? Kind.Money : words.IsPercentage ? Kind.Percent : after;

    private static Kind KindOf(in PrintedNumber number, Kind beside) => number.Of != 1 ? Kind.Percent : beside != Kind.None ? beside : number.HasUnit && number.Word == 0 ? Kind.Money : Kind.None;

    private static bool IsSameKind(Kind one, Kind other) => one == Kind.None || other == Kind.None || one == other;

    /// <summary>Words that may stand between a number in words and the same one in digits.</summary>
    private static readonly FrozenDictionary<string, Kind> Units = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase)
    {
        ["percent"] = Kind.Percent, ["per"] = Kind.None, ["cent"] = Kind.None, ["procent"] = Kind.Percent, ["procenta"] = Kind.Percent, ["prozent"] = Kind.Percent,
        ["zł"] = Kind.Money, ["zl"] = Kind.Money, ["pln"] = Kind.Money, ["złotych"] = Kind.Money, ["zlotych"] = Kind.Money, ["złote"] = Kind.Money, ["złoty"] = Kind.Money, ["eur"] = Kind.Money, ["euro"] = Kind.Money, ["euros"] = Kind.Money,
        ["usd"] = Kind.Money, ["dollars"] = Kind.Money, ["dollar"] = Kind.Money, ["cents"] = Kind.Money, ["gbp"] = Kind.Money, ["pounds"] = Kind.Money, ["chf"] = Kind.Money, ["franken"] = Kind.Money, ["gr"] = Kind.Money, ["groszy"] = Kind.Money,
        ["us"] = Kind.None, ["netto"] = Kind.None, ["brutto"] = Kind.None, ["net"] = Kind.None, ["gross"] = Kind.None, ["business"] = Kind.None, ["calendar"] = Kind.None, ["consecutive"] = Kind.None, ["working"] = Kind.None, ["roboczych"] = Kind.None, ["kalendarzowych"] = Kind.None,
        ["day"] = Kind.Day, ["days"] = Kind.Day, ["dni"] = Kind.Day, ["dzień"] = Kind.Day, ["tag"] = Kind.Day, ["tage"] = Kind.Day, ["tagen"] = Kind.Day, ["werktage"] = Kind.Day, ["werktagen"] = Kind.Day,
        ["month"] = Kind.Month, ["months"] = Kind.Month, ["miesiąc"] = Kind.Month, ["miesiące"] = Kind.Month, ["miesięcy"] = Kind.Month, ["monat"] = Kind.Month, ["monate"] = Kind.Month, ["monaten"] = Kind.Month,
        ["year"] = Kind.Year, ["years"] = Kind.Year, ["rok"] = Kind.Year, ["lat"] = Kind.Year, ["lata"] = Kind.Year, ["jahr"] = Kind.Year, ["jahre"] = Kind.Year, ["jahren"] = Kind.Year,
        ["week"] = Kind.Week, ["weeks"] = Kind.Week, ["tygodnie"] = Kind.Week, ["tygodni"] = Kind.Week, ["wochen"] = Kind.Week, ["hour"] = Kind.Hour, ["hours"] = Kind.Hour, ["godziny"] = Kind.Hour, ["godzin"] = Kind.Hour, ["stunden"] = Kind.Hour,
        ["minutes"] = Kind.Minute, ["minut"] = Kind.Minute, ["minuten"] = Kind.Minute, ["shares"] = Kind.Share, ["akcji"] = Kind.Share, ["aktien"] = Kind.Share, ["sztuk"] = Kind.Share, ["stück"] = Kind.Share,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Kind>.AlternateLookup<ReadOnlySpan<char>> KnownUnits = Units.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// Passes at most four words with the spaces, hyphens and signs of currencies around them, and with <paramref name="marks"/> also commas and colons. <paramref name="isSure"/> says whether all the words
    /// are units, and <paramref name="kind"/> what the first of them counts.
    /// </summary>
    private static int Passed(ReadOnlySpan<char> text, int at, bool marks, out bool isSure, out Kind kind)
    {
        const int longest = 20, most = 4;
        (isSure, kind) = (true, Kind.None);
        for (var words = 0; ; words++)
        {
            for (var steps = 0; steps < SpelledReader.MostBetween && at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] is '%' or '-' || marks && text[at] is ',' or ':' or '–' || char.GetUnicodeCategory(text[at]) == UnicodeCategory.CurrencySymbol); steps++) at++;
            if (at == text.Length || !char.IsLetter(text[at]) || words == most) return at;
            var from = at;
            while (at < text.Length && at - from <= longest && char.IsLetter(text[at])) at++;
            if (!KnownUnits.TryGetValue(text[from..at], out var one)) isSure = false; else if (kind == Kind.None) kind = one;
            if (at < text.Length && text[at] == '.') at++; // zł., Fr.
        }
    }

    /// <summary>Where the bracket opens before a number in words, or "in words" stands; -1 when neither does.</summary>
    private static int Opening(string text, int start, out bool isTold)
    {
        var from = Math.Max(0, start - Near);
        var before = text.AsSpan(from, start - from);
        var told = Told(before);
        isTold = told >= 0;
        var open = before.LastIndexOfAny('(', '[', '/');
        if (open >= 0 && (told > open || IsOfUnits(before[(open + 1)..]))) return from + open;
        return told >= 0 ? from + told : -1;
    }

    /// <summary>Where "słownie:" and the like stand, with nothing but a currency between them and the end; -1 when they do not.</summary>
    private static int Told(ReadOnlySpan<char> before)
    {
        foreach (var label in (ReadOnlySpan<string>)["słownie", "slownie", "in words", "in worten"])
        {
            var at = before.LastIndexOf(label, StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && (at == 0 || !char.IsLetter(before[at - 1])) && IsOfUnits(before[(at + label.Length)..])) return at;
        }
        return -1;
    }

    private static bool IsOfUnits(ReadOnlySpan<char> text)
    {
        foreach (var part in text.Split(' '))
            if (text[part].Trim(" :.,-–()\n\r\t") is { IsEmpty: false } word && !KnownUnits.ContainsKey(word)) return false;
        return true;
    }
}
