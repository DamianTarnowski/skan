using Skan.Values;
using static Skan.Units.ReferenceWords;

namespace Skan.Units;

/// <summary>Whose provision a reference means, as far as the words behind it say.</summary>
internal enum Whose : byte { Unsaid, This, Other }

/// <summary>One step of a reference: "ust. 2".</summary>
internal readonly record struct PrintedStep(int Kinds, string Number, int Rank, string Label, bool InBrackets);

/// <summary>A reference as a text has it, at characters <see cref="Start"/> to <see cref="End"/>.</summary>
internal sealed class PrintedReference
{
    public required int Start, End;
    public required PrintedStep[] Steps;

    /// <summary>The last number of a range: 7 in "art. 5–7".</summary>
    public string? Upper;

    /// <summary>All of the last one where it lies in another provision than the first: "2(b)" in "Sections 1(a) through 2(b)".</summary>
    public PrintedStep[]? UpperSteps;

    /// <summary>A bracket that stands apart behind the number, and may belong to it or to the sentence: "Section 1 (b) applies".</summary>
    public PrintedStep? Loose;
    public Whose Whose;
    public string? Act;

    /// <summary>Whether it cannot be told what it lies in: "ust. 1 w art. 5 i 6".</summary>
    public bool IsVague;

    /// <summary>Whether the text says that it is of the paper itself: "of the Agreement", "umowy".</summary>
    public bool NamesPaper;

    /// <summary>Whether it names the place it stands in: "this Section 5.2".</summary>
    public bool IsSelf;

    /// <summary>Whether the sentence changes what it names: "po pkt 9a dodaje się pkt 9b".</summary>
    public bool IsChanged;

    /// <summary>Where the first of those starts that it is joined with: "pkt 9" in "pkt 9, 13 i 18".</summary>
    public int First;

    /// <summary>Whether a list follows that goes on with it: "in a case named in ust. 1:", and then "1) pkt 8 – …".</summary>
    public bool OpensList;
}

/// <summary>
/// Finds references in a text. The text is gone through once; at each word such as "art." no more than a few hundred characters behind it are looked at, and the next search goes on after them or after the word.
/// </summary>
internal sealed class ReferenceReader(Tongue tongue, Paper own, bool isContract, IReadOnlySet<string> title)
{
    private const int MostSteps = 12, LongestName = 200, LongestChange = 60, MostWords = 24, MostPhrase = 12, Deepest = 3;

    private readonly UnitWord[] _words = WordsOf(tongue);
    private readonly List<PrintedStep> _steps = [];
    private UnitWord? _last;
    private bool _isMany; // "Sections", and not "Section"
    private PrintedStep? _loose;

    // What the words behind a reference told besides whose it is.
    private bool _namesPaper, _isUncertain;

    public void Read(string text, List<PrintedReference> to)
    {
        var (run, last) = (to.Count, -1); // the first reference of a list that goes on, and the end of its last one so far
        for (var at = 0; at < text.Length;)
        {
            if (!char.IsLetter(text[at]) && text[at] != '§') { at++; continue; }
            if (at > 0 && text[at] != '§' && char.IsLetterOrDigit(text[at - 1])) { at = WordEnd(text, at); continue; }
            var count = to.Count;
            var next = Group(text, at, to, 0);
            if (next <= at) { at = WordEnd(text, at); continue; }
            if (last < 0 || !GoesOn(text, last, at)) run = count;
            else if (to.Count > count && to[count].Whose == Whose.Other)
            {
                Share(text, to, run, count);
                run = count; // those before are settled
            }
            (last, at) = (to[^1].End, next);
        }
    }

    /// <summary>Whether only a title and a word such as "and" stand between two references: "Section 6.4 (Record Retention), Section 6.5".</summary>
    private bool GoesOn(string text, int from, int to)
    {
        from = TitleEnd(text, from);
        if (from > 0) from = Spaces(text, from);
        return from > 0 && Link(text, ref from) is not null && Spaces(text, from) == to;
    }

    /// <summary>The place after a title in brackets; 0 when there is none.</summary>
    private static int TitleEnd(string text, int at)
    {
        at = Spaces(text, at);
        if (at + 1 >= text.Length || text[at] != '(' || !char.IsUpper(text[at + 1])) return 0;
        var end = text.AsSpan(at, Math.Min(LongestName, text.Length - at)).IndexOf(')');
        return end < 0 ? 0 : at + end + 1;
    }

    /// <summary>"Section 6.4 (Record Retention) and Section 6.5 (Liability) of the Separation Agreement" are both of that one. Where the last has no title, nobody can tell.</summary>
    private static void Share(string text, List<PrintedReference> to, int first, int count)
    {
        var isSure = TitleEnd(text, to[^1].End) > 0;
        // "this Section 3 (Fees) and Section 6.10 (Orders) of the Separation Agreement": the first is of this paper, and so is what stands before it.
        for (var i = count - 1; i >= first; i--)
        {
            if (!to[i].IsSelf) continue;
            for (first = i + 1; first < count && to[first].First == to[i].First && char.IsAsciiDigit(text[to[first].Start]);) first++; // "this Section 3 or 4"
            break;
        }
        for (var i = first; i < count; i++)
        {
            if (to[i].Whose != Whose.Unsaid) continue;
            if (isSure) (to[i].Whose, to[i].Act) = (Whose.Other, to[count].Act); else to[i].IsVague = true;
        }
    }

    private static int WordEnd(string text, int at)
    {
        var from = at;
        while (at < text.Length && (text[from] == '§' ? text[at] == '§' : char.IsLetter(text[at]))) at++;
        return Math.Max(at, from + 1);
    }

    private static int Spaces(string text, int at)
    {
        while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == '\u200B')) at++;
        return at;
    }

    /// <summary>Reads references that are joined, and the words behind them that say whose they are. Gives the place after them, or 0 when there are none.</summary>
    private int Group(string text, int at, List<PrintedReference> to, int depth)
    {
        var first = to.Count;
        var end = Chain(text, at, to);
        if (end == 0) return 0;
        var (whose, act) = (Whose.Unsaid, (string?)null);
        var next = end;
        (_namesPaper, _isUncertain) = (false, false);
        if (Behind(text, at) is { } before) (whose, act) = (Whose.Other, before);
        else if (Spaces(text, end) is var after && after < text.Length) (whose, act, next) = Tail(text, after, end, to, first, depth);
        to[first].IsSelf = IsAfterThis(text, at);
        var opensList = text.Length - end < LongestName && text.AsSpan().TrimEnd() is [.., ':'];
        var isChanged = tongue == Tongue.Polish && (IsChange(text.AsSpan(end, Math.Min(LongestChange, text.Length - end))) || IsChange(text.AsSpan(Math.Max(0, at - 14), Math.Min(14, at)))
            || opensList && text.AsSpan(0, at).Trim() is ("w" or "W") && text.AsSpan(end).Trim() is ":"); // "9) w art. 26a:" and below it what becomes of it
        for (var i = first; i < to.Count; i++) (to[i].OpensList, to[i].IsChanged, to[i].First) = (opensList, isChanged, at);
        // "pkt 19 części I": a part is hardly ever named in this way but of a treaty.
        const string part = "części ";
        var isOfPart = Spaces(text, end) is var behind && text.AsSpan(behind).StartsWith(part, StringComparison.Ordinal) && behind + part.Length < text.Length && text[behind + part.Length] is ('I' or 'V' or 'X');
        for (var i = first; i < to.Count; i++)
        {
            to[i].IsVague |= isOfPart || _isUncertain;
            if (to[i].Whose == Whose.Unsaid) (to[i].Whose, to[i].Act, to[i].NamesPaper) = (whose, act, whose == Whose.This && _namesPaper);
        }
        return Math.Max(next, end);
    }

    private static bool IsChange(ReadOnlySpan<char> behind)
    {
        foreach (var words in (ReadOnlySpan<string>)["dodaje się", "skreśla się", "uchyla się", "otrzymuje brzmienie", "otrzymują brzmienie", "zastępuje się"])
            if (behind.Contains(words, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool IsAfterThis(string text, int at)
    {
        var end = at;
        while (end > 0 && text[end - 1] == ' ') end--;
        var from = end;
        while (from > 0 && end - from < 14 && char.IsLetter(text[from - 1])) from--;
        return end - from is >= 4 and < 14 && This.Contains(text[from..end].ToLowerInvariant());
    }

    // ---- The units and their numbers

    private int Chain(string text, int at, List<PrintedReference> to)
    {
        _steps.Clear();
        _last = null;
        var start = at;
        if (!Unit(text, ref at) || _steps.Count == 0) return 0;
        string? upper = null;
        PrintedStep[]? upperSteps = null;
        PrintedStep? loose;
        while (true)
        {
            var end = at;
            loose = _loose;
            var next = Spaces(text, at);
            // "art. 5 ust. 2"
            if (next < text.Length && Known(text, next) is { } deeper && deeper.Rank > (deeper.Rank == SentenceRank || _steps.Count == 0 ? RankOfLast : _steps[^1].Rank) && Unit(text, ref next)) { at = next; continue; } // also "Abs. 1 Satz 1 Nr. 2"
            var isComma = next < text.Length && text[next] == ',';
            if (Link(text, ref next) is not { } isRange) break;
            var place = next;
            if (Known(text, next) is null && WordEnd(text, next) is var skip && skip < text.Length && Before.Contains(text[next..skip]) && Spaces(text, skip) is var behind && Known(text, behind) is not null) place = next = behind;
            if (Known(text, next) is { } word)
            {
                // "art. 5, ust. 2" is one, and "art. 5 i ust. 2" are two that have nothing in common.
                var isDeeper = word.Rank > RankOfLast;
                var before = _steps.ToArray();
                if (isDeeper && !isComma) _steps.Clear();
                if (!Unit(text, ref next)) { Restore(before); break; }
                if (isDeeper && isComma) { at = next; continue; }
                if (isRange && upper is null && !isDeeper && _steps.Count == before.Length && _steps[^1].Rank == before[^1].Rank)
                {
                    SetUpper(before);
                    Restore(before);
                    at = next;
                    continue;
                }
                Emit(before);
            }
            else
            {
                var before = _steps.ToArray();
                if (_last is not { } same || !Another(text, ref next, same, text[end - 1] == ')', isComma, isRange, upper)) break;
                if (isRange && upper is null)
                {
                    SetUpper(before);
                    Restore(before);
                    at = next;
                    continue;
                }
                if (_last.Rank != SentenceRank) Emit(before); else { at = next; continue; }
            }
            (start, at) = (place, next);

            void Emit(PrintedStep[] steps)
            {
                to.Add(new() { Start = start, End = end, Steps = steps, Upper = upper, UpperSteps = upperSteps, Loose = loose });
                (upper, upperSteps) = (null, null);
            }

            void SetUpper(PrintedStep[] steps)
            {
                upper = _steps[^1].Number;
                var isBeside = _steps.Count == steps.Length;
                for (var i = 0; isBeside && i < steps.Length - 1; i++) isBeside = _steps[i].Number == steps[i].Number;
                if (!isBeside) upperSteps = [.. _steps];
            }
        }
        to.Add(new() { Start = start, End = at, Steps = [.. _steps], Upper = upper, UpperSteps = upperSteps, Loose = loose });
        return at;

        void Restore(PrintedStep[] steps)
        {
            _steps.Clear();
            _steps.AddRange(steps);
        }
    }

    private int RankOfLast => _last is { Rank: SentenceRank } ? SentenceRank : _steps.Count == 0 ? -1 : _steps[^1].Rank;

    /// <summary>The word of a unit that stands here, when something behind it may be its number.</summary>
    private UnitWord? Known(string text, int at)
    {
        if (at >= text.Length || !char.IsLetter(text[at]) && text[at] != '§' || at > 0 && text[at] != '§' && char.IsLetterOrDigit(text[at - 1])) return null;
        var end = WordEnd(text, at);
        if (end - at > 16 || end >= text.Length) return null;
        var next = end;
        while (next < text.Length && (text[next] == '.' || char.IsWhiteSpace(text[next]))) next++;
        if (next >= text.Length || !char.IsLetterOrDigit(text[next]) && text[next] is not ('(' or '§')) return null;
        return WordOf(text.AsSpan(at, text[at] == '§' ? 1 : end - at), _words);
    }

    private static UnitWord? WordOf(ReadOnlySpan<char> word, UnitWord[] words)
    {
        foreach (var known in words)
            if (known.IsStart ? word.StartsWith(known.Start, StringComparison.OrdinalIgnoreCase) && word.Length <= known.Start.Length + 5 : word.Equals(known.Start, StringComparison.OrdinalIgnoreCase)) return known;
        return null;
    }

    /// <summary>Whether this is "§", "Art" or the like.</summary>
    public static bool IsUnitWord(ReadOnlySpan<char> word, Tongue tongue) => WordOf(word, WordsOf(tongue)) is not null;

    private static UnitWord[] WordsOf(Tongue tongue) => tongue switch { Tongue.Polish => Polish, Tongue.German => German, _ => English };

    /// <summary>Reads "ust. 2" and puts it in place of what lies as deep or deeper.</summary>
    private bool Unit(string text, ref int at)
    {
        if (Known(text, at) is not { } word) return false;
        var next = WordEnd(text, at);
        var isMany = text[at] == '§' ? next - at > 1 : tongue == Tongue.English && text[next - 1] is 's' or 'S';
        while (next < text.Length && (text[next] == '.' || char.IsWhiteSpace(text[next]))) next++;
        // "pkt pkt 1 i 2"
        if (Known(text, next) == word)
            for (next = WordEnd(text, next); next < text.Length && (text[next] == '.' || char.IsWhiteSpace(text[next]));) next++;
        if (word.Rank == (int)ProvisionKind.Annex)
            foreach (var number in (ReadOnlySpan<string>)["nr", "no", "numer", "number"])
                if (next + number.Length < text.Length && text.AsSpan(next, number.Length).Equals(number, StringComparison.OrdinalIgnoreCase) && !char.IsLetter(text[next + number.Length]))
                {
                    next += number.Length;
                    while (next < text.Length && (text[next] == '.' || char.IsWhiteSpace(text[next]))) next++;
                    break;
                }
        // "Nr. 5" alone may be the number of anything.
        if (tongue == Tongue.German && word.Rank == (int)ProvisionKind.Point && _steps.Count == 0) return false;
        if (Number(text, ref next, word.Form, out var inBrackets) is not { } own) return false;
        if (tongue == Tongue.English && char.IsLower(text[at]) && Counts(text, next)) return false; // "cleans each section 30 times"
        if (tongue == Tongue.German && isMany && own.Length > 1 && own[^1] == 'f') own = own[..^1]; // "§§ 377f"
        if (word.Rank == SentenceRank)
        {
            if (_steps.Count == 0) return false;
            _last = word;
            return Keep(ref at, next);
        }
        while (_steps.Count > 0 && _steps[^1].Rank >= word.Rank) _steps.RemoveAt(_steps.Count - 1);
        if (_steps.Count >= MostSteps) return false;
        _steps.Add(inBrackets ? new(Bracket, own, BracketRank, "", true) : new(word.Kinds, own, word.Rank, word.Label, false));
        (_last, _isMany) = (word, isMany);
        Brackets(text, ref next);
        return Keep(ref at, next);

        static bool Keep(ref int at, int next)
        {
            at = next;
            return true;
        }
    }

    /// <summary>The paragraphs and letters right behind a number: "5.2(b)(ii)".</summary>
    private void Brackets(string text, ref int at)
    {
        _loose = null;
        while (_steps.Count < MostSteps)
        {
            var next = at;
            if (tongue == Tongue.English) next = Spaces(text, next);
            if (next >= text.Length || text[next] != '(' || Label(text, ref next) is not { } label) return;
            if (next > at + label.Length + 2 && !EndsHere(text, next))
            {
                _loose = new(Bracket, label, BracketRank, "", true);
                return;
            }
            _steps.Add(new(Bracket, label, Math.Max(BracketRank, _steps[^1].Rank + 1), "", true));
            at = next;
        }
    }

    /// <summary>"Section 5 (b) of" and "Section 5 (b)." go on with the reference; in "Section 5 (a) the Supplier shall" a list starts.</summary>
    private static bool EndsHere(string text, int at)
    {
        at = Spaces(text, at);
        if (at >= text.Length || text[at] is ',' or ';' or '.' or ')' or '(' or ':') return true;
        var end = WordEnd(text, at);
        return text.AsSpan(at, end - at) is "of" or "and" or "or" or "above" or "below" or "hereof" or "shall" or "is" or "are" or "to" or "through" or "may" or "will" or "hereunder";
    }

    private static string? Label(string text, ref int at)
    {
        var from = at + 1;
        var end = from;
        while (end < text.Length && end - from < 6 && char.IsAsciiLetterOrDigit(text[end])) end++;
        if (end == from || end >= text.Length || text[end] != ')') return null;
        var label = text.AsSpan(from, end - from);
        var isNumber = !label.ContainsAnyExceptInRange('0', '9');
        if (isNumber ? label.Length > 3 : label.Length > 1 && MarkReader.Roman(label) == 0 && !(label.Length == 2 && label[0] == label[1])) return null;
        at = end + 1;
        return label.ToString();
    }

    /// <summary>A number behind a word, without the brackets that may stand around it.</summary>
    private string? Number(string text, ref int at, Form form, out bool inBrackets)
    {
        inBrackets = false;
        if (at >= text.Length) return null;
        if (text[at] == '(')
        {
            if ((form & Form.Brackets) == 0) return null;
            inBrackets = true;
            return Label(text, ref at);
        }
        var (from, end) = (at, at);
        if (char.IsAsciiDigit(text[at]))
        {
            if ((form & Form.Digits) == 0) return null;
            while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
            if (end - at > 4) return null;
            while (end < text.Length && Raised.Contains(text[end])) end++;
            if (tongue == Tongue.Polish && form.HasFlag(Form.Roman) && RaisedAfter(text, end, out var raised) is > 0 and var behind)
            {
                // "art. 353 1 kc" and "art. 647(1) § 2 Kodeksu cywilnego": the small 1 of 353¹.
                var digits = text[from..end];
                at = behind;
                return digits + raised;
            }
            Suffix(text, ref end);
            for (var parts = 0; parts < 5 && end + 1 < text.Length && text[end] == '.' && char.IsAsciiDigit(text[end + 1]); parts++)
            {
                end++;
                while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
                Suffix(text, ref end);
            }
            if (end < text.Length && text[end] == '%' || end + 1 < text.Length && text[end] == ' ' && text[end + 1] == '%') return null;
        }
        else if (char.IsUpper(text[at]) && (form & (Form.Roman | Form.Capital)) != 0)
        {
            while (end < text.Length && char.IsAsciiLetterUpper(text[end])) end++;
            var length = end - at;
            if (length > 7 || !((form & Form.Roman) != 0 && MarkReader.Roman(text.AsSpan(at, length)) > 0 || (form & Form.Capital) != 0 && length == 1)) return null;
            if (end < text.Length && char.IsAsciiLetterLower(text[end])) end++;
            if (end + 1 < text.Length && (form & Form.Capital) != 0 && (text[end] is '-' or '.' && char.IsAsciiDigit(text[end + 1]) || char.IsAsciiDigit(text[end])))
                for (end++; end < text.Length && char.IsAsciiDigit(text[end]);) end++;
            if (end < text.Length && char.IsLetterOrDigit(text[end])) return null;
        }
        else if (char.IsLower(text[at]) && (form & (Form.Letters | Form.Ordinal)) != 0)
        {
            while (end < text.Length && char.IsLetter(text[end])) end++;
            if ((form & Form.Ordinal) != 0)
            {
                var ordinal = OrdinalOf(text.AsSpan(at, end - at));
                if (ordinal == 0) return null;
                at = end;
                return ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            if (end - at > 3 || end < text.Length && char.IsAsciiDigit(text[end])) return null;
        }
        else return null;
        var number = text[from..end];
        at = end;
        // "lit. a)" and "pkt 2)", but not "(ust. 2)".
        if (at < text.Length && text[at] == ')' && !IsOpen(text, from)) at++;
        return number;
    }

    private const string Raised = "⁰¹²³⁴⁵⁶⁷⁸⁹";

    private static int RaisedAfter(string text, int at, out string raised)
    {
        raised = "";
        if (at + 2 >= text.Length || text[at] is not (' ' or '(' or '[')) return 0;
        var (from, end) = (at + 1, at + 1);
        while (end < text.Length && end - from < 3 && char.IsAsciiDigit(text[end])) end++;
        if (end == from || end - from > 2 || end >= text.Length) return 0;
        var next = end;
        if (text[at] != ' ' && text[next++] is not (')' or ']')) return 0;
        var behind = Spaces(text, next);
        if (behind == next || behind >= text.Length || text[behind] != '§' && (text[at] != ' ' || Short(text, behind) == 0 && !StartsWith(text, behind, "Kodeks"))) return 0;
        raised = string.Concat(text[from..end].Select(c => Raised[c - '0']));
        return next;
    }

    /// <summary>The letters of "15zzs" and "7a". What is longer is a word that stuck to the number.</summary>
    private void Suffix(string text, ref int at)
    {
        var end = at;
        while (end < text.Length && char.IsLetter(text[end])) end++;
        if (end == at) return;
        var letters = text.AsSpan(at, end - at);
        if (letters.Length == 1 && char.IsAsciiLetterUpper(letters[0]) || !letters.ContainsAnyExceptInRange('a', 'z') && letters.Length <= (tongue != Tongue.Polish ? 1 : letters[0] == 'z' ? 9 : 3)) at = end;
    }

    private static int OrdinalOf(ReadOnlySpan<char> word)
    {
        ReadOnlySpan<string> starts = ["pierwsz", "drug", "trzeci", "czwart", "piąt", "szóst", "siódm", "ósm", "dziewiąt", "dziesiąt"];
        for (var i = 0; i < starts.Length; i++)
            if (word.StartsWith(starts[i], StringComparison.Ordinal) && word.Length <= starts[i].Length + 3) return i + 1;
        return 0;
    }

    private static bool IsOpen(string text, int at)
    {
        var open = 0;
        for (var i = at - 1; i >= 0 && at - i < LongestName; i--)
            if (text[i] == ')') open--; else if (text[i] == '(' && ++open > 0) return true;
        return false;
    }

    // ---- What goes on: "ust. 1, 2 i 4–6"

    /// <summary>Reads ", ", " i ", " oraz ", "–" and the like. Gives whether it makes a range; null when there is none.</summary>
    private static bool? Link(string text, ref int at)
    {
        var next = at;
        if (next >= text.Length) return null;
        if (text[next] is '-' or '–' or '—' or '\u2212')
        {
            at = Spaces(text, next + 1);
            return at < text.Length ? true : null;
        }
        foreach (var words in Together)
            if (text[next] == words[0] && StartsWith(text, next, words) && Spaces(text, next + words.Length) is var behind && behind < text.Length)
            {
                at = behind;
                return false;
            }
        var (found, isRange) = (false, false);
        if (text[next] == ',') (found, next) = (true, Spaces(text, next + 1));
        for (var words = 0; words < 3 && next < text.Length; words++)
        {
            var end = text[next] == '&' ? next + 1 : WordEnd(text, next);
            if (end + 3 < text.Length && text[end] == '/' && text.AsSpan(next, end - next) is "and") end += 3;
            if (end - next > 9 || end < text.Length && char.IsLetterOrDigit(text[end]) || !Links.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text.AsSpan(next, end - next), out var range)) break;
            (found, isRange) = (true, isRange || range);
            next = Spaces(text, end < text.Length && text[end] == '.' ? end + 1 : end);
        }
        if (!found || next >= text.Length) return null;
        at = next;
        return isRange;
    }

    /// <summary>A number without a word of its own, in place of the last one.</summary>
    private bool Another(string text, ref int at, UnitWord word, bool isClosed, bool isComma, bool isRange, string? upper)
    {
        var next = at;
        if (next >= text.Length) return false;
        if (word.Rank == SentenceRank)
        {
            if (Number(text, ref next, word.Form, out _) is null || Counts(text, next)) return false;
            at = next;
            return true;
        }
        if (text[next] == '(')
        {
            if (Label(text, ref next) is not { } label) return false;
            var level = LevelOf(label);
            if (level < 0 || isComma && !EndsHere(text, next)) return false;
            var step = _steps[level];
            _steps.RemoveRange(level, _steps.Count - level);
            _steps.Add(step with { Number = label });
            Brackets(text, ref next);
            at = next;
            return true;
        }
        var found = _steps.FindLastIndex(s => !s.InBrackets);
        if (found < 0 || Number(text, ref next, word.Form & ~Form.Brackets, out _) is not { } number || Counts(text, next)) return false;
        // "art. 483 § 1, 484 § 2 i 473 § 1": a number with a "§" of its own is that of an article.
        if (tongue != Tongue.English && Known(text, Spaces(text, next)) is { } deeper && deeper.Rank <= word.Rank && _steps.FindLastIndex(s => s.Rank < deeper.Rank) is >= 0 and var higher)
        {
            var step = _steps[higher];
            _steps.RemoveRange(higher, _steps.Count - higher);
            _steps.Add(step with { Number = number });
            at = next;
            return true;
        }
        // "Section 5, 30 days" has a comma too, and a list goes up.
        var last = upper ?? _steps[found].Number;
        if (tongue == Tongue.English && isComma && !_isMany && !number.Contains('.')) return false;
        if (char.IsAsciiDigit(number[0]) != char.IsAsciiDigit(last[0]) || char.IsAsciiDigit(number[0]) && !IsAfter(number, last) && !(number == last && next < text.Length && text[next] == '(') || word.Form == Form.Letters && string.CompareOrdinal(number, last) <= 0) return false;
        if (word.Form == Form.Letters && next < text.Length && text[next - 1] != ')' && Before.Contains(number)) return false; // "lit. a, w przypadku"
        if (isRange && upper is not null) return false;
        if (isComma && !isClosed && text[next - 1] == ')') return false; // "§ 13 ust. 1, 5) for a delay": the next item of a list
        var own = _steps[found];
        _steps.RemoveRange(found, _steps.Count - found);
        _steps.Add(own with { Number = number });
        Brackets(text, ref next);
        at = next;
        return true;
    }

    private static bool IsAfter(string number, string last)
    {
        int a = 0, b = 0;
        while (a < number.Length && b < last.Length)
        {
            var (x, y) = (Value(number, ref a), Value(last, ref b));
            if (x != y) return x > y;
            if (a >= number.Length || b >= last.Length || number[a] != '.' || last[b] != '.') break;
            (a, b) = (a + 1, b + 1);
        }
        return string.CompareOrdinal(number, a, last, b, 12) > 0;

        static int Value(string text, ref int at)
        {
            var value = 0;
            while (at < text.Length && char.IsAsciiDigit(text[at])) value = value * 10 + text[at++] - '0';
            return value;
        }
    }

    /// <summary>Whether the number tells how many there are of something: "30 dni", "5%", "1,5".</summary>
    private static bool Counts(string text, int at)
    {
        if (at < text.Length && text[at] is '%' or '/' or ':' || at + 1 < text.Length && text[at] is ',' or '.' && char.IsAsciiDigit(text[at + 1])) return true;
        // "art. 18 – 612 000 000,00 zł"
        if (at + 3 < text.Length && text[at] is ' ' or '\u00A0' && !text.AsSpan(at + 1, 3).ContainsAnyExceptInRange('0', '9') && (at + 4 >= text.Length || !char.IsLetterOrDigit(text[at + 4]))) return true;
        at = Spaces(text, at);
        if (at < text.Length && text[at] is '%' or '(') return at + 1 < text.Length && text[at] == '%' || at + 1 < text.Length && char.IsLetter(text[at + 1]) && at + 2 < text.Length && char.IsLetter(text[at + 2]);
        if (at >= text.Length || !char.IsLetter(text[at])) return false;
        var end = WordEnd(text, at);
        return end - at <= 15 && (Counted.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text.AsSpan(at, end - at)) || end - at >= 3 && MonthNames.Of(text.AsSpan(at, end - at)) > 0);
    }

    /// <summary>Which of the steps in brackets a new one takes the place of: the (b) of "5.2(b)(i)" for (c), the (i) for (ii).</summary>
    private int LevelOf(string label)
    {
        for (var turn = 0; turn < 2; turn++)
            for (var i = _steps.Count - 1; i >= 0 && _steps[i].InBrackets; i--)
            {
                var old = _steps[i].Number;
                if (char.IsAsciiDigit(old[0]) != char.IsAsciiDigit(label[0]) || char.IsUpper(old[0]) != char.IsUpper(label[0])) continue;
                var isNext = char.IsAsciiDigit(old[0]) ? IsAfter(label, old) : old.Length == 1 && label.Length == 1 && label[0] == old[0] + 1 || MarkReader.Roman(old) is > 0 and var was && MarkReader.Roman(label) == was + 1;
                if (isNext || turn == 1 && (label.Length == 1 && old.Length == 1 || MarkReader.Roman(old) > 0 && MarkReader.Roman(label) > 0)) return i;
            }
        return -1;
    }

    // ---- Whose they are

    /// <summary>"Exchange Act Section 13(d)", "11 U.S.C. § 365": the act before the number.</summary>
    private string? Behind(string text, int at)
    {
        if (tongue != Tongue.English) return null;
        var end = at;
        while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || text[end - 1] == ',')) end--;
        var from = end;
        while (from > 0 && end - from < 24 && !char.IsWhiteSpace(text[from - 1]) && text[from - 1] is not ('(' or '"' or '“')) from--;
        var word = text.AsSpan(from, end - from);
        // "FAR Section 12.212"
        if (word.Length is >= 3 and <= 6 && char.IsLower(text[Math.Min(at + 1, text.Length - 1)]) && !word.ContainsAnyExceptInRange('A', 'Z')) return word.ToString();
        if (word is "U.S.C." or "U.S.C" or "USC" or "C.F.R." or "CFR" or "C.F.R" or "Stat." or "Reg." or "Regs.") { }
        else if (PaperOf(word, Tongue.English) is not (Paper.Act or Paper.Other) || !char.IsUpper(word[0]) || word.Length > 4 && !word.ContainsAnyInRange('a', 'z') || word is "Order" or "Statement" or "Schedule" or "Manual" or "Articles") return null;
        // The words of its name are in capitals, or are a number: "11 U.S.C.".
        for (var words = 0; words < 6 && from > 0; words++)
        {
            var before = from;
            while (before > 0 && char.IsWhiteSpace(text[before - 1])) before--;
            var start = before;
            while (start > 0 && before - start < 24 && !char.IsWhiteSpace(text[start - 1]) && text[start - 1] is not ('(' or '"' or '“')) start--;
            if (start == before || !char.IsUpper(text[start]) && !char.IsAsciiDigit(text[start]) || text[before - 1] is ',' or ';' or ':' || text[before - 1] == '.' && before - start > 3) break;
            from = start;
        }
        return text[from..end];
    }

    private (Whose Whose, string? Act, int Next) Tail(string text, int at, int end, List<PrintedReference> to, int first, int depth)
    {
        var none = (Whose.Unsaid, (string?)null, end);
        // "Section 5.2 (Payment) of this Agreement"
        if (text[at] == '(' && text.IndexOf(')', at, Math.Min(80, text.Length - at)) is > 0 and var close && tongue == Tongue.English)
        {
            at = Spaces(text, close + 1);
            if (at >= text.Length || !StartsWith(text, at, "of ") && !StartsWith(text, at, "hereof")) return none;
        }
        // "§§ 631 ff. BGB", "17 U.S.C. § 101 et seq.", "art. 15 i n. ustawy"
        foreach (var more in (ReadOnlySpan<string>)(tongue switch { Tongue.German => ["ff.", "ff", "f."], Tongue.Polish => ["i nast.", "i n.", "i następnych"], _ => ["et seq.", "et. seq."] }))
            if (StartsWith(text, at, more) && at + more.Length < text.Length && !char.IsLetter(text[at + more.Length]))
            {
                at = Spaces(text, at + more.Length);
                break;
            }
        if (at >= text.Length) return none;
        var from = at;
        if (text[at] == ',') at = Spaces(text, at + 1);
        var word = Next(text, at, out var next);
        if (word is "respectively" or "as")
        {
            // "Section 4.6 or 4.7, respectively, of the Transfer Agreement", "Section 8.2, as applicable, of the Indenture"
            if (word is "as" && Next(text, Spaces(text, next), out next) is not "applicable") return none;
            at = Spaces(text, next < text.Length && text[next] == ',' ? next + 1 : next);
            word = Next(text, at, out next);
        }
        if (word.Length == 0) return none;
        if (Here.Contains(word)) return (Whose.This, null, next);
        if (There.Contains(word)) return (Whose.Other, null, next);
        if (text[from] == ',' && tongue != Tongue.English) return none;
        if (tongue == Tongue.English)
        {
            if (word is not ("of" or "to" or "in" or "under")) return none;
            at = Spaces(text, next);
        }
        else if (word is "do" or "zu" or "zum" or "zur" && to[first].Steps[0].Rank == (int)ProvisionKind.Annex) at = Spaces(text, next);
        else if (word is "w" or "z" or "in" && Known(text, Spaces(text, next)) is { } inside && inside.Rank < to[first].Steps[0].Rank) at = Spaces(text, next);

        var (isThis, isThat) = (false, false);
        for (var words = 0; words < 4; words++)
        {
            // "pkt 2 załącznika nr 1", "clauses (a) and (b) of Section 5.2"
            if (depth < Deepest && Known(text, at) is { } outer && outer.Rank < to[first].Steps[0].Rank && Outer(text, at, to, first, depth) is > 0 and var after) return (to[^1].Whose, to[^1].Act, after);
            word = Next(text, at, out next);
            if (word.Length == 0) break; // "the 1933 Act"
            var isHere = This.Contains(word.ToLowerInvariant());
            if (!isHere && !Filling.Contains(word.ToLowerInvariant())) break;
            if (isHere) isThis = true;
            if (word is "tej" or "tego") isThat = true;
            if (isHere && tongue == Tongue.English)
            {
                _namesPaper = PaperOf(Next(text, Spaces(text, next), out _), Tongue.English) is not (Paper.None or Paper.Other); // "this Schedule" is no paper of its own
                return (Whose.This, null, next);
            }
            at = Spaces(text, next < text.Length && text[next] is '.' or '/' ? next + 1 : next);
        }
        if (at >= text.Length) return none;
        return tongue switch { Tongue.English => InEnglish(text, at, from, none), Tongue.Polish => InPolish(text, at, from, isThis, isThat, none), _ => InGerman(text, at, from, isThis, none) };
    }

    private static bool StartsWith(string text, int at, string word) => string.CompareOrdinal(text, at, word, 0, word.Length) == 0;

    private static string Next(string text, int at, out int next)
    {
        next = at;
        while (next < text.Length && next - at < 40 && (char.IsLetter(text[next]) || text[next] == '-' && next > at)) next++;
        return text[at..next];
    }

    /// <summary>Reads what the references before lie in, and puts that before each of them.</summary>
    private int Outer(string text, int at, List<PrintedReference> to, int first, int depth)
    {
        var count = to.Count;
        var (last, isMany) = (_last, _isMany);
        var end = Group(text, at, to, depth + 1);
        (_last, _isMany) = (last, isMany);
        if (end == 0) return 0;
        var outer = to[count];
        for (var i = first; i < count; i++)
        {
            if (to.Count > count + 1 || outer.Upper is not null || outer.Steps.Length + to[i].Steps.Length > MostSteps) to[i].IsVague = true;
            else to[i].Steps = [.. outer.Steps, .. to[i].Steps];
            (to[i].Whose, to[i].Act, to[i].NamesPaper) = (outer.Whose, outer.Act, outer.NamesPaper);
        }
        return end;
    }

    private (Whose, string?, int) InPolish(string text, int at, int from, bool isThis, bool isThat, (Whose, string?, int) none)
    {
        if (Short(text, at) is > 0 and var abbreviation) return (Whose.Other, text[at..abbreviation], abbreviation);
        // "Wspólnotowego Kodeksu Celnego", "ogólnych warunków umowy"
        for (var words = 0; words < 3; words++)
        {
            var word = Next(text, at, out var next);
            if (word.Length == 0) return none;
            var paper = PaperOf(word, Tongue.Polish);
            if (paper == Paper.None || word is "prawa" && !IsNameOfLaw(text, next))
            {
                if (!char.IsUpper(word[0])) return isThis ? (Whose.This, null, next) : none;
                at = Spaces(text, next);
                continue;
            }
            _namesPaper = true;
            if (isThis) return (Whose.This, null, next);
            var behind = Next(text, Spaces(text, next), out var last);
            // "w przepisach wydanych na podstawie art. 115 § 9 tej ustawy": the one named before. This one would be "niniejszej".
            if (isThat && paper != Paper.Contract) return (Whose.Other, text[from..next], next);
            // "ustawy zmienianej w art. 1", "ustawy, o której mowa w art. 2": the act is told by another reference.
            if (ByReference(text, next) is > 0 and var told) return (Whose.Other, Shorten(text, from, told), told);
            if (paper == Paper.Contract && KindOfContract(behind) is { } kind && !title.Contains(kind))
            {
                // "§ 1 umowy najmu" in a contract of sale is another one. In one that does not say what it is, it may be this one.
                if (title.Overlaps(ContractKinds)) return (Whose.Other, Shorten(text, from, last), last);
                _isUncertain = true;
                return (Whose.This, null, next);
            }
            if (IsOwn(paper) && behind is not ("z" or "nr" or "o") && !IsNamed(text, next, paper)) return (Whose.This, null, next);
            var end = EndOfName(text, from, isCode: paper == Paper.Other && !word.StartsWith("dyrekt", StringComparison.OrdinalIgnoreCase) || paper == Paper.Contract && behind is not ("z" or "nr" or "o" or "zawartej"));
            return (Whose.Other, Shorten(text, from, end), Math.Max(end, next));
        }
        return none;

        static bool IsNameOfLaw(string text, int at) => Next(text, Spaces(text, at), out _) is { Length: > 1 } next && (next.EndsWith("go", StringComparison.Ordinal) || next is "zamówień");
    }

    /// <summary>The end of "zmienianej w art. 1" and ", o której mowa w art. 5 pkt 2"; 0 when nothing like that stands here.</summary>
    private int ByReference(string text, int at)
    {
        at = Spaces(text, at);
        if (at < text.Length && text[at] == ',') at = Spaces(text, at + 1);
        // "ustawy nowej", as an act calls the one that it makes room for
        if (Next(text, at, out var behind) is "nowej" or "nowego" or "dotychczasowej" or "dotychczasowego" or "zmienianej" or "zmienianego" or "uchylanej" or "uchylanego" && Known(text, Spaces(text, Spaces(text, behind) + 1)) is null) return behind;
        // "ustawy wymienionej jako druga w odnośniku 24"
        if ((StartsWith(text, at, "wymienionej jako ") || StartsWith(text, at, "wymienionego jako ")) && text.IndexOf("odnośniku ", at, Math.Min(60, text.Length - at), StringComparison.Ordinal) is > 0 and var note) return Math.Min(text.Length, note + "odnośniku ".Length);
        foreach (var words in (ReadOnlySpan<string>)["zmienianej w", "zmienianego w", "uchylanej w", "uchylanego w", "wymienionej w", "wymienionego w", "o której mowa w", "o którym mowa w"])
            if (StartsWith(text, at, words) && Spaces(text, at + words.Length) is var next && Known(text, next) is not null)
            {
                var (steps, last, isMany) = (_steps.ToArray(), _last, _isMany);
                var end = Chain(text, next, []);
                _steps.Clear();
                _steps.AddRange(steps);
                (_last, _isMany) = (last, isMany);
                return end;
            }
            else if (words[0] == 'o' && StartsWith(text, at, words + " odnośniku"))
            {
                next = Spaces(text, at + words.Length + " odnośniku".Length);
                while (next < text.Length && char.IsAsciiDigit(text[next])) next++;
                return next;
            }
        return 0;
    }

    /// <summary>Whether a name follows: "ustawy – Prawo oświatowe", "ustawy Kodeks pracy", "ustawy Pzp".</summary>
    private static bool IsNamed(string text, int at, Paper paper)
    {
        at = Spaces(text, at);
        // "rozporządzenia Prezesa Rady Ministrów"
        if (paper is Paper.Ordinance or Paper.Resolution or Paper.Decision && at + 1 < text.Length && char.IsUpper(text[at]) && char.IsLower(text[at + 1])) return true;
        if (at < text.Length && text[at] is '-' or '–' or '—') at = Spaces(text, at + 1);
        return at < text.Length && (StartsWith(text, at, "Prawo ") || StartsWith(text, at, "Kodeks") || StartsWith(text, at, "Ordynacja") || char.IsLetter(text[at]) && Short(text, at) > 0);
    }

    /// <summary>Whether a word such as "umowy" alone means the document itself.</summary>
    private bool IsOwn(Paper paper) => paper == own || paper == Paper.Contract && own == Paper.None && isContract;

    /// <summary>"k.c.", "u.p.t.u.", "KSH", "Pzp", "BGB", "InsO": the place after it, or 0.</summary>
    private static int Short(string text, int at)
    {
        var end = at;
        for (var parts = 0; end < text.Length; parts++)
        {
            var from = end;
            while (end < text.Length && char.IsLetter(text[end])) end++;
            if (end == from || end - from > 4 || end >= text.Length || text[end] != '.') { end = parts >= 2 ? from : 0; break; }
            end++;
            if (end < text.Length && text[end] == ' ' && end + 2 < text.Length && char.IsLower(text[end + 1]) && text[end + 2] == '.') end++; // "k. c."
        }
        if (end > 0 && text.AsSpan(at, end - at).Count('.') > 1) return end;
        end = at;
        var capitals = 0;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '-' && end > at)) if (char.IsUpper(text[end++])) capitals++;
        return end - at is >= 2 and <= 9 && (capitals >= 2 && char.IsUpper(text[at]) && MarkReader.Roman(text.AsSpan(at, end - at)) == 0 || text.AsSpan(at, end - at) is "Pzp" or "pzp" or "Kpc" or "kpc" or "Ksh" or "ksh" or "Kpa" or "kpa" or "Kpk" or "kpk" or "kc" or "kk" or "kp" or "kro" or "kkw" or "kks") ? end : 0;
    }

    private (Whose, string?, int) InGerman(string text, int at, int from, bool isThis, (Whose, string?, int) none)
    {
        if (Short(text, at) is > 0 and var abbreviation) return (Whose.Other, text[at..abbreviation], abbreviation);
        for (var words = 0; words < 3; words++)
        {
            var word = Next(text, at, out var next);
            // "der Sachverständigen- und Untersuchungsstellen-Verordnung"
            if (word.Length > 0 && word[^1] == '-' && Next(text, Spaces(text, next), out var and) is "und" or "oder") { at = Spaces(text, and); continue; }
            if (word.Length == 0 || !char.IsUpper(word[0])) return none;
            var paper = PaperOf(word, Tongue.German);
            if (paper == Paper.None) { at = Spaces(text, next); continue; }
            _namesPaper = true;
            if (!isThis && paper == Paper.Contract && CompoundOf(word) is { } compound && !title.Contains(compound))
            {
                // "§ 1 des Mietvertrags" in a "Kaufvertrag"
                if (title.Any(t => CompoundOf(t) is not null)) return (Whose.Other, Shorten(text, from, next), next);
                _isUncertain = true;
                return (Whose.This, null, next);
            }
            if (isThis || IsOwn(paper) && Next(text, Spaces(text, next), out _) is not ("vom" or "über" or "zur")) return (Whose.This, null, next);
            var end = Next(text, Spaces(text, next), out _) is "über" or "zur" or "vom" ? EndOfName(text, from, isCode: false) : next;
            return (Whose.Other, Shorten(text, from, end), Math.Max(end, next));
        }
        return isThis ? (Whose.This, null, at) : none;
    }

    /// <summary>Words in capitals, and what may stand between them: "the Securities Exchange Act of 1934".</summary>
    private (Whose, string?, int) InEnglish(string text, int at, int from, (Whose, string?, int) none)
    {
        var (end, next, count) = (at, at, 0);
        var paper = Paper.None;
        for (var words = 0; words < MostPhrase && next < text.Length; words++)
        {
            var start = next;
            if (count > 0 && Known(text, start) is not null) break; // "the Lease and Section 2 of this Agreement"
            while (next < text.Length && next - start < 40 && !char.IsWhiteSpace(text[next]) && text[next] is not (',' or ';' or '(' or ')' or ':' or '”' or '"' or '“')) next++;
            var word = text[start..next];
            if (word.Length == 0) break;
            var isLast = next >= text.Length || !char.IsWhiteSpace(text[next]);
            if (word[^1] == '.' && word.Length > 3 && word.IndexOf('.') == word.Length - 1) (word, isLast) = (word[..^1], true);
            if (char.IsUpper(word[0]) || char.IsAsciiDigit(word[0]) && (count > 0 || word.Length == 4) || word is "agreement" or "contract" or "lease")
            {
                count++;
                end = start + word.Length;
                if (paper == Paper.None && word.Length is >= 3 and <= 6 && char.IsUpper(word[1]) && !word.AsSpan().ContainsAnyExceptInRange('A', 'Z') && MarkReader.Roman(word) == 0) paper = Paper.Other; // "of the APA"
                if (PaperOf(word.EndsWith("’s", StringComparison.Ordinal) ? word[..^2] : word, Tongue.English) is not Paper.None and var found && !(paper != Paper.None && found == Paper.Rules)) paper = found;
            }
            else if (word is not ("of" or "and" or "for" or "&" or "on" or "the" or "to" or "in") || count == 0) break;
            if (isLast) break;
            next = Spaces(text, next);
        }
        if (count == 0) return none;
        var name = text[at..end];
        if (name.StartsWith("Title ", StringComparison.Ordinal) || name.StartsWith("U.S.", StringComparison.Ordinal)) paper = Paper.Other;
        if (paper == Paper.None) return none;
        // "the Agreement" is this one, and "the Indenture" only where that is what the document calls itself.
        if (count == 1 && (IsOwn(paper) || paper == Paper.Contract && own is Paper.Contract or Paper.None && isContract) && (title.Contains(name) || name.Equals("Agreement", StringComparison.OrdinalIgnoreCase) || name.Equals("Contract", StringComparison.OrdinalIgnoreCase)))
        {
            _namesPaper = true;
            return (Whose.This, null, end);
        }
        return (Whose.Other, Shorten(text, from, end), end);
    }

    /// <summary>The name of an act that starts here.</summary>
    public string NameAt(string text, int from) => Shorten(text, from, EndOfName(text, from, isCode: false));

    private static string Shorten(string text, int from, int end)
    {
        // Without "of" and "do", which belong to the sentence.
        foreach (var word in (ReadOnlySpan<string>)[", ", "of ", "to ", "in ", "under ", "do "]) if (StartsWith(text, from, word)) from = Spaces(text, from + word.Length);
        return text[from..Math.Max(from, Math.Min(end, from + LongestName))].TrimEnd(' ', ',', '–', '-');
    }

    /// <summary>Where the name of an act ends: "ustawy z dnia 11 marca 2004 r. o podatku od towarów i usług".</summary>
    private int EndOfName(string text, int from, bool isCode)
    {
        var (at, end, isSure, isPaper, isAbout) = (from, from, true, false, false);
        for (var words = 0; words < MostWords && at < text.Length && at - from < LongestName; words++)
        {
            var start = at;
            while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not (',' or ';' or '(' or ')' or ':' or '”' or '"' or '“' or '„')) at++;
            if (at == start) break;
            var word = text.AsSpan(start, at - start);
            var plain = word.TrimEnd('.');
            if (words > 0 && (Ends.GetAlternateLookup<ReadOnlySpan<char>>().Contains(plain) || isCode && words > 1 && AfterCodes.GetAlternateLookup<ReadOnlySpan<char>>().Contains(plain) && !StartsWith(text, start, "w sprawach") || Known(text, start) is not null)) break;
            if (tongue == Tongue.Polish)
            {
                // "ustawy Pzp w celu", "ustawy o VAT i kwota": a short name is all of it.
                if ((isPaper || isAbout) && Short(text, start) is > 0 and var abbreviation) return abbreviation;
                (isPaper, isAbout) = (PaperOf(plain, tongue) != Paper.None, isPaper && plain is "o");
                // "Prawo zamówień publicznych w zakresie", but "Prawo o szkolnictwie wyższym i nauce"
                if (plain is "Prawo" or "Kodeks" && !StartsWith(text, Spaces(text, at), "o ")) (isCode, words) = (true, 1);
            }
            isSure = word.Length > 1 || char.IsLetterOrDigit(word[0]) && word[0] is not ('i' or 'w' or 'z' or 'o');
            if (isSure) end = start + plain.Length;
            if (word[^1] == '.' && !(plain is "r" or "nr" or "Nr" or "poz" or "późn" or "zm" or "ze" or "vom" or "ww")) break;
            if (word[^1] == '.') end++;
            at = Spaces(text, at);
            if (at > start + word.Length + 3) break;
        }
        return end;
    }
}
