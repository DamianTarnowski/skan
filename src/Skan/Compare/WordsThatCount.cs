using System.Collections.Frozen;
using System.Globalization;
using Skan.Values;

namespace Skan.Compare;

/// <summary>Looks in a difference for the words that change what a provision asks for: numbers written as words, and "not".</summary>
internal sealed class WordsThatCount
{
    /// <summary>Characters on each side of a stretch in which a number that reaches into it may begin or end. The longest amounts in words take about as many.</summary>
    private const int Around = 160;

    private static readonly FrozenSet<string> Negations = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "nie", "ani", "bez", "nigdy", "żaden", "żadna", "żadne", "żadnej", "żadnego", "żadnemu", "żadnym", "żadnych", "żadną",
        "not", "no", "never", "nor", "neither", "none", "cannot", "without",
        "nicht", "kein", "keine", "keiner", "keinen", "keinem", "keines", "niemals", "ohne", "weder");

    /// <summary>What turns a word into its opposite when it is put in front: nieważna, unlawful, invalid, unwirksam.</summary>
    private static readonly string[] Opposites = ["nie", "un", "in", "im", "ir", "il", "non", "dis", "nicht"];

    /// <summary>Beginnings of words that look like the opposite of another and are not: niektóre, unless, income, disclose.</summary>
    private static readonly string[] NoOpposites =
    [
        "niektór", "niekied", "unless", "until", "unter", "income", "incoming", "inland", "inform", "inhalt", "input", "inside", "insight", "install", "insur", "intend", "invest", "invoic", "increas", "inhouse", "in-house",
        "impart", "import", "impos", "impress", "improv", "disclos", "discover", "display", "dispos", "distribut",
    ];

    /// <summary>Words on each side among which opposites are looked for wherever they stand. In longer stretches they have to stand in the same place.</summary>
    private const int FewWords = 24;

    private readonly SpelledReader _reader = new() { Fractions = true };
    private readonly List<SpelledNumber> _numbers = [];

    /// <summary>Whether a number differs, written in digits or in words: ten days and thirty days do, 30 days and thirty days do not.</summary>
    public bool NumbersDiffer(WordList a, WordList b, in Edit edit)
    {
        List<string> digitsA = [.. SameWords.Values(a, edit.A0, edit.A1)], digitsB = [.. SameWords.Values(b, edit.B0, edit.B1)];
        List<(decimal Value, bool IsWeak)> wordsA = Spelled(a, edit.A0, edit.A1), wordsB = Spelled(b, edit.B0, edit.B1);
        // "twenty" and "twenty-five" differ by a word that only one of them has, but the 30 beside a new word is no news.
        if (edit.A0 == edit.A1 && wordsB.Count == 0) wordsA.Clear();
        if (edit.B0 == edit.B1 && wordsA.Count == 0) wordsB.Clear();
        // "One of the parties" counts nothing, unless another number stands in the same place.
        bool noneA = wordsA.Count == 0 && digitsA.Count == 0, noneB = wordsB.Count == 0 && digitsB.Count == 0;
        if (noneB) wordsA.RemoveAll(n => n.IsWeak);
        if (noneA) wordsB.RemoveAll(n => n.IsWeak);
        var differ = !digitsA.SequenceEqual(digitsB);
        if (wordsA.Select(n => n.Value).SequenceEqual(wordsB.Select(n => n.Value))) return differ;
        if (!differ) return true;
        return All(digitsA, wordsA) is not { } allA || All(digitsB, wordsB) is not { } allB || !allA.SequenceEqual(allB);
    }

    private static List<decimal>? All(List<string> digits, List<(decimal Value, bool IsWeak)> words)
    {
        List<decimal> all = [.. words.Select(w => w.Value)];
        foreach (var number in digits)
            if (number[0] == WordNames.Number && decimal.TryParse(number.AsSpan(1), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)) all.Add(value);
            else return null;
        all.Sort();
        return all;
    }

    /// <summary>The numbers in words that reach into a stretch. Of one without words, those that stand right beside it.</summary>
    private List<(decimal Value, bool IsWeak)> Spelled(WordList list, int from, int to)
    {
        var all = new List<(decimal, bool)>();
        if (list.Words.Length == 0) return all;
        if (from == to)
        {
            // The words on both sides. Between two texts nothing stands beside it.
            int left = Math.Max(0, from - 1), right = Math.Min(from, list.Words.Length - 1);
            if (list.Words[left].Segment == list.Words[right].Segment) Look(list, left, right, true, all);
            return all;
        }
        for (var i = from; i < to;)
        {
            var end = i;
            while (end + 1 < to && list.Words[end + 1].Segment == list.Words[i].Segment) end++;
            Look(list, i, end, false, all);
            i = end + 1;
        }
        return all;
    }

    private void Look(WordList list, int first, int last, bool isBeside, List<(decimal, bool)> to)
    {
        var text = list.Segments[list.Words[first].Segment].Text;
        int start = list.Words[first].From, end = list.Words[last].To;
        int left = Math.Max(0, start - Around), right = Math.Min(text.Length, end + Around);
        while (left > 0 && left < start && char.IsLetterOrDigit(text[left - 1])) left++;
        while (right < text.Length && right > end && char.IsLetterOrDigit(text[right])) right--;
        _numbers.Clear();
        _reader.Read(text.AsSpan(left, right - left), _numbers);
        var between = isBeside && last > first ? (From: list.Words[first].To, To: list.Words[last].From) : (From: start, To: end);
        foreach (var number in _numbers)
        {
            int from = number.Start + left, until = number.End + left;
            if (isBeside ? from <= between.To && until >= between.From : from < end && until > start)
                to.Add((number.Value, IsWeak(number, text.AsSpan(from, until - from))));
        }
    }

    /// <summary>Whether a word is a number only when something else says so: "one of them", the Polish "ten", the German "elf" in a text that is not German, "null and void".</summary>
    private bool IsWeak(in SpelledNumber number, ReadOnlySpan<char> text) =>
        number.IsAmbiguous ? !(number.Value == 10 ? _reader.IsTenNumber : _reader.IsElfNumber)
            : number is { Words: 1, HasMoney: false, IsPercentage: false } && (number.Value == 1 || number.Value == 0 && !text.Equals("zero", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether only one side says "not", within a paragraph that both have.</summary>
    public static bool NegationDiffers(WordList a, WordList b, in Edit edit)
    {
        if (!IsInside(a, edit.A0, edit.A1) || !IsInside(b, edit.B0, edit.B1)) return false;
        int notA = Count(a, edit.A0, edit.A1), notB = Count(b, edit.B0, edit.B1);
        // "Nie zależne" and "niezależne" are two ways to write one word.
        if (notA != notB && edit.A0 < edit.A1 && edit.B0 < edit.B1 && Joined(a, edit.A0, edit.A1).Equals(Joined(b, edit.B0, edit.B1), StringComparison.OrdinalIgnoreCase)) return false;
        // "Not valid" and "invalid" say the same.
        return notA + Opposed(a, edit.A0, edit.A1, b, edit.B0, edit.B1) != notB + Opposed(b, edit.B0, edit.B1, a, edit.A0, edit.A1);
    }

    /// <summary>How many words of a stretch are the opposite of a word that only the other one has.</summary>
    private static int Opposed(WordList list, int from, int to, WordList others, int first, int last)
    {
        var count = 0;
        var few = to - from <= FewWords && last - first <= FewWords;
        if (!few && to - from != last - first) return 0;
        for (var i = from; i < to; i++)
        {
            var word = Word(list, i);
            if (word.Length < 6) continue;
            if (!few)
            {
                if (IsOpposite(word, Word(others, first + i - from))) count++;
                continue;
            }
            for (var j = first; j < last; j++)
                if (IsOpposite(word, Word(others, j)) && !Has(others, first, last, word) && !Has(list, from, to, Word(others, j)))
                {
                    count++;
                    break;
                }
        }
        return count;

        static bool Has(WordList list, int from, int to, ReadOnlySpan<char> word)
        {
            for (var i = from; i < to; i++) if (Word(list, i).Equals(word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    /// <summary>Whether a stretch is a part of one paragraph and not the whole of it, whose "not" comes with all the rest. The number in front of a paragraph is no part of its text.</summary>
    private static bool IsInside(WordList list, int from, int to)
    {
        if (from == to) return true;
        if (list.Part(from) != list.Part(to - 1)) return false;
        var before = from - 1;
        while (before >= 0 && list.Words[before].IsLabel) before--;
        var after = to;
        while (after < list.Words.Length && list.Words[after].IsLabel) after++;
        return before >= 0 && list.Part(before) == list.Part(from) || after < list.Words.Length && list.Part(after) == list.Part(from);
    }

    private static string Joined(WordList list, int from, int to)
    {
        var text = new System.Text.StringBuilder();
        for (var i = from; i < to; i++) text.Append(Word(list, i));
        return text.ToString();
    }

    private static int Count(WordList list, int from, int to)
    {
        var count = 0;
        for (var i = from; i < to; i++)
        {
            var word = Word(list, i);
            if (IsShortNot(list, i)) count++;
            // "No. 5" and "Order No 5" are numbers, "no 30 days" is not.
            else if (Negations.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word) && !(word.Equals("no", StringComparison.OrdinalIgnoreCase) && IsNumberNext(list, i))) count++;
        }
        return count;
    }

    /// <summary>The t of "doesn't", which is a word of its own here.</summary>
    private static bool IsShortNot(WordList list, int at)
    {
        var word = list.Words[at];
        if (word.IsMarker) return false;
        var text = list.Segments[word.Segment].Text.AsSpan(0, word.End);
        return text is [_, .., 'n' or 'N', '\'' or '\u2019', 't' or 'T'];
    }

    private static bool IsNumberNext(WordList list, int no)
    {
        var at = no + 1;
        var hasPoint = at < list.Words.Length && Word(list, at) is ".";
        if (hasPoint) at++;
        else if (Word(list, no)[0] != 'N') return false;
        return at < list.Words.Length && list.Words[at].Segment == list.Words[no].Segment && Word(list, at) is [>= '0' and <= '9', ..];
    }

    private static bool IsOpposite(ReadOnlySpan<char> longer, ReadOnlySpan<char> shorter)
    {
        if (shorter.Length < 4 || !longer.EndsWith(shorter, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var other in NoOpposites) if (longer.StartsWith(other, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var opposite in Opposites) if (longer[..^shorter.Length].TrimEnd('-').Equals(opposite, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static ReadOnlySpan<char> Word(WordList list, int at) =>
        list.Words[at] is var word && word.IsMarker ? [] : list.Segments[word.Segment].Text.AsSpan(word.Start, word.End - word.Start);
}
