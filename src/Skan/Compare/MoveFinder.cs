namespace Skan.Compare;

/// <summary>A text that was taken from one place and stands in another, and what was changed in it.</summary>
internal sealed record Move(Edit From, Edit To, List<Edit> Inside);

/// <summary>Finds texts among those removed that were added elsewhere, whole or slightly changed.</summary>
internal sealed class MoveFinder(WordList older, WordList newer, Aligner aligner, Effort effort)
{
    private const int LeastWords = 5, Row = 4;
    private const double LeastLikeness = 0.75;

    /// <summary>Takes both halves of each move out of the edits.</summary>
    public List<Move> Take(List<Edit> edits)
    {
        var removed = new List<int>();
        var added = new List<int>();
        for (var i = 0; i < edits.Count; i++)
            if (edits[i].B0 == edits[i].B1 && Count(older, edits[i].A0, edits[i].A1) >= LeastWords) removed.Add(i);
            else if (edits[i].A0 == edits[i].A1 && Count(newer, edits[i].B0, edits[i].B1) >= LeastWords) added.Add(i);
        var moves = new List<Move>();
        if (removed.Count == 0 || added.Count == 0) return moves;
        var gone = new HashSet<int>();
        var pairs = new List<(int From, int To)>();

        // The same words: the first of several goes to the first.
        var same = new Dictionary<ulong, Queue<int>>();
        foreach (var i in removed)
        {
            var hash = Hash(older, edits[i].A0, edits[i].A1);
            if (!same.TryGetValue(hash, out var queue)) same[hash] = queue = new();
            queue.Enqueue(i);
        }
        foreach (var i in added)
            if (same.TryGetValue(Hash(newer, edits[i].B0, edits[i].B1), out var queue) && queue.TryPeek(out var from) && IsSame(edits[from], edits[i])) Pair(queue.Dequeue(), i);

        // Nearly the same: they share several words in a row that no other removed text has.
        var owners = new Dictionary<ulong, int>();
        if (effort.Left == 0) { effort.GiveUp(); removed.Clear(); added.Clear(); }
        foreach (var i in removed)
        {
            if (gone.Contains(i)) continue;
            foreach (var hash in Rows(older, edits[i].A0, edits[i].A1))
                if (!owners.TryAdd(hash, i) && owners[hash] != i) owners[hash] = -1;
        }
        var votes = new Dictionary<int, int>();
        foreach (var i in added)
        {
            if (gone.Contains(i)) continue;
            votes.Clear();
            foreach (var hash in Rows(newer, edits[i].B0, edits[i].B1))
                if (owners.TryGetValue(hash, out var owner) && owner >= 0 && !gone.Contains(owner)) votes[owner] = votes.GetValueOrDefault(owner) + 1;
            var (best, most) = (-1, 0);
            foreach (var (owner, count) in votes) if (count > most || count == most && owner < best) (best, most) = (owner, count);
            if (effort.Left == 0) { effort.GiveUp(); break; }
            if (best < 0) continue;
            if (aligner.Likeness(edits[best], edits[i]) >= LeastLikeness) Pair(best, i);
        }
        if (gone.Count == 0) return moves;
        // "§ 5" and "Penalties" are too short to be known again alone, but they went with the text beside them.
        for (var next = 0; next < pairs.Count; next++)
            foreach (var step in (ReadOnlySpan<int>)[-1, 1])
                for (var (i, j) = (pairs[next].From + step, pairs[next].To + step); Follows(i - step, i, j - step, j); i += step, j += step) Pair(i, j);
        var kept = new List<Edit>(edits.Count - gone.Count);
        for (var i = 0; i < edits.Count; i++) if (!gone.Contains(i)) kept.Add(edits[i]);
        edits.Clear();
        edits.AddRange(kept);
        return Joined(moves);

        bool Follows(int lastA, int i, int lastB, int j)
        {
            if (i < 0 || j < 0 || i >= edits.Count || j >= edits.Count || gone.Contains(i) || gone.Contains(j)) return false;
            var (a, b) = (edits[i], edits[j]);
            return a.B0 == a.B1 && b.A0 == b.A1 && (lastA < i ? edits[lastA].A1 == a.A0 : a.A1 == edits[lastA].A0) && (lastB < j ? edits[lastB].B1 == b.B0 : b.B1 == edits[lastB].B0) && IsSame(a, b);
        }

        void Pair(int from, int to)
        {
            pairs.Add((from, to));
            gone.Add(from);
            gone.Add(to);
            var inside = new List<Edit>();
            aligner.Compare(inside, edits[from].A0, edits[from].A1, edits[to].B0, edits[to].B1);
            moves.Add(new(edits[from], edits[to], inside));
        }
    }

    /// <summary>Makes one move of paragraphs that stood together and still do.</summary>
    private static List<Move> Joined(List<Move> moves)
    {
        moves.Sort((x, y) => x.To.B0.CompareTo(y.To.B0));
        var joined = new List<Move>();
        foreach (var move in moves)
            if (joined.Count > 0 && joined[^1] is var last && last.From.A1 == move.From.A0 && last.To.B1 == move.To.B0)
            {
                last.Inside.AddRange(move.Inside);
                joined[^1] = new(last.From with { A1 = move.From.A1 }, last.To with { B1 = move.To.B1 }, last.Inside);
            }
            else joined.Add(move);
        return joined;
    }

    /// <summary>
    /// Takes away what one document has as a note and the other among its text, word for word: whether a note stands at the foot of the page or after the paragraph is a matter of the
    /// format and of the program that reads it.
    /// </summary>
    public static void Settle(WordList textA, WordList textB, List<Edit> text, WordList notesA, WordList notesB, List<Edit> notes, bool exact, Effort effort)
    {
        Cancel(textA, text, notesB, notes, e => e.B0 == e.B1, e => e.A0 == e.A1, e => (e.A0, e.A1), e => (e.B0, e.B1));
        Cancel(textB, text, notesA, notes, e => e.A0 == e.A1, e => e.B0 == e.B1, e => (e.B0, e.B1), e => (e.A0, e.A1));

        void Cancel(WordList list, List<Edit> edits, WordList otherList, List<Edit> others, Func<Edit, bool> isWanted, Func<Edit, bool> isOther, Func<Edit, (int, int)> place, Func<Edit, (int, int)> otherPlace)
        {
            var known = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (var i = 0; i < others.Count; i++)
                if (isOther(others[i]) && Bare(otherList, otherPlace(others[i])) is { } key)
                {
                    if (!known.TryGetValue(key, out var queue)) known[key] = queue = new();
                    queue.Enqueue(i);
                }
            if (known.Count == 0) return;
            var gone = new HashSet<int>();
            edits.RemoveAll(e =>
            {
                if (!isWanted(e) || Bare(list, place(e)) is not { } key || !known.TryGetValue(key, out var queue) || queue.Count == 0) return false;
                gone.Add(queue.Dequeue());
                return true;
            });
            var at = 0;
            others.RemoveAll(_ => gone.Contains(at++));
        }

        // The words without the sign of the note in front of them and the point at the end, but with every other sign: 5 % is not 5 ‰; null when there are too few to be sure.
        string? Bare(WordList list, (int From, int To) place)
        {
            var (from, to) = place;
            effort.Pass(to - from);
            while (!exact && from < to && (list.Words[from].IsLabel || list.Names.Key(list.Words[from].Id) is ['^', ..] or ")" or "*" or "(")) from++;
            if (!exact && to > from && list.Names.Key(list.Words[to - 1].Id) == ".") to--;
            return Count(list, from, to) < LeastWords ? null : string.Join(' ', Enumerable.Range(from, to - from).Select(i => list.Words[i].Id));
        }
    }

    private static int Count(WordList list, int from, int to)
    {
        var count = 0;
        for (var i = from; i < to && count < LeastWords; i++) if (!list.Words[i].IsLabel && list.Names.Weight(list.Words[i].Id) > 0) count++;
        return count;
    }

    private ulong Hash(WordList list, int from, int to)
    {
        ulong hash = 1469598103934665603;
        for (var i = from; i < to; i++) if (!list.Words[i].IsLabel) hash = (hash ^ (uint)list.Words[i].Id) * 0xD6E8FEB86659FD93 ^ hash >> 31;
        effort.Pass(to - from);
        return hash;
    }

    private bool IsSame(Edit a, Edit b)
    {
        for (int i = a.A0, j = b.B0; ;)
        {
            while (i < a.A1 && older.Words[i].IsLabel) i++;
            while (j < b.B1 && newer.Words[j].IsLabel) j++;
            if (i == a.A1 || j == b.B1) return i == a.A1 && j == b.B1;
            if (older.Words[i++].Id != newer.Words[j++].Id) return false;
        }
    }

    private IEnumerable<ulong> Rows(WordList list, int from, int to)
    {
        effort.Take(to - from);
        for (var i = from; i + Row <= to; i++) yield return Hash(list, i, i + Row);
    }
}
