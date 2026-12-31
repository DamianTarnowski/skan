using System.Numerics;

namespace Skan.Compare;

/// <summary>So many words from <paramref name="A"/> in the older list that are the same as those from <paramref name="B"/> in the newer one.</summary>
internal readonly record struct Run(int A, int B, int Length)
{
    public int EndA => A + Length;
    public int EndB => B + Length;
}

/// <summary>
/// Finds the long stretches that both documents have, in the same order. Some words in a row that occur once in each document surely belong together; of all such places the longest chain
/// that does not cross itself is kept, and what is between them is looked at again with fewer words. This does not care where paragraphs end, so one that was cut in two costs nothing.
/// </summary>
internal sealed class CommonRuns(ListedWord[] a, ListedWord[] b, Effort effort)
{
    private const int MostPlaces = 2_000_000;
    private static readonly int[] Rows = [8, 4];

    public List<Run> Find()
    {
        var start = 0;
        while (start < a.Length && start < b.Length && a[start].Id == b[start].Id) start++;
        int endA = a.Length, endB = b.Length;
        while (endA > start && endB > start && a[endA - 1].Id == b[endB - 1].Id) { endA--; endB--; }
        effort.Pass(a.Length + b.Length);
        var runs = new List<Run>();
        if (start > 0) runs.Add(new(0, 0, start));
        if (endA < a.Length) runs.Add(new(endA, endB, a.Length - endA));
        foreach (var count in Rows) runs = Refined(runs, count);
        return runs;
    }

    /// <summary>The stretches between the runs, also the empty ones, in order: one more than there are runs.</summary>
    public static IEnumerable<(int A0, int A1, int B0, int B1)> Gaps(IReadOnlyList<Run> runs, int a0, int a1, int b0, int b1)
    {
        var (fromA, fromB) = (a0, b0);
        foreach (var run in runs)
        {
            yield return (fromA, run.A, fromB, run.B);
            (fromA, fromB) = (run.EndA, run.EndB);
        }
        yield return (fromA, a1, fromB, b1);
    }

    private List<Run> Refined(List<Run> known, int count)
    {
        // Of very long texts only every so many-th row of words is looked at, chosen by its contents and so the same ones in both. Those next to it are found by going on from it.
        var step = (ulong)Math.Max(1, a.Length / MostPlaces);
        var places = new Dictionary<ulong, (int A, int B)>();
        var gap = 0;
        foreach (var (a0, a1, b0, b1) in Gaps(known, 0, a.Length, 0, b.Length))
        {
            gap++;
            if (a1 - a0 < count || b1 - b0 < count) continue;
            effort.Pass(a1 - a0);
            for (var i = a0; i + count <= a1; i++)
            {
                var hash = Hash(a, i, count, gap);
                if (step > 1 && hash % step != 0) continue;
                if (!places.TryAdd(hash, (i, -1))) places[hash] = (-1, -1);
            }
        }
        if (places.Count == 0) return known;
        gap = 0;
        foreach (var (a0, a1, b0, b1) in Gaps(known, 0, a.Length, 0, b.Length))
        {
            gap++;
            if (a1 - a0 < count || b1 - b0 < count) continue;
            effort.Pass(b1 - b0);
            for (var i = b0; i + count <= b1; i++)
            {
                var hash = Hash(b, i, count, gap);
                if (step > 1 && hash % step != 0) continue;
                if (places.TryGetValue(hash, out var place) && place.A >= 0) places[hash] = (place.B == -1 ? place.A : -1, i);
            }
        }
        var pairs = places.Values.Where(p => p is { A: >= 0, B: >= 0 }).ToArray();
        Array.Sort(pairs);
        effort.Pass(pairs.Length);
        var all = new List<Run>();
        var next = 0;
        gap = 0;
        foreach (var (a0, a1, b0, b1) in Gaps(known, 0, a.Length, 0, b.Length))
        {
            var from = next;
            while (next < pairs.Length && pairs[next].A < a1) next++;
            var (atA, atB) = (a0, b0);
            foreach (var (x, y) in Chain(pairs.AsSpan(from, next - from)))
            {
                if (x < atA || y < atB || !Same(x, y, count)) continue;
                var (startA, startB, endA, endB) = (x, y, x + count, y + count);
                while (startA > atA && startB > atB && a[startA - 1].Id == b[startB - 1].Id) { startA--; startB--; }
                while (endA < a1 && endB < b1 && a[endA].Id == b[endB].Id) { endA++; endB++; }
                all.Add(new(startA, startB, endA - startA));
                (atA, atB) = (endA, endB);
            }
            effort.Pass(a1 - a0);
            if (gap < known.Count) all.Add(known[gap]);
            gap++;
        }
        return all;
    }

    private static ulong Hash(ListedWord[] words, int at, int count, int gap)
    {
        var hash = (ulong)gap * 0x9E3779B97F4A7C15;
        for (var i = at; i < at + count; i++) hash = BitOperations.RotateLeft((hash ^ (uint)words[i].Id) * 0xD6E8FEB86659FD93, 29);
        return hash ^ hash >> 32;
    }

    private bool Same(int x, int y, int count)
    {
        for (var i = 0; i < count; i++) if (a[x + i].Id != b[y + i].Id) return false;
        return true;
    }

    /// <summary>The longest chain of pairs in which both places go up.</summary>
    private static List<(int A, int B)> Chain(ReadOnlySpan<(int A, int B)> pairs)
    {
        if (pairs.Length == 0) return [];
        // For each length the pair with the smallest place in B at which a chain of that length ends.
        var ends = new List<int>();
        var before = new int[pairs.Length];
        for (var i = 0; i < pairs.Length; i++)
        {
            int low = 0, high = ends.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (pairs[ends[middle]].B < pairs[i].B) low = middle + 1; else high = middle;
            }
            before[i] = low == 0 ? -1 : ends[low - 1];
            if (low == ends.Count) ends.Add(i); else ends[low] = i;
        }
        var chain = new List<(int, int)>(ends.Count);
        for (var i = ends[^1]; i >= 0; i = before[i]) chain.Add(pairs[i]);
        chain.Reverse();
        return chain;
    }
}
