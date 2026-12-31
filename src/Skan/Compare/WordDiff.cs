namespace Skan.Compare;

/// <summary>Words from <paramref name="A0"/> to <paramref name="A1"/> of the older list in whose place those from <paramref name="B0"/> to <paramref name="B1"/> of the newer one stand.</summary>
internal readonly record struct Edit(int A0, int A1, int B0, int B1)
{
    public bool IsEmpty => A0 == A1 && B0 == B1;
}

/// <summary>
/// The differences of two short texts, word by word: the shortest way from one to the other (E. Myers, "An O(ND) Difference Algorithm and Its Variations", 1986), found from the start on.
/// A way of more than <see cref="MostSteps"/> steps is not looked for as a whole; the part that got furthest is taken and the search begins anew from there.
/// </summary>
internal sealed class WordDiff(ListedWord[] a, ListedWord[] b, WordNames names, Effort effort)
{
    private const int MostSteps = 1_000;

    private readonly List<int> _trace = [];
    private readonly List<Run> _runs = [];
    private readonly List<Edit> _edits = [];
    private int[] _furthest = [];

    /// <summary>Adds the differences between two stretches, joined where hardly anything is the same between them.</summary>
    public void Add(List<Edit> to, int a0, int a1, int b0, int b1)
    {
        _runs.Clear();
        Find(a0, a1, b0, b1);
        _edits.Clear();
        long same = 0, most = Math.Max(Weight(a, a0, a1), Weight(b, b0, b1));
        foreach (var run in _runs) same += Weight(a, run.A, run.EndA);
        // Two texts that share only the small change of the language are two texts, and not one that was changed in many places.
        if (same * 5 < most) _edits.Add(new(a0, a1, b0, b1));
        else
        {
            foreach (var (x0, x1, y0, y1) in CommonRuns.Gaps(_runs, a0, a1, b0, b1))
                if (new Edit(x0, x1, y0, y1) is { IsEmpty: false } edit) _edits.Add(edit);
            Join(a0, a1, b0, b1);
        }
        to.AddRange(_edits);
    }

    /// <summary>
    /// Joins neighbours when there are fewer words between them than in either of them: "10 of March" in place of "2 of April" is one change. An edit that grew is held against the one
    /// before it again. The words are counted once ahead, so a long edit is not gone through for every neighbour it takes in.
    /// </summary>
    private void Join(int a0, int a1, int b0, int b1)
    {
        if (_edits.Count < 2) return;
        int[] countA = Counts(a, a0, a1), countB = Counts(b, b0, b1);
        var kept = 0;
        for (var i = 1; i < _edits.Count; i++)
        {
            _edits[++kept] = _edits[i];
            for (; kept > 0 && _edits[kept - 1] is var last && _edits[kept] is var edit && Between(last, edit) < Math.Min(Size(last), Size(edit)); kept--)
                _edits[kept - 1] = new(last.A0, edit.A1, last.B0, edit.B1);
        }
        _edits.RemoveRange(kept + 1, _edits.Count - kept - 1);

        int Size(in Edit edit) => Math.Max(countA[edit.A1 - a0] - countA[edit.A0 - a0], countB[edit.B1 - b0] - countB[edit.B0 - b0]);
        int Between(in Edit last, in Edit edit) => countA[edit.A0 - a0] - countA[last.A1 - a0];
    }

    /// <summary>How many words with something in them there are before each place.</summary>
    private int[] Counts(ListedWord[] list, int from, int to)
    {
        effort.Pass(to - from);
        var counts = new int[to - from + 1];
        for (var i = from; i < to; i++) counts[i - from + 1] = counts[i - from] + (names.Weight(list[i].Id) > 0 && !list[i].IsLabel ? 1 : 0);
        return counts;
    }

    private long Weight(ListedWord[] list, int from, int to)
    {
        long weight = 0;
        for (var i = from; i < to; i++) weight += names.Weight(list[i].Id);
        return weight;
    }

    private void Find(int a0, int a1, int b0, int b1)
    {
        var (stopA, left) = (a1, effort.Left / 2); // one pair of paragraphs may not take what the others need
        while (a1 > a0 && b1 > b0 && a[a1 - 1].Id == b[b1 - 1].Id) { a1--; b1--; }
        while (true)
        {
            var from = a0;
            while (a0 < a1 && b0 < b1 && a[a0].Id == b[b0].Id) { a0++; b0++; }
            Keep(new(from, b0 - (a0 - from), a0 - from));
            if (a0 == a1 || b0 == b1) break;
            if (left <= 0) { effort.GiveUp(); break; }
            Step(ref a0, a1, ref b0, b1, ref left);
        }
        effort.Pass(stopA - a1);
        Keep(new(a1, b1, stopA - a1));
    }

    private void Keep(Run run)
    {
        if (run.Length == 0) return;
        if (_runs.Count > 0 && _runs[^1] is var last && last.EndA == run.A && last.EndB == run.B) _runs[^1] = last with { Length = last.Length + run.Length };
        else _runs.Add(run);
    }

    /// <summary>Goes on as far as the steps reach, at least one word, and keeps what is the same on the way.</summary>
    private void Step(ref int a0, int a1, ref int b0, int b1, ref long left)
    {
        const int Nowhere = int.MinValue / 2;
        int n = a1 - a0, m = b1 - b0, most = (int)Math.Min(MostSteps, (long)n + m), middle = most + 1;
        // On the diagonal k = x - y the furthest x. Those of each number of steps are kept to find the way back.
        if (_furthest.Length < 2 * most + 3) _furthest = new int[2 * most + 3];
        var furthest = _furthest;
        Array.Fill(furthest, Nowhere, 0, 2 * most + 3);
        furthest[middle] = 0;
        _trace.Clear();
        _trace.Add(0); // the first words differ, so without a step nothing is reached
        int steps = 0, foundX = 0, foundK = 0;
        for (var d = 1; d <= most && (d == 1 || left > 0); d++)
        {
            long walked = d + 1, best = -1, offTarget = 0;
            for (var k = -d; k <= d; k += 2)
            {
                var x = Math.Max(furthest[middle + k + 1], furthest[middle + k - 1] + 1);
                var y = x - k;
                if (x < 0 || x > n || y > m) x = Nowhere;
                else
                {
                    var start = x;
                    while (x < n && y < m && a[a0 + x].Id == b[b0 + y].Id) { x++; y++; }
                    walked += x - start;
                    // Of several that are as far the one nearest to the end of both, or a search that is cut short would run through one text and leave the other behind.
                    if ((long)x + y is var far && Math.Abs(k - ((long)n - m)) is var off && (far > best || far == best && off < offTarget)) (best, offTarget, foundX, foundK) = (far, off, x, k);
                }
                furthest[middle + k] = x;
                _trace.Add(x);
            }
            steps = d;
            left -= walked;
            effort.Take(walked);
            if (best == (long)n + m) break;
        }
        Back(a0, b0, steps, foundX, foundK);
        a0 += foundX;
        b0 += foundX - foundK;
    }

    private void Back(int a0, int b0, int d, int x, int k)
    {
        var found = new List<Run>();
        for (; d > 0; d--)
        {
            // What d - 1 steps reached stands from d(d-1)/2 on, one for every second diagonal from -(d - 1).
            var (row, last) = (d * (d - 1) / 2, d - 1);
            int At(int diagonal) => diagonal < -last || diagonal > last ? int.MinValue / 2 : _trace[row + (diagonal + last) / 2];
            var isDown = At(k + 1) >= At(k - 1) + 1;
            var before = isDown ? k + 1 : k - 1;
            var from = isDown ? At(before) : At(before) + 1;
            if (x > from) found.Add(new(a0 + from, b0 + from - k, x - from));
            (x, k) = (At(before), before);
        }
        for (var i = found.Count - 1; i >= 0; i--) Keep(found[i]);
    }
}
