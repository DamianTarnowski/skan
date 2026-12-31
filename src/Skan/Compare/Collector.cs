using System.Text;
using Skan.Quotes;

namespace Skan.Compare;

/// <summary>Turns stretches of words into differences: leaves out what only looks like one, and says where the others stand.</summary>
internal sealed class Collector(Document older, Document newer, CompareOptions options)
{
    /// <summary>A difference before its texts are made.</summary>
    private readonly record struct Found(DifferenceKind Kind, WordList Older, WordList Newer, Edit Edit, bool NumbersDiffer);

    private readonly List<Found> _found = [];
    private readonly AreaFinder _olderAreas = new(older), _newerAreas = new(newer);
    private readonly bool _isLoose = older.Format == DocumentFormat.Pdf || newer.Format == DocumentFormat.Pdf;

    /// <summary>How many paragraphs only have another number in front of them.</summary>
    public int Renumbered { get; private set; }

    public int Omitted { get; private set; }

    public void Add(WordList a, WordList b, IReadOnlyList<Edit> edits, IEnumerable<Move> moves)
    {
        AddAll(a, b, edits);
        foreach (var move in moves)
        {
            _found.Add(new(DifferenceKind.Moved, a, b, new(move.From.A0, move.From.A1, move.To.B0, move.To.B1), false));
            AddAll(a, b, move.Inside);
        }
    }

    private void AddAll(WordList a, WordList b, IReadOnlyList<Edit> all)
    {
        // Some formats give a quotation mark or a semicolon a paragraph of its own. It is no news beside a paragraph that is gone or new itself.
        var edits = new List<Edit>(all.Count);
        foreach (var edit in all)
            if (edits.Count > 0 && edits[^1] is var last && last.A1 == edit.A0 && last.B1 == edit.B0 && (last.B0 == last.B1 && edit.B0 == edit.B1 && IsBare(a, last.A0, last.A1, edit.A0, edit.A1)
                || last.A0 == last.A1 && edit.A0 == edit.A1 && IsBare(b, last.B0, last.B1, edit.B0, edit.B1))) edits[^1] = new(last.A0, edit.A1, last.B0, edit.B1);
            else edits.Add(edit);
        for (var i = 0; i < edits.Count; i++)
        {
            // A word that the end of a page cuts in one of the documents gives two edits, one for each paragraph, which only together say the same.
            if (!options.Exact && i + 1 < edits.Count && edits[i] is var edit && edits[i + 1] is var next && edit.A1 == next.A0 && edit.B1 == next.B0
                && IsSame(a, edit.A0, next.A1, b, edit.B0, next.B1)) i++;
            else if (!options.Exact && i + 1 < edits.Count && IsPointPastNote(a, b, edits[i], edits[i + 1])) i++;
            else Add(a, b, edits[i]);
        }
    }

    /// <summary>Whether one of two stretches has nothing in it but a few signs.</summary>
    private static bool IsBare(WordList list, int from, int to, int nextFrom, int nextTo)
    {
        return Signs(from, to) || Signs(nextFrom, nextTo);

        bool Signs(int start, int end)
        {
            if (end - start > 4) return false;
            for (var i = start; i < end; i++) if (list.Names.Weight(list.Words[i].Id) > 0) return false;
            return true;
        }
    }

    /// <summary>"Art. 5.¹)" and "Art. 5¹).": on which side of the sign of a note the point stands is up to the typesetter.</summary>
    private static bool IsPointPastNote(WordList a, WordList b, Edit edit, Edit next)
    {
        if (edit.A1 - edit.A0 + edit.B1 - edit.B0 != 1 || next.A1 - next.A0 + next.B1 - next.B0 != 1 || edit.A0 == edit.A1 == (next.A0 == next.A1)) return false;
        if (next.A0 - edit.A1 is not (> 0 and <= 3) || SignOf(edit) != SignOf(next) || a.Names.Key(SignOf(edit)) is not ("." or "," or ";")) return false;
        for (var i = edit.A1; i < next.A0; i++) if (a.Names.Key(a.Words[i].Id) is not (['^', ..] or ")" or "*")) return false;
        return true;

        int SignOf(Edit e) => e.A0 < e.A1 ? a.Words[e.A0].Id : b.Words[e.B0].Id;
    }

    private void Add(WordList a, WordList b, Edit edit)
    {
        var (a0, a1, b0, b1) = edit;
        if (!options.Exact)
        {
            var (hadA, hadB) = (a0, b0);
            // A number that only one of the documents has in front of the paragraph, and the other in its text, is compared as text.
            if (a0 == a1 || b0 == b1 || a.Words[a0].IsLabel == b.Words[b0].IsLabel)
            {
                while (a0 < a1 && a.Words[a0].IsLabel) a0++;
                while (b0 < b1 && b.Words[b0].IsLabel) b0++;
                while (a1 > a0 && a.Words[a1 - 1].IsLabel) a1--;
                while (b1 > b0 && b.Words[b1 - 1].IsLabel) b1--;
            }
            if (a0 > hadA && b0 > hadB) Renumbered++;
            if (IsSame(a, a0, a1, b, b0, b1)) return;
            // The number of a paragraph that is gone or new belongs to it.
            if (b0 == b1 && b0 == hadB) a0 = hadA;
            if (a0 == a1 && a0 == hadA) b0 = hadB;
        }
        if (a0 == a1 && b0 == b1) return;
        var kind = a0 == a1 ? DifferenceKind.Added : b0 == b1 ? DifferenceKind.Removed : DifferenceKind.Changed;
        _found.Add(new(kind, a, b, new(a0, a1, b0, b1), !Values(a, a0, a1).SequenceEqual(Values(b, b0, b1))));
    }

    private static IEnumerable<string> Values(WordList list, int from, int to)
    {
        for (var i = from; i < to; i++) if (!list.Words[i].IsLabel && list.Names.Value(list.Words[i].Id) is { } value) yield return value;
    }

    /// <summary>
    /// Whether both say the same with other spaces or hyphens. A PDF does not write spaces down and cannot tell the hyphen of a divided word from one that belongs there, so with one of
    /// them "to gether" is "together". Between two files that do say it, it is a change.
    /// </summary>
    private bool IsSame(WordList a, int a0, int a1, WordList b, int b0, int b1)
    {
        if (a0 == a1 && b0 == b1) return true;
        if (a0 == a1 || b0 == b1 || (a1 - a0) > 4 * (b1 - b0) + 40 || (b1 - b0) > 4 * (a1 - a0) + 40) return false;
        var isLoose = _isLoose;
        for (var i = a0; i < a1 && !isLoose; i++) isLoose = (a.Words[i].Marks & WordMarks.Joined) != 0;
        for (var i = b0; i < b1 && !isLoose; i++) isLoose = (b.Words[i].Marks & WordMarks.Joined) != 0;
        return Written(a, a0, a1, isLoose) == Written(b, b0, b1, isLoose);
    }

    private static string Written(WordList list, int from, int to, bool isLoose)
    {
        var text = new StringBuilder();
        for (var i = from; i < to; i++)
        {
            var key = list.Names.Key(list.Words[i].Id);
            if (text.Length > 0 && char.IsAsciiDigit(text[^1]) && (char.IsAsciiDigit(key[0]) || key is [WordNames.Number, >= '0' and <= '9', ..]))
            {
                // 1 000 is 1000 and 12 345 678 is 12345678, but 1 2 is not 12.
                if (key[0] == WordNames.Number) key = key[1..];
                if (key.Length != 3) text.Append('_');
            }
            else if (text.Length > 0 && char.IsLetterOrDigit(text[^1]) && char.IsLetterOrDigit(key[0]) && !isLoose) text.Append(' ');
            text.Append(key);
        }
        if (!isLoose) return text.ToString();
        var all = text.ToString();
        text.Clear();
        for (var i = 0; i < all.Length; i++)
            if (all[i] != '-' || i == 0 || i == all.Length - 1 || !char.IsLetter(all[i - 1]) || !char.IsLetter(all[i + 1])) text.Append(all[i]);
        return text.ToString();
    }

    /// <summary>The differences in the order of the newer document.</summary>
    public IReadOnlyList<Difference> Describe()
    {
        var chosen = _found.Select((found, index) => (Found: found, Index: index)).ToList();
        if (chosen.Count > options.MaxDifferences)
        {
            Omitted = chosen.Count - options.MaxDifferences;
            chosen = [.. chosen.OrderByDescending(c => c.Found.NumbersDiffer).ThenBy(c => c.Index).Take(options.MaxDifferences)];
        }
        var all = new List<Difference>(chosen.Count);
        Found? last = null;
        foreach (var (found, _) in chosen.OrderBy(c => Place(c.Found)).ThenBy(c => c.Index))
        {
            var (kind, a, b, edit, numbers) = found;
            var before = Side(a, edit.A0, edit.A1, _olderAreas);
            var after = Side(b, edit.B0, edit.B1, _newerAreas);
            var (list, from, to) = kind == DifferenceKind.Removed ? (a, edit.A0, edit.A1) : (b, edit.B0, edit.B1);
            var (lead, isLeadCut) = Lead(list, from);
            var (trail, isTrailCut) = Trail(list, to);
            all.Add(new(kind, before, after)
            {
                NumbersDiffer = numbers, Lead = lead, Trail = trail, IsLeadCut = isLeadCut, IsTrailCut = isTrailCut,
                Between = last is { } l && l.Newer == b && l.Kind != DifferenceKind.Moved && kind != DifferenceKind.Moved ? Between(l, found) : null,
            });
            last = found;
        }
        return all;
    }

    private static (int, int, int) Place(Found found)
    {
        var (list, at) = (found.Newer, found.Edit.B0);
        if (list.Words.Length == 0) return (-1, 0, 0);
        // What was removed stands after the word before it.
        var word = found.Edit.B1 > at ? list.Words[at] : list.Words[Math.Max(0, at - 1)];
        var segment = list.Segments[word.Segment];
        return (segment.Block, segment.Cell, found.Edit.B1 > at ? word.From : word.To);
    }

    /// <summary>The text between two differences of one paragraph, when it is short enough to be shown whole.</summary>
    private string? Between(Found last, Found next)
    {
        var (from, to) = (last.Edit.B1, next.Edit.B0);
        if (to < from || from == 0 || to == 0 || last.Edit.A1 == 0 || next.Edit.A0 == 0) return null;
        var (a, b) = (last.Older, last.Newer);
        var segment = b.Words[from - 1].Segment;
        if (segment != b.Words[to - 1].Segment || next.Edit.B1 > to && b.Words[to].Segment != segment || a.Words[last.Edit.A1 - 1].Segment != a.Words[next.Edit.A0 - 1].Segment) return null;
        if (next.Edit.A1 > next.Edit.A0 && a.Words[next.Edit.A0].Segment != a.Words[next.Edit.A0 - 1].Segment) return null;
        // What was removed has its own spaces around it, so there the older text is taken; it is the same.
        var (list, start, end) = next.Edit.B1 == to ? (a, last.Edit.A1, next.Edit.A0) : (b, from, to);
        var text = list.Segments[list.Words[start - 1].Segment].Text;
        var (first, stop) = (list.Words[start - 1].To, list.Words[end].From);
        return stop >= first && stop - first <= 2 * options.Context ? text[first..stop] : null;
    }

    private (string Text, bool IsCut) Lead(WordList list, int at)
    {
        if (options.Context == 0 || list.Words.Length == 0 || at >= list.Words.Length) return ("", false);
        var word = list.Words[at];
        var segment = list.Segments[word.Segment];
        if (word.From > options.Context) return (Cut(segment.Text[(word.From - options.Context)..word.From], fromStart: true), true);
        var text = segment.Text[..word.From];
        if (segment.Marker is { } marker && !word.IsMarker) text = marker + " " + text;
        for (var i = word.Segment - 1; i >= 0 && list.Segments[i].Part == segment.Part; i--)
        {
            if (text.Length + list.Segments[i].Text.Length > options.Context) return (text, true);
            text = list.Segments[i].Text + "\t" + text;
        }
        return (text, false);
    }

    private (string Text, bool IsCut) Trail(WordList list, int end)
    {
        if (options.Context == 0 || end == 0) return ("", false);
        var word = list.Words[end - 1];
        var segment = list.Segments[word.Segment];
        if (segment.Text.Length - word.To > options.Context) return (Cut(segment.Text.Substring(word.To, options.Context), fromStart: false), true);
        var text = segment.Text[word.To..];
        for (var i = word.Segment + 1; i < list.Segments.Count && list.Segments[i].Part == segment.Part; i++)
        {
            if (text.Length + list.Segments[i].Text.Length > options.Context) return (text, true);
            text += "\t" + list.Segments[i].Text;
        }
        return (text, false);
    }

    /// <summary>Without the piece of a word at the cut.</summary>
    private static string Cut(string text, bool fromStart)
    {
        var at = fromStart ? text.IndexOf(' ') : text.LastIndexOf(' ');
        if (at < 0 || (fromStart ? at : text.Length - at) > text.Length / 2) at = fromStart ? char.IsLowSurrogate(text[0]) ? 0 : -1 : char.IsHighSurrogate(text[^1]) ? text.Length - 1 : text.Length;
        return fromStart ? text[(at + 1)..] : text[..at];
    }

    private static DifferenceSide Side(WordList list, int from, int to, AreaFinder finder)
    {
        var areas = new List<PageArea>();
        var blocks = list.Document.Blocks;
        if (from == to)
        {
            if (list.Words.Length == 0) return new("");
            var word = list.Words[from > 0 ? from - 1 : 0];
            var near = list.Segments[word.Segment];
            Find(near, word.From, word.To);
            var at = near.Cell == Segment.Name ? 0 : from > 0 ? word.To : word.From;
            var here = areas.Count > 0 ? areas[^1].Page : PageOf(near);
            return new("") { Ranges = [new(near.Block, at, 0) { Cell = near.Cell >= 0 ? near.Cell : null }], Page = here, LastPage = here };
        }
        var text = new StringBuilder();
        var ranges = new List<QuoteRange>();
        int? page = null, lastPage = null;
        for (var i = from; i < to;)
        {
            var (index, start, end) = (list.Words[i].Segment, -1, 0);
            var (markerStart, markerEnd) = (-1, 0);
            for (; i < to && list.Words[i] is var word && word.Segment == index; i++)
                if (word.IsMarker) (markerStart, markerEnd) = (markerStart < 0 ? word.Start : markerStart, word.End);
                else (start, end) = (start < 0 ? word.Start : start, word.End);
            var segment = list.Segments[index];
            if (text.Length > 0) text.Append(index > 0 && list.Segments[index - 1].Part == segment.Part ? '\t' : '\n');
            if (markerStart >= 0) text.Append(segment.Marker, markerStart, markerEnd - markerStart).Append(start >= 0 ? " " : "");
            if (start < 0) start = end = 0;
            text.Append(segment.Text, start, end - start);
            ranges.Add(segment.Cell == Segment.Name ? new(segment.Block, 0, 0) : new(segment.Block, start, end - start) { Cell = segment.Cell >= 0 ? segment.Cell : null });
            var known = areas.Count;
            if (end > start) Find(segment, start, end);
            page ??= areas.Count > known ? areas[known].Page : PageOf(segment);
            lastPage = areas.Count > known ? areas[^1].Page : PageOf(segment) ?? lastPage;
        }
        return new(text.ToString()) { Ranges = ranges, Areas = areas, Page = page, LastPage = lastPage };

        int? PageOf(Segment segment) => (segment.Cell >= 0 ? ((Table)blocks[segment.Block]).Cells[segment.Cell].Page : null) ?? blocks[segment.Block].Page;
        void Find(Segment segment, int start, int end)
        {
            if (segment.Cell != Segment.Name) finder.Find(areas, segment.Block, segment.Cell >= 0 ? segment.Cell : null, segment.Text, start, end);
        }
    }
}
