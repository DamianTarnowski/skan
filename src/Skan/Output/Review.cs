using System.Globalization;
using System.Text;

namespace Skan.Output;

/// <summary>
/// Puts tracked changes and comments into Markdown where they stand. The document may have been made by hand or have other blocks than when it was read, so a place that is not there is no
/// mistake: what belongs to it is written at the end.
/// </summary>
internal sealed class Review
{
    private const int LongestQuote = 120;

    /// <summary>Something to be written at a place in a text: around a stretch of it when it has a length, otherwise between two signs.</summary>
    public readonly record struct Piece(int Offset, int Rank, int Number, Change? Change, Comment? Comment, bool IsRow = false);

    private readonly Document _document;
    private readonly ILookup<int, Comment> _answers;
    private readonly Dictionary<Comment, int> _indexes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, List<(int Row, int Column, Piece Piece)>> _pieces = [];
    private readonly Dictionary<int, List<Piece>> _beside = []; // tables: what stood in front of them, with offset 0, or behind
    private readonly Dictionary<int, Comment?> _comments = []; // blocks of comments: the one to be written there, or null when it stands elsewhere
    private readonly List<Piece> _rest = [];

    public Review(Document document, MarkdownOptions options)
    {
        _document = document;
        var comments = document.Comments;
        _answers = comments.Where(c => IsAnswer(c)).ToLookup(c => c.ReplyTo!.Value);
        for (var i = 0; i < comments.Count; i++) _indexes.TryAdd(comments[i], i);
        var number = 0;
        foreach (var comment in comments)
        {
            var isAnswer = IsAnswer(comment);
            var placed = isAnswer || comment.To is { } to && Place(to, new(to.Offset, 1, number++, null, comment));
            foreach (var index in comment.Blocks)
                if (index >= 0 && index < document.Blocks.Count && document.Blocks[index] is { Role: BlockRole.Comment } and not Picture)
                {
                    _comments[index] = placed ? null : comment;
                    placed = true;
                }
            if (!placed) _rest.Add(new(0, 1, number++, null, comment));
        }
        foreach (var change in document.Changes)
            if (change.At is not { } at || !Place(at, new(at.Offset, change.Length > 0 ? 2 : 0, number++, change, null, at is { Row: not null, Column: null }))) _rest.Add(new(0, 0, number++, change, null));
        foreach (var list in _pieces.Values) list.Sort(static (a, b) => (a.Row, a.Column, a.Piece.Offset, a.Piece.Rank, a.Piece.Number).CompareTo((b.Row, b.Column, b.Piece.Offset, b.Piece.Rank, b.Piece.Number)));

        bool IsAnswer(Comment comment) => comment.ReplyTo is { } first && first >= 0 && first < comments.Count && comments[first].ReplyTo is null;

        // What belongs to a block that nobody asked for goes with it.
        bool Place(TextPosition at, Piece piece)
        {
            if (at.Block < 0 || at.Block >= document.Blocks.Count) return false;
            var block = document.Blocks[at.Block];
            if (options.LeavesOut(block)) return true;
            if (block.Role == BlockRole.Comment) return false;
            if (block is Table && at.Row is null)
            {
                if (!_beside.TryGetValue(at.Block, out var beside)) _beside[at.Block] = beside = [];
                beside.Add(piece);
                return true;
            }
            if (block is Table { Cells.Count: 0 }) return false;
            if (!_pieces.TryGetValue(at.Block, out var list)) _pieces[at.Block] = list = [];
            list.Add(block is Table ? (at.Row!.Value, at.Column ?? -1, piece) : (0, 0, piece));
            return true;
        }
    }

    /// <summary>What is written although no place for it is left.</summary>
    public IReadOnlyList<Piece> Rest => _rest;

    /// <summary>Whether the block is a part of a comment, and the comment, when it is to be written here.</summary>
    public bool IsComment(int block, out Comment? comment) => _comments.TryGetValue(block, out comment);

    /// <summary>What stood in front of a table or behind it.</summary>
    public IEnumerable<Piece> Beside(int table, bool behind) => _beside.TryGetValue(table, out var pieces) ? pieces.Where(p => p.Offset > 0 == behind) : [];

    /// <summary>What stands in a block of text, in order; null when there is nothing.</summary>
    public List<Piece>? Of(int block) => _pieces.TryGetValue(block, out var pieces) ? pieces.ConvertAll(static p => p.Piece) : null;

    /// <summary>A table with what stands in its cells. Cells that are empty now but have something to show are added to it, and rows that are gone are shown in the cell after them.</summary>
    public (Table Table, Dictionary<int, List<Piece>> Pieces)? Of(int block, Table table)
    {
        if (!_pieces.TryGetValue(block, out var pieces)) return null;
        var cells = new List<TableCell>(table.Cells.Count);
        var of = new Dictionary<int, List<Piece>>();
        var next = 0;
        var waiting = new List<Piece>();
        var steps = table.Cells.Any(c => c.RowSpan > 1) ? 1_000_000 : 0;
        foreach (var (row, column, piece) in pieces)
        {
            while (next < table.Cells.Count && table.Cells[next] is var cell && (cell.Row < row || cell.Row == row && cell.Column < column)) Add(table.Cells[next++]);
            if (column < 0) waiting.Add(piece);
            else if (next < table.Cells.Count && table.Cells[next] is var here && here.Row == row && here.Column == column)
            {
                Add(here);
                next++;
                To(cells.Count - 1).Add(piece);
            }
            else if (cells.Count > 0 && cells[^1] is var last && last.Row == row && last.Column + (long)last.ColumnSpan > column) To(cells.Count - 1).Add(piece); // the cell just added, or one that covers the place
            else if (row >= table.RowCount || column >= table.ColumnCount) waiting.Add(piece);
            else if (Above(row, column) is >= 0 and var above) To(above).Add(piece with { Offset = int.MaxValue });
            else
            {
                Add(new(row, column, ""));
                To(cells.Count - 1).Add(piece);
            }
        }
        while (next < table.Cells.Count) Add(table.Cells[next++]);
        foreach (var piece in waiting) To(cells.Count - 1).Add(piece with { Offset = int.MaxValue });
        return (table with { Cells = cells }, of);

        // The cell that covers a place from a row above. It is looked for only so long, for a table may have a million of them.
        int Above(int row, int column)
        {
            for (var i = cells.Count - 1; i >= 0 && steps > 0; i--, steps--)
                if (cells[i] is { RowSpan: > 1 } tall && tall.Row < row && tall.Row + (long)tall.RowSpan > row && tall.Column <= column && tall.Column + (long)tall.ColumnSpan > column) return i;
            return -1;
        }

        void Add(TableCell cell)
        {
            cells.Add(cell);
            if (waiting.Count == 0) return;
            To(cells.Count - 1).AddRange(waiting.Select(static p => p with { Offset = 0 }));
            waiting.Clear();
        }

        List<Piece> To(int cell) => of.TryGetValue(cell, out var list) ? list : of[cell] = [];
    }

    /// <summary>Writes a text with the pieces that stand in it.</summary>
    public void Write(StringBuilder to, string text, IReadOnlyList<TextSpan> spans, List<Piece> pieces, bool styles, bool cell = false, bool html = false)
    {
        int at = 0, first = 0;
        foreach (var piece in pieces)
        {
            var from = Math.Clamp(piece.Offset, at, text.Length);
            Part(at, from);
            at = from;
            if (piece.Change is { Length: > 0 } change)
            {
                var end = (int)Math.Min((long)piece.Offset + change.Length, text.Length);
                if (end <= at) continue;
                Open(to, change, false);
                Part(at, end, isInside: true);
                to.Append("</ins>");
                at = end;
            }
            else Write(to, piece, cell, html);
        }
        Part(at, text.Length);

        // Between our tags nothing is written as code, in which a tag of the file could not be told from ours, and no empty line, which would end the paragraph and leave the tag open.
        void Part(int from, int end, bool isInside = false)
        {
            if (end <= from) return;
            while (first < spans.Count && (long)spans[first].Start + spans[first].Length <= from) first++;
            var own = new List<TextSpan>();
            for (var i = first; i < spans.Count && spans[i].Start < end; i++)
            {
                int start = Math.Max(spans[i].Start, from), stop = (int)Math.Min((long)spans[i].Start + spans[i].Length, end);
                if (stop > start) own.Add(spans[i] with { Start = start - from, Length = stop - start, Style = isInside ? spans[i].Style & ~TextStyle.Code : spans[i].Style });
            }
            if (html) Inline.Html(to, text[from..end], own, styles); else Inline.Markdown(to, text[from..end], own, styles, cell || isInside && text.AsSpan(from, end - from).Contains('\n'));
        }
    }

    /// <summary>Writes a text that is gone, or a comment with its answers.</summary>
    public void Write(StringBuilder to, in Piece piece, bool cell, bool html)
    {
        if (piece.Change is { } change)
        {
            Open(to, change, piece.IsRow);
            Said(to, change.Text, cell, html);
            to.Append(change.Kind is ChangeKind.Inserted or ChangeKind.MovedTo ? "</ins>" : "</del>");
        }
        else if (piece.Comment is { } comment) Write(to, comment, cell, html);
    }

    public void Write(StringBuilder to, Comment comment, bool cell = false, bool html = false)
    {
        to.Append("<comment");
        Attribute(to, "author", comment.Author);
        Attribute(to, "date", comment.Date);
        if (comment.IsResolved) Attribute(to, "resolved", "yes");
        Attribute(to, "cell", comment.Address);
        if (_document.TextOf(comment, LongestQuote) is { Length: > 0 } about) Attribute(to, "on", about);
        to.Append('>');
        Said(to, comment.Text, cell, html);
        if (comment.ReplyTo is null)
            foreach (var answer in _answers[_indexes[comment]])
            {
                to.Append("<reply");
                Attribute(to, "author", answer.Author);
                Attribute(to, "date", answer.Date);
                to.Append('>');
                Said(to, answer.Text, cell, html);
                to.Append("</reply>");
            }
        to.Append("</comment>");
    }

    private static void Open(StringBuilder to, Change change, bool isRow)
    {
        to.Append(change.Kind is ChangeKind.Inserted or ChangeKind.MovedTo ? "<ins" : "<del");
        if (change.Kind == ChangeKind.MovedFrom) Attribute(to, "moved", "away");
        if (change.Kind == ChangeKind.MovedTo) Attribute(to, "moved", "here");
        if (isRow) Attribute(to, "whole", "row");
        Attribute(to, "author", change.Author);
        Attribute(to, "date", change.Date);
        to.Append('>');
    }

    /// <summary>Words of the file between two tags of ours. They can neither end the tag, nor the line, nor the cell.</summary>
    private static void Said(StringBuilder to, string text, bool cell, bool html)
    {
        text = text.Replace("\t", " | ");
        if (html)
        {
            Inline.Html(to, text, [], false);
            return;
        }
        for (int from = 0, end; from <= text.Length; from = end + 1)
        {
            end = text.IndexOf('\n', from) is >= 0 and var line ? line : text.Length;
            if (from > 0) to.Append("<br>");
            Inline.Markdown(to, text[from..end], [], false, cell);
        }
    }

    private static void Attribute(StringBuilder to, string name, DateTimeOffset? date)
    {
        if (date is { } time) Attribute(to, name, time.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture));
    }

    private static void Attribute(StringBuilder to, string name, string? value)
    {
        if (value is null) return;
        to.Append(' ').Append(name).Append("=\"");
        foreach (var c in value)
            switch (c)
            {
                case '<': to.Append("&lt;"); break;
                case '>': to.Append("&gt;"); break;
                case '&': to.Append("&amp;"); break;
                case '"': to.Append("&quot;"); break;
                case '|': to.Append("&#124;"); break; // would end a cell
                case '`': to.Append("&#96;"); break; // would begin code, in which a tag is none
                default: to.Append(char.IsWhiteSpace(c) || char.IsControl(c) ? ' ' : c); break;
            }
        to.Append('"');
    }
}
