namespace Skan;

/// <summary>Gives every page what stands on it, in one walk through the document.</summary>
internal sealed class PageSplit
{
    /// <summary>A block of a page and where it comes from: the index of the block, and which of its characters.</summary>
    private readonly record struct Piece(Block Block, int Origin, int Start);

    private sealed class Sheet(DocumentPage page)
    {
        public DocumentPage Page => page;
        public List<Piece> Pieces { get; } = [];

        /// <summary>What goes on from the page before, until its place is found.</summary>
        public List<Piece> Waiting { get; } = [];
    }

    private readonly Document _document;
    private readonly List<Sheet> _sheets = [];
    private readonly Dictionary<int, Sheet> _known = [];

    public PageSplit(Document document)
    {
        _document = document;
        foreach (var page in document.Pages)
        {
            var sheet = new Sheet(page);
            if (_known.TryAdd(page.Number, sheet)) _sheets.Add(sheet);
        }
    }

    public IReadOnlyList<Document> Split()
    {
        var pieces = new List<(int? Page, Piece Piece)>();
        var here = _sheets[0]; // a block without a page stays with the one before it
        for (var i = 0; i < _document.Blocks.Count; i++)
        {
            pieces.Clear();
            Cut(_document.Blocks[i], i, pieces);
            for (var k = 0; k < pieces.Count; k++)
            {
                var (page, piece) = pieces[k];
                var sheet = page is { } number && _known.TryGetValue(number, out var known) ? known : here;
                if (k > 0 && sheet != here)
                {
                    sheet.Waiting.Add(piece);
                    continue;
                }
                if (k == 0) here = sheet;
                Settle(sheet, piece.Block.Role);
                sheet.Pieces.Add(piece);
            }
        }
        foreach (var sheet in _sheets) Settle(sheet, BlockRole.PageFooter);

        var hidden = _document.Hidden.ToLookup(h => h.Page);
        var warnings = _document.Warnings.ToLookup(w => w.Page);
        var signatures = _document.Signatures.ToLookup(s => s.Page);
        var changes = new Dictionary<Sheet, List<Change>>();
        var comments = new Dictionary<Sheet, List<Comment>>();
        if (_document.Changes.Count + _document.Comments.Count > 0) Remarks(changes, comments);
        return
        [
            .. _sheets.Select(s => _document with
            {
                Blocks = [.. s.Pieces.Select(p => p.Block)], Pages = [s.Page], Hidden = [.. hidden[s.Page.Number]], Warnings = [.. warnings[s.Page.Number]], Attachments = [], Signatures = [.. signatures[s.Page.Number]],
                Changes = changes.GetValueOrDefault(s) ?? [], Comments = comments.GetValueOrDefault(s) ?? [],
            }),
        ];
    }

    /// <summary>
    /// Puts what goes on from the page before in front of a block with this role: a paragraph under the head of the page, a note before its next note or the foot.
    /// </summary>
    private static void Settle(Sheet sheet, BlockRole next)
    {
        if (sheet.Waiting.Count == 0 || next == BlockRole.PageHeader) return;
        foreach (var piece in sheet.Waiting)
            if (IsReady(piece)) sheet.Pieces.Add(piece);
        sheet.Waiting.RemoveAll(IsReady);

        bool IsReady(Piece piece) => piece.Block.Role != BlockRole.Footnote || next is BlockRole.Footnote or BlockRole.PageFooter;
    }

    private static void Cut(Block block, int origin, List<(int?, Piece)> to)
    {
        if (block is TextBlock { Parts: { Count: > 1 } parts } text && parts.Any(p => p.Area.Page != parts[0].Area.Page)) Cut(text, origin, to);
        else if (block is Table { LastPage: { } last } table && last != table.Page) Cut(table, origin, to);
        else to.Add((block.Page, new(block, origin, 0)));
    }

    private static void Cut(TextBlock text, int origin, List<(int?, Piece)> to)
    {
        var (parts, spans) = (text.Parts, text.Spans);
        var first = 0; // of the spans that may still matter
        for (int from = 0, end; from < parts.Count; from = end)
        {
            var page = parts[from].Area.Page;
            for (end = from + 1; end < parts.Count && parts[end].Area.Page == page;) end++;
            // Between two parts there is at most a space, but whatever there is stays with the part before it.
            int start = from == 0 ? 0 : parts[from].Start, stop = end == parts.Count ? text.Text.Length : parts[end].Start;
            if (stop <= start) continue;
            var length = end == parts.Count ? stop - start : text.Text.AsSpan(start, stop - start).TrimEnd().Length;
            var own = new List<TextSpan>();
            while (first < spans.Count && spans[first].Start + spans[first].Length <= start) first++;
            for (var s = first; s < spans.Count && spans[s].Start < start + length; s++)
            {
                int left = Math.Max(spans[s].Start, start), right = Math.Min(spans[s].Start + spans[s].Length, start + length);
                if (right > left) own.Add(spans[s] with { Start = left - start, Length = right - left });
            }
            var words = text.Text.Substring(start, length);
            // The number of an item is not printed again where it goes on.
            var piece = from > 0 && text is ListItem ? new Paragraph(words) { Role = text.Role, IsRecognized = text.IsRecognized, Confidence = text.Confidence } : text with { Text = words };
            to.Add((page, new(piece with
            {
                Spans = own, Page = page, Bounds = parts[from].Area.Bounds,
                Parts = end - from == 1 ? [] : [.. parts.Skip(from).Take(end - from).Select(p => p with { Start = p.Start - start })],
            }, origin, start)));
        }
    }

    private static void Cut(Table table, int origin, List<(int?, Piece)> to)
    {
        // A cell without a page is on the first one of the table, which it has to say itself once it stands on another.
        var header = table.Cells.Where(c => c.Row < table.HeaderRows).Select(c => c with { Page = c.Page ?? table.Page }).ToList();
        foreach (var cells in table.Cells.GroupBy(c => c.Page ?? table.Page).OrderBy(g => g.Key))
        {
            var own = cells.ToList();
            var isHeaded = own.Any(c => c.Row < table.HeaderRows) || header.Count > Math.Max(50, own.Count); // a header longer than the page would make much out of little
            var one = table.Only(isHeaded ? own : [.. header, .. own]);
            var places = own.Select(c => c.Bounds).OfType<Bounds>().ToList();
            to.Add((cells.Key, new(one with { Page = cells.Key, LastPage = null, Bounds = places.Count > 0 ? places.Aggregate((a, b) => a.Union(b)) : null }, origin, 0)));
        }
        if (table.Cells.Count == 0) to.Add((table.Page, new(table, origin, 0)));
    }

    /// <summary>Changes and comments go with the text they are about.</summary>
    private void Remarks(Dictionary<Sheet, List<Change>> changes, Dictionary<Sheet, List<Comment>> comments)
    {
        var places = new Dictionary<int, List<(Sheet Sheet, int Index, Piece Piece)>>();
        foreach (var sheet in _sheets)
            for (var i = 0; i < sheet.Pieces.Count; i++)
            {
                var piece = sheet.Pieces[i];
                if (!places.TryGetValue(piece.Origin, out var list)) places[piece.Origin] = list = [];
                list.Add((sheet, i, piece));
            }
        foreach (var change in _document.Changes)
        {
            var (sheet, at) = Find(change.At);
            Of(changes, sheet ?? _sheets[0]).Add(change with { At = at });
        }
        var moved = new (Sheet Sheet, int Index)[_document.Comments.Count];
        for (var i = 0; i < moved.Length; i++)
        {
            var comment = _document.Comments[i];
            var (sheet, from) = Find(comment.From);
            sheet ??= comment.Page is { } page && _known.TryGetValue(page, out var known) ? known : comment.Blocks.Count > 0 ? Find(new(comment.Blocks[0], 0)).Sheet : null;
            sheet ??= _sheets[0];
            var (last, to) = Find(comment.To);
            // What goes on over the page is told as far as this page goes.
            if (from is not null && last is not null && last != sheet) to = sheet.Pieces[^1].Block switch { TextBlock end => new(sheet.Pieces.Count - 1, end.Text.Length), Table => new(sheet.Pieces.Count - 1, 1), _ => new(sheet.Pieces.Count - 1, 0) };
            if (from is null || to is null) (from, to) = (null, null);
            int? parent = comment.ReplyTo is { } reply && reply >= 0 && reply < i && moved[reply].Sheet == sheet ? moved[reply].Index : null;
            var list = Of(comments, sheet);
            moved[i] = (sheet, list.Count);
            list.Add(comment with
            {
                From = from, To = to, ReplyTo = parent,
                Blocks = [.. comment.Blocks.SelectMany(b => places.GetValueOrDefault(b) ?? []).Where(p => p.Sheet == sheet).Select(p => p.Index)],
            });
        }

        (Sheet? Sheet, TextPosition? At) Find(TextPosition? position)
        {
            if (position is not { } at || !places.TryGetValue(at.Block, out var pieces)) return (null, null);
            var (sheet, index, piece) = pieces.LastOrDefault(p => p.Piece.Start <= at.Offset, pieces[0]);
            return (sheet, piece.Block switch
            {
                Table when pieces.Count > 1 => null, // rows of a table that was cut have other numbers now
                TextBlock text => at with { Block = index, Offset = Math.Clamp(at.Offset - piece.Start, 0, text.Text.Length) },
                _ => at with { Block = index },
            });
        }

        static List<T> Of<T>(Dictionary<Sheet, List<T>> all, Sheet sheet)
        {
            if (!all.TryGetValue(sheet, out var list)) all[sheet] = list = [];
            return list;
        }
    }
}
