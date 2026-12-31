using System.Text;
using Skan.Quotes;

namespace Skan.Compare;

/// <summary>
/// Says whether two stretches of words that are not equal still say the same. The difference that is told for nothing costs a look, the one that is not told may cost a contract, so only
/// that is forgiven which the page itself leaves open: a hyphen where a line or a page ends, and the spaces between groups of thousands.
/// </summary>
internal sealed class SameWords(AreaFinder olderAreas, AreaFinder newerAreas)
{
    private readonly List<PageArea> _areas = [];

    public bool Are(WordList a, int a0, int a1, WordList b, int b0, int b1)
    {
        if (a1 - a0 > 4 * (b1 - b0) + 40 || b1 - b0 > 4 * (a1 - a0) + 40) return false;
        while (a0 < a1 && b0 < b1)
        {
            var (groupA, groupB) = (Thousands(a, a0, a1, out var endA), Thousands(b, b0, b1, out var endB));
            if (groupA is not null || groupB is not null)
            {
                if ((groupA ?? ValueOf(a, a0)) != (groupB ?? ValueOf(b, b0))) return false;
                (a0, b0) = (endA, endB);
            }
            else if (a.Words[a0].Id == b.Words[b0].Id || ValueOf(a, a0) is [WordNames.Number, ..] and var value && value == ValueOf(b, b0) && Digits(a, a0).Length > 0 && Digits(b, b0).Length > 0) { a0++; b0++; }
            else if (IsHyphen(a, a0, olderAreas, b, b0, newerAreas)) { a0++; b0++; }
            else if (Joined(a, a0, a1, b, b0, newerAreas) is > 0 and var usedA) { a0 += usedA; b0++; }
            else if (Joined(b, b0, b1, a, a0, olderAreas) is > 0 and var usedB) { b0 += usedB; a0++; }
            else return false;
        }
        return a0 == a1 && b0 == b1;
    }

    /// <summary>What the numbers of a stretch say, one after another, whatever their digits are grouped by.</summary>
    public static IEnumerable<string> Values(WordList list, int from, int to)
    {
        while (from < to)
        {
            if (Thousands(list, from, to, out var end) is { } number) yield return number;
            else if (!list.Words[from].IsLabel && ValueOf(list, from) is { } value) yield return value;
            from = end;
        }
    }

    /// <summary>What the number in a word says. Of numbers in a row it is not known where one ends, so the reader of numbers leaves them alone and they come as plain digits.</summary>
    private static string? ValueOf(WordList list, int at) =>
        list.Names.Value(list.Words[at].Id) is not { } value ? null : value[0] == WordNames.Number || value.AsSpan().ContainsAnyExceptInRange('0', '9') ? value : WordNames.Number + value;

    /// <summary>The number that begins here when a space parts its thousands: 1 000 is 1000 and 12 345 678 is 12345678, but 1 2 is not 12, and two cells are two numbers.</summary>
    private static string? Thousands(WordList list, int from, int to, out int end)
    {
        end = from + 1;
        var first = Digits(list, from);
        if (first.Length is 0 or > 3 || first[0] == '0' || list.Words[from].IsLabel) return null;
        StringBuilder? whole = null;
        for (; end < to && list.Words[end].Segment == list.Words[from].Segment && Digits(list, end) is { Length: 3 } group; end++) (whole ??= new StringBuilder().Append(WordNames.Number).Append(first)).Append(group);
        return whole?.ToString();
    }

    /// <summary>The text of a whole number written with digits alone.</summary>
    private static ReadOnlySpan<char> Digits(WordList list, int at)
    {
        var word = list.Words[at];
        if (word.IsMarker || list.Names.Key(word.Id)[0] is '^' or WordNames.Date) return [];
        var written = list.Segments[word.Segment].Text.AsSpan(word.Start, word.End - word.Start);
        return written.ContainsAnyExceptInRange('0', '9') ? [] : written;
    }

    /// <summary>re-lease and release, when the word stands on two lines in one of the documents and the hyphen may be only that of the line.</summary>
    private bool IsHyphen(WordList a, int i, AreaFinder areasA, WordList b, int j, AreaFinder areasB)
    {
        var (first, second) = (a.Names.Key(a.Words[i].Id), b.Names.Key(b.Words[j].Id));
        if (!first.Contains('-') && !second.Contains('-') || !char.IsLetter(first[0]) || !char.IsLetter(second[0])) return false;
        return Bare(first) == Bare(second) && (IsDivided(a, i, areasA) || IsDivided(b, j, areasB));
    }

    private static string Bare(string key) => key.Replace("-", "");

    /// <summary>
    /// How many words here are the one there: "well – known" beside well-known, and "kan" with "dydata" on the next page beside kandydata, which a PDF gives as two
    /// paragraphs. Two words of one paragraph are two words: "a part" is not "apart". 0 when they are not.
    /// </summary>
    private int Joined(WordList parts, int from, int to, WordList list, int at, AreaFinder areas)
    {
        var whole = list.Names.Key(list.Words[at].Id);
        if (from + 1 >= to || !char.IsLetter(whole[0])) return 0;
        var next = from + 1;
        var hasDash = Key(next) == "-";
        if (hasDash) next++;
        if (next >= to) return 0;
        var (first, second) = (Key(from), Key(next));
        if (!char.IsLetter(first[^1]) || !char.IsLetter(second[0])) return 0;
        if (hasDash && whole == first + "-" + second) return next + 1 - from;
        var (here, there) = (parts.Segments[parts.Words[from].Segment], parts.Segments[parts.Words[next].Segment]);
        if (here.Part == there.Part || here.Cell != Segment.Whole || there.Cell != Segment.Whole || Bare(whole) != Bare(first) + Bare(second)) return 0;
        return hasDash || parts.IsPdf || IsDivided(list, at, areas) ? next + 1 - from : 0;

        string Key(int i) => parts.Names.Key(parts.Words[i].Id);
    }

    /// <summary>Whether a word begins on one line and ends on another.</summary>
    private bool IsDivided(WordList list, int at, AreaFinder areas)
    {
        var word = list.Words[at];
        if ((word.Marks & WordMarks.Joined) != 0) return true;
        var segment = list.Segments[word.Segment];
        if (!list.IsPdf || word.IsMarker || segment.Cell == Segment.Name) return false;
        _areas.Clear();
        areas.Find(_areas, segment.Block, segment.Cell >= 0 ? segment.Cell : null, segment.Text, word.Start, word.End);
        return _areas.Count > 1;
    }
}
