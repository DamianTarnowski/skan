using System.Text;
using Skan.Quotes;

namespace Skan.Output;

/// <summary>
/// Cuts a document into chunks. First every block becomes pieces that surely fit, most blocks a single one; then pieces are put together until a chunk is full or a section ends.
/// Tokens of each piece are counted once and added up, and each finished chunk is counted once more, because tokens of a whole are not exactly the sum.
/// So the number of calls to the tokenizer grows with the length of the document, however long its paragraphs are.
/// </summary>
internal sealed class Chunker(Document document, ChunkOptions options)
{
    /// <summary>A long block is cut into about this many pieces for each chunk, so that a chunk can be filled well.</summary>
    private const int PiecesInChunk = 8;

    /// <summary>A text longer than this is cut before it is first counted, because some tokenizers slow down a lot on very long texts.</summary>
    private const int LongestCounted = 100_000;

    private sealed record Draft(List<ChunkPiece> Overlap, List<ChunkPiece> Pieces, string Text, int Tokens, int Repeated);

    private readonly List<Draft> _done = [];
    private readonly Dictionary<Section, (List<Block> Blocks, int Tokens)> _contexts = [];
    private List<ChunkPiece> _overlap = [], _now = [];
    private Section? _section;
    private int _limit;
    private readonly int _least = Math.Min(options.MinTokens, options.MaxTokens / 2);

    // Kept along with _now, so that adding a piece does not go through all the others: their tokens, and whether there is one that is not a heading, and one that may be the last.
    private long _own;
    private bool _hasText, _hasEnd;

    // The provisions of the document, when it has any, how many tokens the blocks before each block have, and what the address of a chunk may take.
    private readonly ProvisionTree _provisions = document.Provisions();
    private int _nextUnit, _addressTokens;

    public IReadOnlyList<Chunk> Cut()
    {
        var blocks = document.Blocks;
        var units = options.KeepProvisions && _provisions.Count > 0;
        var before = units ? TokensBefore() : [];
        var keptTo = -1; // the last block of a provision that is not to be torn
        if (options.IncludeAddress && _provisions.Count > 0) _addressTokens = Math.Min(options.MaxTokens / 3, Count("art. 100 ust. 10 pkt 10 lit. a – art. 100 ust. 10 pkt 10 lit. a\n\n"));
        _limit = Limit();
        var part = BlockRole.Body;
        Section? own = null; // of what the sender of a mail wrote, while an older one stands between
        for (var i = 0; i < blocks.Count; i++)
        {
            if (options.Markdown.LeavesOut(blocks[i])) continue;
            if (blocks[i].Part() != part)
            {
                // Old and new text of a mail stay apart however short they are, and the headings of one say nothing about the other.
                FlushAll();
                if (part == BlockRole.Body) own = _section;
                part = blocks[i].Part();
                _section = part == BlockRole.Body ? own : null;
                _limit = Limit();
            }
            var group = new List<ChunkPiece>();
            if (blocks[i] is Heading { Text: var title } heading && !string.IsNullOrWhiteSpace(title))
            {
                var level = Math.Clamp(heading.Level, 1, 6);
                while (_section?.Level >= level) _section = _section.Parent;
                if (i > keptTo && _hasText && _own >= _least) FlushAll();
                _section = new(_section, level, heading, QuoteIndex.Shown(title, heading.Spans).ReplaceLineEndings(" "));
                _limit = Limit();
                if (units) Keep(i);
                Pieces(group, i);
                foreach (var piece in group) Add(piece with { IsHeading = true, KeepWithNext = true });
                continue;
            }
            if (units) Keep(i);
            Pieces(group, i);
            if (blocks[i] is ListItem && !units)
                while (i + 1 < blocks.Count && blocks[i + 1] is ListItem && blocks[i + 1].Role == blocks[i].Role) Pieces(group, ++i);
            else if (group.Count == 1 && blocks[i] is Paragraph or ListItem && blocks[i] is TextBlock { Text: var text } && text.AsSpan().TrimEnd().EndsWith(":")) group[0] = group[0] with { KeepWithNext = true };
            AddGroup(group, unbroken: blocks[i] is ListItem or Table or Code || group.Count == 1);
        }
        FlushAll();
        JoinLast();
        var finder = new AreaFinder(document);
        return [.. _done.Select((draft, index) => Describe(draft, index, finder))];

        // Starts a new chunk before a provision that fits in one, but not in what is left of this one.
        void Keep(int block)
        {
            var all = _provisions.All;
            while (_nextUnit < all.Count && all[_nextUnit].FirstBlock < block) _nextUnit++;
            for (; _nextUnit < all.Count && all[_nextUnit].FirstBlock == block; _nextUnit++)
            {
                var unit = all[_nextUnit];
                if (unit.Kind < ProvisionKind.Article || unit.IsQuoted || block <= keptTo) continue;
                var tokens = before[unit.LastBlock + 1] - before[block];
                if (tokens > _limit) continue;
                keptTo = unit.LastBlock;
                var isMain = unit.Kind <= ProvisionKind.Clause;
                if (!_hasEnd || Total() + tokens <= options.MaxTokens || !isMain && _own < _least) return;
                Flush(keepTail: true);
                if (isMain) _overlap = [];
                return;
            }
        }
    }

    /// <summary>For each block the tokens of all before it. A block too long to be kept whole counts as more than any chunk.</summary>
    private long[] TokensBefore()
    {
        var before = new long[document.Blocks.Count + 1];
        for (var i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            var length = block is Table table ? table.Cells.Sum(c => c.Text.Length + 3L) : Text(i).Length;
            var isLong = length > LongestCounted || length > 100L * options.MaxTokens;
            before[i + 1] = before[i] + (options.Markdown.LeavesOut(block) || length == 0 ? 0 : isLong ? options.MaxTokens + 1L : Count(MarkdownWriter.Write([block], options.Markdown) + "\n"));
        }
        return before;
    }

    // ---- The address in front of a chunk

    private (Provision? First, Provision? Last) Provisions(List<ChunkPiece> pieces)
    {
        if (_provisions.Count == 0 || pieces.Count == 0) return default;
        var from = (pieces[0].Block, pieces[0].Table is null && !pieces[0].IsName ? pieces[0].From : 0);
        var to = End(pieces[^1]);
        Provision? first = null, last = null;
        for (var i = 0; i < pieces.Count && first is null; i++)
            if (i == 0 || pieces[i].Block != pieces[i - 1].Block) first = _provisions.FirstIn((pieces[i].Block, i == 0 ? from.Item2 : 0), to);
        for (var i = pieces.Count - 1; i >= 0 && last is null && first is not null; i--)
            if (i == pieces.Count - 1 || pieces[i].Block != pieces[i + 1].Block) last = _provisions.LastIn(from, End(pieces[i]));
        return (first, last);

        static (int, int) End(ChunkPiece piece) => (piece.Block, piece.Table is null && !piece.IsName ? piece.To : 0);
    }

    private Paragraph? AddressOf(List<ChunkPiece> pieces)
    {
        if (!options.IncludeAddress || Provisions(pieces) is not ({ } first, var last)) return null;
        var (from, to) = (first.Address, last?.Address);
        return new(to is null || to == from ? from : $"{from} – {to}");
    }

    private int Count(string text) => Math.Max(0, options.CountTokens(text));

    // ---- Cutting blocks into pieces that fit

    /// <summary>How long a piece may be, so that it fits together with the headings above it.</summary>
    private int Limit() => Math.Max(1, options.MaxTokens - Context(_section).Tokens - _addressTokens);

    private void Pieces(List<ChunkPiece> to, int index)
    {
        if (document.Blocks[index] is Table table) Rows(to, index, table);
        else if (Text(index) is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text)) Fit(to, new(index, 0, text.Length) { Section = _section }, text);
    }

    private string Text(ChunkPiece piece) => piece.IsName ? ((Table)document.Blocks[piece.Block]).Name ?? "" : Text(piece.Block);

    private string Text(int block) => document.Blocks[block] switch { TextBlock text => text.Text, Picture picture => picture.Description ?? "", _ => "" };

    private void Fit(List<ChunkPiece> to, ChunkPiece piece, string text)
    {
        var length = piece.To - piece.From;
        var tokens = length > LongestCounted ? int.MaxValue : Count(Written(piece));
        if (tokens <= _limit)
        {
            if (!string.IsNullOrWhiteSpace(text[piece.From..piece.To])) to.Add(piece with { Tokens = tokens });
            // An empty line of code goes with the one before it, or it would be lost and the code would fall into two.
            else if (to.Count > 0 && document.Blocks[piece.Block] is Code && to[^1] is var before && before.Block == piece.Block && before.To == piece.From && before.Tokens + (long)tokens <= _limit) to[^1] = before with { To = piece.To, Tokens = before.Tokens + tokens };
            return;
        }
        var parts = Slices(text, piece.From, piece.To, tokens == int.MaxValue ? length / LongestCounted + 1 : Parts(tokens), document.Blocks[piece.Block] is Code);
        if (parts.Count == 1) to.Add(piece with { Tokens = tokens }); // one character
        else foreach (var (from, end) in parts) Fit(to, piece with { From = from, To = end }, text);
    }

    private int Parts(int tokens) => (int)Math.Clamp((long)tokens * PiecesInChunk / _limit, 2, 1_000_000);

    /// <summary>Cuts a text into about that many parts: between sentences (lines of code), when there is only one between words, and in a single word between characters.</summary>
    private static List<(int From, int To)> Slices(string text, int from, int to, int parts, bool lines)
    {
        var step = Math.Max(1, (to - from + parts - 1) / parts);
        var slices = Units(lines ? Sentences.LineEnd : Sentences.SentenceEnd);
        if (slices.Count == 1) slices = Units(Sentences.WordEnd);
        if (slices.Count == 1) slices = Units((t, at, stop) => at + step >= stop ? stop : Sentences.CharacterEnd(t, at + step, stop));
        return slices;

        List<(int, int)> Units(Func<string, int, int, int> end)
        {
            var list = new List<(int, int)>();
            var start = from;
            for (var at = from; at < to;)
            {
                var next = end(text, at, to);
                if (at > start && next - start > step)
                {
                    list.Add((start, at));
                    start = at;
                }
                at = next;
            }
            list.Add((start, to));
            return list;
        }
    }

    private void Rows(List<ChunkPiece> to, int index, Table table)
    {
        var cells = table.Cells;
        if (cells.Count == 0)
        {
            Name();
            return;
        }
        // When the file does not say what the header is, the first row counts as one: Markdown shows it so in any case.
        var rows = Math.Max(cells[0].Row + 1, table.HeaderRows);
        var header = 0;
        while (header < cells.Count && cells[header].Row < rows) header++;
        var scattered = new TableShape(table).IsScattered;
        if (scattered) header = 0; // each cell says where it stands
        var plan = new TablePlan(table, header, rows, cells.Max(c => c.Column) + 1) { IsScattered = scattered };
        var wide = !scattered && plan.Shape.Columns > _limit; // the marks between the columns alone would not fit
        var headers = 0L;
        for (var i = 0; i < header; i++) headers += cells[i].Text.Length;
        plan.HeaderTokens = wide || scattered || headers > LongestCounted ? int.MaxValue : Count(Written(new(index, header, header) { Table = plan }));
        if (plan.HeaderTokens > _limit / 2)
        {
            (plan.Repeats, plan.HeaderTokens) = (false, 0);
            Name();
        }
        else if (header == cells.Count) to.Add(new(index, header, header) { Section = _section, Table = plan });
        var first = to.Count;
        var room = _limit - plan.HeaderTokens;
        var step = Math.Max(1, room / PiecesInChunk * 3); // characters: a token of a table is short
        for (var at = plan.HeaderCells; at < cells.Count;)
        {
            var start = at;
            var length = 0;
            while (at < cells.Count)
            {
                var end = at;
                var row = scattered ? 0 : plan.Shape.Columns * 2;
                for (; end < cells.Count && cells[end].Row == cells[at].Row; end++) row += cells[end].Text.Length + (scattered ? 8 : 0);
                if (at > start && length + row > step) break;
                (length, at) = (length + row, end);
            }
            Rows(to, new(index, start, at) { Section = _section, Table = plan }, wide, room);
        }
        // Parts of rows have only the headings of their own columns, or none when there is no room, so when all rows were cut the whole header stands once before them.
        if (plan.Repeats && header < cells.Count && to.FindIndex(first, p => !p.Narrow) < 0) to.Insert(first, new(index, header, header) { Section = _section, Table = plan });

        void Name()
        {
            if (table.Name is { } name && !string.IsNullOrWhiteSpace(name)) Fit(to, new(index, 0, name.Length) { Section = _section, IsName = true }, name);
        }
    }

    private void Rows(List<ChunkPiece> to, ChunkPiece piece, bool wide, int room)
    {
        var cells = piece.Table!.Table.Cells;
        var characters = 0L;
        for (var i = piece.From; i < piece.To; i++) characters += cells[i].Text.Length;
        if (!wide && characters <= LongestCounted)
        {
            var tokens = Count(RowsWritten(piece));
            if (tokens <= room) { to.Add(piece with { Tokens = tokens }); return; }
        }
        if (piece.Table.IsScattered ? piece.To - piece.From == 1 : cells[piece.From].Row == cells[piece.To - 1].Row) { Narrow(to, piece with { Narrow = true, Header = true }); return; }
        for (int start = piece.From, at = start + 1; at <= piece.To; at++)
        {
            if (at < piece.To && cells[at].Row == cells[start].Row && !piece.Table.IsScattered) continue;
            Rows(to, piece with { From = start, To = at }, wide, room);
            start = at;
        }
    }

    /// <summary>Cuts a row that does not fit, first between cells and then inside one.</summary>
    private void Narrow(List<ChunkPiece> to, ChunkPiece piece)
    {
        var cells = piece.Table!.Table.Cells;
        var count = piece.To - piece.From;
        var characters = 0L;
        for (var i = piece.From; i < piece.To; i++) characters += cells[i].Text.Length + 2;
        if (piece.Characters is { } part) characters = part.To - part.From;
        if (piece.Header)
        {
            // The header is the same for every row, so what is over the limit alone is not written above each of them to be counted.
            int left = cells[piece.From].Column, right = cells[piece.To - 1].Column;
            if (count == 1 && HeaderCost(piece) > _limit) { Narrow(to, piece with { Header = false }); return; }
            foreach (var column in piece.Table.Headed(left, right))
            {
                foreach (var cell in piece.Table.Header[column]) characters += cell.Text.Length;
                if (characters > LongestCounted) break;
            }
        }
        var tokens = characters > LongestCounted || piece.Table.Shape.Column(cells[piece.To - 1].Column) - piece.Table.Shape.Column(cells[piece.From].Column) > _limit ? int.MaxValue : Count(Written(piece));
        if (tokens <= _limit) { to.Add(piece with { Tokens = tokens }); return; }
        if (count > 1)
        {
            var middle = piece.From + count / 2;
            Narrow(to, piece with { To = middle });
            Narrow(to, piece with { From = middle });
            return;
        }
        if (piece.Header && HeaderCost(piece) > _limit / 3) { Narrow(to, piece with { Header = false }); return; }
        var text = cells[piece.From].Text;
        var (from, end) = piece.Characters ?? (0, text.Length);
        var parts = Slices(text, from, end, tokens == int.MaxValue ? (int)(characters / LongestCounted) + 1 : Parts(tokens), lines: false);
        if (parts.Count == 1) to.Add(piece with { Tokens = tokens });
        else foreach (var slice in parts) Narrow(to, piece with { Characters = slice });
    }

    /// <summary>Tokens of a part of a row with the header above it and no text.</summary>
    private int HeaderCost(ChunkPiece piece)
    {
        var plan = piece.Table!;
        var cell = plan.Table.Cells[piece.From];
        var place = (cell.Column, Math.Min(cell.Row, plan.RowsOfHeader)); // rows of the header have less above them
        if (plan.HeaderCosts.TryGetValue(place, out var known)) return known;
        var characters = plan.Header[cell.Column].Sum(c => (long)c.Text.Length);
        return plan.HeaderCosts[place] = characters > LongestCounted ? int.MaxValue : Count(Written(piece with { Characters = (0, 0) }));
    }

    // ---- Writing pieces

    private string Written(ChunkPiece piece) => MarkdownWriter.Write([Make(piece, piece)], options.Markdown) + "\n";

    private string RowsWritten(ChunkPiece piece)
    {
        var table = piece.Table!.Table;
        if (piece.Table.Shape.IsScattered || options.Markdown.Tables == TableStyle.Html || options.Markdown.Tables == TableStyle.HtmlWhenMerged && piece.Table.IsMerged) return Written(piece with { Table = new(table, 0, 0, piece.Table.Columns) { Repeats = false, IsScattered = piece.Table.IsScattered } });
        var to = new StringBuilder();
        for (var at = piece.From; at < piece.To; to.Append('\n')) at = MarkdownWriter.Row(to, table, piece.Table.Shape, at, options.Markdown);
        return to.ToString();
    }

    /// <summary>The block that holds what lies between the start of one piece and the end of another of the same block.</summary>
    private Block Make(ChunkPiece first, ChunkPiece last)
    {
        var block = document.Blocks[first.Block];
        if (first.Table is { } plan) return first.Narrow ? NarrowTable(first, plan) : PartOf(plan, first.From, last.To);
        var text = Text(first);
        if (first.From == 0 && last.To == text.Length && !first.IsName) return block;
        var (from, to) = (first.From, last.To);
        if (block is not Code)
        {
            while (from < to && char.IsWhiteSpace(text[from])) from++;
            while (to > from && char.IsWhiteSpace(text[to - 1])) to--;
        }
        if (first.IsName) return new Paragraph(text[from..to]) { Page = block.Page, Role = block.Role };
        if (block is Picture picture) return picture with { Description = text[from..to], Data = default };
        var whole = (TextBlock)block;
        var spans = Within(whole.Spans, from, to);
        // The sign of a heading or an item stands only before its first part.
        return first.From == 0 || block is Code or Paragraph ? whole with { Text = text[from..to], Spans = spans }
            : new Paragraph(text[from..to]) { Spans = spans, Page = block.Page, Bounds = block.Bounds, Role = block.Role };
    }

    private List<TextSpan> Within(IReadOnlyList<TextSpan> spans, int from, int to)
    {
        int low = 0, high = spans.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (spans[middle].Start + spans[middle].Length <= from) low = middle + 1; else high = middle;
        }
        var within = new List<TextSpan>();
        for (; low < spans.Count && spans[low].Start < to; low++)
        {
            var span = spans[low];
            var (start, end) = (Math.Max(span.Start, from), Math.Min(span.Start + span.Length, to));
            if (end <= start) continue;
            // An address of a million letters over a long text would be written again in each of its parts.
            within.Add(span with { Start = start - from, Length = end - start, Link = span.Link?.Length > 2L * options.MaxTokens ? null : span.Link });
        }
        return within;
    }

    private static Table PartOf(TablePlan plan, int from, int to)
    {
        var table = plan.Table;
        if (from == plan.HeaderCells && to == table.Cells.Count) return plan.Repeats ? table : table with { Name = null };
        var cells = new List<TableCell>(plan.HeaderCells + to - from);
        for (var i = 0; i < plan.HeaderCells; i++) cells.Add(Lower(table.Cells[i], plan.HeaderRows));
        var up = from < to ? table.Cells[from].Row - plan.HeaderRows : 0;
        var end = from < to ? table.Cells[to - 1].Row + 1 : 0;
        for (var i = from; i < to; i++) cells.Add(Lower(table.Cells[i], end) with { Row = table.Cells[i].Row - up, Address = plan.IsScattered ? MarkdownWriter.Address(table.Cells[i]) : table.Cells[i].Address });
        return table with { IsScattered = plan.IsScattered, Name = plan.Repeats ? table.Name : null, Cells = cells, RowCount = cells.Count == 0 ? 0 : cells[^1].Row + 1, ColumnCount = plan.Columns, HeaderRows = Math.Min(table.HeaderRows, plan.HeaderRows), Page = from < to ? table.Cells[from].Page ?? table.Page : table.Page };
    }

    /// <summary>A merged cell that ends with the part of the table it is written in.</summary>
    private static TableCell Lower(TableCell cell, int end) => cell.RowSpan > 1 && cell.RowSpan > end - cell.Row ? cell with { RowSpan = Math.Max(1, end - cell.Row) } : cell;

    private Table NarrowTable(ChunkPiece piece, TablePlan plan)
    {
        var table = plan.Table;
        var (left, right) = (table.Cells[piece.From].Column, table.Cells[piece.To - 1].Column);
        List<TableCell> cells = [];
        if (piece.Header && table.Cells[piece.From] is { } start)
            foreach (var column in plan.Headed(left, right))
                foreach (var cell in plan.Header[column])
                    if (cell.Row < start.Row && column == Math.Max(cell.Column, left)) cells.Add(cell with { Column = column - left, ColumnSpan = Math.Clamp(cell.Column + Math.Min(cell.ColumnSpan, plan.Columns) - column, 1, right - column + 1) });
        cells.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Column.CompareTo(b.Column));
        var row = cells.Count == 0 ? 0 : cells[^1].Row + 1;
        for (var i = 0; i < cells.Count; i++) cells[i] = Lower(cells[i], row);
        for (var i = piece.From; i < piece.To; i++)
        {
            var column = table.Cells[i].Column;
            var cell = table.Cells[i] with { Row = row, Column = column - left, RowSpan = 1, ColumnSpan = Math.Clamp(table.Cells[i].ColumnSpan, 1, right - column + 1) };
            if (piece.Characters is { } part)
            {
                var (from, to) = part;
                while (from < to && char.IsWhiteSpace(cell.Text[from])) from++;
                while (to > from && char.IsWhiteSpace(cell.Text[to - 1])) to--;
                cell = cell with { Text = cell.Text[from..to], Spans = Within(cell.Spans, from, to) };
            }
            cells.Add(cell);
        }
        return table with { Name = plan.Repeats ? table.Name : null, Cells = cells, RowCount = row + 1, ColumnCount = right - left + 1, HeaderRows = Math.Min(table.HeaderRows, row), Page = table.Cells[piece.From].Page ?? table.Page };
    }

    private IEnumerable<Block> Blocks(IReadOnlyList<ChunkPiece> pieces)
    {
        for (var i = 0; i < pieces.Count;)
        {
            var first = i++;
            while (i < pieces.Count && pieces[i].Continues(pieces[i - 1])) i++;
            yield return Make(pieces[first], pieces[i - 1]);
        }
    }

    // ---- Headings above a chunk

    /// <summary>The headings to repeat above a text that lies under them, and their tokens. The outer ones go first when all take too much.</summary>
    private (List<Block> Blocks, int Tokens) Context(Section? section)
    {
        if (section is null || !options.IncludeHeadings) return ([], 0);
        if (_contexts.TryGetValue(section, out var known)) return known;
        var path = new List<Block>();
        for (var s = section; s is not null; s = s.Parent) path.Insert(0, s.Heading with { Page = null, Bounds = null });
        var tokens = 0;
        for (; path.Count > 0; path.RemoveAt(0))
            if (path.Sum(b => (long)((Heading)b).Text.Length) <= LongestCounted && (tokens = Count(MarkdownWriter.Write(path, options.Markdown) + "\n")) <= options.MaxTokens / 3) break;
        return _contexts[section] = (path, path.Count == 0 ? 0 : tokens);
    }

    private (List<Block> Blocks, int Tokens) ContextOf(List<ChunkPiece> pieces) => pieces.Count == 0 ? ([], 0) : Context(pieces[0].IsHeading ? pieces[0].Section?.Parent : pieces[0].Section);

    // ---- Putting pieces together

    private void Set(List<ChunkPiece> now) => (_now, _own, _hasText, _hasEnd) = (now, Own(now), now.Exists(p => !p.IsHeading), now.Exists(p => !p.KeepWithNext));

    private static int Own(List<ChunkPiece> pieces)
    {
        var sum = 0L;
        for (var i = 0; i < pieces.Count; i++) sum += Cost(pieces[i], i == 0 ? null : pieces[i - 1]);
        return (int)Math.Min(sum, int.MaxValue);
    }

    private static long Cost(ChunkPiece piece, ChunkPiece? before) => (long)piece.Tokens + (piece.Table is { } plan && !piece.Narrow && (before is null || !piece.Continues(before)) ? plan.HeaderTokens : 0);

    private long Total() => ContextOf(_now).Tokens + _addressTokens + _overlap.Sum(p => (long)p.Tokens) + _own;

    private void AddGroup(List<ChunkPiece> group, bool unbroken)
    {
        if (group.Count == 0) return;
        var tokens = Own(group);
        // What fits in a chunk of its own is not torn in two only because this one is nearly full. A long paragraph may be, when much of the chunk would stay empty.
        var enough = unbroken && group.Count > 1 ? _least : Math.Max(_least, options.MaxTokens / 3);
        if (_hasEnd && Total() + tokens > options.MaxTokens && tokens <= _limit && _own >= enough) Flush(keepTail: true);
        foreach (var piece in group) Add(piece);
    }

    private void Add(ChunkPiece piece)
    {
        while (_now.Count > 0 && Total() + Cost(piece, _now[^1]) > options.MaxTokens)
        {
            var before = _now.Count;
            Flush(keepTail: true);
            if (_now.Count == before) Flush(keepTail: false);
        }
        if (_now.Count == 0 && _overlap.Count > 0 && (piece.IsHeading || _overlap.Sum(p => (long)p.Tokens) + Context(piece.Section).Tokens + piece.Tokens > options.MaxTokens)) _overlap = [];
        _own += Cost(piece, _now.Count == 0 ? null : _now[^1]);
        _now.Add(piece);
        _hasText |= !piece.IsHeading;
        _hasEnd |= !piece.KeepWithNext;
    }

    private void FlushAll()
    {
        while (_now.Count > 0) Flush(keepTail: false);
        _overlap = [];
    }

    /// <summary>Finishes a chunk. What turns out not to fit starts the next one, and so do headings at the end when <paramref name="keepTail"/>.</summary>
    private void Flush(bool keepTail)
    {
        var rest = new List<ChunkPiece>();
        if (keepTail) KeepTail(rest);
        var context = ContextOf(_now).Blocks;
        var hasAddress = true;
        string text;
        int tokens;
        for (var tries = 0; ; tries++)
        {
            text = Written(Under(_now), _overlap, _now);
            tokens = Count(text);
            if (tokens <= options.MaxTokens) break;
            if (_overlap.Count > 0) _overlap = [];
            else if (_now.Count > 1)
            {
                // After a few tries by the numbers, half of them: a tokenizer may count in a way no sum foretells.
                var most = tries < 4 ? _now.Count : (_now.Count + 1) / 2;
                var over = (long)tokens - options.MaxTokens;
                do
                {
                    over -= Math.Max(1, _now[^1].Tokens);
                    rest.Insert(0, _now[^1]);
                    _now.RemoveAt(_now.Count - 1);
                } while (_now.Count > 1 && (over > 0 || _now.Count > most));
                KeepTail(rest);
            }
            else if (context.Count > 0) context = [];
            else if (hasAddress && options.IncludeAddress) hasAddress = false;
            else if (Halves(_now[0]) is [var first, .. var others])
            {
                rest.InsertRange(0, others);
                _now = [first];
            }
            else break;
        }
        var front = Written(Under(_now), _overlap, []);
        _done.Add(new(_overlap, _now, text, tokens, Repeated(front, text)));
        _overlap = options.Overlap > 0 && !_now[^1].IsHeading && (rest.Count == 0 || !rest[0].IsHeading) ? Tail(_now) : [];
        Set(rest);

        List<Block> Under(List<ChunkPiece> pieces) => hasAddress && AddressOf(pieces) is { } address ? [address, .. context] : context;
    }

    private void KeepTail(List<ChunkPiece> rest)
    {
        if (_now.All(p => p.KeepWithNext)) return;
        for (; _now[^1].KeepWithNext; _now.RemoveAt(_now.Count - 1)) rest.Insert(0, _now[^1]);
    }

    private List<ChunkPiece> Halves(ChunkPiece piece)
    {
        if (piece.Table is not null && !piece.Narrow)
        {
            var cells = piece.Table.Table.Cells;
            if (piece.To <= piece.From) return [];
            if (piece.Table.IsScattered && piece.To - piece.From > 1)
            {
                var half = (piece.From + piece.To) / 2;
                return [piece with { To = half, Tokens = piece.Tokens / 2 + 1 }, piece with { From = half, Tokens = piece.Tokens / 2 + 1 }];
            }
            // One row, or rows that fit without the headings above and the table around them: rare enough to go straight to parts of a row.
            var parts = new List<ChunkPiece>();
            for (int start = piece.From, at = start + 1; at <= piece.To; at++)
            {
                if (at < piece.To && cells[at].Row == cells[start].Row) continue;
                Narrow(parts, piece with { From = start, To = at, Narrow = true, Header = true });
                start = at;
            }
            return parts.Count > 1 || !parts[0].Equals(piece) ? parts : [];
        }
        if (piece.Table is not null && piece.Characters is null && piece.To - piece.From > 1)
        {
            var middle = (piece.From + piece.To) / 2;
            return [piece with { To = middle, Tokens = piece.Tokens / 2 + 1 }, piece with { From = middle, Tokens = piece.Tokens / 2 + 1 }];
        }
        var text = piece.Table is { } plan ? plan.Table.Cells[piece.From].Text : Text(piece);
        var (from, to) = piece.Table is null ? (piece.From, piece.To) : piece.Characters ?? (0, text.Length);
        var slices = Slices(text, from, to, 2, document.Blocks[piece.Block] is Code);
        if (slices.Count < 2) return piece.Header ? [piece with { Header = false }] : [];
        return [.. slices.Select(s => (piece.Table is null ? piece with { From = s.From, To = s.To } : piece with { Characters = s }) with { Tokens = piece.Tokens / slices.Count + 1 })];
    }

    private string Written(List<Block> context, List<ChunkPiece> overlap, List<ChunkPiece> pieces) =>
        MarkdownWriter.Write([.. context, .. Blocks([.. overlap, .. pieces])], options.Markdown).TrimEnd('\n');

    private static int Repeated(string front, string text)
    {
        if (front.Length == 0) return 0;
        var same = front.AsSpan().CommonPrefixLength(text);
        while (same < text.Length && char.IsWhiteSpace(text[same])) same++;
        return same;
    }

    /// <summary>The last sentences of a chunk that fit in the overlap, or when the last one is too long its last words.</summary>
    private List<ChunkPiece> Tail(List<ChunkPiece> pieces)
    {
        var tail = new List<ChunkPiece>();
        var room = options.Overlap;
        for (var i = pieces.Count - 1; i >= 0 && room > 0; i--)
        {
            var piece = pieces[i];
            if (piece.Table is not null || piece.IsName || piece.IsHeading || document.Blocks[piece.Block] is Code) break;
            if (piece.Tokens <= room)
            {
                tail.Insert(0, piece);
                room -= piece.Tokens;
                continue;
            }
            var text = Text(piece);
            var ends = new List<int> { piece.From };
            while (ends[^1] < piece.To) ends.Add(Sentences.SentenceEnd(text, ends[^1], piece.To));
            var from = ends.Count - 1;
            for (; from > 0 && Cost(ends[from - 1], ends[from]) is var tokens && tokens <= room; from--) Take(ends[from - 1], ends[from], tokens);
            if (tail.Count > 0) break;
            // Not even one sentence: as many words as should fit, fewer when they do not.
            var length = (int)((long)(piece.To - piece.From) * room / Math.Max(1, piece.Tokens));
            for (var tries = 0; tries < 4 && length > 0; tries++, length /= 2)
            {
                var start = Sentences.WordEnd(text, piece.To - length, piece.To);
                if (start >= piece.To) break;
                if (Cost(start, piece.To) is var words && words > room) continue;
                Take(start, piece.To, words);
                break;
            }
            break;

            int Cost(int start, int end) => Count(Written(piece with { From = start, To = end }));
            void Take(int start, int end, int tokens)
            {
                tail.Insert(0, piece with { From = start, To = end, Tokens = tokens });
                room -= tokens;
            }
        }
        return tail;
    }

    /// <summary>A few last words are better at the end of the chunk before them than alone.</summary>
    private void JoinLast()
    {
        if (_done.Count < 2 || _least == 0) return;
        var (before, last) = (_done[^2], _done[^1]);
        if (document.Blocks[before.Pieces[0].Block].Part() != document.Blocks[last.Pieces[0].Block].Part()) return;
        if (Own(last.Pieces) >= _least || Own(last.Pieces) + (long)before.Tokens > options.MaxTokens) return;
        List<ChunkPiece> pieces = [.. before.Pieces, .. last.Pieces];
        var context = ContextOf(pieces).Blocks;
        if (AddressOf(pieces) is { } address) context = [address, .. context];
        var text = Written(context, before.Overlap, pieces);
        var tokens = Count(text);
        if (tokens > options.MaxTokens) return;
        _done.RemoveRange(_done.Count - 2, 2);
        _done.Add(new(before.Overlap, pieces, text, tokens, Repeated(Written(context, before.Overlap, []), text)));
    }

    // ---- Describing

    private Chunk Describe(Draft draft, int index, AreaFinder finder)
    {
        var pieces = draft.Pieces;
        var headings = new List<string>();
        for (var s = (pieces.Find(p => !p.IsHeading) ?? pieces[^1]).Section; s is not null; s = s.Parent) headings.Insert(0, s.Title);
        var role = document.Blocks[pieces[0].Block].Role;
        if (pieces.Exists(p => document.Blocks[p.Block].Role != role)) role = BlockRole.Body;
        var areas = new List<PageArea>();
        int? page = null, last = null;
        for (var i = 0; i < pieces.Count;)
        {
            var first = i++;
            while (i < pieces.Count && pieces[i].Continues(pieces[i - 1])) i++;
            var known = areas.Count;
            var (from, to) = Areas(areas, pieces[first], pieces[i - 1], finder);
            for (var k = known; k < areas.Count; k++)
            {
                from = from is null ? areas[k].Page : Math.Min(from.Value, areas[k].Page);
                to = to is null ? areas[k].Page : Math.Max(to.Value, areas[k].Page);
            }
            // Notes and columns may go back to a page before.
            page = page is null || from < page ? from ?? page : page;
            last = last is null || to > last ? to ?? last : last;
        }
        var (firstUnit, lastUnit) = Provisions(pieces);
        return new(index, draft.Text)
        {
            Address = firstUnit?.Address, LastAddress = lastUnit?.Address ?? firstUnit?.Address, Scale = Scale(pieces),
            Role = role, IsRecognized = pieces.Exists(p => document.Blocks[p.Block].IsRecognized), Headings = headings, Tokens = draft.Tokens, Repeated = draft.Repeated, Page = page, LastPage = last, Areas = areas, FirstBlock = pieces[0].Block, LastBlock = pieces[^1].Block,
        };
    }

    /// <summary>The scale of all numbers in the tables of a chunk; 1 when they differ or when one is not sure.</summary>
    private decimal Scale(List<ChunkPiece> pieces)
    {
        decimal? scale = null;
        foreach (var piece in pieces)
        {
            if (piece.Table is null) continue;
            var scales = Values.ValueIndex.Of(document).ScalesOf(piece.Block);
            for (var i = piece.From; i < Math.Min(piece.To, scales.Count); i++)
            {
                if (!scales[i].IsOfAmount) continue;
                if (!scales[i].IsSure || scale is { } other && other != scales[i].Times) return 1;
                scale = scales[i].Times;
            }
        }
        return scale ?? 1;
    }

    private (int? Page, int? LastPage) Areas(List<PageArea> to, ChunkPiece first, ChunkPiece last, AreaFinder finder)
    {
        var block = document.Blocks[first.Block];
        if (first.Table is { } plan) return AreasOfCells(to, plan.Table, first.From == plan.HeaderCells && !first.Narrow ? 0 : first.From, last.To);
        var text = Text(first);
        if (first.IsName || first.From == 0 && last.To == text.Length)
        {
            if (block is TextBlock { Parts: { Count: > 0 } parts })
            {
                foreach (var part in parts) to.Add(part.Area);
                return (null, null);
            }
            if (block is { Page: { } page, Bounds: { } bounds }) to.Add(new(page, bounds));
            return (block.Page, block.Page);
        }
        var lines = new List<PageArea>();
        finder.Find(lines, first.Block, null, text, first.From, last.To);
        Join(to, lines);
        return lines.Count > 0 ? (null, null) : (block.Page, block.Page);
    }

    /// <summary>Adds lines as one area for as long as they stand under each other.</summary>
    internal static void Join(List<PageArea> to, List<PageArea> lines)
    {
        foreach (var line in lines)
            if (to.Count > 0 && lines[0] != line && to[^1].Page == line.Page && line.Bounds.Top >= to[^1].Bounds.Top && line.Bounds.Left < to[^1].Bounds.Right && line.Bounds.Right > to[^1].Bounds.Left)
                to[^1] = to[^1] with { Bounds = to[^1].Bounds.Union(line.Bounds) };
            else to.Add(line);
    }

    internal static (int? Page, int? LastPage) AreasOfCells(List<PageArea> to, Table table, int from, int end)
    {
        var known = to.Count;
        int? page = null, last = null;
        var paged = false;
        for (var i = from; i < end; i++)
        {
            var cell = table.Cells[i];
            var here = cell.Page ?? table.Page;
            page = page is null || here < page ? here ?? page : page;
            last = last is null || here > last ? here ?? last : last;
            paged |= cell.Page is not null;
            if (here is not { } number || cell.Bounds is not { } bounds) continue;
            if (to.Count > known && to[^1].Page == number) to[^1] = to[^1] with { Bounds = to[^1].Bounds.Union(bounds) };
            else to.Add(new(number, bounds));
        }
        if (to.Count == known && table is { Page: { } only, Bounds: { } whole }) to.Add(new(only, whole));
        return (page ?? table.Page, !paged && end == table.Cells.Count && table.LastPage is not null ? table.LastPage : last ?? table.Page);
    }
}
