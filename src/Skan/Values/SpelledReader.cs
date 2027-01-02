using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Skan.Values;

/// <summary>A currency, as far as two of them have to be told apart. All dollars are one, and so are all crowns.</summary>
internal enum Currency : byte { None, Zloty, Euro, Dollar, Pound, Franc, Crown }

/// <summary>A number written in words at characters <paramref name="Start"/> to <paramref name="End"/> of a text.</summary>
/// <param name="Start">Where it starts.</param>
/// <param name="End">Where it ends, with the currency and the hundredths that belong to it.</param>
/// <param name="Value">Its value.</param>
/// <param name="Words">How many words make the number itself.</param>
/// <param name="HasMoney">Whether a currency follows.</param>
/// <param name="IsPercentage">Whether the word "percent" follows.</param>
internal readonly record struct SpelledNumber(int Start, int End, decimal Value, int Words, bool HasMoney, bool IsPercentage = false)
{
    /// <summary>Whether it is a word that means something else in another language: "ten" is "this" in Polish and Czech, an "elf" is no number in English.</summary>
    public bool IsAmbiguous { get; init; }
    /// <summary>Whether it is an amount in cents alone: "fifty cents" is 0.50, and digits beside it may say 50.</summary>
    public bool IsInCents { get; init; }
    /// <summary>The currency, when it is a known one.</summary>
    public Currency Currency { get; init; }
}

/// <summary>Reads numbers written in words, in Polish, English and German: "jeden tysiąc dwieście trzydzieści cztery złote 50/100", "thirty", "eintausendzweihundert Euro".</summary>
internal sealed class SpelledReader
{
    /// <summary>Of 999 999 in German, and some more.</summary>
    private const int LongestWord = 80;

    private enum Role : byte
    {
        /// <summary>1 to 9.</summary>
        Unit,
        /// <summary>10 to 19.</summary>
        Teen,
        /// <summary>20 to 90.</summary>
        Ten,
        /// <summary>100 to 900 in one word.</summary>
        Hundred,
        /// <summary>The English word "hundred", which needs a number before it.</summary>
        TimesHundred,
        /// <summary>A thousand, a million and so on.</summary>
        Scale,
        /// <summary>A whole number under a million in one word: zweihundertfünfzigtausend.</summary>
        Joined,
        /// <summary>Nought, which stands alone.</summary>
        Zero,
    }

    [Flags]
    private enum Language : byte { Polish = 1, English = 2, German = 4 }

    /// <param name="Role">What it does in a number.</param>
    /// <param name="Value">Its value.</param>
    /// <param name="Language">The languages it belongs to.</param>
    /// <param name="IsSingular">Whether it may stand without a number before it, as "tysiąc" does and "tysięcy" does not.</param>
    private readonly record struct Word(Role Role, long Value, Language Language, bool IsSingular = false);

    /// <summary>A Billion has twelve noughts in German and nine in English.</summary>
    private static readonly Word GermanBillion = new(Role.Scale, 1_000_000_000_000, Language.German);

    /// <summary>A number word in a text.</summary>
    private readonly record struct Place(int Start, int End, Word Word);

    // Without marks over and through the letters, as many write them: piecset, szescdziesiat.
    private static readonly FrozenDictionary<string, Word> Words = Table();

    private static readonly FrozenDictionary<string, Word>.AlternateLookup<ReadOnlySpan<char>> Known = Words.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Currencies as they are written after a number in words, without marks.</summary>
    private static readonly FrozenDictionary<string, Currency> Money = new (Currency Currency, string Words)[]
    {
        (Currency.Zloty, "zl pln zloty zlote zlotych zlotego zlotymi zlotowki"), (Currency.Euro, "eur euro euros"), (Currency.Pound, "gbp pound pounds funt funty funtow"),
        (Currency.Dollar, "usd dollar dollars dolar dolary dolarow"), (Currency.Franc, "chf franken frank franki frankow franc francs"), (Currency.Crown, "czk koron korony korona kronen sek nok dkk"),
    }.SelectMany(m => m.Words.Split(' '), (m, word) => KeyValuePair.Create(word, m.Currency)).ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>What a word or a sign says by itself.</summary>
    public Currency CurrencyOf(ReadOnlySpan<char> word) => word switch
    {
        "$" => Currency.Dollar, "\u20AC" => Currency.Euro, "\u00A3" => Currency.Pound, { Length: 0 or > 10 } => Currency.None,
        _ => Money.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(Plain(word), out var known) ? known : Currency.None,
    };

    /// <summary>"Six (6,000,000) Million shares"</summary>
    public static bool IsScale(ReadOnlySpan<char> word) => word.Length <= 10 && Scales.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);

    private static readonly FrozenSet<string> Scales = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "hundred", "thousand", "million", "billion", "tysiąc", "tysiące", "tysięcy", "milion", "miliony", "milionów", "tausend", "millionen");

    /// <summary>"cents", "gr"</summary>
    public static bool IsHundredth(ReadOnlySpan<char> word) => word.Length <= 12 && Hundredths.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);

    private static readonly FrozenSet<string> Hundredths = FrozenSet.Create(StringComparer.Ordinal, "gr", "grosz", "grosze", "groszy", "cent", "cents", "centy", "centow", "eurocent", "eurocents", "eurocentow", "pence", "penny", "pennies");

    /// <summary>Words between a number and its currency: "polskich złotych", "US dollars", "British pounds".</summary>
    private static readonly FrozenSet<string> OfMoney = FrozenSet.Create(StringComparer.Ordinal, "polskich", "us", "u", "s", "united", "states", "american", "canadian", "australian", "british", "schweizer", "amerykanskich", "szwajcarskich", "czeskich");

    private static readonly FrozenSet<string> Ands = FrozenSet.Create(StringComparer.Ordinal, "i", "oraz", "and", "und");

    private static readonly FrozenSet<string> Ordinals = FrozenSet.Create(StringComparer.Ordinal,
        "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth", "eleventh", "twelfth", "thirteenth", "fourteenth", "fifteenth", "sixteenth", "seventeenth", "eighteenth", "nineteenth",
        "twentieth", "thirtieth", "fortieth", "fiftieth", "sixtieth", "seventieth", "eightieth", "ninetieth", "hundredth", "thousandth", "half", "halves", "thirds", "quarters", "fifths", "tenths");

    /// <summary>Beginnings of Polish words for "the second", "the twenty-sixth": "dwa tysiące dwudziestego szóstego" is a year, and two thousand is no part of it.</summary>
    private static readonly string[] PolishOrdinals =
        ["pierwsz", "drugi", "drugie", "druga", "trzeci", "czwart", "piat", "szost", "siodm", "osm", "dziewiat", "dziesiat", "jedenast", "dwunast", "trzynast", "czternast", "pietnast", "szesnast", "siedemnast", "osiemnast", "dziewietnast", "dwudziest", "trzydziest", "czterdziest", "piecdziesiat", "szescdziesiat", "siedemdziesiat", "osiemdziesiat", "dziewiecdziesiat", "setn", "tysieczn"];

    /// <summary>What a part of one is called, and how many of them make one.</summary>
    private static readonly FrozenDictionary<string, int> Parts = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["half"] = 2, ["halves"] = 2, ["third"] = 3, ["thirds"] = 3, ["quarter"] = 4, ["quarters"] = 4, ["fourth"] = 4, ["fourths"] = 4, ["fifth"] = 5, ["fifths"] = 5, ["eighth"] = 8, ["eighths"] = 8,
        ["tenth"] = 10, ["tenths"] = 10, ["hundredth"] = 100, ["hundredths"] = 100, ["thousandth"] = 1000, ["thousandths"] = 1000,
        ["druga"] = 2, ["trzecia"] = 3, ["trzecie"] = 3, ["trzecich"] = 3, ["czwarta"] = 4, ["czwarte"] = 4, ["czwartych"] = 4, ["piata"] = 5, ["piate"] = 5, ["piatych"] = 5, ["osma"] = 8, ["osme"] = 8, ["osmych"] = 8,
        ["drugiej"] = 2, ["trzeciej"] = 3, ["trzecimi"] = 3, ["czwartej"] = 4, ["czwartymi"] = 4, ["piatej"] = 5, ["osmej"] = 8, ["dziesiatej"] = 10, ["setnej"] = 100, ["tysiecznej"] = 1000,
        ["halfte"] = 2, ["drittel"] = 3, ["dritteln"] = 3, ["viertel"] = 4, ["vierteln"] = 4, ["funftel"] = 5, ["funfteln"] = 5, ["achtel"] = 8, ["zehntel"] = 10, ["hundertstel"] = 100, ["tausendstel"] = 1000,
        ["dziesiata"] = 10, ["dziesiate"] = 10, ["dziesiatych"] = 10, ["setna"] = 100, ["setne"] = 100, ["setnych"] = 100, ["tysieczna"] = 1000, ["tysieczne"] = 1000, ["tysiecznych"] = 1000,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> Points = FrozenSet.Create(StringComparer.Ordinal, "point", "przecinek", "komma");

    private readonly List<Place> _places = [];
    private readonly char[] _plain = new char[LongestWord * 2];

    /// <summary>How often "the" and "ten" were read, and "und" and "elf": of the two in each pair the first tells the language.</summary>
    private int _the, _ten, _und, _elf;

    /// <summary>Whether "ten" is a number in what was read so far.</summary>
    public bool IsTenNumber => _the > 0 && _the >= _ten;

    /// <summary>Whether "elf" is one.</summary>
    public bool IsElfNumber => _und > 0 && _und >= _elf;

    /// <summary>Whether "two thirds" and "trzech czwartych" are numbers too. Most have no end in decimals, so they are good to be compared and not to be looked for.</summary>
    public bool Fractions { get; init; }

    private int Denominator(ReadOnlySpan<char> text, int end, out int stop)
    {
        var at = end;
        while (at < text.Length && at - end < MostBetween && (char.IsWhiteSpace(text[at]) || text[at] is '-')) at++;
        stop = EndOfWord(text, at);
        return at > end && stop > at && stop - at <= LongestWord && Parts.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(Plain(text[at..stop]), out var parts) ? parts : 0;
    }

    /// <summary>Gives the numbers of a text in their order. A single word comes too, and whoever asks has to decide whether "one" is meant as a number.</summary>
    public void Read(ReadOnlySpan<char> text, List<SpelledNumber> to)
    {
        for (var at = 0; at < text.Length;)
        {
            while (at < text.Length && !char.IsLetter(text[at])) at++;
            if (at == text.Length) return;
            var end = EndOfWord(text, at);
            if (end - at == 3)
            {
                if (text[at..end].Equals("the", StringComparison.OrdinalIgnoreCase)) _the++;
                else if (text[at..end].Equals("ten", StringComparison.OrdinalIgnoreCase)) _ten++;
                else if (text[at..end].Equals("und", StringComparison.OrdinalIgnoreCase)) _und++;
                else if (text[at..end].Equals("elf", StringComparison.OrdinalIgnoreCase)) _elf++;
            }
            if (Find(text[at..end]) is not { } first) { at = end; continue; }
            // "5 tysięcy" is a number in digits.
            if (first.Role == Role.Scale && IsAfterDigit(text, at)) { at = end; continue; }
            _places.Clear();
            _places.Add(new(at, end, first));
            // All number words that follow one another, whatever they make.
            while (Next(text, end, first.Language) is { } next)
            {
                _places.Add(next);
                end = next.End;
            }
            at = end;
            if (_places.Count > MostWords || Value() is not { } value) continue;
            var (start, words, isAmbiguous) = (_places[0].Start, _places.Count, _places.Count == 1 && _places[0].Word is { Language: Language.English, Value: 10 } or { Language: Language.German, Value: 11 });
            if (Fractions && words <= 4 && Denominator(text, end, out var behind) is > 0 and var whole && value > 0 && value < whole)
            {
                to.Add(new(start, behind, value / whole, words + 1, false));
                at = behind;
                continue;
            }
            if (IsOrdinal(text, end) || !Fractions && IsPartOf(text, start)) continue; // where all is compared, the amount that a part is of counts too
            if (!Part(text, ref end, first.Language, out var part, out var hasPart)) continue;
            value += part;
            if (hasPart && value < 1_000 && Next(text, end, first.Language) is { Word.Role: Role.Scale } scale) (value, end) = (value * scale.Word.Value, scale.End); // two and a half million
            var number = With(text, start, end, value, words);
            if (isAmbiguous) number = number with { IsAmbiguous = !IsSaid(text, end) };
            if (Minus(text, start) is >= 0 and var minus) number = number with { Start = minus, Value = -number.Value };
            to.Add(number);
            at = Math.Max(end, number.End);
        }
    }

    private const int MostWords = 40;

    /// <summary>A line that ends in "ninety-" may be followed by the spaces that the next one begins with.</summary>
    public const int MostBetween = 24;

    /// <summary>"one half of one percent" is not one percent, and what comes after "point" alone is no number.</summary>
    private bool IsPartOf(ReadOnlySpan<char> text, int start)
    {
        var before = WordBefore(text, ref start);
        if (before.Length is >= 5 and <= 9 && Points.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Plain(before))) return true;
        if (before is not "of") return false;
        return Parts.GetAlternateLookup<ReadOnlySpan<char>>().ContainsKey(Plain(WordBefore(text, ref start)));

        static ReadOnlySpan<char> WordBefore(ReadOnlySpan<char> text, ref int at)
        {
            var end = at;
            while (end > 0 && at - end < MostBetween && (char.IsWhiteSpace(text[end - 1]) || text[end - 1] is '(' or ')')) end--;
            at = end;
            while (at > 0 && end - at < 12 && char.IsLetter(text[at - 1])) at--;
            return text[at..end];
        }
    }

    /// <summary>"ten dollars" is English and "elf Euro" German, whatever the rest of the document is.</summary>
    private bool IsSaid(ReadOnlySpan<char> text, int end)
    {
        while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
        var stop = EndOfWord(text, end);
        return stop > end && stop - end <= LongestWord && (_places[0].Word.Language == Language.English
            ? Plain(text[end..stop]) is "dollars" or "pounds" or "euros" or "cents" or "percent" or "pence" or "francs" : Plain(text[end..stop]) is "euro" or "franken" or "prozent" or "cent");
    }

    /// <summary>Where "minus" stands before a number; -1 when it does not.</summary>
    private static int Minus(ReadOnlySpan<char> text, int start)
    {
        var end = start;
        while (end > 0 && start - end < 3 && char.IsWhiteSpace(text[end - 1])) end--;
        return end < start && end >= 5 && text[(end - 5)..end].Equals("minus", StringComparison.OrdinalIgnoreCase) && (end == 5 || !char.IsLetterOrDigit(text[end - 6])) ? end - 5 : -1;
    }

    private static bool IsAfterDigit(ReadOnlySpan<char> text, int at)
    {
        var before = at - 1;
        while (before >= 0 && at - before < 4 && char.IsWhiteSpace(text[before])) before--;
        return before >= 0 && char.IsAsciiDigit(text[before]);
    }

    /// <summary>What comes after the whole ones: "and one-half", "and seven tenths", "point five", "i pół". False when it has no end in decimals or cannot be read; then the whole ones alone would be wrong.</summary>
    private bool Part(ReadOnlySpan<char> text, ref int end, Language language, out decimal part, out bool isAny)
    {
        (part, isAny) = (0, false);
        var at = Skip(text, end);
        if (at == end || at == text.Length) return true;
        var stop = EndOfWord(text, at);
        if (stop == at || stop - at > LongestWord) return true;
        var word = Plain(text[at..stop]);
        if (Points.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word))
        {
            // "point two five", "point twenty-five" and "point zero five"
            var size = 1m;
            for (var digits = 0; digits < 6; digits++)
            {
                at = Skip(text, stop);
                var last = EndOfWord(text, at);
                if (Find(text[at..last]) is not { } digit || (digit.Language & language) == 0) break;
                var value = digit.Value;
                if (digit.Role is Role.Unit or Role.Zero) size *= 0.1m;
                else if (digits == 0 && digit.Role is Role.Teen or Role.Ten)
                {
                    size = 0.01m;
                    var next = Skip(text, last);
                    var nextEnd = EndOfWord(text, next);
                    if (digit.Role == Role.Ten && Find(text[next..nextEnd]) is { Role: Role.Unit } unit && (unit.Language & language) != 0) (value, last) = (value + unit.Value, nextEnd);
                    digits = 6;
                }
                else break;
                part += value * size;
                isAny = true;
                (stop, end) = (last, last);
            }
            return true;
        }
        if (!Ands.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word)) return true;
        at = Skip(text, stop);
        stop = EndOfWord(text, at);
        if (stop == at || stop - at > LongestWord) return true;
        word = Plain(text[at..stop]);
        if (word is "pol") { (end, part, isAny) = (stop, 0.5m, true); return true; }
        long many = 1;
        if (word is not "a")
        {
            if (Find(text[at..stop]) is not { } first || (first.Language & language) == 0) return true;
            _places.Clear();
            _places.Add(new(at, stop, first));
            while (_places.Count < 4 && Next(text, stop, language) is { } next)
            {
                _places.Add(next);
                stop = next.End;
            }
            if (Value() is not (> 0 and < 1000 and var value)) return true;
            many = (long)value;
        }
        at = Skip(text, stop);
        stop = EndOfWord(text, at);
        if (stop == at || stop - at > LongestWord || !Parts.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(Plain(text[at..stop]), out var of)) return true;
        if (of == 3 && !Fractions || many >= of) return false;
        (end, part, isAny) = (stop, (decimal)many / of, true);
        return true;

        static int Skip(ReadOnlySpan<char> text, int at)
        {
            for (var steps = 0; steps < 3 && at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] is '-' or '\u2011' or '\u2010'); steps++) at++;
            return at;
        }
    }

    private static int EndOfWord(ReadOnlySpan<char> text, int at)
    {
        while (at < text.Length && char.IsLetter(text[at])) at++;
        return at;
    }

    /// <summary>The next number word, when only a space, a hyphen, "and" or the comma after a thousand lies between.</summary>
    private Place? Next(ReadOnlySpan<char> text, int end, Language language)
    {
        var at = end;
        var wasThousand = _places[^1].Word.Role is Role.Scale;
        if (at < text.Length && text[at] == ',' && wasThousand) at++;
        var from = at;
        while (at < text.Length && at - from < MostBetween && (char.IsWhiteSpace(text[at]) || text[at] is '-' or '\u2011' or '\u2010' or '\u00AD')) at++;
        if (at == from || at == text.Length || !char.IsLetter(text[at])) return null;
        var stop = EndOfWord(text, at);
        if (language != Language.Polish && text[at..stop] is "and" or "And" or "AND" or "und" && _places[^1].Word.Role is Role.Scale or Role.TimesHundred or Role.Joined)
        {
            at = stop;
            while (at < text.Length && at - stop < MostBetween && (char.IsWhiteSpace(text[at]) || text[at] == '-')) at++;
            if (at == stop || at == text.Length || !char.IsLetter(text[at])) return null;
            stop = EndOfWord(text, at);
            // "one thousand dollars and fifty cents" ends before "and", but "one hundred and fifty" does not.
        }
        if (language == Language.German && text[at..stop] is "Billion" or "Billionen") return new(at, stop, GermanBillion);
        return Find(text[at..stop]) is { } word && (word.Language & language) != 0 ? new(at, stop, word) : null;
    }

    private Word? Find(ReadOnlySpan<char> word)
    {
        if (word.Length is < 2 or > LongestWord) return null;
        var plain = Plain(word);
        if (Known.TryGetValue(plain, out var known)) return known;
        return plain.Length >= 7 && German(plain, out var value) ? new(Role.Joined, value, Language.German) : null;
    }

    /// <summary>The word in small letters without marks.</summary>
    private ReadOnlySpan<char> Plain(ReadOnlySpan<char> word)
    {
        var count = 0;
        foreach (var c in word)
        {
            if (count + 2 > _plain.Length) break;
            switch (char.ToLowerInvariant(c))
            {
                case 'ą': _plain[count++] = 'a'; break;
                case 'ć': _plain[count++] = 'c'; break;
                case 'ę': _plain[count++] = 'e'; break;
                case 'ł': _plain[count++] = 'l'; break;
                case 'ń': _plain[count++] = 'n'; break;
                case 'ó' or 'ö': _plain[count++] = 'o'; break;
                case 'ś': _plain[count++] = 's'; break;
                case 'ź' or 'ż': _plain[count++] = 'z'; break;
                case 'ü': _plain[count++] = 'u'; break;
                case 'ä': _plain[count++] = 'a'; break;
                case 'ß': _plain[count++] = 's'; _plain[count++] = 's'; break;
                case var other: _plain[count++] = other; break;
            }
        }
        return _plain.AsSpan(0, count);
    }

    /// <summary>What the words make together; null when they do not follow each other as in a number: "one two", "twenty fifteen".</summary>
    private decimal? Value()
    {
        decimal total = 0;
        long group = 0, scale = long.MaxValue;
        var hasGroup = false;
        for (var i = 0; i < _places.Count; i++)
        {
            var word = _places[i].Word;
            switch (word.Role)
            {
                case Role.Zero: return _places.Count == 1 ? 0 : null;
                case Role.Unit when !hasGroup || group % 10 == 0 && group % 100 != 10: group += word.Value; break;
                case Role.Teen or Role.Ten when !hasGroup || group % 100 == 0: group += word.Value; break;
                case Role.Hundred when !hasGroup: group = word.Value; break;
                case Role.TimesHundred when hasGroup && group is > 0 and < 100 && group % 10 != 0 || !hasGroup && word.IsSingular && total == 0 && i == 0: group = Math.Max(group, 1) * 100; break;
                // zweitausend fünfhundert
                case Role.Joined when !hasGroup && word.Value < scale: group = word.Value; break;
                case Role.Joined when group % 1_000 == 0 && word.Value < 1_000: group += word.Value; break;
                case Role.Scale when word.Value < scale && (hasGroup ? group > 0 && group < 1_000 || word.Value > 1_000 && group < 1_000_000 && word.Language == Language.German : word.IsSingular):
                    total += (decimal)Math.Max(group, 1) * word.Value;
                    (group, scale, hasGroup) = (0, word.Value, false);
                    continue;
                default: return null;
            }
            if (group >= scale) return null;
            hasGroup = true;
        }
        return total + group;
    }

    /// <summary>zweihundertfünfunddreißigtausendeinhundertzwölf</summary>
    private static bool German(ReadOnlySpan<char> word, out long value)
    {
        value = 0;
        var thousand = word.IndexOf("tausend", StringComparison.Ordinal);
        if (thousand < 0) return Hundreds(word, out value);
        long many = 1, rest = 0;
        if (thousand > 0 && !Hundreds(word[..thousand], out many)) return false;
        var after = word[(thousand + 7)..];
        if (after.StartsWith("und", StringComparison.Ordinal)) after = after[3..];
        if (after.Length > 0 && !Hundreds(after, out rest)) return false;
        value = many * 1_000 + rest;
        return true;

        static bool Hundreds(ReadOnlySpan<char> word, out long value)
        {
            value = 0;
            var hundred = word.IndexOf("hundert", StringComparison.Ordinal);
            if (hundred < 0) return Tens(word, out value);
            long many = 1, rest = 0;
            if (hundred > 0 && !(Tens(word[..hundred], out many) && many is > 0 and < 20 and not 10)) return false;
            var after = word[(hundred + 7)..];
            if (after.StartsWith("und", StringComparison.Ordinal)) after = after[3..];
            if (after.Length > 0 && !Tens(after, out rest)) return false;
            value = many * 100 + rest;
            return true;
        }

        static bool Tens(ReadOnlySpan<char> word, out long value)
        {
            value = 0;
            if (Of(word) is { } one) { value = one; return true; }
            var and = word.IndexOf("und", StringComparison.Ordinal);
            if (and <= 0 || Of(word[..and]) is not (> 0 and < 10 and var unit) || Of(word[(and + 3)..]) is not (>= 20 and var ten)) return false;
            value = unit + ten;
            return true;
        }

        static long? Of(ReadOnlySpan<char> word) => Known.TryGetValue(word, out var known) && (known.Language & Language.German) != 0 && known.Role is Role.Unit or Role.Teen or Role.Ten ? known.Value : null;
    }

    private bool IsOrdinal(ReadOnlySpan<char> text, int end)
    {
        var at = end;
        while (at < text.Length && at - end < 3 && (text[at] is '-' || char.IsWhiteSpace(text[at]))) at++;
        if (at == end || at == text.Length || !char.IsLetter(text[at])) return false;
        var stop = EndOfWord(text, at);
        if (stop - at > LongestWord) return false;
        var word = Plain(text[at..stop]);
        if (_places[0].Word.Language.HasFlag(Language.English) && Ordinals.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word)) return true;
        if (!_places[0].Word.Language.HasFlag(Language.Polish) || Known.ContainsKey(word)) return false;
        foreach (var start in PolishOrdinals) if (word.StartsWith(start, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Takes what follows: "złotych 50/100", "zł i 50 gr", "and 50/100 dollars", "euros and fifty cents".</summary>
    private SpelledNumber With(ReadOnlySpan<char> text, int start, int end, decimal value, int words)
    {
        var parts = Fraction(text, end, out var afterFraction);
        var hasMoney = IsMoney(text, parts is null ? end : afterFraction, out var afterMoney, out var currency);
        if (parts is null && hasMoney && (parts = Fraction(text, afterMoney, out afterFraction)) is not null) afterMoney = afterFraction;
        else if (parts is null && hasMoney && Small(text, afterMoney, out afterFraction) is { } small) (parts, afterMoney) = (small, afterFraction);
        else if (parts is not null && !hasMoney) (hasMoney, afterMoney) = (true, afterFraction); // nobody writes 50/100 of anything else
        if (!hasMoney && Percent(text, end) is > 0 and var percent) return new(start, percent, value, words, false, true);
        if (!hasMoney && Cents(text, end) is > 0 and var cents) return new(start, cents, value / 100m, words, true) { IsInCents = true };
        return new(start, hasMoney ? afterMoney : end, value + (parts ?? 0) / 100m, words, hasMoney) { Currency = currency };
    }

    private int Cents(ReadOnlySpan<char> text, int at)
    {
        var from = at;
        while (at < text.Length && at - from < MostBetween && char.IsWhiteSpace(text[at])) at++;
        var stop = EndOfWord(text, at);
        return at > from && stop > at && stop - at <= LongestWord && Hundredths.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Plain(text[at..stop])) ? stop : 0;
    }

    /// <summary>Where "percent" ends after a number; 0 when something else follows.</summary>
    private int Percent(ReadOnlySpan<char> text, int at)
    {
        var from = at;
        while (at < text.Length && at - from < MostBetween && (char.IsWhiteSpace(text[at]) || text[at] == '-')) at++;
        if (at < text.Length && text[at] == '%') return at + 1;
        var stop = EndOfWord(text, at);
        if (at == from || stop == at || stop - at > LongestWord) return 0;
        var word = Plain(text[at..stop]);
        if (word is "percent" or "procent" or "procenta" or "procentow" or "prozent") return stop;
        return word is "per" && text[stop..].StartsWith(" cent", StringComparison.OrdinalIgnoreCase) && EndOfWord(text, stop + 1) == stop + 5 ? stop + 5 : 0;
    }

    /// <summary>50/100, perhaps after "and".</summary>
    private decimal? Fraction(ReadOnlySpan<char> text, int at, out int end)
    {
        end = at;
        at = AfterAnd(text, at);
        var digits = at;
        while (at < text.Length && at - digits < 2 && char.IsAsciiDigit(text[at])) at++;
        var value = 0;
        if (at > digits) value = int.Parse(text[digits..at], NumberStyles.None, CultureInfo.InvariantCulture);
        else if (text[at..].StartsWith("no", StringComparison.OrdinalIgnoreCase)) at += 2; // "and No/100 Dollars"
        else return null;
        while (at < text.Length && text[at] == ' ') at++;
        if (at == text.Length || text[at] != '/') return null;
        at++;
        while (at < text.Length && text[at] == ' ') at++;
        if (!text[at..].StartsWith("100", StringComparison.Ordinal) || at + 3 < text.Length && char.IsDigit(text[at + 3])) return null;
        end = at + 3;
        if (text[end..].StartsWith("ths", StringComparison.OrdinalIgnoreCase)) end += 3;
        return value;
    }

    /// <summary>"pięćdziesiąt groszy", "50 gr" after the currency.</summary>
    private decimal? Small(ReadOnlySpan<char> text, int at, out int end)
    {
        end = at;
        at = AfterAnd(text, at);
        decimal? value = null;
        var digits = at;
        while (at < text.Length && at - digits < 2 && char.IsAsciiDigit(text[at])) at++;
        if (at > digits) value = int.Parse(text[digits..at], NumberStyles.None, CultureInfo.InvariantCulture);
        else
        {
            if (at == text.Length || !char.IsLetter(text[at])) return null;
            var stop = EndOfWord(text, at);
            if (Find(text[at..stop]) is not { } first) return null;
            _places.Clear();
            _places.Add(new(at, stop, first));
            while (_places.Count < 4 && Next(text, stop, first.Language) is { } next)
            {
                _places.Add(next);
                stop = next.End;
            }
            at = stop;
            value = Value();
        }
        if (value is not < 100) return null;
        while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
        var last = EndOfWord(text, at);
        if (last - at is 0 or > LongestWord || !Hundredths.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Plain(text[at..last]))) return null;
        end = last;
        return value;
    }

    private int AfterAnd(ReadOnlySpan<char> text, int at)
    {
        for (var steps = 0; steps < 4 && at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] is ',' or '.'); steps++) at++;
        var stop = EndOfWord(text, at);
        if (stop == at || stop - at > 4 || !Ands.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Plain(text[at..stop]))) return at;
        while (stop < text.Length && char.IsWhiteSpace(text[stop])) stop++;
        return stop;
    }

    private bool IsMoney(ReadOnlySpan<char> text, int at, out int end, out Currency currency)
    {
        (end, currency) = (at, Currency.None);
        for (var words = 0; words < 4; words++)
        {
            var from = at;
            while (at < text.Length && at - from < MostBetween && (char.IsWhiteSpace(text[at]) || text[at] == '.' && words > 0)) at++;
            if (at == text.Length) return false;
            if (char.GetUnicodeCategory(text[at]) == UnicodeCategory.CurrencySymbol) { (end, currency) = (at + 1, CurrencyOf(text.Slice(at, 1))); return true; }
            var stop = EndOfWord(text, at);
            if (stop == at || at == from || stop - at > LongestWord) return false;
            var word = Plain(text[at..stop]);
            if (Money.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(word, out currency)) { end = stop; return true; }
            if (!OfMoney.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word)) return false;
            at = stop;
        }
        return false;
    }

    private static FrozenDictionary<string, Word> Table()
    {
        var words = new Dictionary<string, Word>(StringComparer.Ordinal);
        void Add(Language language, Role role, long value, string forms, bool isSingular = false)
        {
            foreach (var form in forms.Split(' '))
                // The same word in two languages must mean the same: million.
                words[form] = words.TryGetValue(form, out var known) && known.Role == role && known.Value == value ? known with { Language = known.Language | language, IsSingular = known.IsSingular | isSingular } : new(role, value, language, isSingular);
        }
        string[] polish =
        [
            "jeden jedna jedno jednego jednej jednemu jednym", "dwa dwie dwoch dwom dwu dwoma dwiema dwaj", "trzy trzech trzem trzema trzej", "cztery czterech czterem czterema czterej", "piec pieciu piecioma", "szesc szesciu szescioma",
            "siedem siedmiu siedmioma", "osiem osmiu osmioma", "dziewiec dziewieciu dziewiecioma", "dziesiec dziesieciu dziesiecioma", "jedenascie jedenastu jedenastoma", "dwanascie dwunastu dwunastoma", "trzynascie trzynastu trzynastoma",
            "czternascie czternastu czternastoma", "pietnascie pietnastu pietnastoma", "szesnascie szesnastu szesnastoma", "siedemnascie siedemnastu siedemnastoma", "osiemnascie osiemnastu osiemnastoma", "dziewietnascie dziewietnastu dziewietnastoma",
        ];
        for (var i = 0; i < polish.Length; i++) Add(Language.Polish, i < 9 ? Role.Unit : Role.Teen, i + 1, polish[i]);
        string[] tens =
        [
            "dwadziescia dwudziestu dwudziestoma", "trzydziesci trzydziestu trzydziestoma", "czterdziesci czterdziestu czterdziestoma", "piecdziesiat piecdziesieciu piecdziesiecioma", "szescdziesiat szescdziesieciu szescdziesiecioma",
            "siedemdziesiat siedemdziesieciu siedemdziesiecioma", "osiemdziesiat osiemdziesieciu osiemdziesiecioma", "dziewiecdziesiat dziewiecdziesieciu dziewiecdziesiecioma",
        ];
        for (var i = 0; i < tens.Length; i++) Add(Language.Polish, Role.Ten, 10 * (i + 2), tens[i]);
        string[] hundreds = ["sto stu", "dwiescie dwustu dwustoma", "trzysta trzystu trzystoma", "czterysta czterystu czterystoma", "piecset pieciuset", "szescset szesciuset", "siedemset siedmiuset", "osiemset osmiuset", "dziewiecset dziewieciuset"];
        for (var i = 0; i < hundreds.Length; i++) Add(Language.Polish, Role.Hundred, 100 * (i + 1), hundreds[i]);
        Add(Language.Polish, Role.Zero, 0, "zero zera");
        Add(Language.Polish, Role.Scale, 1_000, "tysiac tysiacem", true);
        Add(Language.Polish, Role.Scale, 1_000, "tysiaca tysiace tysiecy tysiacom tysiacami tysiacach");
        Add(Language.Polish, Role.Scale, 1_000_000, "milion milionem", true);
        Add(Language.Polish, Role.Scale, 1_000_000, "miliona miliony milionow milionom milionami milionach");
        Add(Language.Polish, Role.Scale, 1_000_000_000, "miliard miliardem", true);
        Add(Language.Polish, Role.Scale, 1_000_000_000, "miliarda miliardy miliardow miliardom miliardami miliardach");

        Add(Language.Polish, Role.Scale, 1_000_000_000_000, "bilion bilionem", true);
        Add(Language.Polish, Role.Scale, 1_000_000_000_000, "biliona biliony bilionow bilionom bilionami bilionach");

        string[] english = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
        for (var i = 0; i < english.Length; i++) Add(Language.English, i < 9 ? Role.Unit : Role.Teen, i + 1, english[i]);
        string[] ties = ["twenty", "thirty", "forty fourty", "fifty", "sixty", "seventy", "eighty", "ninety ninty"];
        for (var i = 0; i < ties.Length; i++) Add(Language.English, Role.Ten, 10 * (i + 2), ties[i]);
        Add(Language.English, Role.TimesHundred, 100, "hundred");
        Add(Language.English, Role.Scale, 1_000, "thousand");
        Add(Language.English, Role.Scale, 1_000_000, "million");
        Add(Language.English, Role.Scale, 1_000_000_000, "billion");
        Add(Language.English, Role.Scale, 1_000_000_000_000, "trillion");
        Add(Language.English | Language.Polish, Role.Zero, 0, "zero");

        string[] german = ["ein eins eine einen einem einer", "zwei", "drei", "vier", "funf fuenf", "sechs", "sieben", "acht", "neun", "zehn", "elf", "zwolf zwoelf", "dreizehn", "vierzehn", "funfzehn fuenfzehn", "sechzehn", "siebzehn", "achtzehn", "neunzehn"];
        for (var i = 0; i < german.Length; i++) Add(Language.German, i < 9 ? Role.Unit : Role.Teen, i + 1, german[i]);
        string[] zig = ["zwanzig", "dreissig", "vierzig", "funfzig fuenfzig", "sechzig", "siebzig", "achtzig", "neunzig"];
        for (var i = 0; i < zig.Length; i++) Add(Language.German, Role.Ten, 10 * (i + 2), zig[i]);
        Add(Language.German, Role.Hundred, 100, "hundert einhundert");
        Add(Language.German, Role.Joined, 1_000, "tausend eintausend");
        Add(Language.German, Role.Scale, 1_000_000, "million millionen");
        Add(Language.German, Role.Scale, 1_000_000_000, "milliarde milliarden");
        Add(Language.German, Role.Zero, 0, "null");
        return words.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
