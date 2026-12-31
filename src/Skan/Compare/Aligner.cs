namespace Skan.Compare;

/// <summary>
/// Says which words of the newer document stand in place of which of the older one. Long stretches that are the same come first (<see cref="CommonRuns"/>). Between them paragraphs and
/// rows of tables are matched by the words they share, and the matched ones are compared word by word (<see cref="WordDiff"/>). The rest was added or removed.
/// </summary>
internal sealed class Aligner(WordList older, WordList newer, Effort effort)
{
    private const int MostPlacesOfWord = 16, FewParts = 50, MostSlide = 200, ShortText = 16, Phrase = 48, LongText = 400, MostAtSplit = 6, StepsToKeep = 8;

    private readonly ListedWord[] _a = older.Words, _b = newer.Words;
    private readonly WordNames _names = older.Names;
    private readonly WordDiff _words = new(older.Words, newer.Words, older.Names, effort);
    private readonly List<Edit> _edits = [];

    /// <summary>A paragraph or a row, or what a gap has of it, and the words that count in it, sorted.</summary>
    private sealed class Part(int from, int to)
    {
        public int From => from;
        public int To => to;
        public int[] Bag = [];
        public long Weight;
    }

    public List<Edit> Find()
    {
        var runs = Solid(new CommonRuns(_a, _b, effort).Find());
        foreach (var (a0, a1, b0, b1) in Slid(CommonRuns.Gaps(runs, 0, _a.Length, 0, _b.Length))) Match(a0, a1, b0, b1);
        return [.. Slid(_edits.Select(e => (e.A0, e.A1, e.B0, e.B1))).Select(e => new Edit(e.A0, e.A1, e.B0, e.B1)).Where(e => !e.IsEmpty)];
    }

    /// <summary>
    /// Takes away the pieces of runs that say little about the paragraphs they join: the "Art." with which two articles begin, or a phrase that two unrelated paragraphs share. The share is
    /// that of the shorter paragraph, so one that became two, or a part of another, stays joined.
    /// </summary>
    private List<Run> Solid(List<Run> runs)
    {
        var (allA, allB) = (WeightOfParts(older), WeightOfParts(newer));
        var pieces = new List<(Run Run, int A, int B)>();
        var shared = new Dictionary<(int, int), long>();
        foreach (var run in runs)
            for (var at = 0; at < run.Length;)
            {
                var (partA, partB, from, weight) = (older.Part(run.A + at), newer.Part(run.B + at), at, 0L);
                for (; at < run.Length && older.Part(run.A + at) == partA && newer.Part(run.B + at) == partB; at++)
                    if (!_a[run.A + at].IsLabel) weight += _names.Weight(_a[run.A + at].Id);
                effort.Pass(at - from);
                pieces.Add((new(run.A + from, run.B + from, at - from), partA, partB));
                shared[(partA, partB)] = shared.GetValueOrDefault((partA, partB)) + weight;
            }
        // One paragraph that became two: what it shares with the second goes on nearly where that with the first ended.
        var split = new HashSet<(int, int)>();
        for (var i = 1; i < pieces.Count; i++)
        {
            var (last, next) = (pieces[i - 1], pieces[i]);
            if (last.A == next.A == (last.B == next.B) || next.Run.A - last.Run.EndA > MostAtSplit || next.Run.B - last.Run.EndB > MostAtSplit) continue;
            split.Add((last.A, last.B));
            split.Add((next.A, next.B));
        }
        var kept = new List<Run>();
        foreach (var (run, partA, partB) in pieces)
        {
            var (weight, least) = (shared[(partA, partB)], Math.Min(allA[partA], allB[partB]));
            if (weight * 2 < least && (weight < Phrase || weight * 7 < least)) continue;
            // Articles that all begin with the same words: whether these two are the same one is seen better when all that are near are compared.
            if (weight * 5 < least * 4 && weight < LongText && !split.Contains((partA, partB))) continue;
            if (kept.Count > 0 && kept[^1] is var last && last.EndA == run.A && last.EndB == run.B) kept[^1] = last with { Length = last.Length + run.Length };
            else kept.Add(run);
        }
        return kept;
    }

    private long[] WeightOfParts(WordList list)
    {
        var weights = new long[list.Segments.Count > 0 ? list.Segments[^1].Part + 1 : 0];
        for (var i = 0; i < list.Words.Length; i++) if (!list.Words[i].IsLabel) weights[list.Part(i)] += _names.Weight(list.Words[i].Id);
        effort.Pass(list.Words.Length);
        return weights;
    }

    /// <summary>
    /// "Art. 5 … Art. 6 …" with one article put in between can be cut in several places that all give the same text. Of these the one is taken where a paragraph or at least a sentence begins.
    /// </summary>
    private List<(int A0, int A1, int B0, int B1)> Slid(IEnumerable<(int A0, int A1, int B0, int B1)> gaps)
    {
        var all = gaps.ToList();
        for (var i = 0; i < all.Count; i++)
        {
            var (a0, a1, b0, b1) = all[i];
            if (a0 == a1 == (b0 == b1)) continue;
            var (list, s, e) = a0 < a1 ? (older, a0, a1) : (newer, b0, b1);
            var words = list.Words;
            var room = i > 0 ? Math.Min(a0 - all[i - 1].A1, b0 - all[i - 1].B1) : Math.Min(a0, b0);
            var further = i + 1 < all.Count ? Math.Min(all[i + 1].A0 - a1, all[i + 1].B0 - b1) : Math.Min(_a.Length - a1, _b.Length - b1);
            var (best, breaks, score) = (0, 0, Boundary(list, s) + Boundary(list, e));
            // A place counts only when no more paragraphs and cells end in one of the documents and go on in the other: what was taken out of one cell must not become the next cell.
            var (other, at) = a0 < a1 ? (newer, b0) : (older, a0);
            var now = 0;
            for (var d = 1; d <= Math.Min(room, MostSlide) && words[s - d].Id == words[e - d].Id; d++)
            {
                now += Differ(list, e - d, other, at - d) - Differ(list, s - d - 1, other, at - d - 1);
                Try(-d);
            }
            now = 0;
            for (var d = 1; d <= Math.Min(further, MostSlide) && words[s + d - 1].Id == words[e + d - 1].Id; d++)
            {
                now += Differ(list, s + d - 2, other, at + d - 2) - Differ(list, e + d - 1, other, at + d - 1);
                Try(d);
            }
            all[i] = (a0 + best, a1 + best, b0 + best, b1 + best);

            void Try(int d)
            {
                if (Boundary(list, s + d) + Boundary(list, e + d) is var here && (now < breaks || now == breaks && here > score)) (best, breaks, score) = (d, now, here);
            }
        }
        return all;
    }

    /// <summary>1 when a paragraph or a cell ends after this word in only one of the documents.</summary>
    private static int Differ(WordList a, int x, WordList b, int y) =>
        x < 0 || y < 0 || x + 1 >= a.Words.Length || y + 1 >= b.Words.Length || a.Words[x].Segment != a.Words[x + 1].Segment == (b.Words[y].Segment != b.Words[y + 1].Segment) ? 0 : 1;

    private int Boundary(WordList list, int at)
    {
        if (at == 0 || at == list.Words.Length || list.Part(at) != list.Part(at - 1)) return 8;
        if (list.Words[at].Segment != list.Words[at - 1].Segment) return 6;
        return _names.Key(list.Words[at - 1].Id) switch { "." or ";" or ":" => 3, "," => 1, _ => 0 };
    }

    private void Match(int a0, int a1, int b0, int b1)
    {
        if (a0 == a1 && b0 == b1) return;
        // What goes on in the same paragraph as the text before the gap belongs together, however little it shares.
        var goesOn = a0 > 0 && b0 > 0 && a0 < a1 && b0 < b1 && older.Part(a0) == older.Part(a0 - 1) && newer.Part(b0) == newer.Part(b0 - 1);
        var leadsOn = a1 < _a.Length && b1 < _b.Length && a0 < a1 && b0 < b1 && older.Part(a1) == older.Part(a1 - 1) && newer.Part(b1) == newer.Part(b1 - 1);
        var (partsA, partsB) = (Parts(older, a0, a1), Parts(newer, b0, b1));
        int fromA = 0, fromB = 0, toA = partsA.Count, toB = partsB.Count;
        if (goesOn) { Pair(partsA[0], partsB[0]); (fromA, fromB) = (1, 1); }
        var pairsLast = leadsOn && toA > fromA && toB > fromB;
        if (pairsLast) { toA--; toB--; }
        foreach (var (i, j) in Chain(partsA, fromA, toA, partsB, fromB, toB))
        {
            Rest(partsA, fromA, i, partsB, fromB, j);
            Pair(partsA[i], partsB[j]);
            (fromA, fromB) = (i + 1, j + 1);
        }
        Rest(partsA, fromA, toA, partsB, fromB, toB);
        if (pairsLast) Pair(partsA[toA], partsB[toB]);
    }

    /// <summary>Parts between two matched ones that match nothing: replaced one by one when they are alike in number and short, and otherwise removed and added.</summary>
    private void Rest(List<Part> a, int a0, int a1, List<Part> b, int b0, int b1)
    {
        if (a1 - a0 == b1 - b0 && a.GetRange(a0, a1 - a0).TrueForAll(p => p.Weight <= ShortText) && b.GetRange(b0, b1 - b0).TrueForAll(p => p.Weight <= ShortText))
        {
            for (var i = 0; i < a1 - a0; i++) Pair(a[a0 + i], b[b0 + i]);
            return;
        }
        var place = b0 < b.Count ? b[b0].From : b.Count > 0 ? b[^1].To : _place;
        for (var i = a0; i < a1; i++) _edits.Add(new(a[i].From, a[i].To, place, place));
        var end = a1 > 0 ? a[a1 - 1].To : a.Count > 0 ? a[0].From : _placeA;
        for (var i = b0; i < b1; i++) _edits.Add(new(end, end, b[i].From, b[i].To));
    }

    private int _place, _placeA; // where a side of the gap is that has no words in it

    private List<Part> Parts(WordList list, int from, int to)
    {
        if (list == older) _placeA = from; else _place = from;
        var parts = new List<Part>();
        for (var i = from; i < to;)
        {
            var (start, part) = (i, list.Part(i));
            while (i < to && list.Part(i) == part) i++;
            parts.Add(new(start, i));
        }
        effort.Pass(to - from);
        foreach (var part in parts)
        {
            var bag = new List<int>();
            for (var i = part.From; i < part.To; i++)
                if (!list.Words[i].IsLabel && _names.Weight(list.Words[i].Id) is > 0 and var weight) { bag.Add(list.Words[i].Id); part.Weight += weight; }
            bag.Sort();
            part.Bag = [.. bag];
        }
        return parts;
    }

    /// <summary>The pairs of parts that share enough words, in an order that both documents have, so that as much as possible is shared.</summary>
    private List<(int A, int B)> Chain(List<Part> a, int a0, int a1, List<Part> b, int b0, int b1)
    {
        var (n, m) = (a1 - a0, b1 - b0);
        if (n == 0 || m == 0) return [];
        var pairs = new List<(int A, int B, long Score)>();
        if ((long)n * m <= FewParts * FewParts)
        {
            for (var i = a0; i < a1; i++)
                for (var j = b1 - 1; j >= b0; j--)
                {
                    if (effort.Left == 0) { effort.GiveUp(); i = a1; break; }
                    if (Alike(a[i], b[j]) is > 0 and var score) pairs.Add((i, j, score));
                }
        }
        else
        {
            // Not every part can be compared with every other, so only those are that share a word which is not in many parts.
            var places = new Dictionary<int, List<int>>();
            for (var j = b0; j < b1; j++)
                for (var w = 0; w < b[j].Bag.Length; w++)
                {
                    if (w > 0 && b[j].Bag[w] == b[j].Bag[w - 1]) continue;
                    if (!places.TryGetValue(b[j].Bag[w], out var list)) places[b[j].Bag[w]] = list = [];
                    if (list.Count <= MostPlacesOfWord) list.Add(j);
                }
            var near = new SortedSet<int>(Comparer<int>.Create((x, y) => y.CompareTo(x)));
            for (var i = a0; i < a1; i++)
            {
                if (effort.Left == 0) { effort.GiveUp(); break; }
                near.Clear();
                // Rows that are all alike have no such word; they are tried in turn, counted from both ends.
                if (b0 + i - a0 < b1) near.Add(b0 + i - a0);
                if (b1 - (a1 - i) >= b0) near.Add(b1 - (a1 - i));
                for (var w = 0; w < a[i].Bag.Length && effort.Left > 0; w++)
                {
                    if (w > 0 && a[i].Bag[w] == a[i].Bag[w - 1] || !places.TryGetValue(a[i].Bag[w], out var list) || list.Count > MostPlacesOfWord) continue;
                    near.UnionWith(list);
                    effort.Take(StepsToKeep * list.Count);
                }
                foreach (var j in near)
                {
                    if (effort.Left == 0) { effort.GiveUp(); break; }
                    if (Alike(a[i], b[j]) is > 0 and var score) pairs.Add((i, j, score));
                }
            }
        }
        if (pairs.Count == 0) return [];
        // The best chain that ends before each place, in a tree of prefixes (P. Fenwick). The pairs come by their place in A and backwards in B, so that no part is used twice.
        var tree = new (long Score, int Pair)[m + 1];
        Array.Fill(tree, (0, -1));
        var before = new int[pairs.Count];
        var best = (Score: 0L, Pair: -1);
        for (var p = 0; p < pairs.Count; p++)
        {
            var (_, j, score) = pairs[p];
            var known = (Score: 0L, Pair: -1);
            for (var at = j - b0; at > 0; at &= at - 1) if (tree[at].Score > known.Score) known = tree[at];
            before[p] = known.Pair;
            var own = (known.Score + score, p);
            if (own.Item1 > best.Score) best = own;
            for (var at = j - b0 + 1; at <= m; at += at & -at) if (own.Item1 > tree[at].Score) tree[at] = own;
        }
        effort.Take(pairs.Count);
        var chain = new List<(int, int)>();
        for (var p = best.Pair; p >= 0; p = before[p]) chain.Add((pairs[p].A, pairs[p].B));
        chain.Reverse();
        return chain;
    }

    /// <summary>How much two parts share; 0 when it is too little for one to be a new version of the other.</summary>
    private long Alike(Part a, Part b)
    {
        effort.Take(a.Bag.Length + b.Bag.Length + 1);
        var shared = Shared(a.Bag, b.Bag);
        var least = Math.Min(a.Weight, b.Weight);
        // More than four words in ten, or nearly all of a text that was put into a longer one.
        if (shared * 5 < a.Weight + b.Weight && (shared < 16 || shared * 4 < least * 3)) return 0;
        return shared == 0 ? 0 : 1000 * shared + 2000 * shared / (a.Weight + b.Weight) * shared;
    }

    /// <summary>The weight of the words that two sorted bags have in common.</summary>
    private long Shared(int[] a, int[] b)
    {
        long shared = 0;
        for (int i = 0, j = 0; i < a.Length && j < b.Length;)
            if (a[i] == b[j]) { shared += _names.Weight(a[i]); i++; j++; }
            else if (a[i] < b[j]) i++; else j++;
        return shared;
    }

    /// <summary>How alike two stretches are, from 0 to 1.</summary>
    public double Likeness(Edit removed, Edit added)
    {
        var (a, b) = (Parts(older, removed.A0, removed.A1), Parts(newer, added.B0, added.B1));
        int[] bagA = [.. a.SelectMany(p => p.Bag).Order()], bagB = [.. b.SelectMany(p => p.Bag).Order()];
        effort.Take(bagA.Length + bagB.Length);
        var all = a.Sum(p => p.Weight) + b.Sum(p => p.Weight);
        return all == 0 ? 0 : 2.0 * Shared(bagA, bagB) / all;
    }

    /// <summary>The differences between two stretches that are known to belong together.</summary>
    public void Compare(List<Edit> to, int a0, int a1, int b0, int b1)
    {
        var (first, second) = (older.Segments[_a[a0].Segment], newer.Segments[_b[b0].Segment]);
        if (first.Cell < 0 || second.Cell < 0 || Columns(older, first) != Columns(newer, second) || older.Part(a1 - 1) != first.Part || newer.Part(b1 - 1) != second.Part)
        {
            _words.Add(to, a0, a1, b0, b1);
            return;
        }
        // Rows of tables with the same columns: each cell is compared with the one in its place.
        while (a0 < a1 || b0 < b1)
        {
            var (columnA, columnB) = (a0 < a1 ? older.Segments[_a[a0].Segment].Column : int.MaxValue, b0 < b1 ? newer.Segments[_b[b0].Segment].Column : int.MaxValue);
            var column = Math.Min(columnA, columnB);
            var (endA, endB) = (a0, b0);
            while (endA < a1 && older.Segments[_a[endA].Segment].Column == column) endA++;
            while (endB < b1 && newer.Segments[_b[endB].Segment].Column == column) endB++;
            if (endA > a0 && endB > b0) _words.Add(to, a0, endA, b0, endB);
            else to.Add(new(a0, endA, b0, endB));
            (a0, b0) = (endA, endB);
        }
    }

    private void Pair(Part a, Part b) => Compare(_edits, a.From, a.To, b.From, b.To);

    private static int Columns(WordList list, Segment segment) => ((Table)list.Document.Blocks[segment.Block]).ColumnCount;
}
