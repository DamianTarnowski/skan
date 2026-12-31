using System.Globalization;

namespace Skan.Output;

/// <summary>Where a text may be cut. Every method gives the end of the unit that starts at a place, always after it, spaces that follow included.</summary>
internal static class Sentences
{
    // A sentence does not end after these. One that is missing only means that a cut may fall there. Polish, English, German.
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "art", "ust", "pkt", "par", "lit", "poz", "tj", "tzn", "tzw", "np", "nr", "ul", "al", "os", "św", "dr", "inż", "mgr", "prof", "hab", "gen", "płk", "ks", "im", "godz", "str",
        "rys", "tab", "zob", "por", "ok", "in", "wg", "tel", "dz", "woj", "zał", "sygn", "zm", "późn", "mr", "mrs", "ms", "st", "vs", "no", "nos", "fig", "eq", "sec", "ltd", "inc", "co", "jr",
        "sr", "approx", "vol", "pp", "ed", "cf", "dept", "ca", "bzw", "abs", "hr", "fr", "gem", "ziff", "vgl",
    };

    public static int SentenceEnd(string text, int start, int stop)
    {
        for (var i = start; i < stop; i++)
        {
            var c = text[i];
            if (c == '\n') return Skip(text, i, stop);
            if (c is not ('.' or '!' or '?' or '…' or '。' or '！' or '？')) continue;
            var end = i + 1;
            while (end < stop && text[end] is '.' or '!' or '?' or '…' or '"' or '\'' or '”' or '’' or '»' or ')' or ']' or '」' or '』') end++;
            if (c is '。' or '！' or '？') return Skip(text, end, stop);
            if (end == stop) return stop;
            var next = Skip(text, end, stop);
            if (next == stop) return stop;
            if (next == end || char.IsLower(text[next]) || c == '.' && end == i + 1 && Shortened(text, start, i))
            {
                i = end - 1; // a line of a million dots is gone through once
                continue;
            }
            return next;
        }
        return stop;
    }

    /// <summary>Whether the dot at this place belongs to the word before it: "art.", "J.", or "1." at the start of an item.</summary>
    private static bool Shortened(string text, int start, int dot)
    {
        var from = dot;
        while (from > start && dot - from < 12 && char.IsLetterOrDigit(text[from - 1])) from--;
        var word = text.AsSpan(from, dot - from);
        if (word.IsEmpty) return false;
        if (!word.ContainsAnyExceptInRange('0', '9')) return from == start;
        return word.Length == 1 || Abbreviations.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);
    }

    public static int LineEnd(string text, int start, int stop) => text.IndexOf('\n', start, stop - start) is var at and >= 0 ? at + 1 : stop;

    public static int WordEnd(string text, int start, int stop)
    {
        var i = Skip(text, start, stop);
        while (i < stop && !char.IsWhiteSpace(text[i])) i++;
        return Skip(text, i, stop);
    }

    /// <summary>The nearest place, not before <paramref name="at"/>, that does not cut a character people see as one.</summary>
    public static int CharacterEnd(string text, int at, int stop)
    {
        for (var steps = 0; at < stop && steps < 32; at++, steps++)
            if (!char.IsLowSurrogate(text[at]) && text[at] is not ('\u200D' or >= '\uFE00' and <= '\uFE0F') && text[at - 1] != '\u200D'
                && char.GetUnicodeCategory(text[at]) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark)) break;
        return at < stop && char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1]) ? at + 1 : at;
    }

    private static int Skip(string text, int at, int stop)
    {
        while (at < stop && char.IsWhiteSpace(text[at])) at++;
        return at;
    }
}
