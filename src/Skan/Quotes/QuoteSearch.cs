using System.Globalization;
using System.Text;

namespace Skan.Quotes;

/// <summary>A place where a quotation was found: characters <paramref name="Start"/> to <paramref name="End"/> of the key.</summary>
internal readonly record struct Hit(int Start, int End);

/// <summary>Finds one folded text in another, in time that grows with their length and not with their product, whatever a stranger put in them.</summary>
internal static class QuoteSearch
{
    // Dashes are compared after the letters agreed, and a text made for it could agree a million times. This stops it after a second or so.
    private const long MostSteps = 400_000_000;

    /// <summary>The table of Knuth, Morris and Pratt: how much of the word still holds after a mismatch.</summary>
    public static int[] Fallback(ReadOnlySpan<char> word)
    {
        var table = new int[word.Length];
        for (int i = 1, k = 0; i < word.Length; i++)
        {
            while (k > 0 && word[i] != word[k]) k = table[k - 1];
            if (word[i] == word[k]) k++;
            table[i] = k;
        }
        return table;
    }

    /// <summary>All places where the letters agree, overlapping ones too, until <paramref name="found"/> says it took one, which the next must not overlap.</summary>
    /// <returns>Length of the longest beginning of the word that ends the text or, when nothing was found, stands anywhere in it, and where it ends.</returns>
    public static (int Length, int End) Find(ReadOnlySpan<char> text, ReadOnlySpan<char> word, int[] fallback, Func<int, bool> found)
    {
        var best = (Length: 0, End: 0);
        for (int i = 0, k = 0; i < text.Length; i++)
        {
            if (k == 0)
            {
                var step = text[i..].IndexOf(word[0]);
                if (step < 0) break;
                i += step;
            }
            while (k > 0 && text[i] != word[k]) k = fallback[k - 1];
            if (text[i] == word[k]) k++;
            if (k > best.Length) best = (k, i + 1);
            if (k == word.Length) k = found(i + 1 - k) ? 0 : fallback[k - 1];
        }
        return best;
    }

    /// <summary>Gives the places one after another to <paramref name="wanted"/>, until it wants no more.</summary>
    /// <returns>Whether the whole text was searched.</returns>
    public static bool Hits(FoldedText text, string key, FoldedText quote, LocateOptions options, Func<Hit, bool> wanted)
    {
        var word = quote.Key.AsSpan();
        // A dash at an edge of the quotation has a letter on one side only, while in the document it may stand between two.
        var (dashFirst, dashLast) = (word.StartsWith("-"), word.Length > 1 && word.EndsWith("-"));
        // "docu-" at the end is a word cut by the end of a line, so in the document it may go on.
        var cut = dashLast && word.Length > 2 && char.IsLetter(word[^2]) && FoldedText.InWord(word[^2]); // a number is never cut
        var skip = dashFirst ? 1 : 0;
        word = word[skip..(word.Length - (dashLast ? 1 : 0))];
        if (word.IsEmpty) return true;
        var length = word.Length;
        var steps = MostSteps;
        var isWhole = true;
        var (before, origin) = (text.Before, quote.Before);
        Find(key, word, Fallback(word), start =>
        {
            var end = start + length;
            if (!Edges(key, before, start, end, options.PartsOfWords, dashFirst, dashLast, cut)) return false;
            if (steps <= 0) return isWhole = false;
            for (var i = 1; i < length; i++)
                if (!Agree(before[start + i], origin[skip + i])) { steps -= i; return false; }
            steps -= length;
            var hit = new Hit(dashFirst && start > 0 && key[start - 1] == '-' ? start - 1 : start, dashLast && end < key.Length && key[end] == '-' ? end + 1 : end);
            if (!wanted(hit)) (steps, isWhole) = (0, false);
            return true;
        });
        return isWhole;
    }

    /// <summary>A dash agrees with a dash; a hyphen before the end of a line agrees with anything, since nobody can tell what the word was.</summary>
    private static bool Agree(Before a, Before b) => ((a | b) & Before.Break) != 0 || ((a ^ b) & Before.Dash) == 0;

    /// <summary>Whether the quotation starts and ends where a word does, and does not cut a number.</summary>
    private static bool Edges(string key, Before[] before, int start, int end, bool partsOfWords, bool dashFirst, bool dashLast, bool cut)
    {
        if (dashFirst && (start == 0 || key[start - 1] != '-' && (before[start] & (Before.Dash | Before.Break)) == 0)) return false;
        if (dashLast && !cut && (end == key.Length || key[end] != '-' && (before[end] & (Before.Dash | Before.Break)) == 0)) return false;
        if (partsOfWords) return true;
        if (start > 0 && !dashFirst)
        {
            var (last, first) = (key[start - 1], key[start]);
            if (FoldedText.InWord(last) && FoldedText.InWord(first) && (before[start] & Before.Dash) == 0 && !Apart(before[start - 1], before[start], last, first)) return false;
            if (char.IsAsciiDigit(first) && (last is '.' or ',' && start > 1 && char.IsAsciiDigit(key[start - 2]) || (before[start] & (Before.Minus | Before.Group)) != 0)) return false;
        }
        if (end < key.Length && !dashLast)
        {
            var (last, first) = (key[end - 1], key[end]);
            if (FoldedText.InWord(last) && FoldedText.InWord(first) && (before[end] & Before.Dash) == 0 && !Apart(before[end - 1], before[end], last, first)) return false;
            if (char.IsAsciiDigit(last) && end + 1 < key.Length && char.IsAsciiDigit(key[end + 1]) && (first is '.' or ',' || (before[end + 1] & Before.Group) != 0)) return false;
        }
        return true;
    }

    /// <summary>The number of a footnote is apart from the word it stands at, but not from a number: art. 109² is not art. 109.</summary>
    private static bool Apart(Before last, Before first, char a, char b) => ((last ^ first) & Before.Raised) != 0 && !(char.IsAsciiDigit(a) && char.IsAsciiDigit(b));

    /// <summary>Where the character that starts here ends: a pair of surrogates and the accents that follow belong to it.</summary>
    public static int EndOf(string text, int at)
    {
        var end = at + 1;
        while (end < text.Length && (char.IsLowSurrogate(text[end]) || text[end] >= '\u0300' && char.GetUnicodeCategory(text[end]) == UnicodeCategory.NonSpacingMark)) end++;
        return end;
    }

    /// <summary>Whether two texts are the same but for white space.</summary>
    public static bool Same(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        int i = 0, k = 0;
        while (true)
        {
            int spacesA = i, spacesB = k;
            while (i < a.Length && char.IsWhiteSpace(a[i])) i++;
            while (k < b.Length && char.IsWhiteSpace(b[k])) k++;
            if (i == a.Length || k == b.Length) return i == a.Length && k == b.Length;
            if (i > spacesA != k > spacesB && spacesA > 0 && spacesB > 0 || a[i++] != b[k++]) return false;
        }
    }

    // An item of a list may be known without the mark it is printed with.
    private const string Bullets = "-*+\u2022\u2013\u2014\u2010\u00B7\u25AA\u25CF\u25E6\u25A0\u2023\u2043\uF0B7\uF0A7";

    /// <summary>The quotation without the marks of Markdown at the start of its lines and, when <paramref name="inside"/>, also within them; null when there are none.</summary>
    public static string? WithoutMarkdown(string quote, bool inside)
    {
        if (!quote.AsSpan().ContainsAny("*`|~#>[<&\\_") && !quote.AsSpan().ContainsAny(Bullets) && !quote.Contains('\n')) return null;
        var to = new StringBuilder(quote.Length);
        foreach (var line in quote.EnumerateLines())
        {
            var rest = line.Trim();
            while (rest.StartsWith(">")) rest = rest[1..].TrimStart();
            if (rest.StartsWith("#")) rest = rest.TrimStart('#').TrimStart();
            else while (rest.Length > 1 && Bullets.Contains(rest[0]) && rest[1] == ' ') rest = rest[2..].TrimStart();
            if (!rest.IsEmpty && !rest.ContainsAnyExcept("|-: ")) continue; // the line under the header of a table
            if (!inside) to.Append(rest);
            var lastClose = rest.LastIndexOf(')'); // looked for once, or a line of a million "](" would be gone through as often
            var links = inside && lastClose > 0 ? Links(rest, lastClose) : null;
            for (var i = 0; inside && i < rest.Length; i++)
            {
                var c = rest[i];
                var next = i + 1 < rest.Length ? rest[i + 1] : '\0';
                if (c == '*')
                {
                    // Marks of Markdown touch what they stand at: "2 * 3" is a sum, and so is "2*3". A quotation may be cut in the middle of bold text, so they need not come in pairs.
                    var after = i + 1;
                    while (after < rest.Length && rest[after] == '*') after++;
                    var (left, right) = (i > 0 ? rest[i - 1] : ' ', after < rest.Length ? rest[after] : ' ');
                    if (left == ' ' && right == ' ' || char.IsAsciiDigit(left) && char.IsAsciiDigit(right)) to.Append(rest[i..after]);
                    i = after - 1;
                }
                else if (c == '`' || c == '~' && next == '~') { if (c == '~') i++; }
                else if (c == '|') to.Append(' ');
                else if (c == '\\' && char.IsAsciiLetterOrDigit(next) is false && next is > ' ' and < '\x7F') { to.Append(next); i++; }
                else if (c == '&' && rest[i..].StartsWith("&lt;")) { to.Append('<'); i += 3; }
                else if (c == '<' && Tag(rest[i..]) is var tag and > 0)
                {
                    if (rest[i..].StartsWith("<br")) to.Append(' ');
                    i += tag - 1;
                }
                else if (c == ']' && next == '(' && lastClose > i) i = EndOfLink(rest, i + 1);
                else
                {
                    // "[1]" stays as it is, and the brackets of "[a link](address)" go.
                    if (c != '[' || links?.Contains(i) != true) to.Append(c);
                }
            }
            to.Append('\n');
        }
        return to.ToString();
    }

    private const int LongestAddress = 4_000;

    /// <summary>Where the texts of links begin in a line: at the brackets whose partner has an address behind it.</summary>
    private static HashSet<int>? Links(ReadOnlySpan<char> line, int lastClose)
    {
        HashSet<int>? output = null;
        var open = new Stack<int>();
        for (var i = line.IndexOf('['); i >= 0 && i < lastClose; i++)
        {
            if (line[i] == '\\') i++;
            else if (line[i] == '[') open.Push(i);
            else if (line[i] == ']' && open.TryPop(out var at) && line[i + 1] == '(')
            {
                (output ??= []).Add(at);
                i = EndOfLink(line, i + 1);
            }
        }
        return output;
    }

    /// <summary>Where the address ends that begins with this bracket. It may have brackets of its own, as long as each has its partner, and after it a title in quotation marks, where they mean nothing.</summary>
    private static int EndOfLink(ReadOnlySpan<char> line, int open)
    {
        var depth = 0;
        var mayHaveTitle = true;
        for (var i = open; i < line.Length && i < open + LongestAddress; i++)
        {
            if (line[i] == '\\') i++;
            else if (mayHaveTitle && line[i] is '"' or '\'' && line[i - 1] is ' ' or '\t')
            {
                var end = i + 1;
                while (end < line.Length && end < open + LongestAddress && line[end] != line[i]) end += line[end] == '\\' ? 2 : 1;
                for (end++; end < line.Length && line[end] is ' ' or '\t';) end++;
                if (end < line.Length && line[end] == ')') return end;
                mayHaveTitle = false; // looked for once only, or a line of quotation marks would be gone through again and again
            }
            else if (line[i] == '(') depth++;
            else if (line[i] == ')' && --depth == 0) return i;
        }
        return open + line[open..].IndexOf(')');
    }

    private static int Tag(ReadOnlySpan<char> text)
    {
        foreach (var tag in (ReadOnlySpan<string>)["<br>", "<sup>", "</sup>", "<sub>", "</sub>"])
            if (text.StartsWith(tag)) return tag.Length;
        return 0;
    }
}
