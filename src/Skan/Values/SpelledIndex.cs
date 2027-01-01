using System.Runtime.CompilerServices;
using Skan.Quotes;

namespace Skan.Values;

/// <summary>A number in words and the same one in digits beside it, when there is one.</summary>
internal readonly record struct SpelledPair(ValueIndex.Place Place, SpelledNumber Words, ValueIndex.Place DigitsPlace, PrintedNumber? Digits, bool IsTold)
{
    /// <summary>Whether both say the same; null when there are no digits.</summary>
    public bool? Agrees => Digits is { } digits ? SpelledIndex.Agree(Words, digits) : null;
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

    /// <summary>How far the digits may be from the words, in characters.</summary>
    private const int Near = 40;

    private SpelledIndex(Document document)
    {
        var values = ValueIndex.Of(document);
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

        // An invoice says its sum in words on a line of its own. The digits are then those nearest before it that say the same.
        Dictionary<decimal, List<int>>? digits = null;
        List<SpelledPair> pairs = [], alone = [];
        foreach (var one in all)
        {
            var pair = one;
            if (pair is { Digits: null } && (pair.IsTold || pair.Words is { HasMoney: true, Words: > 1 }) && Elsewhere(pair) is { } at) pair = pair with { DigitsPlace = values.Numbers[at].Place, Digits = values.Numbers[at].Number };
            var isNumber = !pair.Words.IsAmbiguous || (pair.Words.Value == 10 ? reader.IsTenNumber : reader.IsElfNumber);
            if (pair.Digits is not null || pair.IsTold || pair.Words.HasMoney && isNumber && pair.Words.Words > 0) pairs.Add(pair);
            if (one.Agrees == true) continue;
            if (isNumber && (pair.Words.Value is not (0 or 1) || pair.Words is { HasMoney: true } or { IsPercentage: true } || one.Digits is not null)) alone.Add(pair);
        }
        (Pairs, Alone) = (pairs, alone);

        void Read(ValueIndex.Place place, string text)
        {
            var first = next;
            while (next < values.Numbers.Count && values.Numbers[next].Place == place) next++;
            if (text.Length < 3) return;
            found.Clear();
            reader.Read(text, found);
            foreach (var words in found)
            {
                var digits = After(text, words, first, next) ?? Before(text, words, first, next, out var isTold);
                all.Add(new(place, words, place, digits is { } at ? values.Numbers[at].Number : null, digits is null && IsTold(text, words.Start)));
            }
        }

        // thirty (30) days, five percent (5%), one hundred thousand US dollars ($100,000)
        int? After(string text, SpelledNumber words, int from, int to)
        {
            var at = Passed(text, words.End, out var isSure);
            if (at >= text.Length || text[at] is not ('(' or '[')) return null;
            var i = First(from, to, at);
            if (i == to || values.Numbers[i].Number.Start > at + 12) return null;
            var end = text.AsSpan(at + 1).IndexOfAny(')', ']');
            if (end is < 0 or > 50) return null;
            end += at + 1;
            // "from three to ten (3-10) days" has two, and the one that says the same is meant.
            var last = i;
            for (; last < to && values.Numbers[last].Number.Start < end; last++) if (Agree(words, values.Numbers[last].Number)) return last;
            // "for two reasons (1)" is no mistake but the beginning of a list.
            return isSure && last == i + 1 && IsPlain(text, values.Numbers[i].Number, end) && IsSameKind(text, words, values.Numbers[i].Number) ? i : null;
        }

        // 30 (thirty) days, 1 230,00 zł (słownie: jeden tysiąc dwieście trzydzieści złotych), EUR 500, in words: five hundred
        int? Before(string text, SpelledNumber words, int from, int to, out bool isTold)
        {
            var at = Opening(text, words.Start, out isTold);
            if (at < 0) return null;
            var last = First(from, to, at) - 1;
            if (last < from) return null;
            var number = values.Numbers[last].Number;
            var end = Math.Min(number.End + number.Word, at);
            if (at - end > Near) return null;
            if (Agree(words, number)) return last;
            return Passed(text, end, out var isKnown) >= at && isKnown && IsPlain(text, number, at) && IsSameKind(text, words, number) ? last : null;
        }

        // The first number that starts at this place or after it.
        int First(int from, int to, int at)
        {
            while (from < to)
            {
                var middle = (from + to) >>> 1;
                if (values.Numbers[middle].Number.Start < at) from = middle + 1; else to = middle;
            }
            return from;
        }

        int? Elsewhere(in SpelledPair pair)
        {
            if (digits is null)
            {
                digits = [];
                for (var i = 0; i < values.Numbers.Count; i++)
                {
                    var (size, number) = (Size(values.Numbers[i].Number), values.Numbers[i].Number);
                    if (!digits.TryGetValue(size, out var places)) digits[size] = places = [];
                    places.Add(i);
                    if (number.Doubt != 0 && number.Other != 0) { if (!digits.TryGetValue(number.Other, out places)) digits[number.Other] = places = []; places.Add(i); }
                }
            }
            if (!digits.TryGetValue(pair.Words.Value, out var same)) return null;
            var place = pair.Place;
            var after = same.FindIndex(i => values.Numbers[i].Place is var at && (at.Block > place.Block || at.Block == place.Block && at.Cell > place.Cell));
            return after < 0 ? same[^1] : after == 0 ? same[0] : same[after - 1];
        }
    }

    public static decimal Size(in PrintedNumber number) => number.Value * (number.Noughts switch { 3 => 1_000m, 6 => 1_000_000m, 9 => 1_000_000_000m, 12 => 1_000_000_000_000m, _ => 1m });

    public static bool Agree(in SpelledNumber words, in PrintedNumber digits) => Says(words.Value, digits) || words.IsInCents && Says(words.Value * 100, digits);

    private static bool Says(decimal words, in PrintedNumber digits) => Size(digits) == words || digits.Doubt != 0 && digits.Other == words || digits.Under.Noughts > 0 && Size(digits) * digits.Under.Times == words;

    /// <summary>Whether nothing follows that makes another number of it, as in "1 ½", "1 1/2" and "24x7".</summary>
    private static bool IsPlain(string text, in PrintedNumber number, int end)
    {
        if (number.End < end && char.IsLetter(text[number.End]) && !text.AsSpan(number.End).StartsWith("th", StringComparison.Ordinal)) return false;
        foreach (var c in text.AsSpan(number.End, Math.Max(0, end - number.End))) if (char.IsNumber(c) || c is '/' or '\u2215' or '\u2044') return false;
        return true;
    }

    /// <summary>Whether the two can be about the same thing: "Year One (1998)" and "$4,000,000 (Two Years)" are not.</summary>
    private static bool IsSameKind(string text, in SpelledNumber words, in PrintedNumber digits)
    {
        if (digits is { Of: 1, Noughts: 0, LastDigit: 0, Value: >= 1900 and < 2100 } && digits.End - digits.Start == 4 && words.Value < 1900) return false;
        return !digits.HasUnit || digits.Of != 1 || words.HasMoney || words.End >= text.Length || text[words.End] is ')' or ']' or '/' || !IsTime(text, words.End);

        static bool IsTime(string text, int at)
        {
            Passed(text, at, out var isSure);
            return isSure;
        }
    }

    /// <summary>Words that stand between a number in words and the same one in digits.</summary>
    private static bool IsUnit(ReadOnlySpan<char> word) => word.Length <= 12 && Units.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);

    private static readonly HashSet<string> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        "percent", "per", "cent", "procent", "procenta", "prozent", "zł", "zl", "pln", "złotych", "złote", "złoty", "eur", "euro", "euros", "usd", "us", "dollars", "dollar", "gbp", "pounds", "chf", "franken", "netto", "brutto", "net", "gross",
        "day", "days", "business", "calendar", "working", "month", "months", "year", "years", "week", "weeks", "hour", "hours", "minutes", "dni", "dzień", "roboczych", "kalendarzowych", "miesięcy", "miesiące", "miesiąc", "lat", "lata", "rok",
        "tygodni", "tygodnie", "godzin", "godziny", "tage", "tagen", "tag", "monate", "monaten", "monat", "jahre", "jahren", "jahr", "wochen", "stunden", "werktage", "werktagen", "shares", "akcji", "aktien", "sztuk", "stück",
    };

    /// <summary>Passes at most four words and the spaces around them. <paramref name="isSure"/> says whether all of them are units.</summary>
    private static int Passed(string text, int at, out bool isSure)
    {
        isSure = true;
        for (var words = 0; words <= 4; words++)
        {
            for (var steps = 0; steps < SpelledReader.MostBetween && at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] is '%' or '-' || char.GetUnicodeCategory(text[at]) == System.Globalization.UnicodeCategory.CurrencySymbol); steps++) at++;
            if (at == text.Length || !char.IsLetter(text[at]) || words == 4) return at;
            var from = at;
            while (at < text.Length && at - from <= 20 && char.IsLetter(text[at])) at++;
            if (!IsUnit(text.AsSpan(from, at - from))) isSure = false;
        }
        return at;
    }

    /// <summary>Where the bracket opens before a number in words, or "in words" stands; -1 when neither does.</summary>
    private static int Opening(string text, int start, out bool isTold)
    {
        var from = Math.Max(0, start - Near);
        var before = text.AsSpan(from, start - from);
        var told = Told(before);
        isTold = told >= 0;
        var open = before.LastIndexOfAny('(', '[', '/');
        if (open >= 0)
        {
            var between = before[(open + 1)..].Trim();
            var isShort = true;
            foreach (var word in between.Split(' ')) isShort &= between[word].Trim(" :.,").IsEmpty || IsUnit(between[word].Trim(" :.,"));
            if (isShort || told > open) return from + open;
        }
        return told >= 0 ? from + told : -1;
    }

    private static bool IsTold(string text, int start)
    {
        var from = Math.Max(0, start - Near);
        return Told(text.AsSpan(from, start - from)) >= 0;
    }

    /// <summary>Where "słownie:" and the like stand, with nothing but a currency between them and the end; -1 when they do not.</summary>
    private static int Told(ReadOnlySpan<char> before)
    {
        foreach (var label in (ReadOnlySpan<string>)["słownie", "slownie", "in words", "amount in letters", "in worten", "worten"])
        {
            var at = before.LastIndexOf(label, StringComparison.OrdinalIgnoreCase);
            if (at < 0 || at > 0 && char.IsLetter(before[at - 1])) continue;
            var rest = before[(at + label.Length)..];
            var isAll = true;
            foreach (var word in rest.Split(' ')) isAll &= rest[word].Trim(" :.,-–()\n\t").IsEmpty || IsUnit(rest[word].Trim(" :.,-–()\n\t"));
            if (isAll) return at;
        }
        return -1;
    }
}
