namespace Skan.Units;

/// <summary>A term in a text, and the words that give it its meaning: after it, or before it where the name is given in passing.</summary>
/// <param name="Start">Where the term starts, behind its quotation mark.</param>
/// <param name="End">The character after it.</param>
/// <param name="IsAhead">Whether the term stands before its meaning: "X means …".</param>
/// <param name="Edge">Where the meaning starts when it follows; where it ends when it stands before.</param>
internal readonly record struct PrintedTerm(int Start, int End, bool IsAhead, int Edge)
{
    /// <summary>The term is what its paragraph starts with, so all of the paragraph is about it.</summary>
    public bool IsFirst { get; init; }

    /// <summary>"collectively, the “Parties”": the name is for all that stands before, and not for the last of them alone.</summary>
    public bool IsOfAll { get; init; }

    /// <summary>Where the words start that a name in brackets is short for; -1 when the sentence has to tell.</summary>
    public int From { get; init; } = -1;
}

/// <summary>Finds the places where a text gives a meaning to a word. It goes by quotation marks and a few words, and looks only so far around each of them, so its work grows with the length of the text and no faster.</summary>
internal sealed class TermReader
{
    public const int LongestName = 120, MostWords = 14;
    private const int LongestBefore = 160, LongestAside = 110, MostLinks = 24;

    private readonly record struct Quoted(int Open, int Start, int End, int Close);

    private readonly List<Quoted> _quotes = [];

    /// <summary>Where the words of the text start that was read last, behind "1.1", "(a)" or "Section 3.".</summary>
    public int First { get; private set; }

    /// <param name="text">A paragraph, a list item without its marker, or a cell.</param>
    /// <param name="isInList">Whether it stands in a list of definitions, where "Umowa – niniejsza umowa" is one.</param>
    /// <param name="to">Gets what is found, in the order of the text.</param>
    /// <param name="isPlain">Whether it is a paragraph without a number, which in such a list may start with the term as a title: "Contractor. Lighthouse Ltd. or its successors."</param>
    public void Read(string text, bool isInList, bool isPlain, List<PrintedTerm> to)
    {
        to.Clear();
        First = AfterNumber(text);
        if (text.Length < 4) return;
        FindQuotes(text);
        for (var i = 0; i < _quotes.Count; i++)
        {
            var quote = _quotes[i];
            if (Meant(text, i, isInList) is { } edge) to.Add(new(quote.Start, quote.End, true, edge) { IsFirst = IsStart(text, quote.Open) });
            else if (Named(text, i, out var isOfAll) is { } end) to.Add(new(quote.Start, quote.End, false, end) { IsOfAll = isOfAll });
        }
        if (AtStart(text, isInList, to) is { } title && to.Count == 0 && isPlain && title.Start == 0 && !UnitWords.Starts.ContainsKey(Word(text, 0).ToString().ToUpperInvariant())) to.Add(title);
        ByWords(text, to);
        InBrackets(text, to);
        to.RemoveAll(t => t.End - t.Start > LongestName);
        if (to.Count < 2) return;
        to.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
        var kept = 0;
        for (var i = 1; i < to.Count; i++)
            if (to[i].Start >= to[kept].End) to[++kept] = to[i];
        to.RemoveRange(kept + 1, to.Count - kept - 1);
    }

    // ---- Quotation marks

    private void FindQuotes(string text)
    {
        _quotes.Clear();
        for (var i = 0; i < text.Length; i++)
        {
            var length = Opens(text, i);
            if (length == 0) continue;
            var start = i + length;
            var last = Math.Min(text.Length, start + LongestName + 2);
            for (var end = start; end < last; end++)
            {
                if (Closes(text, i, end) is not (> 0 and var closing)) continue;
                var (from, to) = (start, end);
                while (to > from && (char.IsWhiteSpace(text[to - 1]) || text[to - 1] is ',' or '.' or ';' or ':')) to--;
                while (from < to && char.IsWhiteSpace(text[from])) from++;
                // (“the Company”)
                foreach (var article in (ReadOnlySpan<string>)["the ", "The ", "a ", "an "])
                    if (to - from > article.Length && string.CompareOrdinal(text, from, article, 0, article.Length) == 0 && char.IsUpper(text[from + article.Length])) from += article.Length;
                // ("Company")'s parent ("Parent")
                if (!IsName(text.AsSpan(from, to - from), MostWords) || !IsDouble(text, i) && text.AsSpan(from, to - from).ContainsAny('"', '“', '”')) break;
                _quotes.Add(new(i, from, to, end + closing));
                i = end + closing - 1;
                break;
            }
        }
    }

    /// <summary>The length of an opening quotation mark, or 0.</summary>
    private static int Opens(string text, int at)
    {
        var isInWord = at > 0 && char.IsLetterOrDigit(text[at - 1]);
        // The end of a quotation that was too long to be a name does not start one: „Budowa …" (zwanego dalej „Przedmiotem”)
        if (text[at] is '"' or '”' or '“' or '«' or '»' && at > 0 && !char.IsWhiteSpace(text[at - 1]) && text[at - 1] is not ('(' or '[') && (at + 1 == text.Length || char.IsWhiteSpace(text[at + 1]) || text[at + 1] is ')' or ',' or '.' or ';' or ':')) return 0;
        if (text[at] is '\'' or '’' && at > 0 && text[at - 1] is ')' or ']' or '"' or '”' && at + 1 < text.Length && text[at + 1] == 's') return 0;
        return text[at] switch
        {
            '"' or '“' or '„' or '«' or '»' or '”' or '‟' => 1,
            '‘' or '‚' or '\'' or '’' or '`' => isInWord ? 0 : at + 1 < text.Length && text[at + 1] == text[at] ? 2 : 1,
            ',' => !isInWord && at + 2 < text.Length && text[at + 1] == ',' && char.IsLetter(text[at + 2]) ? 2 : 0,
            _ => 0,
        };
    }

    private static int Closes(string text, int opening, int at)
    {
        if (text[opening] is '«') return text[at] == '»' ? 1 : 0;
        if (text[opening] is '»') return text[at] == '«' ? 1 : 0;
        if (IsDouble(text, opening)) return text[at] is '"' or '”' or '“' ? 1 : text[at] is '\'' or '’' or '`' or '‘' && at + 1 < text.Length && text[at + 1] == text[at] ? 2 : 0;
        return text[at] is '\'' or '’' or '‘' or '`' && (at + 1 == text.Length || !char.IsLetterOrDigit(text[at + 1])) ? 1 : 0;
    }

    private static bool IsDouble(string text, int opening) => text[opening] is '"' or '“' or '„' or '”' or '‟' or ',' or '«' or '»' || opening + 1 < text.Length && text[opening + 1] == text[opening];

    private static bool IsName(ReadOnlySpan<char> name, int mostWords)
    {
        if (name.Length is 0 or > LongestName || !(char.IsLetterOrDigit(name[0]) || name[0] is '[' or '$' or '@' or '(')) return false;
        var (words, letters) = (1, 0);
        foreach (var letter in name)
        {
            if (letter is ';' or '?' or '…' or '_' or '„') return false;
            if (char.IsWhiteSpace(letter)) words++; else if (char.IsLetter(letter)) letters++;
        }
        return letters > 0 && words <= mostWords;
    }

    // ---- "X" means …

    /// <summary>Where the meaning of a quoted term starts, when it follows.</summary>
    private int? Meant(string text, int index, bool isInList)
    {
        var (at, isFirst) = (_quotes[index].Close, IsStart(text, _quotes[index].Open));
        var next = index + 1;
        var wasAside = false;
        for (var i = 0; i < MostLinks; i++)
        {
            at = Spaces(text, at);
            if (at >= text.Length) return null;
            if (Verb(text, at, TermWords.Means) is > 0) return at;
            if (next < _quotes.Count && _quotes[next].Open == at) { at = _quotes[next++].Close; continue; }
            switch (text[at])
            {
                case '(':
                {
                    var close = text.IndexOf(')', at, Math.Min(LongestAside, text.Length - at));
                    if (close < 0) return null;
                    at = close + 1;
                    while (next < _quotes.Count && _quotes[next].Open < at) next++;
                    continue;
                }
                case ':' when isFirst && at + 1 < text.Length && char.IsWhiteSpace(text[at + 1]): return at + 1;
                case ':': return null;
                case '–' or '—' or '-' when isFirst || isInList && index == 0: return at + 1;
                case '–' or '—' or '-': at++; continue;
                case ',':
                {
                    at = Spaces(text, at + 1);
                    if (at >= text.Length || next < _quotes.Count && _quotes[next].Open == at || Verb(text, at, TermWords.Means) > 0 || IsLink(Word(text, at))) continue;
                    // "“Price”, when used in this Agreement, means"
                    var comma = text.IndexOf(',', at, Math.Min(LongestAside, text.Length - at));
                    if (wasAside || comma < 0) return null;
                    (at, wasAside) = (comma + 1, true);
                    while (next < _quotes.Count && _quotes[next].Open < at) next++;
                    continue;
                }
            }
            var word = Word(text, at);
            if (IsLink(word)) { at += word.Length; continue; }
            if (word is "when" or "as" or "with" or "for" or "in" or "under" or "of" or "used" or "w" or "im")
            {
                // "“Price” when used in this Agreement means"
                for (var far = at; far < Math.Min(text.Length, at + LongestAside); far++)
                {
                    if (text[far] is '.' or ';' or '"' or '“' or '„') return null;
                    if (text[far] == ' ' && Verb(text, far + 1, TermWords.Means) > 0) return far + 1;
                }
                return null;
            }
            return Verb(text, at, TermWords.Is) > 0 && SpeaksOfTerm(text, _quotes[index].Open) ? at : null;
        }
        return null;

        static bool IsLink(ReadOnlySpan<char> word) => word is "and" or "or" or "i" or "oraz" or "lub" or "und" or "oder" or "each";
    }

    private static bool SpeaksOfTerm(string text, int before)
    {
        var words = text.AsSpan(Math.Max(0, before - 24), Math.Min(24, before));
        foreach (var word in (ReadOnlySpan<string>)["term", "word", "phrase", "expression", "Begriff", "pojęci", "określeni"])
            if (words.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The length of one of the verbs that stands here; 0 when none does.</summary>
    private static int Verb(string text, int at, string[] verbs)
    {
        if (at > 0 && char.IsLetter(text[at - 1])) return 0;
        var best = 0;
        foreach (var verb in verbs)
        {
            if (verb.Length <= best || string.Compare(text, at, verb, 0, verb.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
            var end = at + verb.Length;
            if (end < text.Length && char.IsLetterOrDigit(text[end])) continue;
            // "has the meaning", and not "has the right"; "means", and not "means of"; "oznacza, że" tells what follows from a fact.
            if (verb.EndsWith(" the", StringComparison.Ordinal) || verb.EndsWith(" die", StringComparison.Ordinal) || verb.EndsWith("respective", StringComparison.Ordinal))
            {
                var behind = text.AsSpan(end, Math.Min(40, text.Length - end));
                if (!behind.Contains("meaning", StringComparison.OrdinalIgnoreCase) && !behind.Contains("Bedeutung", StringComparison.Ordinal)) continue;
            }
            if (verb is "means" or "mean" && Word(text, Spaces(text, end)) is "of" or "whereby" || verb is "oznacza" or "oznaczają" && text.AsSpan(end).StartsWith(", że", StringComparison.Ordinal)) continue;
            best = verb.Length;
        }
        return best;
    }

    // ---- … (the "X")

    /// <summary>Where the words end that are given a quoted name.</summary>
    private int? Named(string text, int index, out bool isOfAll)
    {
        isOfAll = false;
        var quote = _quotes[index];
        var (at, before, least) = (quote.Open, index - 1, Math.Max(0, quote.Open - LongestBefore));
        var (isStrong, hasArticle, isAs, isReferred) = (false, false, false, false);
        for (var i = 0; i < MostLinks; i++)
        {
            while (at > least && char.IsWhiteSpace(text[at - 1])) at--;
            if (at <= least) return isStrong ? at : null;
            if (before >= 0 && _quotes[before].Close == at) { at = _quotes[before--].Open; continue; }
            var last = text[at - 1];
            if (last is '(' or '[')
                // ("as is") is no name, and neither is ("yes" or "no").
                return isStrong || hasArticle || HasCapital(text, quote) && Spaces(text, quote.Close) is var behind && behind < text.Length && (text[behind] is ')' or ']' or ',' or ';' || char.IsLetter(text[behind]) || Opens(text, behind) > 0) ? at - 1 : null;
            if (last is ',' or ';' or ':' or '-' or '–' or '—') { at--; continue; }
            // "zwaną/ym"
            if (text.AsSpan(Math.Max(0, at - 4), at - Math.Max(0, at - 4)).IndexOf('/') is >= 0 and var slash) { at = Math.Max(0, at - 4) + slash; continue; }
            if (!char.IsLetter(last)) break;
            var start = at;
            while (start > least && char.IsLetter(text[start - 1])) start--;
            var word = text.AsSpan(start, at - start);
            if (TermWords.IsNamed(word)) isStrong = true;
            else if (!Has(TermWords.Light, word) || isStrong && Has(TermWords.Papers, word) && !IsPartOfLink(text, start, word)) break;
            else if (word.Equals("referred", StringComparison.OrdinalIgnoreCase) || word.Equals("bezeichnet", StringComparison.OrdinalIgnoreCase)) isReferred = true;
            else if (Has(TermWords.Strong, word) && !(start > 0 && text[start - 1] == '-')) isStrong = true; // not "so-called"
            hasArticle |= word is "the" or "The" or "a" or "an";
            isOfAll |= before == index - 1 && Has(TermWords.Together, word);
            isAs |= word is "as" or "als";
            isStrong |= isReferred && isAs;
            at = start;
        }
        if (isStrong) return at;
        // "(such date, the “Effective Date”)": the bracket opens before other words, and closes behind the name.
        var next = Spaces(text, quote.Close);
        if (!hasArticle && !HasCapital(text, quote) || next >= text.Length || !(text[next] is ')' or ']' or ',' || Word(text, next) is "and" or "or" or "und" or "oraz") || Spaces(text, at) is var chain && !(chain < text.Length && (text[chain] is ',' or ';' or '-' or '–' || Word(text, chain) is "being" or "is" or "shall"))) return null;
        for (var i = at - 1; i >= least; i--)
        {
            if (text[i] is ')' or ']') return null;
            if (text[i] is '(' or '[') return at;
        }
        return null;
    }

    /// <summary>Whether a word like "umowy" is one of those that lead to the name: "w dalszej części umowy zwane", but not "wykonane w ramach umowy, zwane".</summary>
    private static bool IsPartOfLink(string text, int start, ReadOnlySpan<char> word)
    {
        for (var i = 0; i < 4; i++)
        {
            if (word is "części" or "treści" or "dalszej" or "in" or "throughout") return true;
            start = WordBefore(text, start, out word);
            if (word.Length == 0) return false;
        }
        return false;
    }

    private static bool HasCapital(string text, Quoted quote)
    {
        for (var i = quote.Start; i < quote.End; i++) if (char.IsUpper(text[i]) || char.IsDigit(text[i])) return true;
        return false;
    }

    // ---- Without quotation marks

    /// <summary>"Affiliate means …" and "Umowa – …" at the start of a paragraph.</summary>
    /// <returns>In a list of definitions the title of the paragraph, "Contractor." before what it is: a term, if there is nothing better.</returns>
    private PrintedTerm? AtStart(string text, bool isInList, List<PrintedTerm> to)
    {
        PrintedTerm? title = null;
        var start = Introduced(text, First);
        if (start >= text.Length || !char.IsLetterOrDigit(text[start])) return title;
        // "Party A: Lighthouse Ltd."
        if (text.AsSpan(start).StartsWith("Party ") && start + 9 < text.Length && char.IsAsciiLetterUpper(text[start + 6]) && text[start + 7] is ':' or '：' && Spaces(text, start + 8) is var who && who < text.Length)
        {
            to.Add(new(start, start + 7, true, who) { IsFirst = true });
            return title;
        }
        if (Day(text, start) is { } day) { to.Add(day); return title; }
        var (at, end, isCapital) = (start, start, char.IsUpper(text[start]));
        for (var words = 0; words < MostWords && at < text.Length && at - start <= LongestName; words++)
        {
            if (words > 0)
            {
                if (isCapital && Verb(text, at, Unquoted) > 0 || InSense(text, at)) { to.Add(new(start, end, true, at) { IsFirst = true }); return title; }
                if (text[at] is '–' or '—' or '-' && at + 1 < text.Length && text[at + 1] == ' ')
                {
                    var behind = Spaces(text, at + 1);
                    if (behind < text.Length && (isInList && !IsCase(Word(text, behind)) || Verb(text, behind, Dashed) > 0)) to.Add(new(start, end, true, behind) { IsFirst = true });
                    return title;
                }
                if (isInList && Verb(text, at, Dashed) > 0) { to.Add(new(start, end, true, at) { IsFirst = true }); return title; }
            }
            if (text[at] == '(')
            {
                var close = text.IndexOf(')', at, Math.Min(LongestAside, text.Length - at));
                if (close < 0) return title;
                at = Spaces(text, close + 1);
                continue;
            }
            var from = at;
            while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not ('(' or ',' or ';' or ':' or '–' or '—')) at++;
            if (at == from) return title;
            var word = text.AsSpan(from, at - from);
            if (words == 0 && Has(TermWords.Starts, word)) isCapital = false;
            if (!char.IsUpper(word[0]) && !char.IsDigit(word[0]) && !Has(TermWords.Inside, word)) isCapital = false;
            if (word[^1] == '.' && word.Length > 2 && isCapital && (word.Length > 4 || isInList && char.IsUpper(word[^2])))
            {
                if (isInList && title is null && words < MostInTitle && Spaces(text, at) is var rest && rest < text.Length) title = new(start, at - 1, true, rest) { IsFirst = true };
                // "Event of Default. An Event of Default shall mean": the title, and then the sentence.
                start = at = Spaces(text, at);
                if (Word(text, at) is "A" or "An" or "The" or "An") start = at = Spaces(text, at + Word(text, at).Length);
                if (at >= text.Length || !char.IsUpper(text[at])) return title;
                words = -1;
                end = start;
                continue;
            }
            if (!isCapital && word[^1] == '.') return title;
            end = at;
            if (isInList && at < text.Length && text[at] == ':' && at + 1 < text.Length) { to.Add(new(start, end, true, at + 1) { IsFirst = true }); return title; }
            at = Spaces(text, at);
        }
        return title;
    }

    /// <summary>The place after "The term" or "Pojęcie"; the end of the text where another rule has to find the term: "Przez dzień roboczy rozumie się".</summary>
    private static int Introduced(string text, int start)
    {
        if (Word(text, start) is "Przez" or "Ilekroć" or "Pod") return text.Length;
        foreach (var words in (ReadOnlySpan<string>)["The term ", "The terms ", "The expression ", "Der Begriff ", "Die Begriffe ", "Pojęcie ", "Określenie ", "Termin "])
            if (string.CompareOrdinal(text, start, words, 0, words.Length) == 0) return Spaces(text, start + words.Length);
        return start;
    }

    private const int MostInTitle = 8;

    /// <summary>"Dniem zapłaty jest dzień obciążenia rachunku", "Datą odbioru będzie data podpisania protokołu".</summary>
    private static PrintedTerm? Day(string text, int start)
    {
        if (Word(text, start) is not ("Datą" or "Dniem" or "Terminem" or "Momentem" or "Chwilą")) return null;
        for (int at = start, words = 0; words < MostWords && at < text.Length && at - start <= LongestName; words++)
        {
            var word = Word(text, at);
            if (word.Length == 0) return null;
            var behind = Spaces(text, at + word.Length);
            if (words > 1 && word is "jest" or "będzie" && Word(text, behind) is "dzień" or "data" or "moment" or "chwila" or "termin")
            {
                var end = at;
                while (char.IsWhiteSpace(text[end - 1])) end--;
                return new(start, end, true, at) { IsFirst = true };
            }
            at = behind;
        }
        return null;
    }

    /// <summary>"Siłą wyższą w rozumieniu niniejszej umowy jest …", "Vertrauliche Informationen im Sinne dieses Vertrages sind …".</summary>
    private static bool InSense(string text, int at)
    {
        var start = text.AsSpan(at);
        if (!(start.StartsWith("w rozumieniu niniejsz") || start.StartsWith("w rozumieniu umowy ") || start.StartsWith("im Sinne diese"))) return false;
        at = Spaces(text, at + (start[0] == 'w' ? 12 : 8));
        for (var i = 0; i < 5 && at < text.Length; i++)
        {
            var word = Word(text, at);
            if (word is "jest" or "są" or "oznacza" or "oznaczają" or "uważa" or "uznaje" or "rozumie" or "ist" or "sind" or "bedeutet" or "gelten" or "gilt") return true;
            if (word.Length == 0) return false;
            at = Spaces(text, at + word.Length);
        }
        return false;
    }

    // ---- "numer identyfikacji podatkowej (NIP)"

    private const int LongestShort = 12, LongestFull = 200;

    /// <summary>Short names in brackets whose letters are the first ones of the words before them. Any other word in brackets may be something else.</summary>
    private static void InBrackets(string text, List<PrintedTerm> to)
    {
        for (var open = text.IndexOf('('); open >= 0 && open + 3 < text.Length; open = text.IndexOf('(', open + 1))
        {
            if (Loud(text, open) is { } loud) { to.Add(loud); continue; }
            var (end, capitals) = (open + 1, 0);
            while (end < text.Length && end - open <= LongestShort && (char.IsLetterOrDigit(text[end]) || text[end] is '-' or '&')) if (char.IsUpper(text[end++])) capitals++;
            if (capitals < 2 || end >= text.Length || text[end] != ')' || !char.IsLetter(text[open + 1])) continue;
            if (Full(text, open, text.AsSpan(open + 1, end - open - 1)) is not { } from) continue;
            var edge = open;
            while (edge > from && !char.IsLetterOrDigit(text[edge - 1])) edge--;
            to.Add(new(open + 1, end, false, edge) { From = from });
        }
    }

    /// <summary>"(the SOURCE CODE)", "(collectively, the TRADEMARKS)": capital letters do here what quotation marks do elsewhere.</summary>
    private static PrintedTerm? Loud(string text, int open)
    {
        var (at, isOfAll) = (open + 1, false);
        if (Word(text, at) is "collectively" or "hereinafter" or "together")
        {
            isOfAll = text[at] != 'h';
            at = Spaces(text, at + Word(text, at).Length);
            if (at < text.Length && text[at] == ',') at = Spaces(text, at + 1);
        }
        if (Word(text, at) is not "the") return null;
        var (start, end, letters) = (Spaces(text, at + 3), 0, 0);
        for (end = start; end < text.Length && end - start < LongestAside / 2 && text[end] != ')'; end++)
        {
            if (char.IsUpper(text[end])) letters++;
            else if (text[end] is not (' ' or '-' or '&' or '/')) return null;
        }
        return letters >= 4 && end < text.Length && text[end] == ')' ? new(start, end, false, open) { IsOfAll = isOfAll } : null;
    }

    private static int? Full(string text, int before, ReadOnlySpan<char> name)
    {
        var (left, least, skipped) = (name.Length - 1, Math.Max(0, before - LongestFull), 0);
        for (var at = before; at > least;)
        {
            while (at > least && (char.IsWhiteSpace(text[at - 1]) || text[at - 1] is '-' or ',' or '"' or '”' or '“' or '’' or '/')) at--;
            var end = at;
            while (at > least && char.IsLetterOrDigit(text[at - 1])) at--;
            if (at == end) return null;
            while (left >= 0 && !char.IsLetterOrDigit(name[left])) left--;
            if (char.ToLowerInvariant(text[at]) == char.ToLowerInvariant(name[left]))
            {
                if (--left < 0) return at;
                skipped = 0;
            }
            else if (!Has(TermWords.Inside, text.AsSpan(at, end - at)) && !Has(TermWords.Light, text.AsSpan(at, end - at)) || ++skipped > 3) return null;
        }
        return null;
    }

    /// <summary>"renta stała – jeżeli niezdolność jest trwała" tells when, and not what it is.</summary>
    private static bool IsCase(ReadOnlySpan<char> word) => word is "jeżeli" or "jeśli" or "gdy" or "gdyby" or "od" or "do" or "if" or "when" or "wenn" or "falls";

    private static readonly string[] Unquoted = ["means", "shall mean", "will mean", "mean", "has the", "have the", "shall have the", "oznacza", "oznaczają", "bedeutet", "bezeichnet"];
    private static readonly string[] Dashed = ["należy przez to rozumieć", "rozumie się przez to", "rozumie się", "należy rozumieć", "oznacza", "oznaczają", "oznaczać będzie", "means", "shall mean", "bedeutet", "bezeichnet"];

    /// <summary>"zwanym dalej Wykonawcą", "hereinafter called the Lessor", "przez siłę wyższą rozumie się".</summary>
    private void ByWords(string text, List<PrintedTerm> to)
    {
        var quote = 0;
        for (var at = 0; at < text.Length;)
        {
            if (!char.IsLetter(text[at])) { at++; continue; }
            var start = at;
            while (at < text.Length && char.IsLetter(text[at])) at++;
            while (quote < _quotes.Count && _quotes[quote].Close <= start) quote++;
            if (quote < _quotes.Count && _quotes[quote].Open < start) continue;
            var word = text.AsSpan(start, at - start);
            if (word.Length is < 5 or > 12) continue;
            if (word.Equals("dalej", StringComparison.OrdinalIgnoreCase) || word is "dalszej" && Word(text, Spaces(text, at)) is "części" or "treści" || TermWords.IsNamed(word) && Word(text, Spaces(text, at)) is "w") Passing(text, start, at, Tongue.Polish, to);
            else if (word.Equals("hereinafter", StringComparison.OrdinalIgnoreCase) || word.Equals("hereafter", StringComparison.OrdinalIgnoreCase) || word is "referred") Passing(text, start, at, Tongue.English, to);
            else if (word.Equals("nachfolgend", StringComparison.OrdinalIgnoreCase) || word.Equals("nachstehend", StringComparison.OrdinalIgnoreCase) || word is "Folgenden" or "folgenden" or "künftig") Passing(text, start, at, Tongue.German, to);
            else if (word is "rozumieć" or "rozumie" or "rozumieją" && !(WordBefore(text, start, out var not) >= 0 && not is "nie")) Understood(text, start, at, to);
            else if (word is "uznaje" or "uważa" or "przyjmuje" or "uważać" or "przyjmują" or "uznają" or "uznawać" or "uważają") Taken(text, start, at, to);
            else if (word is "łącznie" or "wspólnie" or "razem" or "zusammen" or "gemeinsam") OfBoth(text, start, at, to);
        }
    }

    private void Passing(string text, int start, int at, Tongue tongue, List<PrintedTerm> to)
    {
        // What is named ends before the words that lead to the name.
        var edge = start;
        // "zwanym w treści umowy Wykonawcą", but not "zwana w okolicy światłem": without "dalej" the capital letter has to tell.
        var isBare = TermWords.IsNamed(Word(text, start));
        var isNamed = isBare;
        for (var i = 0; i < 6; i++)
        {
            var from = WordBefore(text, edge, out var word);
            if (word.Length == 0 || !(TermWords.IsNamed(word) || word is "w" or "części" or "dalszej" or "im" or "collectively" or "herein" or "both" or "i" or "oraz")) break;
            isNamed |= TermWords.IsNamed(word);
            edge = from;
        }
        var before = edge;
        while (before > 0 && char.IsWhiteSpace(text[before - 1])) before--;
        var isAside = before > 0 && text[before - 1] is '(' or '–' or '-' or '—';
        var (isAs, isColon) = (false, false);
        for (var i = 0; i < 8; i++)
        {
            at = Spaces(text, at);
            if (at >= text.Length) return;
            if (text[at] is ':' or ',' or '-' or '–') { isColon |= text[at] == ':'; at++; continue; }
            var word = Word(text, at);
            if (word.Length == 0 || char.IsUpper(text[at]) && word is not ("Umowy" or "Umowie")) break;
            isNamed |= TermWords.IsNamed(word);
            if (!TermWords.IsNamed(word) && (!Has(TermWords.Light, word) || word.Length == 1 && word is not ("a" or "w" or "z"))) break;
            isAs |= word is "as" or "jako" or "called" or "als";
            at += word.Length;
        }
        if (at >= text.Length || !char.IsLetterOrDigit(text[at])) return;
        var isCapital = char.IsUpper(text[at]);
        if (tongue == Tongue.Polish ? !(isNamed && (isCapital || !isBare) || isCapital && (isAside || isAs || isColon)) : !isCapital || tongue == Tongue.English && !isAs) return;
        var end = NameEnd(text, at, tongue, out _);
        if (end == at || tongue == Tongue.German && !isAside && !IsCalled(text, end)) return;
        var until = before > 0 && isAside ? before - 1 : edge;
        to.Add(new(at, end, false, until));
        // "nachstehend Auftraggeber (AG) genannt"
        var open = Spaces(text, end);
        if (open + 1 >= text.Length || text[open] != '(' || !char.IsUpper(text[open + 1])) return;
        var close = open + 1;
        while (close < text.Length && close - open <= LongestShort && char.IsLetterOrDigit(text[close])) close++;
        if (close < text.Length && text[close] == ')') to.Add(new(open + 1, close, false, until));
    }

    /// <summary>"… genannt": in German the word that tells that a name is given comes at the end.</summary>
    private static bool IsCalled(string text, int at)
    {
        for (var last = Math.Min(text.Length, at + LongestAside); at < last; at++)
        {
            if (text[at] is '.' or ';') return false;
            if (text[at] == ' ' && Word(text, at + 1) is "genannt" or "bezeichnet") return true;
        }
        return false;
    }

    /// <summary>"zwani z osobna Stroną, zaś wspólnie Stronami", "und zusammen die Parteien genannt". Only for the parties, for "łącznie" stands in many other sentences.</summary>
    private static void OfBoth(string text, int start, int at, List<PrintedTerm> to)
    {
        at = Spaces(text, at);
        if (Word(text, at) is "die" or "jako" or "również" or "auch") at = Spaces(text, at + Word(text, at).Length);
        var name = Word(text, at);
        if (name is "Stronami" or "Strony" && IsNamedBefore(text, start) || name is "Parteien" or "Vertragsparteien" && IsCalled(text, at)) to.Add(new(at, at + name.Length, false, start) { IsOfAll = true });
    }

    private static bool IsNamedBefore(string text, int at)
    {
        for (var from = Math.Max(0, at - LongestAside); from < at; from++)
            if (text[from] == 'z' && (from == 0 || !char.IsLetter(text[from - 1])) && TermWords.IsNamed(Word(text, from))) return true;
        return false;
    }

    /// <summary>"Za dzień zapłaty uznaje się dzień obciążenia rachunku", "Za datę zapłaty Strony przyjmują …".</summary>
    private static void Taken(string text, int start, int at, List<PrintedTerm> to)
    {
        var end = start;
        if (WordBefore(text, start, out var who) is var from && who is "Strony" or "strony") end = from;
        else if (Word(text, Spaces(text, at)) is not "się") return;
        // "Za siłę wyższą nie uznaje się deszczu" tells what it is not.
        if (who is "nie") return;
        while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || text[end - 1] is ',' or '–' or '-' or '—')) end--;
        var least = Math.Max(0, end - LongestName);
        var window = text.AsSpan(least, end - least);
        var name = window.LastIndexOf("Za ", StringComparison.Ordinal);
        if (name < 0 || name > 0 && char.IsLetterOrDigit(window[name - 1]) || window[name..].Contains('.') || !IsName(window[(name + 3)..], MostWords)) return;
        to.Add(new(least + name + 3, end, true, start));
    }

    /// <summary>The end of a name without quotation marks: it goes on to a comma, a bracket or a small word such as "and", and not for long.</summary>
    private static int NameEnd(string text, int at, Tongue tongue, out ReadOnlySpan<char> behind)
    {
        behind = default;
        var end = at;
        for (var i = 0; i < 6 && at < text.Length; i++)
        {
            var from = at;
            while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '-' or '&' or '\'' or '’' or '/')) at++;
            if (at == from) break;
            var word = text.AsSpan(from, at - from);
            if (i > 0 && (tongue != Tongue.Polish && !char.IsUpper(word[0]) || Ends.Contains(word.ToString()))) { behind = word; break; }
            end = at;
            if (at < text.Length && text[at] != ' ') break;
            at = Spaces(text, at);
        }
        return end;
    }

    private static readonly HashSet<string> Ends = new(StringComparer.Ordinal)
    {
        "a", "i", "oraz", "lub", "albo", "w", "we", "z", "ze", "dla", "na", "przez", "do", "o", "po", "pod", "od", "jest", "są", "który", "która", "które", "którego", "której", "reprezentowanym", "reprezentowaną", "reprezentowany", "reprezentowana", "będącym", "będącą", "stanowi", "stanowiącym", "stanowiący", "stanowiące", "zgodnie", "określający", "określone", "określonej", "zawierający", "sporządzony", "przy", "ma", "zostanie", "zostały", "został", "genannt",
    };

    /// <summary>"Przez siłę wyższą rozumie się …", "ilekroć jest mowa o produkcie, należy przez to rozumieć …".</summary>
    private static void Understood(string text, int start, int at, List<PrintedTerm> to)
    {
        // All of "należy przez to rozumieć", "Strony rozumieją", "rozumie się przez to".
        var verb = start;
        var isToIt = false;
        for (var i = 0; i < 4; i++)
        {
            var from = WordBefore(text, verb, out var word);
            if (word.Length == 0 || !(word is "należy" or "to" or "przez" or "Strony" or "się" or "Zamawiający") || word is "przez" && !isToIt) break;
            isToIt |= word is "to";
            verb = from;
        }
        if (!text.AsSpan(at).TrimStart().StartsWith("się", StringComparison.Ordinal) && text[start..at] == "rozumie") return;
        var end = verb;
        while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || text[end - 1] is ',' or '–' or '-' or '—')) end--;
        var least = Math.Max(0, end - LongestName);
        var window = text.AsSpan(least, end - least);
        var name = window.LastIndexOf("mowa o ", StringComparison.Ordinal) is >= 0 and var spoken ? spoken + 7 : window.LastIndexOf("mowa jest o ", StringComparison.Ordinal) is >= 0 and var other ? other + 12 : -1;
        if (name < 0 && !isToIt && window.LastIndexOf("rzez ", StringComparison.Ordinal) is > 0 and var by)
        {
            // "Przez X" starts a sentence or a part of it; "zapłata przez Port" does not.
            var from = by;
            while (from > 0 && char.IsLetter(window[from - 1])) from--;
            var left = window[..from].TrimEnd();
            if ((left.Length == 0 || left[^1] is '.' or ',' or ':' or ';' or ')') && window[(by + 5)..].IndexOfAny(',', '.') < 0) name = by + 5;
        }
        if (name < 0) return;
        var found = window[name..];
        var skipped = found.Length - found.TrimStart().Length;
        if (found.Trim() is "to" or "co" or "który" or "która" or "które" or "którą" or "którego" or "których" || !IsName(found.Trim(), MostWords)) return;
        to.Add(new(least + name + skipped, end, true, verb));
    }

    // ---- Small things

    /// <summary>Whether nothing but a number and a bracket stands before.</summary>
    private bool IsStart(string text, int at) => First >= at || SpeaksOnly(text.AsSpan(0, Math.Min(at, 40)), at);

    private static bool SpeaksOnly(ReadOnlySpan<char> before, int at) => at <= 40 && before.Trim() is "The term" or "the term" or "Term" or "The terms" or "Pojęcie" or "Der Begriff";

    /// <summary>The place after "1.1", "(a)", "§ 3." or "Section 3." at the start of a paragraph.</summary>
    private static int AfterNumber(string text)
    {
        var at = Spaces(text, 0);
        if (Word(text, at) is { Length: > 1 and < 14 } label && UnitWords.Starts.ContainsKey(label.ToString().ToUpperInvariant()))
        {
            var number = at + label.Length;
            if (number < text.Length && text[number] == '.') number++;
            number = Spaces(text, number);
            var end = number;
            while (end < text.Length && end - number < 12 && !char.IsWhiteSpace(text[end])) end++;
            if (end > number && (char.IsAsciiDigit(text[number]) || !text.AsSpan(number, end - number).TrimEnd(".:)").ContainsAnyExcept("IVXLC"))
                // "Exhibit C sets forth …" is a sentence about the exhibit.
                && Spaces(text, end) is var behind && !(behind < text.Length && char.IsLower(text[behind]))) at = behind;
        }
        for (var i = 0; i < 3; i++)
        {
            var (from, digits) = (at, false);
            while (at < text.Length && at - from < 10 && !char.IsWhiteSpace(text[at])) { digits |= char.IsAsciiDigit(text[at]); at++; }
            var mark = text.AsSpan(from, at - from);
            if (mark.Length == 0 || at >= text.Length || !(mark is "§" or "•" or "-" or "–" || mark[^1] is ')' or '.' && mark.Length <= 8 && (digits || mark.Length <= 4 && mark[0] == '(') || digits && !mark.ContainsAnyInRange('A', 'z') && mark.Contains('.'))) return from;
            at = Spaces(text, at);
        }
        return at;
    }

    private static int Spaces(string text, int at)
    {
        while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == '\u200B')) at++;
        return at;
    }

    private static ReadOnlySpan<char> Word(string text, int at)
    {
        var end = at;
        while (end < text.Length && char.IsLetter(text[end])) end++;
        return text.AsSpan(at, end - at);
    }

    private static int WordBefore(string text, int at, out ReadOnlySpan<char> word)
    {
        while (at > 0 && char.IsWhiteSpace(text[at - 1])) at--;
        var start = at;
        while (start > 0 && at - start < 20 && char.IsLetter(text[start - 1])) start--;
        word = text.AsSpan(start, at - start);
        return start;
    }

    private static bool Has(HashSet<string> words, ReadOnlySpan<char> word) => word.Length <= 20 && words.GetAlternateLookup<ReadOnlySpan<char>>().Contains(word);
}
