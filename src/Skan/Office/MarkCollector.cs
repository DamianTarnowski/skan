using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// Takes the marks out of the finished blocks and makes changes and comments of them. Only here is it known which block is which, because the readers put headers in front, notes behind and
/// leave out what repeats.
/// </summary>
internal sealed class MarkCollector
{
    private const int LongestName = 100, DeepestThread = 64;

    private readonly ReadContext _context;
    private readonly List<Block> _blocks;
    private readonly List<Change> _changes = [];
    private readonly Dictionary<string, (TextPosition? From, TextPosition? To, TextPosition? Here)> _places = new(StringComparer.Ordinal);
    private readonly List<(Remark Remark, int? Page, List<int> Blocks)> _remarks = [];

    // The change that is being put together.
    private Revision? _open;
    private TextPosition? _at;
    private int _length; // of a stretch that was put in
    private string? _text; // that it lies in
    private StringBuilder? _gone;
    private long _end = -1; // where it ends, counted in signs that are seen
    private int _source; // the paragraph it came from last
    private long _passed; // signs in front of the block that is being looked at
    private int _sources;

    private MarkCollector(int count, ReadContext context) => (_blocks, _context) = (new(count), context);

    /// <summary>The same document without the marks, and with what they said.</summary>
    public static Document Collect(Document document, ReadContext context)
    {
        var found = false;
        foreach (var block in document.Blocks)
            if (block is Trace or TextBlock { Marks.Count: > 0 } or Table { Marks.Count: > 0 }) { found = true; break; }
        if (!found) return document;
        var collector = new MarkCollector(document.Blocks.Count, context);
        collector.Walk(document.Blocks);
        return document with { Blocks = collector._blocks, Changes = collector._changes, Comments = collector.Comments() };
    }

    private void Walk(IReadOnlyList<Block> blocks)
    {
        var loose = new List<TextMark>();
        var role = BlockRole.Body; // of what is being looked at: the body, the notes, one comment
        foreach (var block in blocks)
        {
            _context.Work();
            if (block.Role != role || block is Trace { Remark: not null })
            {
                // Nothing goes on from a header into the text, or from one comment into the next.
                if (loose.Count > 0) Settle(Last(), Last());
                Finish();
                role = block.Role;
            }
            if (block is Trace trace)
            {
                if (trace.Remark is { } remark) _remarks.Add((remark, trace.Page, []));
                if (!trace.Nowhere) { loose.AddRange(trace.Marks); if (trace.Marks.Count > 0) loose.Add(default); }
                else
                {
                    _passed += int.MaxValue;
                    _sources++;
                    foreach (var mark in trace.Marks) Take(mark, null, null, _passed);
                    Finish();
                }
                continue;
            }
            // What stood between two blocks belongs in front of the second.
            if (loose.Count > 0) Settle(new(_blocks.Count, 0), new(_blocks.Count, 0) { Row = block is Table ? 0 : null });
            _sources++;
            switch (block)
            {
                case TextBlock text:
                    foreach (var mark in text.Marks) Take(mark, new(_blocks.Count, mark.At), text.Text, _passed + mark.At);
                    Close(text.Text.Length);
                    _passed += text.Text.Length;
                    _blocks.Add(text.Marks.Count > 0 ? text with { Marks = [] } : text);
                    break;
                case Table table:
                    Cells(table);
                    Close(0);
                    _passed += int.MaxValue;
                    _blocks.Add(table.Marks.Count > 0 ? table with { Marks = [] } : table);
                    break;
                default:
                    Close(0);
                    _passed++;
                    _blocks.Add(block);
                    break;
            }
            if (block.Role == BlockRole.Comment && _remarks.Count > 0) _remarks[^1].Blocks.Add(_blocks.Count - 1);
        }
        Settle(Last(), Last());
        Finish();

        // A comment is about cells, while a paragraph that is gone stood in front of the table or behind it.
        void Settle(TextPosition? at, TextPosition? comment)
        {
            _sources++;
            if (at is { Row: not null } behind) at = new(behind.Block, 1);
            foreach (var mark in loose)
                if (mark == default) _sources++; // the end of a paragraph that is gone
                else Take(mark, mark.Kind == MarkKind.To ? Last() ?? comment : mark.Comment is null ? at : comment, null, _passed);
            loose.Clear();
        }

        // The end of the last block, when that is a part of the same text; otherwise what is gone has no place.
        TextPosition? Last() => _blocks.Count > 0 && _blocks[^1].Role == role && (role != BlockRole.Comment || _remarks.Count == 0 || _remarks[^1].Blocks is [.., var last] && last == _blocks.Count - 1) ? End() : null;
    }

    private TextPosition? End() => _blocks.Count == 0 ? null : _blocks[^1] switch
    {
        TextBlock text => new(_blocks.Count - 1, text.Text.Length),
        Table table => new(_blocks.Count - 1, 0) { Row = table.RowCount },
        _ => new(_blocks.Count - 1, 0),
    };

    private void Cells(Table table)
    {
        var cell = 0;
        (int, int) last = (-1, -1);
        foreach (var (row, column, mark) in table.Marks)
        {
            _context.Work();
            if ((row, column) != last || column < 0) _sources++;
            // Text in two cells never makes one change; rows without anything between them do.
            if ((row, column) != last) _passed += int.MaxValue;
            last = (row, column);
            while (cell < table.Cells.Count && table.Cells[cell] is var c && (c.Row < row || c.Row == row && c.Column < column)) cell++;
            Take(mark, new(_blocks.Count, mark.At) { Row = row, Column = column < 0 ? null : column }, cell < table.Cells.Count ? table.Cells[cell].Text : null, _passed + mark.At);
        }
    }

    /// <param name="mark">The mark.</param>
    /// <param name="at">Its place in the document.</param>
    /// <param name="text">The text it lies in.</param>
    /// <param name="passed">How many signs are seen in front of it.</param>
    private void Take(in TextMark mark, TextPosition? at, string? text, long passed)
    {
        if (mark.Comment is { } comment)
        {
            var place = _places.GetValueOrDefault(comment);
            _places[comment] = mark.Kind switch { MarkKind.From => place with { From = place.From ?? at }, MarkKind.To => place with { To = place.To ?? at }, _ => place with { Here = place.Here ?? at } };
            return;
        }
        if (mark.Revision is not { } revision) return;
        if (_open is { } open && open.Joins(revision) && passed == _end && (_gone is not null || text is not null && ReferenceEquals(text, _text)))
        {
            _open = revision;
            if (_gone is not null)
            {
                if (_source != _sources) _gone.Append('\n');
                _gone.Append(mark.Gone);
            }
            _length += mark.Length;
            _end = passed + mark.Length;
            _source = _sources;
            return;
        }
        Finish();
        (_open, _at, _length, _gone, _end, _source, _text) = (revision, at, mark.Length, mark.Gone, passed + mark.Length, _sources, text);
    }

    /// <summary>A text that was put in is known only as long as its block is at hand; one that was taken out may go on in the next.</summary>
    private void Close(int length)
    {
        if (_open is not null && (_gone is null || _end < _passed + length)) Finish();
    }

    private void Finish()
    {
        if (_open is not { } open) return;
        _open = null;
        var text = _gone is not null ? Whole(_gone.ToString()) : _text is not null && _at is { } at && at.Offset + _length <= _text.Length ? _text.Substring(at.Offset, _length) : "";
        if (_gone is not null) text = text.TrimEnd('\n');
        _gone = null;
        if (text.Length == 0) return;
        _context.Held(120);
        if (open.Author?.Length > LongestName) _context.Characters(open.Author.Length); // one name in the file may stand in a million changes
        _changes.Add(new(open.Kind, text) { Author = open.Author, Date = open.Date, At = _at });
    }

    /// <summary>The text with a sign for every half of a letter that has lost its other half: some of the letters may not have been deleted.</summary>
    public static string Whole(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF')) return text;
        var signs = text.ToCharArray();
        for (var i = 0; i < signs.Length; i++)
            if (char.IsHighSurrogate(signs[i]) && i + 1 < signs.Length && char.IsLowSurrogate(signs[i + 1])) i++;
            else if (char.IsSurrogate(signs[i])) signs[i] = '\uFFFD';
        return new(signs);
    }

    private List<Comment> Comments()
    {
        var threads = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < _remarks.Count; i++) if (_remarks[i].Remark.Thread is { } thread) threads.TryAdd(thread, i);
        var comments = new List<Comment>(_remarks.Count);
        var cells = Addressed();
        for (var i = 0; i < _remarks.Count; i++)
        {
            _context.Work(4);
            _context.Held(200);
            var (remark, page, blocks) = _remarks[i];
            var first = i;
            var steps = 0;
            for (; steps < DeepestThread && _remarks[first].Remark.Parent is { } parent && threads.TryGetValue(parent, out var above) && above != first; steps++) first = above;
            if (steps == DeepestThread) first = i; // they answer each other
            var place = remark.Id is { } id ? _places.GetValueOrDefault(id) : default;
            if (remark.Range is { } range && _places.TryGetValue(range, out var around)) (place.From, place.To) = (around.From, around.To);
            // Without its end, or with the end in front, only a place is left. An answer is about what the first comment is about, and Word writes that for each.
            var from = place.From ?? place.Here;
            var to = place.From is null ? from : place.To ?? from;
            if (from is { } a && to is { } b && Before(b, a)) to = from;
            if (remark.Address is { } address && page is { } sheet && cells.TryGetValue((sheet, address), out var cell)) (from, to) = cell;
            if (remark.Author?.Length > LongestName) _context.Characters(remark.Author.Length);
            comments.Add(new(remark.Text ?? Text(blocks))
            {
                Author = remark.Author, Date = remark.Date, IsResolved = remark.Resolved || _remarks[first].Remark.Resolved, ReplyTo = first == i ? null : first, Page = page, Address = remark.Address,
                From = from, To = to, Blocks = blocks,
            });
        }
        return comments;
    }

    /// <summary>The cells of sheets that comments name by their addresses.</summary>
    private Dictionary<(int Page, string Address), (TextPosition From, TextPosition To)> Addressed()
    {
        var found = new Dictionary<(int, string), (TextPosition, TextPosition)>();
        var wanted = new HashSet<(int, string)>();
        foreach (var (remark, page, _) in _remarks) if (remark.Address is { } address && page is { } sheet) wanted.Add((sheet, address));
        if (wanted.Count == 0) return found;
        for (var i = 0; i < _blocks.Count; i++)
        {
            if (_blocks[i] is not Table { Page: { } page } table) continue;
            _context.Work(table.Cells.Count);
            foreach (var cell in table.Cells)
                if (cell.Address is { } address && wanted.Contains((page, address)))
                    found.TryAdd((page, address), (new(i, 0) { Row = cell.Row, Column = cell.Column }, new(i, cell.Text.Length) { Row = cell.Row, Column = cell.Column }));
        }
        return found;
    }

    private string Text(List<int> blocks)
    {
        if (blocks.Count == 0) return "";
        if (blocks.Count == 1 && _blocks[blocks[0]] is TextBlock { } only) return only.Text;
        return TableBuilder.Flat([.. blocks.Select(b => _blocks[b])], _context).Text;
    }

    private static bool Before(in TextPosition one, in TextPosition other) =>
        (one.Block, one.Row ?? 0, one.Column ?? -1, one.Offset).CompareTo((other.Block, other.Row ?? 0, other.Column ?? -1, other.Offset)) < 0;
}
