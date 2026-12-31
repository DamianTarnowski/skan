using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>What RTF says about a paragraph, as far as it matters. A group gives its own back when it ends.</summary>
internal record struct RtfParagraph
{
    public int Style { get; set; }
    /// <summary>Level in the outline from 0; 9 is ordinary text.</summary>
    public int? Outline { get; set; }
    public int List { get; set; }
    public int Level { get; set; }
    public bool InTable { get; set; }
    /// <summary>How deep the table lies in others, from 1; null when it is not said.</summary>
    public int? Depth { get; set; }
    /// <summary>Colour behind the paragraph.</summary>
    public int? Behind { get; set; }
}

/// <summary>One run of paragraphs of an RTF file: the text itself, a note, a header, a box. It collects letters and turns them into blocks where a paragraph, a cell or a row ends.</summary>
internal sealed class RtfStory(ReadContext context, RtfHead head, List<Block> to, BlockRole role)
{
    private const int MostNested = 16, MostEdges = 10_000;

    /// <summary>The cells of a row as \trowd and what follows it define them. The definition holds until the next one, however many rows end meanwhile.</summary>
    private sealed class Row
    {
        public List<int> Edges { get; } = [0];
        public List<int> Merged { get; } = [];
        public int Next { get; set; }
        public bool Header { get; set; }
        public bool Used { get; set; }
        /// <summary>Edges and merges of as many cells as the last row had.</summary>
        public (IReadOnlyList<int> Edges, IReadOnlyList<int> Merged)? Fitted { get; set; }

        public bool Same(Row other) => Header == other.Header && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Edges).SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(other.Edges))
            && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Merged).SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(other.Merged));
    }

    /// <summary>The row that is being defined, and the last one that was used. Word defines every row anew, mostly in the same words, and then they are one.</summary>
    private sealed class Rows
    {
        public Row Now { get; private set; } = new();
        private Row? _last, _spare;

        public void Start()
        {
            Now = _spare ?? new();
            _spare = null;
        }

        public Row Use()
        {
            if (_last is { } last && !ReferenceEquals(Now, last) && Now.Same(last))
            {
                _spare = Now;
                (_spare.Header, _spare.Next) = (false, 0);
                _spare.Edges.Clear();
                _spare.Edges.Add(0);
                _spare.Merged.Clear();
                Now = last;
            }
            Now.Used = true;
            return _last = Now;
        }
    }

    private sealed class Table
    {
        public List<EdgeRow> Rows { get; } = [];
        public List<(string Text, IReadOnlyList<TextSpan> Spans, IReadOnlyList<TextMark> Marks)> Cells { get; set; } = [];
        public List<Block> Cell { get; } = [];
        /// <summary>What lay in the first cell: a table of one cell is a frame around text.</summary>
        public List<Block>? First { get; set; }
        /// <summary>What stands after the last text of the last cell and is gone.</summary>
        public List<TextMark>? Rest { get; set; }
    }

    private readonly TextBuilder _text = new();
    private readonly StringBuilder _unseen = new();
    private readonly List<TextMark> _loose = []; // of paragraphs that have no text any more; the next one in the same cell takes them
    private readonly List<Table> _tables = [];
    private HiddenReason _reason;
    private readonly Rows _row = new(), _inner = new(); // of the outermost table, and of those inside it
    private string? _mark;
    private bool _marked;

    public BlockRole Role => role;

    public List<Block> Blocks => to;

    /// <summary>Boxes and pictures that hang in the paragraph; they come after it, or after the table.</summary>
    public List<Block> After { get; } = [];

    /// <summary>Whether something was drawn that may lie behind the text.</summary>
    public bool Floating { get; set; }

    /// <summary>Colour of the paper; null when it cannot be told.</summary>
    public int? Paper { get; set; } = role is BlockRole.Body or BlockRole.Footnote or BlockRole.Comment ? 0xFFFFFF : null;

    /// <summary>The number in front of the next paragraph, as the file wrote it for programs that do not count. Null inside: a bullet.</summary>
    public void Mark(string text)
    {
        text = text.Trim();
        (_marked, _mark) = (text.Length > 0, text.AsSpan().ContainsAny(Letters) || text.Any(char.IsLetterOrDigit) ? text : null);
    }

    private static readonly System.Buffers.SearchValues<char> Letters = System.Buffers.SearchValues.Create("0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");

    /// <summary>Takes a text that was deleted while changes were tracked.</summary>
    public void Gone(ReadOnlySpan<char> text, Revision revision)
    {
        context.Characters(text.Length);
        _text.Gone(context, revision, text);
    }

    /// <summary>Notes where the text a comment is about begins or ends.</summary>
    public void Comment(MarkKind kind, string id) => _text.Comment(context, kind, id);

    public void Put(ReadOnlySpan<char> text, in Look look, string? link, in RtfParagraph paragraph, Revision? change = null)
    {
        if (text.IsEmpty) return;
        context.Characters(text.Length);
        var blank = text.IsWhiteSpace();
        // The shade of a cell may be told only after its text, so what is behind it cannot be told in a table.
        var behind = paragraph.Behind ?? (Floating || paragraph.InTable || _tables.Count > 0 ? Look.Unknown : Paper ?? Look.Unknown);
        if (look.Unseen(behind) is { } why && (why == HiddenReason.Marked || !blank))
        {
            if (why != _reason) Reveal();
            _reason = why;
            _unseen.Append(text);
            if (!context.KeepHidden) return;
        }
        else if (_unseen.Length > 0 && !blank) Reveal();
        var from = _text.Length;
        _text.Text.Append(text);
        _text.Mark(from, look.Style, link);
        if (change is not null) _text.Changed(context, from, change);
    }

    /// <summary>The number of a note, in the text or in front of the note.</summary>
    public void Number(string number, bool space, Revision? change = null)
    {
        context.Characters(number.Length);
        var from = _text.Length;
        _text.Append(number, TextStyle.Superscript);
        if (change is not null) _text.Changed(context, from, change);
        if (space) _text.Text.Append(' ');
    }

    /// <summary>Whether a space would only double the one that is there.</summary>
    public bool AfterSpace => _text.Length > 0 && _text.Text[^1] == ' ';

    private void Reveal()
    {
        if (_unseen.Length > 0) context.Hide(_unseen.ToString().Trim(), _reason);
        _unseen.Clear();
    }

    public void StartRow(bool inner)
    {
        (inner ? _inner : _row).Start();
    }

    /// <summary>The definition a word is about. One that rows were already made of is not changed under them.</summary>
    private Row Defined(bool inner)
    {
        var rows = inner ? _inner : _row;
        if (rows.Now.Used) rows.Start();
        return rows.Now;
    }

    public void LeftEdge(bool inner, int place) => Defined(inner).Edges[0] = place;

    public void HeaderRow(bool inner) => Defined(inner).Header = true;

    public void Merge(bool inner, int how) => Defined(inner).Next |= how;

    public void RightEdge(bool inner, int place)
    {
        var row = Defined(inner);
        if (row.Merged.Count >= MostEdges) return;
        // An edge to the left of the one before makes no sense; the cell is there all the same.
        row.Edges.Add(Math.Max(place, row.Edges[^1] + 1));
        row.Merged.Add(row.Next);
        row.Next = 0;
    }

    /// <summary>The table a paragraph lies in, from 1, or 0. A row that has begun goes on until it ends, even where its paragraphs do not say that they are in a table.</summary>
    private int DepthOf(in RtfParagraph paragraph)
    {
        var depth = Math.Clamp(paragraph.Depth ?? (paragraph.InTable ? 1 : 0), 0, MostNested);
        return depth == 0 && _tables is [{ Cells.Count: > 0 }, ..] ? 1 : depth;
    }

    /// <summary>Ends the paragraph.</summary>
    public void End(in RtfParagraph paragraph) => End(paragraph, DepthOf(paragraph));

    private void End(in RtfParagraph paragraph, int depth)
    {
        Reveal();
        var (text, spans) = _text.Take(out _, out var marks);
        Close(depth);
        if (depth > 0 && _tables.Count == 0 && _loose.Count > 0)
        {
            to.Add(new Trace([.. _loose]) { Role = role }); // it stood in front of the table and not in its first cell
            _loose.Clear();
        }
        while (_tables.Count < depth) _tables.Add(new());
        var target = depth > 0 ? _tables[^1].Cell : to;
        // Every paragraph of a list is counted, also when the file wrote its number itself: the next one may come without.
        string? mark = null;
        var item = paragraph.List > 0 && head.Numbering.Next(ListNumbers.Plain(paragraph.List), paragraph.Level, out mark, text.Length > 0);
        if (_marked && !(item && mark is null)) (item, mark) = (true, _mark); // a bullet may be a letter, such as an "o"
        if (text.Length == 0) _loose.AddRange(marks);
        else
        {
            if (_loose.Count > 0)
            {
                marks = [.. _loose.Select(static m => m with { At = 0 }), .. marks];
                _loose.Clear();
            }
            context.Work(8);
            if (mark is not null) context.Characters(mark.Length);
            var heading = paragraph.Outline is { } outline ? outline is >= 0 and < 9 ? outline + 1 : null : head.HeadingOf(paragraph.Style);
            spans = Plain(spans, head.LookOf(paragraph.Style), heading is null ? 0 : text.Length);
            target.Add(heading is { } level ? Heading(text, spans, Math.Clamp(level, 1, 6), mark, marks)
                : item ? new ListItem(text) { Spans = spans, Level = Math.Clamp(paragraph.Level, 0, 8), Marker = mark, Role = role, Marks = marks }
                : new Paragraph(text) { Spans = spans, Role = role, Marks = marks });
        }
        (_marked, _mark) = (false, null);
        if (depth > 0 || After.Count == 0) return;
        to.AddRange(After);
        After.Clear();
    }

    /// <summary>RTF repeats the look of a style in every paragraph. In a paragraph that is bold as a whole because of its style nothing stands out; nor does it in a heading.</summary>
    private static IReadOnlyList<TextSpan> Plain(IReadOnlyList<TextSpan> spans, TextStyle usual, int heading)
    {
        usual &= TextStyle.Bold | TextStyle.Italic;
        if (heading > 0 && spans.Count > 0)
        {
            var bold = 0;
            foreach (var span in spans) if (span.Style.HasFlag(TextStyle.Bold)) bold += span.Length;
            if (bold >= heading) usual |= TextStyle.Bold;
        }
        if (usual == 0 || spans.Count == 0) return spans;
        var kept = new List<TextSpan>(spans.Count);
        foreach (var span in spans) if (span with { Style = span.Style & ~usual } is var left && (left.Style != 0 || left.Link is not null)) kept.Add(left);
        return kept;
    }

    private Heading Heading(string text, IReadOnlyList<TextSpan> spans, int level, string? mark, IReadOnlyList<TextMark> marks)
    {
        text = text.Replace('\n', ' ');
        return mark is null ? new(text, level) { Spans = spans, Role = role, Marks = marks }
            : new(mark + " " + text, level) { Spans = [.. spans.Select(s => s with { Start = s.Start + mark.Length + 1 })], Role = role, Marks = TextBuilder.Moved(marks, mark.Length + 1) };
    }

    public void EndCell(in RtfParagraph paragraph, bool inner)
    {
        End(paragraph, inner ? Math.Max(2, DepthOf(paragraph)) : 1);
        _tables[^1].Cells.Add(Taken(_tables[^1]));
    }

    public void EndRow(in RtfParagraph paragraph, bool inner)
    {
        var depth = inner ? Math.Max(2, DepthOf(paragraph)) : 1;
        if (_text.Length > 0 || _unseen.Length > 0) End(paragraph, depth); else Close(depth);
        if (_tables.Count < depth) return; // the end of a row that never began
        var table = _tables[^1];
        if (table.Cell.Count > 0) table.Cells.Add(Taken(table));
        if (table.Cells.Count == 0) return;
        var row = (inner ? _inner : _row).Use();
        table.Rows.Add(Fitted(table.Cells, row));
        table.Cells = [];
    }

    /// <summary>Makes the cells of a row and their edges agree in number.</summary>
    private EdgeRow Fitted(List<(string Text, IReadOnlyList<TextSpan> Spans, IReadOnlyList<TextMark> Marks)> cells, Row row)
    {
        if (row.Merged.Count == 0) return new(cells, null, null, row.Header);
        context.Work(cells.Count);
        if (row.Fitted is not { } fitted || fitted.Merged.Count != cells.Count)
        {
            // The same row is often used again and again, so what was made to fit is kept.
            var count = Math.Min(cells.Count, row.Merged.Count);
            var more = Enumerable.Range(1, cells.Count - count);
            fitted = cells.Count == row.Merged.Count ? (row.Edges, row.Merged) : ([.. row.Edges.Take(count + 1), .. more.Select(i => row.Edges[count] + i * 100)], [.. row.Merged.Take(count), .. more.Select(_ => 0)]);
            row.Fitted = fitted;
        }
        var (edges, merged) = fitted;
        // Text in a cell that only goes on with the one before is not shown by Word; it stays all the same.
        for (int i = 0, next; i < cells.Count; i = next)
        {
            for (next = i + 1; next < cells.Count && (merged[next] & 3) == EdgeRow.WithBefore;) next++;
            if (!cells.Slice(i, next - i).Skip(1).Any(static c => c.Text.Length > 0)) continue;
            var whole = new TextBuilder();
            for (var j = i; j < next; j++)
            {
                if (cells[j].Text.Length == 0) continue;
                if (whole.Length > 0) whole.Text.Append('\n');
                whole.Append(cells[j].Text, cells[j].Spans, cells[j].Marks, context);
                cells[j] = ("", [], []);
            }
            var (text, spans) = whole.Take(out _, out var marks);
            cells[i] = (text, spans, marks);
        }
        return new(cells, edges, merged, row.Header);
    }

    private (string, IReadOnlyList<TextSpan>, IReadOnlyList<TextMark>) Taken(Table table)
    {
        if (table is { Rows.Count: 0, Cells.Count: 0 }) table.First = [.. table.Cell.Where(static b => b is not Picture)];
        var (text, spans) = TableBuilder.Flat(table.Cell, context, After, out var marks);
        context.Characters(text.Length / 16);
        table.Cell.Clear();
        if (_loose.Count > 0)
        {
            marks = [.. marks, .. _loose.Select(m => m with { At = text.Length })];
            table.Rest = [.. _loose];
            _loose.Clear();
        }
        return (text, spans, marks);
    }

    /// <summary>Ends the tables that lie deeper than this.</summary>
    private void Close(int depth)
    {
        while (_tables.Count > depth)
        {
            var table = _tables[^1];
            _tables.RemoveAt(_tables.Count - 1);
            var target = _tables.Count > 0 ? _tables[^1].Cell : to;
            if (table.Rows.Count == 0 && table.Cells.Count == 0) target.AddRange(table.Cell); // paragraphs that said they were in a table, and no table came
            else
            {
                if (table.Cell.Count > 0) table.Cells.Add(Taken(table));
                if (table.Cells.Count > 0) table.Rows.Add(new(table.Cells, null, null, false));
                if (table.Rows is [{ Cells.Count: 1 }] && table.First is { } only)
                {
                    target.AddRange(only);
                    if (table.Rest is { } rest) _loose.AddRange(rest);
                }
                else if (EdgeTable.Build(table.Rows, context, role, out var left) is { } made) target.Add(made);
                else if (left is not null) _loose.AddRange(left.Marks);
            }
            if (_tables.Count > 0) continue;
            to.AddRange(After);
            After.Clear();
        }
    }

    /// <summary>Ends the last paragraph and the tables that are still open.</summary>
    public void Finish(in RtfParagraph paragraph)
    {
        if (_text.Length > 0 || _unseen.Length > 0 || After.Count > 0) End(paragraph);
        Close(0);
        if (_loose.Count > 0) to.Add(new Trace([.. _loose]) { Role = role });
        _loose.Clear();
        to.AddRange(After);
        After.Clear();
    }
}
