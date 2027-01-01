namespace Skan.Units;

/// <summary>
/// Finds the lists that run on inside one paragraph, as English contracts have them: "the Supplier shall (a) deliver the goods; and (b) insure them". A mark counts only when the next one of its kind
/// follows in the same paragraph, with words of its own between the two, or when it comes right after the title; "under clauses (a) and (b)" speaks of a list and is none.
/// </summary>
internal static class InlineLists
{
    /// <summary>Where an item starts, and how deep it lies under what its paragraph starts with: 0 beside it, 1 in it, -1 beside what that lies in.</summary>
    public readonly record struct Item(int At, int Level, bool IsRoman);

    private const int MostNested = 4, LongestMark = 4, LongestTitle = 120;

    /// <summary>Words after which a mark in brackets is a reference.</summary>
    private static readonly string[] Names =
        ["section", "sections", "clause", "clauses", "paragraph", "paragraphs", "subsection", "subsections", "sub-section", "subclause", "subclauses", "sub-clause", "sub-clauses", "subparagraph", "subparagraphs", "sub-paragraph", "sub-paragraphs", "article", "articles",
         "item", "items", "part", "parts", "point", "points", "phase", "class", "rule", "either", "both", "foregoing", "romanette", "romanettes"];

    private static readonly string[] Numbers =
        ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety",
         "hundred", "thousand", "million", "first", "second", "third", "fourth", "fifth", "no", "number", "note", "figure", "table"];

    private enum Form : byte { Letter, Roman, Digit, UpperLetter, UpperRoman }

    /// <summary>A mark in the text: as what it can be read, and with which value.</summary>
    private readonly record struct Token(int At, int End, Form Form, int Value, int Roman);

    /// <summary>A list: the places of its marks so far, the value of the last of them, and the place of the mark it lies under, -1 for none.</summary>
    private sealed class Row(Form form, int value, int parent, int place, int level)
    {
        public readonly List<Item> Items = [new(place, level, form is Form.Roman or Form.UpperRoman)];
        public readonly bool IsOfStart = place == 0;
        public readonly Form Form = form;
        public readonly int Parent = parent;
        public int Value = value;
    }

    /// <summary>The places inside a text where an item of such a list starts, in order. Empty for nearly all texts. The marker is that of a list item, "(a)", and stands before the text.</summary>
    public static List<Item> In(string? marker, string text)
    {
        if (!text.Contains('(')) return [];
        var (all, open, starts) = (new List<Row>(), new List<Row>(), 0);
        if (marker is not null && Read(marker + " x ", 0) is { } own) Put(own with { At = 0 }, true);
        var (end, wasReference, wasStart) = (-1, false, false); // of the mark before
        for (var at = text.IndexOf('('); at >= 0; at = text.IndexOf('(', at + 1))
        {
            if (Read(text, at) is not { } token) continue;
            // "(a)(i) the lamp": the second starts a list, and nothing is cut between the two.
            var isGlued = end == at;
            var isStart = at == 0 || isGlued && wasStart || IsAfterNumber(text, at);
            var isReference = end >= 0 && wasReference && IsJoin(text.AsSpan(end, at - end)) || at > 0 && !isGlued && text[at - 1] != ' ' || !isStart && IsNamed(text, at, token.Form) || IsListed(text, token.End);
            (end, wasReference, wasStart) = (token.End, isReference, isStart);
            if (!isReference) Put(token, wasStart);
        }
        // Two lists (a), (b) under the same number cannot be told apart by an address, so neither is one.
        var lists = all.Where(r => r.Items.Count > 1 || r.IsOfStart || r.Parent < 0 && IsAfterTitle(text, r.Items[0].At)).ToList();
        var twice = lists.GroupBy(r => (r.Parent, r.Form)).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        var (found, gone) = (new List<Item>(), new HashSet<int>());
        foreach (var row in lists)
            if (twice.Contains(row) || gone.Contains(row.Parent)) gone.UnionWith(row.Items.Where(p => p.At > 0).Select(p => p.At));
            else found.AddRange(row.Items.Where(p => p.At > 0));
        found.Sort((a, b) => a.At.CompareTo(b.At));
        return found;

        // A mark that is not cut off still counts as the first of its list; it has the place 0, or less for those that follow another.
        void Put(Token token, bool isStart)
        {
            var place = isStart ? 0 : token.At;
            if (isStart) starts = open.Count + 1;
            for (var level = open.Count - 1; level >= 0; level--)
            {
                var row = open[level];
                if (row.Form == token.Form && token.Value == row.Value + 1) row.Value = token.Value;
                else if (token.Roman > 0 && row.Form == (token.Form == Form.UpperLetter ? Form.UpperRoman : Form.Roman) && token.Roman == row.Value + 1) row.Value = token.Roman;
                else continue;
                row.Items.Add(new(place, level + 1 - starts, row.Form is Form.Roman or Form.UpperRoman));
                open.RemoveRange(level + 1, open.Count - level - 1);
                return;
            }
            // A list starts with its first mark, or goes on from the paragraph before when the text starts with a mark.
            var isRoman = token.Roman == 1;
            if (!isRoman && token.Value != 1 && !isStart) return;
            var (form, value) = isRoman ? (token.Form == Form.UpperLetter ? Form.UpperRoman : Form.Roman, 1) : (token.Form, token.Value);
            var same = open.FindIndex(r => r.Form == form);
            var parent = same >= 0 ? open[same].Parent : open.Count > 0 ? open[^1].Items[^1].At : -1;
            if (same >= 0) open.RemoveRange(same, open.Count - same);
            if (open.Count == MostNested) return;
            open.Add(new(form, value, parent, place, open.Count + 1 - starts));
            all.Add(open[^1]);
        }
    }

    /// <summary>"Section 1. (a) The Seller shall …": nothing but the number of the provision stands before, so the mark is a part of what the paragraph starts with.</summary>
    private static bool IsAfterNumber(string text, int at)
    {
        if (at is 0 or > 24) return false;
        var before = text.AsSpan(0, at).TrimEnd();
        if (before.Length < 2 || before[^1] != '.' || before.IndexOfAnyInRange('0', '9') is not (>= 0 and var digit)) return false;
        foreach (var letter in before[..digit]) if (!char.IsLetter(letter) && letter is not (' ' or '.' or '§')) return false;
        return !before[digit..].ContainsAnyExcept("0123456789.") && before[..digit].TrimEnd().IndexOf(' ') < 0;
    }

    /// <summary>"Section 7. Indemnification. (a) The Company shall…": the first mark right after a title, when the paragraphs after this one go on with (b).</summary>
    private static bool IsAfterTitle(string text, int at)
    {
        if (at is 0 or > LongestTitle) return false;
        var title = text.AsSpan(0, at).TrimEnd();
        return title.Length > 0 && title[^1] is '.' or ':' or '-' or '\u2013' or '\u2014' && !title[..^1].ContainsAny(';', ',');
    }

    private static Token? Read(string text, int at)
    {
        var end = at + 1;
        while (end < text.Length && end - at <= LongestMark && char.IsAsciiLetterOrDigit(text[end])) end++;
        if (end == at + 1 || end + 2 >= text.Length || text[end] != ')' || text[end + 1] != ' ' && text[end + 1] != '(') return null;
        var mark = text.AsSpan(at + 1, end - at - 1);
        if (!mark.ContainsAnyExceptInRange('0', '9')) return mark.Length <= 2 && int.Parse(mark, System.Globalization.CultureInfo.InvariantCulture) is > 0 and var number ? new(at, end + 1, Form.Digit, number, 0) : null;
        var isUpper = char.IsAsciiLetterUpper(mark[0]);
        foreach (var c in mark) if (isUpper ? !char.IsAsciiLetterUpper(c) : !char.IsAsciiLetterLower(c)) return null;
        var roman = MarkReader.Roman(mark);
        var form = isUpper ? Form.UpperLetter : Form.Letter;
        if (mark.Length == 1) return new(at, end + 1, form, mark[0] - (isUpper ? 'A' : 'a') + 1, roman);
        // (aa) comes after (z), and (ii) after (i).
        if (mark.Length == 2 && mark[0] == mark[1]) return new(at, end + 1, form, mark[0] - (isUpper ? 'A' : 'a') + 27, roman);
        return roman > 0 ? new(at, end + 1, form, -1, roman) : null;
    }

    /// <summary>Whether the word before says that this is a reference, "under clause (b)", or a number in words, "two (2) lamps".</summary>
    private static bool IsNamed(string text, int at, Form form)
    {
        var to = at;
        while (to > 0 && text[to - 1] == ' ') to--;
        var from = to;
        while (from > 0 && to - from < 20 && (char.IsLetterOrDigit(text[from - 1]) || text[from - 1] is '-' or '.')) from--;
        if (from == to) return false;
        if (form == Form.Digit)
        {
            var last = text.AsSpan(from, to - from);
            last = last[(last.LastIndexOf('-') + 1)..];
            foreach (var number in Numbers) if (last.Equals(number, StringComparison.OrdinalIgnoreCase)) return true;
        }
        // "Section 5.2 (b)" and "Rule 144 (a)".
        if (char.IsAsciiDigit(text[from])) return true;
        foreach (var name in Names) if (text.AsSpan(from, to - from).Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Whether only another mark comes next, as in "(a) and (b)" and "(a), (b) or (c)", or words that speak of it: "(a) above".</summary>
    private static bool IsListed(string text, int end)
    {
        var next = text.IndexOf('(', end, Math.Min(12, text.Length - end));
        if (next > end && IsJoin(text.AsSpan(end, next - end)) && Read(text, next) is not null) return true;
        var rest = text.AsSpan(end).TrimStart();
        return rest.StartsWith("above") || rest.StartsWith("below") || rest.StartsWith("hereof") || rest.StartsWith("of this ") || rest.StartsWith("of the definition");
    }

    private static bool IsJoin(ReadOnlySpan<char> between)
    {
        between = between.Trim(" ,;");
        return between.Length <= 7 && between is "" or "and" or "or" or "and/or" or "to" or "through" or "-" or "\u2013";
    }
}
