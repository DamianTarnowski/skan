using System.Globalization;
using System.Text;

namespace Skan.Units;

/// <summary>Understands how people write an address, and finds what it stands for.</summary>
internal static class Citation
{
    private const int Longest = 400, MostSteps = 24;

    private const int Annex = 1 << (int)ProvisionKind.Annex, Part = 1 << (int)ProvisionKind.Part, Book = 1 << (int)ProvisionKind.Book, Title = 1 << (int)ProvisionKind.Title, Division = 1 << (int)ProvisionKind.Division,
        Chapter = 1 << (int)ProvisionKind.Chapter, Subchapter = 1 << (int)ProvisionKind.Subchapter, Article = 1 << (int)ProvisionKind.Article, Section = 1 << (int)ProvisionKind.Section, Clause = 1 << (int)ProvisionKind.Clause,
        Paragraph = 1 << (int)ProvisionKind.Paragraph, Point = 1 << (int)ProvisionKind.Point, Letter = 1 << (int)ProvisionKind.Letter, Item = 1 << (int)ProvisionKind.Item, Indent = 1 << (int)ProvisionKind.Indent;
    private const int Small = Clause | Paragraph | Point | Letter | Item, Sentence = 0, Named = (Clause << 1) - 1;

    // Whole words, and for longer ones their beginnings, because Polish and German words change their ends: "ustępu 2", "Buchstaben a".
    private static readonly (string Word, bool IsStart, int Kinds)[] Words =
    [
        ("§", false, Section), ("art", false, Article), ("artyku", true, Article), ("article", true, Article), ("artikel", true, Article), ("par", false, Section), ("paragraf", true, Section), ("paragraph", true, Paragraph | Clause | Section),
        ("section", true, Section | Subchapter | Clause), ("sec", false, Section | Clause), ("clause", true, Clause | Section | Paragraph), ("cl", false, Clause | Section | Paragraph),
        ("ust", false, Paragraph | Clause), ("ustęp", true, Paragraph | Clause), ("abs", false, Paragraph), ("absatz", true, Paragraph), ("absätze", true, Paragraph), ("pkt", false, Point | Clause), ("punkt", true, Point | Clause), ("point", true, Point | Letter | Item | Clause),
        ("nummer", true, Point), ("ziffer", true, Clause | Point), ("ziff", false, Clause | Point), ("lit", false, Letter), ("liter", true, Letter), ("letter", true, Letter), ("buchst", true, Letter),
        ("tiret", true, Indent), ("indent", true, Indent), ("spiegelstrich", true, Indent), ("item", true, Small), ("subparagraph", true, Small), ("subclause", true, Small), ("subsection", true, Small),
        ("załącznik", true, Annex), ("annex", true, Annex), ("schedule", true, Annex), ("appendix", true, Annex), ("exhibit", true, Annex), ("attachment", true, Annex), ("anlage", true, Annex), ("anhang", true, Annex),
        ("część", false, Part), ("części", false, Part), ("part", false, Part), ("teil", true, Part), ("księ", true, Book), ("book", false, Book), ("buch", false, Book), ("tytuł", true, Title), ("title", false, Title), ("titel", false, Title),
        ("dział", true, Division), ("division", false, Division), ("abschnitt", true, Division), ("rozdzia", true, Chapter), ("chapter", false, Chapter), ("kapitel", true, Chapter), ("oddzia", true, Subchapter), ("subchapter", false, Subchapter), ("untertitel", true, Subchapter),
        ("zd", false, Sentence), ("zdani", true, Sentence), ("sentence", true, Sentence), ("satz", false, Sentence),
    ];

    /// <summary>One step of an address: "ust. 2" may be of these kinds and has this number. "Article IV" is worth 4, but Exhibit C is C and not a hundred, so both are looked for.</summary>
    internal readonly record struct Step(int Kinds, string Number, bool InBrackets = false, string? Worth = null);

    public static IReadOnlyList<Provision> Find(ProvisionTree tree, string address)
    {
        if (tree.Count == 0 || address.Length > Longest || Read(address) is not { Count: > 0 } steps) return [];
        return Find(tree, steps);
    }

    /// <summary>The step as it is compared with the provisions.</summary>
    public static Step StepOf(int kinds, string number, bool inBrackets) =>
        Plain(number) is var plain && inBrackets ? new(kinds, plain, true) : new(kinds, plain, Worth: (kinds & Named) != 0 || kinds == Indent ? Worth(plain, kinds != Indent) : null);

    public static IReadOnlyList<Provision> Find(ProvisionTree tree, List<Step> steps)
    {
        var found = Search(tree, steps);
        if (found.Count == 0) found = Search(tree, Split(steps));
        if (found.Count == 0) found = Search(tree, Raised(steps));
        if (found.Count > 0) return found;
        // "Section 7.0" is the seventh.
        if (steps.Exists(s => IsWhole(s.Number))) return Search(tree, [.. steps.Select(s => IsWhole(s.Number) ? s with { Number = s.Number[..^2] } : s)]);
        // "Article 9" is what some contracts call their clause 9, which is printed as a number alone. Clause 9 of an exhibit is not what they mean.
        if (tree.HasArticles || !steps.Exists(s => (s.Kinds & Article) != 0)) return found;
        found = Search(tree, [.. steps.Select(s => (s.Kinds & Article) != 0 ? s with { Kinds = s.Kinds | Clause } : s)]);
        return tree.Roots.Any(r => r.Kind == ProvisionKind.Clause) ? [.. found.Where(u => !Addresses.IsOfAnnex(u))] : found;

        static bool IsWhole(string number) => number.EndsWith(".0", StringComparison.Ordinal) && number.IndexOf('.') == number.Length - 2;
    }

    private static IReadOnlyList<Provision> Search(ProvisionTree tree, List<Step> steps)
    {
        if (steps.Count == 0) return [];
        IEnumerable<Provision> units = tree.Ranges;
        if (tree.ByNumber.TryGetValue(steps[^1].Number, out var known)) units = known.Concat(units);
        if (steps[^1].Worth is { } worth && worth != steps[^1].Number && tree.ByNumber.TryGetValue(worth, out known)) units = known.Concat(units);
        // Those of the document itself first, then those of its annexes, then those of others that it quotes.
        return [.. units.Where(u => Is(u, steps)).Distinct().OrderBy(u => u.IsQuoted ? 2 : Addresses.IsOfAnnex(u) ? 1 : 0).ThenBy(u => u.FirstBlock).ThenBy(u => u.Start)];
    }

    /// <summary>"Article 4.2" may be the second paragraph of Article 4.</summary>
    private static List<Step> Split(List<Step> steps)
    {
        if (!steps.Exists(s => s.Number.Contains('.'))) return [];
        var split = new List<Step>();
        foreach (var step in steps)
        {
            var parts = step.Number.Split('.');
            split.Add(step with { Number = parts[0] });
            foreach (var part in parts.Skip(1)) split.Add(new(Small, part));
        }
        return split;
    }

    /// <summary>"art. 109(2)" is how art. 109² is written where nothing can be raised.</summary>
    private static List<Step> Raised(List<Step> steps)
    {
        var at = steps.FindIndex(s => s.InBrackets && char.IsAsciiDigit(s.Number[0]));
        if (at < 1 || (steps[at - 1].Kinds & (Article | Section)) == 0) return [];
        var raised = new List<Step>(steps) { [at - 1] = steps[at - 1] with { Number = $"{steps[at - 1].Number}^{steps[at].Number}" } };
        raised.RemoveAt(at);
        return raised;
    }

    /// <summary>Whether the address leads to this unit, and says all that has to be said: "pkt 3" is not an address of a point of an article.</summary>
    private static bool Is(Provision unit, List<Step> steps)
    {
        if (!Agrees(unit, steps[^1])) return false;
        var below = unit;
        var above = unit.Parent;
        for (var i = steps.Count - 2; i >= 0; i--, below = above!, above = above!.Parent)
        {
            for (; above is not null && !Agrees(above, steps[i]); below = above, above = above.Parent)
                if (above.Kind >= ProvisionKind.Article && !(IsImplied(below, above))) return false;
            if (above is null) return false;
        }
        for (; above is { Kind: >= ProvisionKind.Article } && above.Quote == below.Quote; below = above, above = above.Parent)
            if (!IsImplied(below, above)) return false;
        return true;
    }

    /// <summary>4.2 says already that it lies in 4, and Section 1.2 needs no Article I.</summary>
    private static bool IsImplied(Provision unit, Provision above) =>
        unit.Mark.Digits == Digits.Dotted && above.Quote == unit.Quote && (unit.Mark.Word is not null || unit.Number.StartsWith(KeyOf(above) + ".", StringComparison.Ordinal));

    public static bool Agrees(Provision unit, Step step) => ((step.Kinds & 1 << (int)unit.Kind) != 0 || (step.Kinds & Article) != 0 && unit.Mark.Digits == Digits.Dotted) && (KeyOf(unit) is var key && (key == step.Number || key == step.Worth) || unit.Mark.Upper is { } upper && OrderOf(step.Number) is { } order && order.CompareTo(unit.Mark.Order) >= 0 && order.CompareTo(upper) <= 0);

    /// <summary>The value of "7a" or "109^2"; null for anything else.</summary>
    public static Order? OrderOf(string number)
    {
        var end = number.AsSpan().IndexOfAnyExceptInRange('0', '9') is >= 0 and var letters ? letters : number.Length;
        if (!int.TryParse(number.AsSpan(0, end), NumberStyles.None, CultureInfo.InvariantCulture, out var main)) return null;
        var raised = 0;
        if (end < number.Length && number[end] == '^')
        {
            var from = ++end;
            while (end < number.Length && char.IsAsciiDigit(number[end])) end++;
            if (!int.TryParse(number.AsSpan(from, end - from), NumberStyles.None, CultureInfo.InvariantCulture, out raised)) return null;
        }
        return number.AsSpan(end).ContainsAnyExceptInRange('a', 'z') ? null : new(main, raised, number[end..]);
    }

    /// <summary>A number as it is compared: "7a", "109^2", "4" for IV where there is only one way to count.</summary>
    public static string KeyOf(Provision unit)
    {
        if (unit.Mark.Digits == Digits.UpperRoman && unit.Mark.Word is not null) return unit.Mark.Order.Main.ToString(CultureInfo.InvariantCulture) + unit.Mark.Order.Letters;
        return Plain(unit.Number);
    }

    private static string Plain(string number)
    {
        var to = new StringBuilder(number.Length);
        var raised = false;
        foreach (var c in number)
        {
            var digit = "⁰¹²³⁴⁵⁶⁷⁸⁹".IndexOf(c);
            if (digit >= 0 && !raised) to.Append('^');
            raised = digit >= 0;
            to.Append(raised ? (char)('0' + digit) : c is '-' or '—' or '−' ? '–' : char.ToLowerInvariant(c));
        }
        return to.ToString();
    }

    // ---- Reading an address

    private static List<Step>? Read(string text)
    {
        var steps = new List<Step>();
        text = Plain(text.Trim());
        var at = 0;
        while (true)
        {
            while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] is ',' or '.' or '„' or '”' or '“' or '"' or '\u00A0')) at++;
            if (at >= text.Length) return steps;
            if (steps.Count >= MostSteps) return null;
            if (text[at] == '(' || char.IsAsciiDigit(text[at]))
            {
                var brackets = text[at] == '(';
                if (Number(text, ref at) is not { } alone) return null;
                steps.Add(new(brackets ? Small : Section | Small, alone, brackets));
                continue;
            }
            var from = at;
            while (at < text.Length && (char.IsLetter(text[at]) || text[at] == '§' && at == from)) if (text[at++] == '§') break;
            if (at == from) return null;
            var word = text[from..at];
            var known = Array.FindIndex(Words, w => w.IsStart ? word.StartsWith(w.Word, StringComparison.Ordinal) : word == w.Word);
            if (known < 0 && word == "nr" && steps.Count > 0) known = Array.FindIndex(Words, w => w.Word == "nummer");
            if (known < 0) return null;
            var kinds = Words[known].Kinds;
            Spaces(text, ref at);
            if (kinds == Annex && (Is(text, at, "nr") || Is(text, at, "no"))) { at += 2; Spaces(text, ref at); }
            var before = at;
            if (Number(text, ref at) is { } number)
            {
                // "art. 41–43" is cited as it is printed; "ust. 1–2" of what is not printed so is nothing.
                var dash = at;
                while (dash < text.Length && text[dash] == ' ') dash++;
                if (dash < text.Length && text[dash] == '–')
                {
                    at = dash + 1;
                    Spaces(text, ref at);
                    if (Number(text, ref at) is not { } last) return null;
                    number = $"{number}–{last}";
                }
                if (kinds != Sentence) steps.Add(new(kinds, number, Worth: (kinds & Named) != 0 || kinds == Indent ? Worth(number, kinds != Indent) : null));
            }
            else if (kinds == Annex) { steps.Add(new(kinds, "")); at = before; }
            else return null;
        }
    }

    private static bool Is(string text, int at, string word) => string.CompareOrdinal(text, at, word, 0, word.Length) == 0 && (at + word.Length >= text.Length || !char.IsLetter(text[at + word.Length]));

    private static void Spaces(string text, ref int at)
    {
        while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == '.')) at++;
    }

    private static string? Number(string text, ref int at)
    {
        var open = at < text.Length && text[at] == '(';
        if (open) at++;
        var from = at;
        while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] == '^' || text[at] == '.' && at > from && at + 1 < text.Length && char.IsAsciiDigit(text[at + 1]))) at++;
        var letters = at;
        while (at < text.Length && char.IsLetter(text[at])) at++;
        // "7ust. 2": a word that stuck to the number is not a part of it.
        var suffix = text[letters..at];
        if (suffix.Length > (letters > from ? 3 : 14) || letters > from && suffix.Length > 0 && Array.Exists(Words, w => w.Word == suffix) && HasNumber(text, at)) at = letters;
        // "załącznik art. 1": the annex has no number, and "art" is none.
        if (at == from || letters == from && !open && Array.Exists(Words, w => w.IsStart ? suffix.StartsWith(w.Word, StringComparison.Ordinal) : suffix == w.Word))
        {
            at = from;
            return null;
        }
        var number = text[from..at];
        if (open)
        {
            if (at >= text.Length || text[at] != ')') return null;
            at++;
        }
        else if (at < text.Length && text[at] == ')') at++;
        if (letters > from) return number;
        var upper = number.ToUpperInvariant();
        return number.Length <= 6 || UnitWords.Ordinals.ContainsKey(upper) || UnitWords.Names.Contains(upper) || MarkReader.Roman(number) > 0 ? number : null;
    }

    /// <summary>Whether a number or a letter comes next: "7ust. 2" is art. 7 ust. 2, but art. 62zd is an article.</summary>
    private static bool HasNumber(string text, int at)
    {
        Spaces(text, ref at);
        return at < text.Length && (char.IsAsciiDigit(text[at]) || char.IsLetter(text[at]) && (at + 1 == text.Length || !char.IsLetter(text[at + 1])));
    }

    /// <summary>What a Roman number or one in words is worth: "iva" is 4a, "drugie" 2.</summary>
    private static string? Worth(string number, bool roman)
    {
        if (UnitWords.Ordinals.TryGetValue(number.ToUpperInvariant(), out var ordinal)) return ordinal.ToString(CultureInfo.InvariantCulture);
        for (var end = number.Length; roman && end > 0 && end >= number.Length - 2; end--)
            if (MarkReader.Roman(number.AsSpan(0, end)) is > 0 and var value) return value.ToString(CultureInfo.InvariantCulture) + number[end..];
        return null;
    }
}
