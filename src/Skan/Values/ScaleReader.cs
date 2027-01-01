using System.Collections.Frozen;
using System.Globalization;

namespace Skan.Values;

/// <summary>What a heading says about the numbers under it: the noughts that were left out, and the currency. "w tys. zł" gives 3 and PLN, "EUR" alone 0 and EUR.</summary>
internal readonly record struct Scale(byte Noughts, string? Money);

/// <summary>Where the words stand. In a heading of a column they are short and mean little else, in a sentence they may speak of anything.</summary>
internal enum ScalePlace
{
    Heading,
    /// <summary>The name of a row.</summary>
    Label,
    /// <summary>A line over a table.</summary>
    Caption,
    /// <summary>A sentence for the whole document: "Amounts are presented in thousands of euros."</summary>
    Sentence,
}

/// <summary>Finds words such as "w tys. zł", "in millions of euros", "TEUR", "€m" and "$'000".</summary>
internal sealed class ScaleReader
{
    private const int LongestHeading = 400, LongestWord = 16;

    private enum Kind : byte { Word, Symbol, Digits, Mark, Line }

    private readonly record struct Token(int Start, int End, Kind Kind);

    private static readonly FrozenDictionary<string, byte> Scales = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
    {
        ["tys"] = 3, ["tysiąc"] = 3, ["tysiące"] = 3, ["tysięcy"] = 3, ["tysiącach"] = 3, ["mln"] = 6, ["milion"] = 6, ["miliony"] = 6, ["milionów"] = 6, ["milionach"] = 6, ["mld"] = 9, ["miliardy"] = 9, ["miliardów"] = 9, ["miliardach"] = 9,
        ["thousand"] = 3, ["thousands"] = 3, ["thous"] = 3, ["million"] = 6, ["millions"] = 6, ["billion"] = 9, ["billions"] = 9, ["bn"] = 9,
        ["Tsd"] = 3, ["Tausend"] = 3, ["Mio"] = 6, ["Millionen"] = 6, ["Mrd"] = 9, ["Milliarden"] = 9,
        ["milliers"] = 3, ["milliards"] = 9, ["miles"] = 3, ["millones"] = 6, ["migliaia"] = 3, ["milioni"] = 6, ["miliardi"] = 9, ["tis"] = 3, ["tisíc"] = 3, ["tisících"] = 3, ["tisícoch"] = 3, ["mil"] = 6, ["milionech"] = 6, ["miliónoch"] = 6,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Letters that are a scale only right beside a currency: k€, €m, EUR m. T is only before one.</summary>
    private static readonly FrozenDictionary<string, byte> Letters = new Dictionary<string, byte>(StringComparer.Ordinal)
    {
        ["k"] = 3, ["K"] = 3, ["T"] = 3, ["m"] = 6, ["M"] = 6, ["mn"] = 6, ["Mn"] = 6, ["MM"] = 6, ["mm"] = 6, ["Md"] = 9, ["B"] = 9, ["b"] = 9,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> Currencies = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["zł"] = "PLN", ["zl"] = "PLN", ["ZŁ"] = "PLN", ["Zł"] = "PLN", ["PLN"] = "PLN", ["pln"] = "PLN", ["złotych"] = "PLN", ["złote"] = "PLN", ["zlotys"] = "PLN", ["zloty"] = "PLN", ["ZŁOTYCH"] = "PLN", ["Zlotys"] = "PLN", ["Zloty"] = "PLN",
        ["€"] = "EUR", ["EUR"] = "EUR", ["eur"] = "EUR", ["Eur"] = "EUR", ["euro"] = "EUR", ["Euro"] = "EUR", ["EURO"] = "EUR", ["euros"] = "EUR", ["Euros"] = "EUR", ["EUROS"] = "EUR", ["eur"] = "EUR",
        ["$"] = "USD", ["USD"] = "USD", ["dollars"] = "USD", ["Dollars"] = "USD", ["DOLLARS"] = "USD", ["dolarów"] = "USD", ["dolarach"] = "USD",
        ["£"] = "GBP", ["GBP"] = "GBP", ["pounds"] = "GBP", ["CHF"] = "CHF", ["francs"] = "CHF", ["Franken"] = "CHF", ["Kč"] = "CZK", ["kč"] = "CZK", ["CZK"] = "CZK", ["korun"] = "CZK", ["korunách"] = "CZK",
        ["SEK"] = "SEK", ["NOK"] = "NOK", ["DKK"] = "DKK", ["HUF"] = "HUF", ["RON"] = "RON", ["UAH"] = "UAH", ["RUB"] = "RUB", ["TRY"] = "TRY", ["JPY"] = "JPY", ["¥"] = "JPY", ["CNY"] = "CNY", ["RMB"] = "CNY", ["HKD"] = "HKD", ["SGD"] = "SGD",
        ["KRW"] = "KRW", ["INR"] = "INR", ["AUD"] = "AUD", ["CAD"] = "CAD", ["NZD"] = "NZD", ["ZAR"] = "ZAR", ["BRL"] = "BRL", ["MXN"] = "MXN", ["ILS"] = "ILS", ["DM"] = "DEM",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The currencies that are written in one word with their scale: TEUR, kUSD, MPLN.</summary>
    private static readonly FrozenSet<string> Joined = FrozenSet.Create(StringComparer.Ordinal, "EUR", "USD", "PLN", "CHF", "GBP", "CZK", "SEK", "NOK", "DKK", "HUF", "CAD", "AUD", "JPY", "DM", "Euro");

    private static readonly FrozenSet<string> Before = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "w", "we", "in", "en", "v", "ve", "em", "i");

    private static readonly FrozenSet<string> Between = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "of", "d", "de", "des", "di", "in", "US", "Polish", "polskich", "amerykańskich", "U", "S");

    /// <summary>Beginnings of words by which a sentence tells that it is about the numbers of the document.</summary>
    private static readonly string[] Telling =
    [
        "sprawozda", "dane", "kwoty", "liczby", "wartości", "wykazan", "wyrażon", "przedstawi", "zaprezentow", "prezentow", "podan", "sporządz", "zaokrągl",
        "amounts", "figures", "presented", "expressed", "stated", "rounded", "reported", "otherwise", "prepared", "values",
        "beträge", "angaben", "zahlen", "werte", "angegeben", "dargestellt", "aufgestellt", "gerundet", "ausgewiesen",
        "montants", "chiffres", "présenté", "exprimé", "importes", "cifras", "expresad", "importi", "espressi", "částky", "údaje", "uveden",
    ];

    private const int MostAsked = 50; // in one text

    private readonly List<Token> _tokens = [];
    private int _asked;

    /// <summary>What a text says about the numbers it stands over or beside; null when it says nothing.</summary>
    public Scale? Read(string text, ScalePlace place)
    {
        if (place != ScalePlace.Sentence && text.Length > LongestHeading) return null;
        Divide(text, place == ScalePlace.Sentence ? MostTokens : LongestHeading);
        Scale? found = null;
        for (var i = 0; i < _tokens.Count; i++)
        {
            if (Find(text, i) is not { Scale: var scale } phrase || !Stands(text, phrase.From, phrase.To, place, false, scale.Money is not null)) continue;
            // "2024 EUR, 2023 TEUR" in one cell says nothing about which number is which.
            if (found is { } other && other.Noughts != scale.Noughts) return null;
            found ??= scale;
        }
        if (found is not null || place is ScalePlace.Caption or ScalePlace.Sentence) return found;
        for (var i = 0; i < _tokens.Count; i++) if (Money(text, i) is { } money && Stands(text, i, i, place, true)) return new(0, money);
        return null;
    }

    /// <summary>The units of a line that holds nothing else but them and dates, in their order: "EUR TEUR", "2024 TEUR 2023 TEUR". Null when there are other words.</summary>
    public List<Scale>? Units(string text)
    {
        if (text.Length > LongestHeading) return null;
        Divide(text, LongestHeading);
        var units = new List<Scale>();
        for (var i = 0; i < _tokens.Count; i++)
        {
            Phrase? here = null;
            for (var k = i; k < Math.Min(i + 4, _tokens.Count) && here is null; k++) if (Find(text, k) is { } phrase && phrase.From == i) here = phrase;
            if (here is { } found)
            {
                // "12 million EUR" over a table is an amount, unlike "2024 TEUR" and "31.12.2024 TEUR".
                if (IsKind(i - 1, Kind.Digits) && !IsYear(text, i - 1)) return null;
                i = found.To;
                if (IsKind(i + 1, Kind.Digits) && !IsYear(text, i + 1) && !IsDate(i + 1) && !IsNote(text, i + 1)) return null;
            }
            else if (_tokens[i].Kind is Kind.Mark or Kind.Line or Kind.Digits || IsBefore(text, i)) continue;
            else if (Money(text, i) is { } money) here = new(new(0, money), i, i);
            else return null;
            units.Add(here.GetValueOrDefault().Scale);
        }
        return units.Count > 0 ? units : null;
    }

    private const int MostTokens = 20_000;

    private void Divide(ReadOnlySpan<char> text, int most)
    {
        _tokens.Clear();
        _asked = 0;
        for (var i = 0; i < text.Length && _tokens.Count < most;)
        {
            var (c, start) = (text[i++], i - 1);
            Kind kind;
            if (char.IsLetter(c)) { while (i < text.Length && char.IsLetter(text[i])) i++; kind = Kind.Word; }
            else if (char.IsAsciiDigit(c)) { while (i < text.Length && char.IsAsciiDigit(text[i])) i++; kind = Kind.Digits; }
            else if (c is '\n' or '\r') kind = Kind.Line;
            else if (char.IsWhiteSpace(c)) continue;
            else kind = char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol ? Kind.Symbol : Kind.Mark;
            _tokens.Add(new(start, i, kind));
        }
    }

    private bool IsKind(int i, Kind kind) => (uint)i < (uint)_tokens.Count && _tokens[i].Kind == kind;

    private bool Touches(int i) => i > 0 && i < _tokens.Count && _tokens[i - 1].End == _tokens[i].Start;

    private bool IsMark(ReadOnlySpan<char> text, int i, string marks) => IsKind(i, Kind.Mark) && marks.Contains(text[_tokens[i].Start]);

    private bool IsBefore(ReadOnlySpan<char> text, int i) => IsKind(i, Kind.Word) && Before.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text[_tokens[i].Start.._tokens[i].End]);

    private string? Money(ReadOnlySpan<char> text, int i)
    {
        if (!IsKind(i, Kind.Word) && !IsKind(i, Kind.Symbol)) return null;
        var word = text[_tokens[i].Start.._tokens[i].End];
        return word.Length <= LongestWord && Currencies.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(word, out var code) ? code : null;
    }

    private readonly record struct Phrase(Scale Scale, int From, int To);

    /// <summary>The words of a scale of which this is the main one, wherever they stand.</summary>
    private Phrase? Find(ReadOnlySpan<char> text, int i)
    {
        var token = _tokens[i];
        var word = text[token.Start..token.End];
        if (word.Length > LongestWord) return null;
        byte noughts;
        var (from, to) = (i, i);
        string? money = null;
        if (token.Kind == Kind.Digits)
        {
            // '000, €000 and EUR 000, but not the end of 1 000 or of 1,000.
            if (word is not "000") return null;
            var isMarked = IsMark(text, i - 1, "'’‘`");
            if (isMarked) from--;
            if (IsKind(from - 1, Kind.Digits) || IsMark(text, from - 1, ".,") || IsKind(i + 1, Kind.Digits) || IsMark(text, i + 1, ".,'’") && IsKind(i + 2, Kind.Digits)) return null;
            if (IsKind(i + 1, Kind.Word) && Touches(i + 1) && text[_tokens[i + 1].Start.._tokens[i + 1].End] is "s") to++;
            (noughts, money) = (3, Around(text, ref from, ref to));
            if (money is null && !isMarked) return null;
        }
        else if (token.Kind != Kind.Word) return null;
        else if (Scales.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(word, out noughts))
        {
            if (IsMark(text, i + 1, ".") && Touches(i + 1)) to++; else if (word is "mil" or "Mil" or "MIL" or "thous") return null;
            money = Around(text, ref from, ref to);
            // "miles" and "i" are words of other languages too.
            if (word.Equals("miles", StringComparison.OrdinalIgnoreCase) && money is null) return null;
        }
        else if (word.Length is 3 or 4 or 5 && word[0] is 'T' or 'k' or 'K' or 'M' or 'm' && Joined.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word[1..]))
            (noughts, money) = (word[0] is 'M' or 'm' ? (byte)6 : (byte)3, word is [_, 'E', 'u', ..] ? "EUR" : word is [_, 'D', 'M'] ? "DEM" : word[1..].ToString());
        else if (Letters.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(word, out noughts))
        {
            if (Money(text, i + 1) is { } after && Touches(i + 1)) (money, to) = (after, i + 1);
            else if (word is not "T" && Money(text, i - 1) is { } before && (Touches(i) || word is "k" or "K" or "m" or "M" or "mn")) (money, from) = (before, i - 1);
            else return null;
        }
        else return null;
        return new(new(noughts, money), from, to);
    }

    /// <summary>The currency beside the words of a scale, which are made longer by it: "tys. zł", "millions of euros", "EUR in thousands".</summary>
    private string? Around(ReadOnlySpan<char> text, ref int from, ref int to)
    {
        for (int i = to + 1, steps = 0; steps < 4 && i < _tokens.Count; i++, steps++)
        {
            if (Money(text, i) is { } money) { to = i; return money; }
            if (IsMark(text, i, "'’.")) continue;
            if (!IsKind(i, Kind.Word) || !Between.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text[_tokens[i].Start.._tokens[i].End])) break;
        }
        var before = from - 1;
        if (IsKind(before, Kind.Word) && text[_tokens[before].Start.._tokens[before].End] is "in" or "In" or "w") before--;
        if (Money(text, before) is not { } first) return null;
        from = before;
        return first;
    }

    /// <summary>Whether the words from one token to another are a statement about numbers somewhere else, and not an amount or a part of a sentence.</summary>
    private bool Stands(ReadOnlySpan<char> text, int from, int to, ScalePlace place, bool isOnlyMoney, bool hasMoney = true)
    {
        // "12 mln zł" and "TEUR 952" are amounts, also where a narrow cell parts them into two lines. Over a column there may be a year: "2024 TEUR".
        int before = from - 1, after = to + 1;
        while (IsKind(before, Kind.Line)) before--;
        while (IsKind(after, Kind.Line)) after++;
        var mayHaveYear = place is ScalePlace.Heading or ScalePlace.Caption;
        if (IsKind(before, Kind.Digits) && !(mayHaveYear && IsYear(text, before))) return false;
        // TEUR1) has the number of a note.
        var hasNote = IsNote(text, after);
        if (IsKind(after, Kind.Digits) && !hasNote && !(mayHaveYear && IsYear(text, after))) return false;
        if (IsMark(text, after, "-–−") && IsKind(after + 1, Kind.Digits) && Touches(after + 1)) return false;
        if (IsDenied(text, from)) return false;
        var isAfterWord = IsBefore(text, from - 1);
        var isOpen = from == 0 || _tokens[from - 1].Kind is Kind.Line or Kind.Digits || IsMark(text, from - 1, "([{/|:;,–—-*");
        var isClosed = to == _tokens.Count - 1 || _tokens[to + 1].Kind is Kind.Line or Kind.Digits || IsMark(text, to + 1, ")]}/|:;,.–—-*");
        return place switch
        {
            ScalePlace.Heading or ScalePlace.Label => isOnlyMoney ? (isAfterWord || isOpen) && isClosed : hasMoney || isAfterWord || isOpen && isClosed,
            ScalePlace.Caption => isAfterWord && (hasMoney || isClosed) || isOpen && isClosed && !IsCut(text, from, to),
            _ => isAfterWord && hasMoney && _asked++ < MostAsked && IsToldBy(text, from, to),
        };
    }

    /// <summary>The 1 of "TEUR1)"</summary>
    private bool IsNote(ReadOnlySpan<char> text, int i) => IsKind(i, Kind.Digits) && Touches(i) && _tokens[i].End - _tokens[i].Start == 1 && (i + 1 == _tokens.Count || IsMark(text, i + 1, ")"));

    /// <summary>The 31 of 31.12.2024 and of 31.12., but not the 1 of 1.25</summary>
    private bool IsDate(int i) => IsShort(i) && IsKind(i + 1, Kind.Mark) && Touches(i + 1) && IsShort(i + 2) && Touches(i + 2) && IsKind(i + 3, Kind.Mark) && Touches(i + 3);

    private bool IsShort(int i) => IsKind(i, Kind.Digits) && _tokens[i].End - _tokens[i].Start <= 2;

    /// <summary>"in euros, not in thousands of euros"</summary>
    private bool IsDenied(ReadOnlySpan<char> text, int from)
    {
        var i = from - 1;
        for (; i >= from - 3 && IsKind(i, Kind.Word); i--) if (IsNo(text[_tokens[i].Start.._tokens[i].End])) return true;
        // "NOT (in millions)", while "not audited (in millions)" denies something else.
        return IsMark(text, i, "([\"") && IsKind(i - 1, Kind.Word) && IsNo(text[_tokens[i - 1].Start.._tokens[i - 1].End]);

        static bool IsNo(ReadOnlySpan<char> word) => word is "not" or "Not" or "NOT" or "nie" or "Nie" or "NIE" or "nicht" or "Nicht" or "NICHT" or "non" or "pas" or "no" or "ne" or "never";
    }

    /// <summary>Whether the text ends inside brackets, as "(last year: TEUR" does when the number stands in the next block.</summary>
    private bool IsCut(ReadOnlySpan<char> text, int from, int to)
    {
        if (to < _tokens.Count - 1) return false;
        for (var i = from - 1; i >= 0 && !IsMark(text, i, ")]"); i--) if (IsMark(text, i, "([")) return true;
        return false;
    }

    private bool IsYear(ReadOnlySpan<char> text, int i) => text[_tokens[i].Start.._tokens[i].End] is ['1', '9', _, _] or ['2', '0', _, _] && !IsKind(i - 1, Kind.Digits) && !IsMark(text, i - 1, ",");

    /// <summary>Whether a word near by tells that the sentence is about the numbers of the document.</summary>
    private bool IsToldBy(ReadOnlySpan<char> text, int from, int to)
    {
        const int Far = 30;
        for (var i = Math.Max(0, from - Far); i < Math.Min(_tokens.Count, to + Far); i++)
        {
            if (_tokens[i].Kind != Kind.Word) continue;
            var word = text[_tokens[i].Start.._tokens[i].End];
            foreach (var start in Telling) if (word.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
