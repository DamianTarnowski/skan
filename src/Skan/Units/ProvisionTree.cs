using System.Runtime.CompilerServices;
using Skan.Output;
using Skan.Quotes;
using Skan.Units;

namespace Skan;

public sealed partial class ProvisionTree
{
    private static readonly ConditionalWeakTable<Document, ProvisionTree> Known = [];

    /// <summary>The tree of a document, made at the first question and kept as long as the document is.</summary>
    internal static ProvisionTree Of(Document document) => Known.GetValue(document, d => new(d));

    private readonly List<Provision> _roots = [];
    private readonly Provision[] _all = [];

    // Shared by all questions about places, so that a text made to be slow is slow only once.
    private readonly AreaFinder _finder;
    private readonly Lock _finding = new();

    /// <summary>For looking up: the provisions by their numbers.</summary>
    internal Dictionary<string, List<Provision>> ByNumber
    {
        get
        {
            if (field is { } known) return known;
            var units = new Dictionary<string, List<Provision>>(StringComparer.Ordinal);
            foreach (var unit in _all)
                if (Citation.KeyOf(unit) is var key && units.TryGetValue(key, out var same)) same.Add(unit); else units[key] = [unit];
            return field = units;
        }
    }

    /// <summary>Those that stand for more than one number, "art. 41–43".</summary>
    internal Provision[] Ranges => field ??= [.. _all.Where(u => u.Mark.Upper is not null)];

    /// <summary>Whether something in the document starts as an article, also when it did not get into the tree.</summary>
    internal bool HasArticles { get; }

    internal Document Document { get; }
    internal Tongue Tongue { get; }

    private ProvisionTree(Document document)
    {
        (Document, _finder) = (document, new(document));
        (Tongue, var isContract) = UnitWords.Look(document.Blocks);
        foreach (var byNumbers in (ReadOnlySpan<bool>)[false, true])
        {
            var leads = Leads();
            if (byNumbers && !MayBeByNumbers(leads, isContract)) break;
            var builder = new UnitBuilder(this, leads, Tongue, byNumbers);
            var roots = builder.Build();
            if (byNumbers ? !(isContract && AreClauses(roots) || IsByNumbers(roots, leads)) : builder.Mains < 2 || builder.InOrder == 0 || AreOnlyNames(roots)) continue;
            _roots = roots;
            HasArticles = leads.Exists(l => l.Marks is [{ Word: ProvisionKind.Article, Quoted: false }, ..]);
            _all = [.. InOrder(roots)];
            if (roots[0].Kind == ProvisionKind.Annex && IsOnTop(roots[0]) && Holds(roots[0]) && !roots.Skip(1).Any(Holds)) roots[0].IsWholeDocument = true;
            break;
        }
    }

    private List<Lead> Leads()
    {
        var reader = new MarkReader(Tongue);
        var leads = new List<Lead>();
        for (var i = 0; i < Document.Blocks.Count; i++)
        {
            var block = Document.Blocks[i];
            if (block.Role == BlockRole.Body && block is not TextBlock { Text.Length: 0 }) reader.Read(leads, i, block);
            // "Annex 2" printed at the top of its first page looks like the header of the pages, and often it is that too.
            else if (block is TextBlock { Role: BlockRole.PageHeader, Text.Length: < 40 })
            {
                var before = leads.Count;
                reader.Read(leads, i, block);
                if (leads.Count == before + 1 && leads[^1].Marks is [{ Word: ProvisionKind.Annex, Number.Length: > 0 }]) leads[^1].IsHeader = true;
                else leads.RemoveRange(before, leads.Count - before);
            }
        }
        return leads;
    }

    /// <summary>Whether nothing but a number of a case or the like stands before it.</summary>
    private bool IsOnTop(Provision annex)
    {
        var before = 0;
        for (var i = 0; i < annex.FirstBlock && before <= ShortestText; i++)
            if (Document.Blocks[i].Role == BlockRole.Body) before += Document.Blocks[i] is TextBlock { Text.Length: var length } ? length : Document.Blocks[i] is Table ? ShortestText + 1 : 0;
        return before <= ShortestText;
    }

    /// <summary>Whether it is a few articles, sections or clauses, or an annex that holds such.</summary>
    private static bool Holds(Provision root)
    {
        var found = 0;
        foreach (var unit in InOrder(root.Kind == ProvisionKind.Annex ? root.Inside : [root]))
            if (unit is { IsQuoted: false, Kind: ProvisionKind.Article or ProvisionKind.Section or ProvisionKind.Clause } && (root.Kind != ProvisionKind.Annex || ++found >= 3)) return true;
        return false;
    }

    private const int ShortestText = 120;

    /// <summary>Whether there is nothing in the articles and sections but their names, as in a list of what a book has.</summary>
    private static bool AreOnlyNames(List<Provision> roots) =>
        InOrder(roots).Where(u => u is { Kind: ProvisionKind.Article or ProvisionKind.Section or ProvisionKind.Clause, IsQuoted: false, Mark.Word: not null }).Count(u => u.Title is null || u.LastBlock > u.FirstBlock && u.Inside is not [{ Mark.Word: not null }, ..]) < 2;

    private static bool MayBeByNumbers(List<Lead> leads, bool isContract) => leads.Count(l => l.Marks is [{ Digits: Digits.Dotted }, ..] || isContract && l.Marks is [{ Digits: Digits.Number, Word: null }, ..]) >= 3;

    /// <summary>Whether the numbers of a contract are those of its clauses: a few at least, and nearly each of them right after the one before.</summary>
    private static bool AreClauses(IReadOnlyList<Provision> roots)
    {
        // A contract that was filed as a paper of another one has its clauses in that: "Exhibit A", and the contract after it.
        foreach (var annex in roots) if (annex.Kind == ProvisionKind.Annex && AreClauses(annex.Inside)) return true;
        var (all, inOrder) = (0, 0);
        Provision? last = null;
        foreach (var clause in roots)
        {
            if (clause.Kind != ProvisionKind.Clause) continue;
            all++;
            // 3.1 after 2.9 is in order too, where the titles have no numbers.
            if (clause.Mark.Order.IsFirst && (last is null || clause.Mark.Digits == Digits.Dotted) || last is not null && clause.Mark.Order.Follows(last.Mark.Order)) inOrder++;
            last = clause;
        }
        return all >= 3 && inOrder * 4 >= all * 3;
    }

    /// <summary>
    /// Whether numbers alone make a contract. A paper or a manual has numbers on its headings too, but the text under them has none; in a contract nearly every paragraph is numbered, and those
    /// are sentences.
    /// </summary>
    private static bool IsByNumbers(List<Provision> roots, List<Lead> leads)
    {
        if (roots.Count(r => r.Kind == ProvisionKind.Clause) < 2) return false;
        long numbered = 0, all = 0;
        var sentences = 0;
        var starts = InOrder(roots).Where(u => u.Kind >= ProvisionKind.Article).Select(u => u.FirstBlock).ToHashSet();
        foreach (var lead in leads)
        {
            if (!lead.IsText || lead.IsHeading || lead.IsContents) continue;
            all += lead.Length;
            if (!starts.Contains(lead.Block) || lead.Marks.Length == 0) continue;
            numbered += lead.Length;
            if (lead.Marks[0].Digits == Digits.Dotted && lead.Length >= 40 && (lead.EndsSentence || lead.EndsWithColon || lead.EndsWithComma)) sentences++;
        }
        return sentences >= 3 && numbered * 2 > all;
    }

    private static IEnumerable<Provision> InOrder(List<Provision> roots)
    {
        var stack = new Stack<Provision>();
        for (var i = roots.Count - 1; i >= 0; i--) stack.Push(roots[i]);
        while (stack.TryPop(out var unit))
        {
            yield return unit;
            for (var i = unit.Inside.Count - 1; i >= 0; i--) stack.Push(unit.Inside[i]);
        }
    }

    // ---- What stands at a place

    private Provision? Innermost(int block, int character)
    {
        if (block >= Document.Blocks.Count || Document.Blocks[block].Role != BlockRole.Body) return null;
        int low = 0, high = _all.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_all[middle].FirstBlock < block || _all[middle].FirstBlock == block && _all[middle].Start <= character) low = middle + 1; else high = middle;
        }
        for (var unit = low > 0 ? _all[low - 1] : null; unit is not null; unit = unit.Parent)
            if (block < unit.LastBlock || block == unit.LastBlock && (character < unit.End || Document.Blocks[block] is not TextBlock || character == 0 && unit.FirstBlock == block)) return unit;
        return null;
    }

    private Provision? Holding(QuoteMatch match)
    {
        Provision? common = null;
        foreach (var range in match.Ranges)
        {
            if (range.Block < 0 || range.Block >= Document.Blocks.Count) return null;
            // A quotation that goes on over a page may take in a footnote, which belongs to nothing.
            if (Document.Blocks[range.Block].Role != BlockRole.Body) continue;
            foreach (var place in (ReadOnlySpan<int>)[range.Start, range.Start + Math.Max(0, range.Length - 1)])
            {
                if (Innermost(range.Block, range.Cell is null ? Math.Max(0, place) : 0) is not { } unit) return null;
                common = common is null ? unit : Common(common, unit);
                if (common is null) return null;
            }
        }
        return common;
    }

    /// <summary>The smallest one that holds both.</summary>
    internal static Provision? Common(Provision a, Provision b)
    {
        for (Provision? one = a; one is not null; one = one.Parent)
            for (Provision? other = b; other is not null; other = other.Parent)
                if (one == other) return one;
        return null;
    }

    /// <summary>
    /// What a stretch of the document starts with: the largest article, paragraph or point that starts there and lies in it whole; when there is none, the smallest one the stretch starts in. What is
    /// quoted counts as the one that quotes it, and chapters do not count.
    /// </summary>
    internal Provision? FirstIn((int Block, int Character) from, (int Block, int Character) to)
    {
        if (Innermost(from.Block, from.Character) is not { } inner || Cited(inner) is not { } unit) return null;
        while (unit.Parent is { Kind: >= ProvisionKind.Article } parent && Within(parent, from, to)) unit = parent;
        // "Art. 7. 1. …" cut before its end: what starts here is art. 7 ust. 1.
        while (unit.FirstBlock == from.Block && unit.Start >= from.Character && !Within(unit, from, to) && unit.Inside is [{ IsQuoted: false } child, ..] && child.FirstBlock == from.Block) unit = child;
        return unit;
    }

    /// <summary>What a stretch of the document ends with, told in the same way.</summary>
    internal Provision? LastIn((int Block, int Character) from, (int Block, int Character) to)
    {
        if (Innermost(to.Block, Math.Max(0, to.Character - 1)) is not { } inner || Cited(inner) is not { } unit) return null;
        while (unit.Parent is { Kind: >= ProvisionKind.Article } parent && parent.LastBlock == unit.LastBlock && parent.End == unit.End && Within(parent, from, to)) unit = parent;
        return unit;
    }

    private static Provision? Cited(Provision unit)
    {
        var cited = unit;
        while (cited is { IsQuoted: true }) cited = cited.Parent;
        return cited is { Kind: >= ProvisionKind.Article or ProvisionKind.Annex } ? cited : null;
    }

    private static bool Within(Provision unit, (int Block, int Character) from, (int Block, int Character) to) =>
        (unit.FirstBlock > from.Block || unit.FirstBlock == from.Block && unit.Start >= from.Character) && (unit.LastBlock < to.Block || unit.LastBlock == to.Block && unit.End <= to.Character);

    // ---- Texts and places

    internal IEnumerable<Block> BlocksOf(Provision unit)
    {
        for (var i = unit.FirstBlock; i <= unit.LastBlock && i < Document.Blocks.Count; i++)
        {
            var block = Document.Blocks[i];
            if (block.Role != BlockRole.Body && i != unit.FirstBlock) continue;
            var (from, to) = Range(unit, i);
            if (block is not TextBlock text || from == 0 && to == text.Text.Length) yield return block;
            else if (to > from) yield return from == 0 ? text with { Text = text.Text[..to], Spans = Within(text.Spans, 0, to) } : new Paragraph(text.Text[from..to]) { Spans = Within(text.Spans, from, to), Page = block.Page };
        }
    }

    private (int From, int To) Range(Provision unit, int block)
    {
        var length = Document.Blocks[block] is TextBlock text ? text.Text.Length : 0;
        return (block == unit.FirstBlock ? Math.Min(unit.Start, length) : 0, block == unit.LastBlock ? Math.Min(unit.End, length) : length);
    }

    private static List<TextSpan> Within(IReadOnlyList<TextSpan> spans, int from, int to)
    {
        var within = new List<TextSpan>();
        foreach (var span in spans)
            if (Math.Max(span.Start, from) is var start && Math.Min(span.Start + span.Length, to) is var end && end > start) within.Add(span with { Start = start - from, Length = end - start });
        return within;
    }

    internal string TextOf(Provision unit) => MarkdownWriter.Plain([.. BlocksOf(unit)], new()).TrimEnd('\n', ' ');

    internal int? PageOf(Provision unit, bool last)
    {
        var block = Document.Blocks[last ? unit.LastBlock : unit.FirstBlock];
        if (block is Table { LastPage: { } end } && last) return end;
        if (block is TextBlock { Parts: { Count: > 0 } parts })
        {
            var at = last ? unit.End - 1 : unit.Start;
            var page = parts[0].Area.Page;
            foreach (var part in parts)
                if (part.Start <= at) page = part.Area.Page; else break;
            return page;
        }
        return block.Page;
    }

    internal IReadOnlyList<PageArea> AreasOf(Provision unit)
    {
        var areas = new List<PageArea>();
        for (var i = unit.FirstBlock; i <= unit.LastBlock; i++)
        {
            var block = Document.Blocks[i];
            if (block.Role != BlockRole.Body && i != unit.FirstBlock) continue;
            var (from, to) = Range(unit, i);
            if (block is TextBlock && to <= from) continue;
            if (block is Table table) Chunker.AreasOfCells(areas, table, 0, table.Cells.Count);
            else if (block is TextBlock text && (from > 0 || to < text.Text.Length))
            {
                var lines = new List<PageArea>();
                lock (_finding) _finder.Find(lines, i, null, text.Text, from, to);
                Chunker.Join(areas, lines);
            }
            else if (block is TextBlock { Parts: { Count: > 0 } parts }) foreach (var part in parts) areas.Add(part.Area);
            else if (block is { Page: { } page, Bounds: { } bounds }) areas.Add(new(page, bounds));
        }
        return areas;
    }
}
