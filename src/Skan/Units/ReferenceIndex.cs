using System.Globalization;
using System.Runtime.CompilerServices;
using Skan.Quotes;
using Skan.Reading;
using Skan.Values;
using static Skan.Units.ReferenceWords;

namespace Skan.Units;

/// <summary>All references of a document to provisions, and where they lead. Made at the first question and kept as long as the document is.</summary>
internal sealed class ReferenceIndex
{
    /// <summary>How much may be looked at for all references together. What is asked after that is unclear; no real document comes near.</summary>
    private const long MostWork = 40_000_000;
    private const int MostTold = 8, FewestInRow = 3, OpeningBlocks = 15, LongestTitle = 200, LongestMarker = 8, LongestOpening = 400;

    private static readonly ConditionalWeakTable<Document, ReferenceIndex> Known = [];

    public static ReferenceIndex Of(Document document) => Known.GetValue(document, d => new(d));

    public IReadOnlyList<ProvisionReference> All { get; }

    private readonly Document _document;
    private readonly ProvisionTree _tree;
    private readonly Dictionary<string, IReadOnlyList<Provision>> _known = new(StringComparer.Ordinal);

    /// <summary>What the introduction of a list refers to last, by the provision that has the list.</summary>
    private readonly Dictionary<Provision, Provision?> _opening = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Provision, string?> _changed = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, bool> _isOfAnother = [], _hasGroup = [];
    private readonly Dictionary<int, List<Provision>> _tops = [];
    private readonly Dictionary<(IReadOnlyList<Provision> All, Provision? Annex, bool NamesPaper), (IReadOnlyList<Provision> Found, bool IsSure)> _nearest = [];
    private readonly Dictionary<Provision, bool> _isPaper = [];
    private readonly Paper _own;
    private bool _isAmending;

    /// <summary>What the document calls itself: "Lease", "Agreement".</summary>
    private readonly HashSet<string> _title = new(StringComparer.OrdinalIgnoreCase);
    private long _left = MostWork;

    /// <summary>Numbers that a paragraph starts with, also where the tree has no such provision.</summary>
    private HashSet<string> Starts => field ??= StartsOfBlocks(isNamed: false);

    /// <summary>The same with a word before the number: "§ 5", "Art. 7".</summary>
    private HashSet<string> NamedStarts => field ??= StartsOfBlocks(isNamed: true);

    private ReferenceIndex(Document document)
    {
        (_document, _tree) = (document, document.Provisions());
        (_, var isContract) = UnitWords.Look(document.Blocks);
        _own = OwnPaper();
        var all = new List<ProvisionReference>();
        var waiting = new List<(ValueIndex.Place Place, PrintedReference Printed, Provision? From)>();
        var (reader, places, found) = (new ReferenceReader(_tree.Tongue, _own, isContract, _title), new PlaceMaker(document), new List<PrintedReference>());
        for (var i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            if (block is Table table)
            {
                for (var c = 0; c < table.Cells.Count; c++) Read(new(i, c), QuoteIndex.Shown(table.Cells[c].Text, table.Cells[c].Spans));
                continue;
            }
            if (block.Role is BlockRole.PageHeader or BlockRole.PageFooter) continue;
            Read(new(i, ValueIndex.Whole), QuoteIndex.TextOf(block));
        }
        // Only now is it known which numbers stand somewhere.
        foreach (var (place, printed, from) in waiting)
        {
            var (state, address, to, act) = Resolve(printed, from);
            if (printed.OpensList && from is not null) _opening[from] = state == ReferenceState.Found && to is [var one] ? one : null;
            all.Add(new(address, places.At(QuoteMatchKind.Exact, place, printed.Start, printed.End)) { State = state, From = from, To = to, Act = act });
        }
        All = Listed<ProvisionReference>.Of(all);

        void Read(ValueIndex.Place place, string text)
        {
            found.Clear();
            reader.Read(text, found);
            var titles = TitlesInRow(text, found);
            foreach (var printed in found)
            {
                if (titles-- > 0) { Starts.Add(printed.Steps[^1].Number); NamedStarts.Add(printed.Steps[^1].Number); continue; }
                var from = place.Cell >= 0 ? _tree.At(place.Block) : _tree.At(place.Block, printed.Start);
                if (place.Cell < 0 && IsOwnNumber(document.Blocks[place.Block], place.Block, printed, from, text)) { Starts.Add(printed.Steps[^1].Number); NamedStarts.Add(printed.Steps[^1].Number); } else waiting.Add((place, printed, from));
            }
        }
    }

    /// <summary>How many numbers at the start of a text are titles of a table of contents that became one paragraph: "Section 5.1: The Model Section 5.2: The Write Up Section 5.3: …".</summary>
    private static int TitlesInRow(string text, List<PrintedReference> found)
    {
        var (count, last) = (0, 0);
        foreach (var printed in found)
        {
            if (printed.Steps.Length != 1 || printed.Upper is not null || (count == 0 ? printed.Start > 1 : text[printed.Start] != text[found[0].Start] || printed.Start != printed.First)) break;
            // "Annex A – Lamps; Annex B – Glass; and Annex C" is a sentence that names them.
            var before = printed.Start - 1;
            while (before >= 0 && char.IsWhiteSpace(text[before])) before--;
            if (count > 0 && before >= 0 && text[before] is (';' or ',')) break;
            var next = printed.End;
            while (next < text.Length && (char.IsWhiteSpace(text[next]) || text[next] is '.' or ':' or '-' or '–' or '—')) next++;
            var number = printed.Steps[0].Number;
            var value = ValueOf(number[(number.LastIndexOf('.') + 1)..], null);
            var isTitle = next < text.Length && (char.IsUpper(text[next]) || char.IsLetter(text[next]) && text.AsSpan(printed.End, next - printed.End).Contains(':'));
            if (!isTitle || count > 0 && value != last + 1) break;
            (count, last) = (count + 1, value);
        }
        return count >= FewestInRow ? count : 0;
    }

    /// <summary>"§ 5. The price", and the same in a table of contents, is the provision itself and no reference to it.</summary>
    private static bool IsOwnNumber(Block block, int index, PrintedReference printed, Provision? from, string text)
    {
        for (var unit = from; unit is not null; unit = unit.Parent)
            if (unit.FirstBlock == index && unit.Mark.Word is not null && printed.Start - unit.Start is >= 0 and <= 2 && (printed.Steps[0].Kinds & 1 << (int)unit.Kind) != 0) return true;
        var before = printed.Start;
        while (before > 0 && char.IsWhiteSpace(text[before - 1])) before--;
        // A title that got into the middle of a paragraph: "… in any period. Section 7.2 Right of First Refusal."
        if (before > 0 && printed.Start > 1 && !(before < printed.Start && text[before - 1] == '.' && printed.Steps[0].Rank is >= (int)ProvisionKind.Article and <= (int)ProvisionKind.Clause && printed.End < text.Length && text[printed.End] is ' ' or '.')) return false;
        var next = printed.End;
        while (next < text.Length && (char.IsWhiteSpace(text[next]) || text[next] is '.' or ':' or '-' or '–' or '—' or '[' or '(')) next++;
        if (printed.Steps.Length == 1 && printed.Whose == Whose.Unsaid && (next >= text.Length || char.IsUpper(text[next]))) return true;
        if (before > 0 && printed.Start > 1) return false;
        return block is Heading || printed.Whose == Whose.Unsaid && printed.Steps[0].Rank <= (int)ProvisionKind.Clause && text.Length < LongestTitle && text.TrimEnd() is var line && line[^1] is not ('.' or ';' or ':' or ',');
    }

    // ---- Where they lead

    private (ReferenceState, string, IReadOnlyList<Provision>, string?) Resolve(PrintedReference printed, Provision? from)
    {
        var steps = printed.Steps;
        if (printed.Whose == Whose.Other) return (ReferenceState.Elsewhere, Written(steps, printed.Upper), [], printed.Act);
        if (_tree.IsEmpty || printed.IsVague || _left <= 0) return (ReferenceState.Unclear, Written(steps, printed.Upper), [], null);
        var isRelative = steps[0].Rank > (int)ProvisionKind.Section && !(steps[0].Rank == (int)ProvisionKind.Clause && !steps[0].InBrackets) && !steps[0].Number.Contains('.');
        if (from is { IsQuoted: true } && printed.Whose != Whose.This)
        {
            // What is quoted speaks of the text that it is from; some of that is quoted too.
            var quoted = isRelative ? Climb(steps, from, out _) : [.. Find(steps).Where(u => u.Quote == from.Quote)];
            return quoted.Count == 1 && printed.Upper is null ? (ReferenceState.Found, quoted[0].Address, quoted, null) : (ReferenceState.Elsewhere, Written(steps, printed.Upper), [], Changed(from));
        }
        if (printed.Whose != Whose.This && from is not null && Changed(from) is { } act) return (ReferenceState.Elsewhere, Written(steps, printed.Upper), [], act);

        Provision? inside = null;
        var (found, isSure) = ((IReadOnlyList<Provision>)[], true);
        var goesOn = isRelative && from is { Parent: { } list } && printed.First - from.Start <= LongestMarker && _opening.ContainsKey(list);
        if (goesOn && _opening[from!.Parent!] is { } opened)
        {
            // "In a case named in ust. 1: 1) pkt 8 – …" is ust. 1 pkt 8.
            found = [opened];
            foreach (var step in steps) found = [.. found.SelectMany(u => Children(u, step))];
        }
        if (isRelative && from is not null && found.Count == 0) found = Climb(steps, from, out inside);
        if (found.Count == 0) (found, isSure) = Top(steps, from, isRelative, printed.NamesPaper);
        if (found.Count == 0 && _tree.Tongue == Tongue.English && steps[^1] is { InBrackets: false, Number: { Length: > 1 } number } lettered && char.IsAsciiDigit(number[0]) && char.IsAsciiLetter(number[^1]))
        {
            // "Section 8A" is paragraph A of Section 8, where no section has that number.
            steps = [.. steps[..^1], lettered with { Number = number[..^1] }, new(Bracket, number[^1..], BracketRank, "", true)];
            (found, isSure) = Top(steps, from, false, printed.NamesPaper);
            if (found.Count == 0) return (ReferenceState.Unclear, Written(printed.Steps, printed.Upper), [], null);
        }
        if (found.Count == 0 && !isRelative && steps.Length > 1 && steps[^1] is { Rank: (int)ProvisionKind.Point or (int)ProvisionKind.Paragraph, InBrackets: false })
        {
            // Many a contract calls the paragraphs of its sections points: "§ 12 pkt 2", where § 12 has paragraphs and no points.
            PrintedStep[] other = [.. steps[..^1], steps[^1] with { Kinds = 1 << (int)ProvisionKind.Point | 1 << (int)ProvisionKind.Paragraph }];
            if (Top(steps[..^1], from, false, printed.NamesPaper) is { Found: [var whole], IsSure: true } && !whole.Inside.Exists(u => (steps[^1].Kinds & 1 << (int)u.Kind) != 0))
            {
                (found, isSure) = Top(other, from, false, printed.NamesPaper);
                if (found.Count == 0) steps = other;
            }
        }
        if (found.Count == 1 && isSure)
        {
            // Point 1 that says "the condition of point 1", without "this", means something else: in the contract where we saw it, ust. 1. English papers do speak so of the clause they are in.
            if (_tree.Tongue != Tongue.English && isRelative && !printed.IsSelf && printed.Whose == Whose.Unsaid && printed.Upper is null && found[0] == from) return (ReferenceState.Unclear, found[0].Address, found, null);
            // "Section 1 (b) applies" may be Section 1(b), or Section 1 before an item (b) of the sentence.
            if (printed.Loose is { } loose && Children(found[0], loose) is [var part]) return (ReferenceState.Unclear, found[0].Address, [found[0], part], null);
            if (printed.Upper is null) return (ReferenceState.Found, found[0].Address, found, null);
            if (printed.UpperSteps is { } upper)
            {
                // "Sections 1(a) through 2(b)"
                var written = $"{found[0].Address}–{Written(upper, null)[(upper[0].Label.Length > 0 ? upper[0].Label.Length + 1 : 0)..]}";
                return Top(upper, from, false, printed.NamesPaper) is { Found: [var end], IsSure: true } && end.Kind == found[0].Kind && AnnexOf(end) == AnnexOf(found[0])
                    ? (ReferenceState.Found, written, Between(_tree.All, found[0], end), null) : (ReferenceState.Unclear, written, [found[0]], null);
            }
            var (range, isWhole) = Range(found[0], printed.Upper, steps[^1]);
            return (isWhole ? ReferenceState.Found : ReferenceState.Unclear, $"{found[0].Address}–{printed.Upper}", range, null);
        }
        var context = isRelative && inside is not null ? inside.Address : null;
        var address = context is null ? Written(steps, printed.Upper) : steps[0].InBrackets && _tree.Tongue == Tongue.English ? context + Written(steps, printed.Upper) : $"{context} {Written(steps, printed.Upper)}";
        if (found.Count > 0) return (ReferenceState.Unclear, address, [.. found.Take(MostTold)], null);
        if (isRelative && from is not null && printed.Upper is null && Near(steps, from) is { Count: > 0 } near) return (ReferenceState.Unclear, address, near, null);
        if (steps[0].Rank < (int)ProvisionKind.Article && !HasGroup(steps[0])) return (ReferenceState.Elsewhere, address, [], null);
        if (IsOfAnother(steps[0])) return (ReferenceState.Elsewhere, address, [], null);
        return (!printed.IsSelf && !printed.IsChanged && !goesOn && IsMissing(steps, isRelative ? inside : null, isRelative, from, printed.Whose) ? ReferenceState.Missing : ReferenceState.Unclear, address, [], null);
    }

    /// <summary>Whether a contract made of sections is asked for an article, or an act made of articles for a section. English contracts say both of the same thing.</summary>
    private bool IsOfAnother(PrintedStep step)
    {
        if (_tree.Tongue == Tongue.English || step.Rank is not ((int)ProvisionKind.Article or (int)ProvisionKind.Section)) return false;
        return _isOfAnother.TryGetValue(step.Rank, out var known) ? known : _isOfAnother[step.Rank] = IsOfAnother(step.Rank);
    }

    private bool IsOfAnother(int rank)
    {
        var others = 0;
        foreach (var unit in _tree.All)
            if (unit is { IsQuoted: false, Kind: ProvisionKind.Article or ProvisionKind.Section, Mark.Word: not null })
                if ((int)unit.Kind == rank) return false; else others++;
        return others >= FewestInRow;
    }

    /// <summary>Whether there is an annex here, or a chapter, when one is asked for.</summary>
    private bool HasGroup(PrintedStep step)
    {
        if (_hasGroup.TryGetValue(step.Kinds, out var known)) return known;
        return _hasGroup[step.Kinds] = _tree.All.Any(u => (step.Kinds & 1 << (int)u.Kind) != 0 && u is { IsQuoted: false, IsWholeDocument: false });
    }

    private bool Worked(long work) => (_left -= work) >= 0;

    private List<Provision> Children(Provision unit, PrintedStep step)
    {
        if (!Worked(unit.Inside.Count + 1)) return [];
        var asked = Citation.StepOf(step.Kinds, step.Number, step.InBrackets);
        return [.. unit.Inside.Where(u => u.Quote == unit.Quote && Citation.Agrees(u, asked))];
    }

    /// <summary>"ust. 2" in art. 5 ust. 1 pkt 3 is looked for in the point, in the paragraph, and then in the article.</summary>
    private IReadOnlyList<Provision> Climb(PrintedStep[] steps, Provision from, out Provision? inside)
    {
        inside = null;
        for (var unit = from; unit is not null && unit.Quote == from.Quote; unit = unit.Parent)
        {
            if (unit.Kind is < ProvisionKind.Article and not ProvisionKind.Annex) continue;
            var found = Children(unit, steps[0]);
            // Where the number is not here, it is missing in what has others of its kind.
            if (found.Count == 0)
            {
                if (inside is null && Worked(unit.Inside.Count) && unit.Inside.Exists(u => u.Quote == unit.Quote && IsSameKind(u, steps[0]))) inside = unit;
                continue;
            }
            inside ??= unit;
            for (var i = 1; i < steps.Length && found.Count > 0; i++) found = [.. found.SelectMany(u => Children(u, steps[i]))];
            return found;
        }
        return [];
    }

    /// <summary>What "pkt 2" may mean in ust. 2, which has no points, where ust. 1 beside it has: all with this number in the same section.</summary>
    private List<Provision> Near(PrintedStep[] steps, Provision from)
    {
        var main = from;
        while (main is { Parent: { Kind: >= ProvisionKind.Article } parent } && !main.Mark.IsMain) main = parent;
        return [.. Find(steps).Where(u => !u.IsQuoted && u.FirstBlock >= main.FirstBlock && u.LastBlock <= main.LastBlock && u != main).Take(MostTold)];
    }

    /// <summary>Whether a provision is written the way the number of a step is: (b) among (a) and (c), and not among 1 and 2.</summary>
    private static bool IsSameKind(Provision unit, PrintedStep step)
    {
        if ((step.Kinds & 1 << (int)unit.Kind) == 0) return false;
        return char.IsAsciiDigit(step.Number[0]) ? unit.Mark.Digits is Digits.Number or Digits.Dotted
            : char.IsUpper(step.Number[0]) ? unit.Mark.Digits is Digits.UpperLetter or Digits.UpperRoman : unit.Mark.Digits is Digits.Letter or Digits.Double or Digits.Roman;
    }

    private IReadOnlyList<Provision> Find(ReadOnlySpan<PrintedStep> steps)
    {
        var key = string.Join('|', steps.ToArray().Select(s => $"{s.Kinds}{(s.InBrackets ? '(' : ' ')}{s.Number}"));
        if (_known.TryGetValue(key, out var known)) return known;
        var asked = new List<Citation.Step>(steps.Length);
        foreach (var step in steps) asked.Add(Citation.StepOf(step.Kinds, step.Number, step.InBrackets));
        var many = _tree.ByNumber.TryGetValue(asked[^1].Number, out var same) ? same.Count : 0;
        if (asked[^1].Worth is { } worth && worth != asked[^1].Number && _tree.ByNumber.TryGetValue(worth, out same)) many += same.Count;
        return _known[key] = Worked(8 + 4L * (many + _tree.Ranges.Length)) ? Citation.Find(_tree, asked) : [];
    }

    /// <summary>Finds by the whole address, first in the annex that the reference stands in and then in the document itself.</summary>
    /// <param name="steps">The address.</param>
    /// <param name="from">The provision that the reference stands in.</param>
    /// <param name="isRelative">Whether the address starts with something that may lie in many places, such as "ust. 2".</param>
    /// <param name="namesPaper">Whether the text says "of the Agreement", which in an annex is the paper that it is an annex of.</param>
    private (IReadOnlyList<Provision> Found, bool IsSure) Top(PrintedStep[] steps, Provision? from, bool isRelative, bool namesPaper = false)
    {
        if (isRelative && from is not null) steps = [.. steps.Select((s, i) => i > 0 ? s : s with { Kinds = s.Kinds & 1 << (int)ProvisionKind.Clause })];
        if (steps[0].Kinds == 0) return ([], false);
        // A long contract names its most important section thousands of times.
        var (all, annex) = (Find(steps), AnnexOf(from));
        if (_nearest.TryGetValue((all, annex, namesPaper), out var known)) return known;
        if (!Worked(all.Count)) return ([], false);
        return _nearest[(all, annex, namesPaper)] = Nearest([.. all.Where(u => !u.IsQuoted)], steps[0], annex, namesPaper);
    }

    private (IReadOnlyList<Provision> Found, bool IsSure) Nearest(List<Provision> all, PrintedStep first, Provision? annex, bool namesPaper)
    {
        if (all.Count == 0 || first.Rank == (int)ProvisionKind.Annex) return (all, true);
        List<Provision> main = [.. all.Where(u => AnnexOf(u) is null)];
        if (namesPaper && annex is not null && main.Count > 0 && !IsPaper(annex)) return (main, true);
        List<Provision> near = [.. all.Where(u => AnnexOf(u) == annex)];
        if (near.Count > 0) return (near, true);
        // An annex with sections of its own speaks of those.
        if (main.Count > 0) return (main, annex is null || !annex.Inside.Exists(u => u.Mark.IsMain));
        return (all, false);
    }

    /// <summary>Whether an annex is a contract of its own, "Exhibit B – Form of License Agreement", so that "this Agreement" in it is that one. "Załącznik nr 1 do umowy" is not.</summary>
    private bool IsPaper(Provision annex)
    {
        if (!_isPaper.TryGetValue(annex, out var known)) _isPaper[annex] = known = IsPaper(_document, _tree.Tongue, annex);
        return known;
    }

    internal static bool IsPaper(Document document, Tongue tongue, Provision annex)
    {
        var last = annex.Children is [var child, ..] ? child.FirstBlock - 1 : annex.LastBlock;
        for (var i = annex.FirstBlock; i <= last && i < annex.FirstBlock + 3; i++)
        {
            if (document.Blocks[i] is not TextBlock { Text: var text } || i > annex.FirstBlock && text.Length > LongestTitle) break;
            var (at, one, two) = (i == annex.FirstBlock ? Math.Min(annex.Start, text.Length) : 0, "", "");
            for (var end = Math.Min(text.Length, at + LongestTitle); at < end;)
            {
                if (!char.IsLetter(text[at])) { at++; continue; }
                var start = at;
                while (at < text.Length && char.IsLetter(text[at])) at++;
                var word = text[start..at];
                if ((char.IsUpper(word[0]) || tongue == Tongue.Polish) && PaperOf(word, tongue) == Paper.Contract && !IsTo(one) && !IsTo(two)) return true;
                (one, two) = (two, word.ToLowerInvariant());
            }
        }
        return false;

        static bool IsTo(string word) => word is "do" or "to" or "zu" or "zum" or "zur";
    }

    internal static Provision? AnnexOf(Provision? unit)
    {
        for (; unit is not null; unit = unit.Parent)
            if (unit is { Kind: ProvisionKind.Annex, IsWholeDocument: false } and not { Number: "", AnnouncesAct: true }) return unit;
        return null;
    }

    /// <summary>"pkt 1–3": the first one, and all up to the last.</summary>
    private (IReadOnlyList<Provision> Range, bool IsWhole) Range(Provision first, string upper, PrintedStep step)
    {
        var siblings = first.Parent?.Inside ?? _tree.Roots;
        if (!Worked(siblings.Count)) return ([first], false);
        var last = Citation.StepOf(step.Kinds, upper, step.InBrackets);
        var range = new List<Provision>();
        foreach (var unit in siblings.SkipWhile(u => u != first).Where(u => u.Quote == first.Quote))
        {
            range.Add(unit);
            if (Citation.Agrees(unit, last)) return (range, true);
        }
        // "art. 41–43" that was repealed is one. And articles of two chapters are no siblings.
        if (first.Mark.Upper is not null && Citation.Agrees(first, last)) return ([first], true);
        return first.Mark.IsMain && Top([step with { Number = upper }], first, false) is { Found: [var end], IsSure: true } && AnnexOf(end) == AnnexOf(first) ? (Between(_tree.All, first, end), true) : ([first], false);
    }

    private List<Provision> Between(IReadOnlyList<Provision> all, Provision first, Provision last)
    {
        var range = new List<Provision>();
        if (!Worked(all.Count)) return [first, last];
        foreach (var unit in all.SkipWhile(u => u != first))
        {
            if (unit.Kind == first.Kind && unit.Quote == first.Quote) range.Add(unit);
            if (unit == last) return range;
        }
        return [first, last];
    }

    // ---- What is not here

    /// <summary>
    /// Whether the document should have the provision and has not: the numbers of its kind go on from 1 without a gap and end before it, and no paragraph starts with the number. All else may be a mistake of
    /// the reading, or the reference is to another act that it does not name.
    /// </summary>
    private bool IsMissing(PrintedStep[] steps, Provision? inside, bool isRelative, Provision? from, Whose whose)
    {
        // What changes other acts speaks of their provisions.
        if (_own == Paper.Amendment || _isAmending) return false;
        if (isRelative)
        {
            for (var i = 0; inside is not null; i++)
            {
                var found = Children(inside, steps[i]);
                if (found.Count == 0) return i == steps.Length - 1 && IsMissingIn(inside, steps[i], whose);
                inside = found.Count == 1 && i < steps.Length - 1 ? found[0] : null;
            }
            return false;
        }
        for (var count = steps.Length - 1; count > 0; count--)
        {
            var (found, isSure) = Top(steps[..count], from, false);
            if (found.Count == 0) continue;
            return found.Count == 1 && isSure && count == steps.Length - 1 && IsMissingIn(found[0], steps[count], whose);
        }
        return steps[0].Rank is >= (int)ProvisionKind.Article and <= (int)ProvisionKind.Clause && AnnexOf(from) is null && IsMissingOnTop(steps[0], whose);
    }

    private bool IsMissingIn(Provision parent, PrintedStep step, Whose whose)
    {
        if (!Worked(parent.Inside.Count + 1) || IsLeftOut(parent)) return false;
        List<Provision> siblings = [.. parent.Inside.Where(u => u.Quote == parent.Quote)];
        // "tiret 2" counts the dots of a list, and dots have no number that could be missing.
        if (step.Rank == (int)ProvisionKind.Indent && siblings.Count == 0) return false;
        // English contracts speak of acts that they do not name: "as it is defined for purposes of Section 15(b)".
        if (siblings.Count == 0) return (_tree.Tongue != Tongue.English || whose == Whose.This) && ValueOf(step.Number, null) >= 2 && !Says(parent, step.Number);
        if (!siblings.TrueForAll(u => IsSameKind(u, step) && u.Mark.Digits == siblings[0].Mark.Digits && u.Mark.Upper is null)) return false;
        return IsBeyond(siblings, step.Number) && !Says(parent, step.Number);
    }

    /// <summary>"Art. 470. (pominięty)", "§ 12 (weggefallen)", "Section 4.2 [Reserved]": what it had is not told here.</summary>
    private bool IsLeftOut(Provision unit)
    {
        if (_document.Blocks[unit.FirstBlock] is not TextBlock { Text: var text }) return false;
        var opening = text.AsSpan(Math.Min(unit.Start, text.Length));
        if (opening.Length > LongestTitle) opening = opening[..LongestTitle];
        foreach (var words in (ReadOnlySpan<string>)["(pominię", "(uchylon", "(utracił", "(zawiera", "(weggefallen", "(aufgehoben", "reserved]", "(reserved", "intentionally omitted", "intentionally left", "[***", "[* * *", "[ * ]", "[…", "[•"])
            if (opening.Contains(words, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Whether the numbers go 1, 2, 3 … and this one is not among them.</summary>
    private static bool IsBeyond(List<Provision> units, string number)
    {
        var last = 0;
        foreach (var unit in units)
        {
            var main = unit.Mark.Order.Main;
            if (main != last && main != last + 1) return false;
            last = main;
        }
        var value = ValueOf(number, units[0].Mark.Digits);
        return value > last || value > 0 && char.IsAsciiDigit(number[0]) && char.IsLetter(number[^1]);
    }

    private static int ValueOf(string number, Digits? digits)
    {
        if (char.IsAsciiDigit(number[0]))
        {
            var end = number.AsSpan().IndexOfAnyExceptInRange('0', '9') is >= 0 and var at ? at : number.Length;
            return end <= 6 && !number.Contains('.') ? int.Parse(number.AsSpan(0, end), NumberStyles.None, CultureInfo.InvariantCulture) : 0;
        }
        if (digits is Digits.Roman or Digits.UpperRoman) return MarkReader.Roman(number);
        return number.Length == 1 && char.IsAsciiLetter(number[0]) ? char.ToLowerInvariant(number[0]) - 'a' + 1 : 0;
    }

    private bool IsMissingOnTop(PrintedStep step, Whose whose)
    {
        if (!Worked(_tree.Count)) return false;
        var (number, dot) = (step.Number, step.Number.LastIndexOf('.'));
        if (dot > 0)
        {
            // 5.7 is missing when there are 5.1 to 5.6, and 14.2 when there is no 14.
            var before = number[..dot];
            List<Provision> beside = [.. _tree.All.Where(u => !u.IsQuoted && AnnexOf(u) is null && u.Mark.Digits == Digits.Dotted && u.Mark.Order.Before == before)];
            if (beside.Count > 0) return !Starts.Contains(number) && IsBeyond(beside, number[(dot + 1)..]);
            return Find([step with { Number = before }]).Count == 0 && IsMissingOnTop(step with { Number = before }, whose) && !Starts.Contains(number);
        }
        // Sections of articles may start anew in each.
        var kinds = step.Kinds & (1 << (int)ProvisionKind.Article | 1 << (int)ProvisionKind.Section | 1 << (int)ProvisionKind.Clause);
        if (kinds == 1 << (int)ProvisionKind.Article && !_tree.HasArticles) return false;
        if (!_tops.TryGetValue(kinds, out var tops))
            _tops[kinds] = tops = [.. _tree.All.Where(u => !u.IsQuoted && u.Mark.Digits is Digits.Number or Digits.UpperRoman && (kinds & 1 << (int)u.Kind) != 0 && u.Parent is null or { Kind: < ProvisionKind.Article } && AnnexOf(u) is null)];
        if (tops.Count < FewestInRow || tops.Exists(u => u.Kind != tops[0].Kind || u.Mark.Upper is not null) || (tops.TrueForAll(u => u.Mark.Word is not null) ? NamedStarts : Starts).Contains(number)) return false;
        var value = ValueOf(number, tops[0].Mark.Digits);
        return IsBeyond(tops, number) && (whose == Whose.This || value <= 2 * tops.Count + 5);
    }

    /// <summary>
    /// Whether the text of a provision has the number as if a part started there, which was not read as one. The starts of paragraphs behind it count too, up to the provision that comes next: where the reading
    /// went wrong, the further parts may lie beside the one they belong to.
    /// </summary>
    private bool Says(Provision unit, string number)
    {
        var main = unit;
        while (main is { Parent: { Kind: >= ProvisionKind.Article } parent } && !main.Mark.IsMain) main = parent;
        var end = main.LastBlock;
        foreach (var other in main.Inside)
            if (!Worked(1)) return true;
            else if (other.FirstBlock > unit.LastBlock && other.Kind == unit.Kind && other.Mark.Digits == unit.Mark.Digits && other.Mark.Order.Main == unit.Mark.Order.Main + 1) { end = Math.Min(end, other.FirstBlock - 1); break; }
        for (var i = unit.FirstBlock; i <= end; i++)
        {
            if (!Worked(1)) return true;
            var isInside = i <= unit.LastBlock;
            if (_document.Blocks[i] is Table && isInside) return true;
            if (_document.Blocks[i] is not TextBlock { Text: var text } block) continue;
            if (block is ListItem { Marker: { } marker } && marker.AsSpan().Trim("(). ").Equals(number, StringComparison.OrdinalIgnoreCase)) return true;
            if (!isInside) { if (StartsWith(text, number)) return true; continue; }
            if (!Worked(text.Length / 4 + 1)) return true;
            for (var at = text.IndexOf(number, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(number, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                var next = at + number.Length;
                if (at > 0 && char.IsLetterOrDigit(text[at - 1]) || next >= text.Length || text[next] is not (')' or '.') || next + 1 < text.Length && char.IsLetterOrDigit(text[next + 1])) continue;
                // Not in "ust. 3." or "Section 5(c)", which are references.
                var before = at;
                while (before > 0 && text[before - 1] is ' ' or '(' or '\u00A0') before--;
                if (before == at && at > 0 || before == at - 1 && text[before] == '(' && before > 0 && text[before - 1] != ' ' || IsUnitWord(text, before)) continue;
                return true;
            }
        }
        return false;

        static bool StartsWith(string text, string number)
        {
            var at = 0;
            while (at < text.Length && at < 3 && text[at] is '(' or ' ') at++;
            return string.Compare(text, at, number, 0, number.Length, StringComparison.OrdinalIgnoreCase) == 0 && at + number.Length < text.Length && text[at + number.Length] is ')' or '.';
        }

        static bool IsUnitWord(string text, int end)
        {
            while (end > 0 && text[end - 1] is ' ' or '.') end--;
            var from = end;
            while (from > 0 && end - from < 14 && char.IsLetter(text[from - 1])) from--;
            return text[from..end].ToLowerInvariant() is "art" or "ust" or "lit" or "pkt" or "abs" or "nr" or "ziff" or "ziffer" or "satz" or "section" or "sections" or "clause" or "clauses" or "paragraph" or "paragraphs" or "subsection" or "article" or "articles" or "item" or "items" or "punkt" or "punkcie" or "buchst" or "buchstabe"
                || end > 0 && text[end - 1] == '§';
        }
    }

    private HashSet<string> StartsOfBlocks(bool isNamed)
    {
        var starts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in _document.Blocks)
        {
            if (block is not TextBlock { Role: BlockRole.Body } text) continue;
            if (block is ListItem { Marker: { Length: < 24 } marker }) Add(marker);
            Add(text.Text);
        }
        return starts;

        void Add(string text)
        {
            var at = 0;
            while (at < text.Length && at < 24 && !char.IsAsciiDigit(text[at])) at++;
            var from = at;
            while (at < text.Length && at - from < 16 && (char.IsAsciiDigit(text[at]) || char.IsAsciiLetterLower(text[at]) || text[at] == '.' && at + 1 < text.Length && char.IsAsciiDigit(text[at + 1]))) at++;
            if (isNamed && !ReferenceReader.IsUnitWord(text.AsSpan(0, from).Trim(" .\t\u00A0"), _tree.Tongue)) return;
            if (at > from) starts.Add(text[from..at]);
            // "§ 4.1. Wynagrodzenie …" is § 4 as much as § 4.1.
            if (text.AsSpan(from, at - from).IndexOf('.') is > 0 and var dot) starts.Add(text[from..(from + dot)]);
            if (isNamed) return;
            // "… of the Company 4.4 Non-Circumvention. …": two clauses that were read as one paragraph.
            for (at = text.IndexOf(' '); at >= 0 && at + 5 < text.Length; at = text.IndexOf(' ', at + 1))
            {
                var (start, end) = (at + 1, at + 1);
                if (!char.IsAsciiDigit(text[start])) continue;
                while (end < text.Length && end - start < 12 && (char.IsAsciiDigit(text[end]) || text[end] == '.' && end + 1 < text.Length && char.IsAsciiDigit(text[end + 1]))) end++;
                if (!text.AsSpan(start, end - start).Contains('.')) continue;
                var (next, before) = (end < text.Length && text[end] == '.' ? end + 1 : end, at);
                while (before > 0 && at - before < 16 && char.IsLetter(text[before - 1])) before--;
                if (next + 1 < text.Length && text[next] == ' ' && char.IsUpper(text[next + 1]) && !ReferenceReader.IsUnitWord(text.AsSpan(before, at - before), _tree.Tongue) && !ReferenceWords.Links.ContainsKey(text[before..at])) starts.Add(text[start..end]);
            }
        }
    }

    // ---- The document itself

    /// <summary>What the document calls itself, by its first lines: "UMOWA NR 5", "DISTRIBUTION AGREEMENT", "Satzung".</summary>
    private Paper OwnPaper()
    {
        var (seen, own) = (0, Paper.None);
        foreach (var block in _document.Blocks)
        {
            if (block is not TextBlock { Role: BlockRole.Body, Text: { Length: > 0 } text }) continue;
            if (++seen > OpeningBlocks) break;
            if (text.Length > LongestTitle && own != Paper.None) break;
            if (own is Paper.Act or Paper.Ordinance or Paper.Resolution && (text.StartsWith("o zmianie ", StringComparison.Ordinal) || text.StartsWith("zmieniając", StringComparison.Ordinal) || text.Contains(" o zmianie ustawy", StringComparison.Ordinal) || text.StartsWith("zur Änderung", StringComparison.Ordinal))) _isAmending = true;
            var (isFirst, since) = (true, 9); // how many words ago it was that a title said "UMOWA"
            for (var at = 0; at < text.Length && at < LongestTitle;)
            {
                if (!char.IsLetter(text[at])) { at++; continue; }
                var from = at;
                while (at < text.Length && char.IsLetter(text[at])) at++;
                var word = text.AsSpan(from, at - from);
                var isLoud = char.IsUpper(word[0]) && !word.ContainsAnyInRange('a', 'z');
                var paper = isLoud || (isFirst || block is Heading || _tree.Tongue == Tongue.English && text.Length < 60) && char.IsUpper(word[0]) ? PaperOf(word, _tree.Tongue) : Paper.None;
                isFirst = false;
                // "PROJEKTOWANE POSTANOWIENIA UMOWY" is a contract, and no "POSTANOWIENIE" of a court.
                if (paper == Paper.Decision && word.StartsWith("postanowieni", StringComparison.OrdinalIgnoreCase) && !word.EndsWith("e", StringComparison.OrdinalIgnoreCase)) continue;
                if (paper == Paper.Amendment) return paper;
                if (paper == Paper.Contract) since = 0; else since++;
                if (since is > 0 and < 5 && KindOfContract(word) is { } kind) _title.Add(kind);
                if (paper is Paper.None or Paper.Other) continue;
                if (own == Paper.None) own = paper;
                if (_title.Count == 0 || isLoud) _title.Add(CompoundOf(word.ToString()) ?? word.ToString());
            }
        }
        return own;
    }

    /// <summary>"W ustawie z dnia … wprowadza się następujące zmiany": all that stands in such a provision speaks of that act. Null for others.</summary>
    private string? Changed(Provision unit)
    {
        if (_changed.TryGetValue(unit, out var known)) return known;
        // The tree is not deep.
        var act = unit.Parent is { } parent ? Changed(parent) : null;
        if (act is null && !unit.IsQuoted && _tree.Tongue != Tongue.English && _document.Blocks[unit.FirstBlock] is TextBlock { Text: var text })
        {
            var opening = text.AsSpan(Math.Min(unit.Start, text.Length));
            if (opening.Length > LongestOpening) opening = opening[..LongestOpening];
            act = ChangedBy(opening.ToString());
        }
        return _changed[unit] = act;
    }

    private string? ChangedBy(string text)
    {
        var isPolish = _tree.Tongue == Tongue.Polish;
        var verb = isPolish ? text.IndexOf("wprowadza się", StringComparison.Ordinal) : text.IndexOf("wird wie folgt geändert", StringComparison.Ordinal);
        if (verb < 0) verb = isPolish ? text.IndexOf("otrzymuje brzmienie", StringComparison.Ordinal) : text.IndexOf("werden wie folgt geändert", StringComparison.Ordinal);
        if (verb < 0) return null;
        for (var at = 0; at < verb;)
        {
            if (!char.IsLetter(text[at])) { at++; continue; }
            var from = at;
            while (at < verb && char.IsLetter(text[at])) at++;
            if (PaperOf(text.AsSpan(from, at - from), _tree.Tongue) is not (Paper.None or Paper.Decision)) return new ReferenceReader(_tree.Tongue, Paper.None, false, _title).NameAt(text, from);
            // "W ustawie", "1) w rozporządzeniu", "Das Gesetz über": nothing else may come before the name.
            if (at - from > 3) return null;
        }
        return null;
    }

    // ---- Addresses

    private string Written(PrintedStep[] steps, string? upper)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            if (step.InBrackets) text.Append(CultureInfo.InvariantCulture, $"({step.Number})");
            else text.Append(text.Length == 0 ? "" : _tree.Tongue == Tongue.English ? ", " : " ").Append(step.Label).Append(step.Label.Length == 0 ? "" : " ").Append(step.Number);
        }
        return (upper is null ? text : text.Append('–').Append(upper)).ToString();
    }
}
