using System.Runtime.CompilerServices;
using System.Text;
using Skan.Quotes;
using Skan.Reading;
using Skan.Values;

namespace Skan.Units;

/// <summary>The defined terms of a document, and where they are used. Made once for a document.</summary>
internal sealed class TermIndex
{
    private const int LongestMeaning = 2_000, MostMisses = 6, ShortestStem = 3, LongestEnd = 4, MostOfAll = 2_000_000;
    private const long MostWork = 50_000_000;
    private static readonly ConditionalWeakTable<Document, TermIndex> Known = [];

    public static TermIndex Of(Document document) => Known.GetValue(document, d => new(d));

    public IReadOnlyList<DefinedTerm> All => field ??= Listed<DefinedTerm>.Of(_all);

    private readonly Document _document;
    private readonly ProvisionTree _tree;
    private readonly List<DefinedTerm> _all = [];

    private TermIndex(Document document)
    {
        (_document, _tree) = (document, document.Provisions());
        var (reader, places, found) = (new TermReader(), new PlaceMaker(document), new List<PrintedTerm>());
        // A list of definitions: after "Ilekroć w ustawie jest mowa o:" each "1) latarni – …" is one. Its items have one kind of marker; "a) …" under one of them is a part of it.
        var (isList, kind, misses, level) = (false, '\0', 0, 0);
        var (next, wholeLeft) = (new List<int>(), MostOfAll);
        for (var i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            if (block is Table table)
            {
                for (var c = 0; c < table.Cells.Count; c++) Read(new(i, c), QuoteIndex.Shown(table.Cells[c].Text, table.Cells[c].Spans), false, false);
                continue;
            }
            if (block is not TextBlock line || block.Role is BlockRole.PageHeader or BlockRole.PageFooter) continue;
            var text = QuoteIndex.TextOf(block);
            var marker = KindOf(block);
            // "Art. 3." ends what "Art. 2." began.
            if (isList && _tree.At(i) is { } own && own.FirstBlock == i && Level(own) <= level) isList = false;
            Read(new(i, ValueIndex.Whole), text, isList && (kind == '\0' || kind == marker), marker == 'p');
            if (Introduces(line, text)) (isList, kind, misses, level) = (true, '\0', 0, _tree.At(i) is { } holder ? Level(holder) : 0);
            else if (!isList) continue;
            else if (found is [{ IsFirst: true }, ..]) { if (kind is '\0') kind = marker; misses = 0; }
            else if (block is Heading || ++misses > MostMisses) isList = false;
        }

        void Read(ValueIndex.Place place, string text, bool isInList, bool isPlain)
        {
            reader.Read(text, isInList, isPlain, found);
            if (found.Count == 0) return;
            // "Gmina Latarniowo," and in the next paragraph "zwaną dalej „Zamawiającym”"
            var last = place.Cell < 0 && found[0] is { IsAhead: false, Edge: < 4 } ? Above(place.Block) : "";
            // For each the next one that stands before its meaning.
            System.Runtime.InteropServices.CollectionsMarshal.SetCount(next, found.Count);
            for (var (i, ahead) = (found.Count - 1, found.Count); i >= 0; i--) { next[i] = ahead; if (found[i].IsAhead) ahead = i; }
            var known = (From: -1, To: -1);
            for (var i = 0; i < found.Count; i++)
            {
                var term = found[i];
                int from, to;
                if (term.IsAhead)
                {
                    from = term.Edge;
                    // “Lamp” or “Light” means: both have the meaning that follows.
                    var other = next[i];
                    while (other < found.Count && found[other].Start < from) other = next[other];
                    to = other < found.Count ? SentenceStart(text, from, found[other].Start) : text.Length;
                    if (!term.IsFirst) to = SentenceEnd(text, from, to);
                }
                else if (term.From >= 0) (from, to) = (term.From, term.Edge);
                else if (term.IsOfAll && wholeLeft > 0)
                {
                    from = SentenceStart(text, Math.Clamp(term.Edge - LongestMeaning, Math.Min(TermReader.AfterNumber(text), term.Edge), term.Edge), term.Edge);
                    to = term.Edge;
                    wholeLeft -= LongestMeaning;
                    // Parties that stand in paragraphs of their own: none is better than the last of them alone.
                    if (to - from < 4) last = "";
                }
                else
                {
                    // Names that are given one after the other part the sentence among them.
                    from = SentenceStart(text, i > 0 ? Math.Min(found[i - 1].End, term.Edge) : Math.Clamp(term.Edge - LongestMeaning, Math.Min(TermReader.AfterNumber(text), term.Edge), term.Edge), term.Edge);
                    to = term.Edge;
                }
                if (known != (from, to) && InOneLine(text, from, Math.Min(to, from + LongestMeaning)) is { Length: > 2 } meaning) last = meaning;
                known = (from, to);
                var match = places.At(QuoteMatchKind.Exact, place, term.Start, term.End);
                _all.Add(new(InOneLine(text, term.Start, term.End), match) { Meaning = last, From = place.Cell >= 0 ? _tree.At(place.Block) : _tree.At(place.Block, term.Start) });
            }
        }
    }

    private static int Level(Provision provision)
    {
        var level = 0;
        for (Provision? one = provision; one is not null; one = one.Parent) level++;
        return level;
    }

    private string Above(int block)
    {
        for (var i = block - 1; i >= 0 && i >= block - 3; i--)
            if (_document.Blocks[i] is TextBlock { Role: BlockRole.Body, Text: { Length: > 2 } text }) return InOneLine(text, SentenceStart(text, Math.Max(0, text.Length - LongestMeaning), text.Length), text.Length);
        return "";
    }

    private static char KindOf(Block block) => block is not ListItem { Marker: { Length: > 0 } marker } ? 'p' : marker.Any(char.IsAsciiDigit) ? '1' : marker.Any(char.IsLetter) ? 'a' : marker[0];

    private static bool Introduces(TextBlock block, string text)
    {
        if (!(block is Heading || text.Length < 100 || text.AsSpan().TrimEnd() is [.., ':'])) return false;
        var end = text.AsSpan(Math.Max(0, text.Length - 300));
        var isIntroduction = end.TrimEnd() is [.., ':'];
        foreach (var words in TermWords.Lists)
            if (end.Contains(words, StringComparison.OrdinalIgnoreCase) && (isIntroduction || block is Heading || text.Length < 60 && words.StartsWith("defini", StringComparison.Ordinal))) return true;
        return false;
    }

    // ---- The words of a meaning

    /// <summary>The start of the sentence that goes on to a place, not before the first one.</summary>
    private static int SentenceStart(string text, int first, int to)
    {
        for (var i = to - 2; i > first; i--)
            if (IsSentenceEnd(text, i)) return i + 1;
        return first;
    }

    private static int SentenceEnd(string text, int from, int last)
    {
        for (var i = from; i < last - 1; i++)
            if (IsSentenceEnd(text, i)) return i + 1;
        return last;
    }

    /// <summary>A point with a space and a capital letter behind it, unless it stands after something short, such as "Sp.", "Inc." or "ul.".</summary>
    private static bool IsSentenceEnd(string text, int at)
    {
        if (text[at] is not ('.' or ';') || at + 2 >= text.Length || !char.IsWhiteSpace(text[at + 1]) || text[at] == '.' && !(char.IsUpper(text[at + 2]) || text[at + 2] is '"' or '“' or '„' or '(')) return false;
        var start = at;
        while (start > 0 && at - start < 6 && char.IsLetterOrDigit(text[start - 1])) start--;
        return at - start > 4 || at > 0 && text[at - 1] is ')' or '"' or '”' or '%';
    }

    private static string InOneLine(string text, int from, int to)
    {
        while (from < to && (char.IsWhiteSpace(text[from]) || text[from] is ',' or ';' or ')' or ']' or '.' or '"' or '”' or '“' or ':' or '-' or '–' or '—')) from++;
        while (to > from && (char.IsWhiteSpace(text[to - 1]) || text[to - 1] is ',' or ';' or '(' or '[' or ':')) to--;
        if (to <= from) return "";
        var line = new StringBuilder(to - from);
        foreach (var letter in text.AsSpan(from, to - from))
        {
            if (letter is '\u00AD' or '\u200B') continue;
            if (!char.IsWhiteSpace(letter)) line.Append(letter); else if (line.Length > 0 && line[^1] != ' ') line.Append(' ');
        }
        return line.ToString();
    }

    // ---- Where they are used

    private sealed record Form(string[] Words, List<DefinedTerm> Terms);

    private Dictionary<string, List<Form>>? _forms;

    /// <summary>The terms that the words of a provision use and that are defined outside of it, in the order of the text. Of several with the same name the nearest one above.</summary>
    public IReadOnlyList<DefinedTerm> UsedIn(Provision provision)
    {
        var forms = _forms ??= Forms();
        if (forms.Count == 0) return [];
        var (used, seen, left) = (new List<DefinedTerm>(), new HashSet<Form>(), MostWork);
        for (var i = provision.FirstBlock; i <= provision.LastBlock && i < _document.Blocks.Count; i++)
        {
            var block = _document.Blocks[i];
            if (block is Table table) { foreach (var cell in table.Cells) Look(cell.Text, 0, cell.Text.Length); continue; }
            if (block.Role is BlockRole.PageHeader or BlockRole.PageFooter) continue;
            var text = QuoteIndex.TextOf(block);
            Look(text, i == provision.FirstBlock ? Math.Min(provision.Start, text.Length) : 0, i == provision.LastBlock ? Math.Min(provision.End, text.Length) : text.Length);
        }
        return Listed<DefinedTerm>.Of(used);

        void Look(string text, int at, int end)
        {
            Span<char> key = stackalloc char[TermReader.LongestName];
            while (at < end && left > 0)
            {
                if (!char.IsLetterOrDigit(text[at])) { at++; continue; }
                var next = WordEnd(text, at, end);
                // The longest one that stands here: "Initial Term" and not "Term".
                var (best, bestEnd) = ((Form?)null, next);
                Longest(forms, text, at, next, end, key, ref left, ref best, ref bestEnd);
                if (best is not null && seen.Add(best) && Nearest(best.Terms, provision) is { } term) used.Add(term);
                at = bestEnd;
            }
        }
    }

    private void Longest(Dictionary<string, List<Form>> forms, string text, int at, int next, int end, Span<char> key, ref long left, ref Form? best, ref int bestEnd)
    {
        var word = text.AsSpan(at, next - at);
        for (var stem = word.Length; IsStem(word, stem); stem--)
        {
            if (!Ends.Contains(Low(word[stem..], key)) || !forms.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(Low(word[..stem], key), out var candidates)) continue;
            foreach (var form in candidates)
            {
                left -= form.Words.Length;
                if (left <= 0) return;
                if (Matches(form, text, at, end) is > 0 and var stop && (best is null || stop > bestEnd)) (best, bestEnd) = (form, stop);
            }
        }
    }

    private static DefinedTerm? Nearest(List<DefinedTerm> terms, Provision provision)
    {
        DefinedTerm? nearest = null;
        foreach (var term in terms)
        {
            if (term.Place.Ranges is not [var range, ..]) continue;
            if (range.Block > provision.FirstBlock || range.Block == provision.FirstBlock && range.Start >= provision.Start)
            {
                // What it defines itself needs no explaining.
                if (range.Block < provision.LastBlock || range.Block == provision.LastBlock && range.Start < provision.End) return null;
                return nearest ?? term;
            }
            nearest = term;
        }
        return nearest;
    }

    private Dictionary<string, List<Form>> Forms()
    {
        var byName = new Dictionary<string, Form>(StringComparer.Ordinal);
        var forms = new Dictionary<string, List<Form>>(StringComparer.Ordinal);
        Span<char> key = stackalloc char[TermReader.LongestName];
        var left = MostWork;
        foreach (var term in _all)
        {
            if (byName.TryGetValue(term.Name, out var known)) { known.Terms.Add(term); continue; }
            var words = new List<string>();
            for (var at = 0; at < term.Name.Length;)
            {
                if (!char.IsLetterOrDigit(term.Name[at])) { at++; continue; }
                var end = WordEnd(term.Name, at, term.Name.Length);
                words.Add(term.Name[at..end]);
                at = end;
            }
            if (words.Count == 0) continue;
            // "zwanym dalej „Wykonawcą”" here and "obowiązki „Wykonawcy”" there are one term.
            var (first, other, stop) = (term.Name.AsSpan().IndexOf(words[0], StringComparison.Ordinal), (Form?)null, 0);
            Longest(forms, term.Name, first, first + words[0].Length, term.Name.Length, key, ref left, ref other, ref stop);
            if (other is not null && other.Words.Length == words.Count) { other.Terms.Add(term); byName[term.Name] = other; continue; }
            var form = byName[term.Name] = new([.. words], [term]);
            // Under the word without each of the ends that it may have.
            for (var stem = words[0].Length; IsStem(words[0], stem); stem--)
            {
                if (!Ends.Contains(Low(words[0].AsSpan(stem), key))) continue;
                var start = Low(words[0].AsSpan(0, stem), key).ToString();
                if (!forms.TryGetValue(start, out var same)) forms[start] = same = [];
                same.Add(form);
            }
        }
        return forms;
    }

    private static int WordEnd(string text, int at, int end)
    {
        while (at < end && char.IsLetterOrDigit(text[at])) at++;
        return at;
    }

    private HashSet<string>.AlternateLookup<ReadOnlySpan<char>> Ends =>
        (_tree.Tongue switch { Tongue.Polish => TermWords.PolishEnds, Tongue.German => TermWords.GermanEnds, _ => TermWords.EnglishEnds }).GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Whether so many letters may be all that two forms of a word have in common. The whole word always may.</summary>
    private static bool IsStem(ReadOnlySpan<char> word, int length) => word.Length <= TermReader.LongestName && (length == word.Length || length >= ShortestStem && word.Length - length <= LongestEnd && length * 2 >= word.Length);

    private static ReadOnlySpan<char> Low(ReadOnlySpan<char> word, Span<char> to)
    {
        for (var i = 0; i < word.Length; i++) to[i] = char.ToLowerInvariant(word[i]);
        return to[..word.Length];
    }

    private int Matches(Form form, string text, int at, int end)
    {
        for (var i = 0; i < form.Words.Length; i++)
        {
            if (i > 0)
            {
                var from = at;
                while (at < end && at - from < 3 && !char.IsLetterOrDigit(text[at])) at++;
                if (at == from) return 0;
            }
            var next = WordEnd(text, at, end);
            if (next == at || !IsSameWord(form.Words[i], text.AsSpan(at, next - at))) return 0;
            at = next;
        }
        return at;
    }

    /// <summary>Whether two words are the same but for the ending: "Wykonawcą" and "Wykonawcy". A term with a capital letter is not meant by a word without one.</summary>
    private bool IsSameWord(string term, ReadOnlySpan<char> word)
    {
        if (word.SequenceEqual(term)) return true;
        if (char.IsUpper(term[0]) && !char.IsUpper(word[0])) return false;
        var same = 0;
        while (same < term.Length && same < word.Length && char.ToLowerInvariant(term[same]) == char.ToLowerInvariant(word[same])) same++;
        if (same == term.Length && same == word.Length) return term.Length > LongestEnd || char.IsLower(term[^1]);
        // The ends may start with the same letter: "Umową" and "Umowa", but also "Stronami" and "Stronach".
        Span<char> end = stackalloc char[LongestEnd];
        for (var stem = same; stem >= ShortestStem && IsStem(term, stem) && IsStem(word, stem); stem--)
            if (Ends.Contains(Low(term.AsSpan(stem), end)) && Ends.Contains(Low(word[stem..], end))) return true;
        return false;
    }
}
