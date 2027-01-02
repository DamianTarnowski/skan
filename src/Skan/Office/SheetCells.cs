using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>A part of a text with letters of its own.</summary>
internal readonly record struct TextPart(int Start, int Length, Look Look)
{
    /// <summary>What one takes in memory, and what it takes while the list it is put in grows and its style is kept beside it.</summary>
    public const long Size = 80, SizeWhileRead = 200;

    /// <summary>The parts as they lie in a text that lost so many signs at its start, and what goes beyond its length at its end.</summary>
    public static List<TextPart> Moved(List<TextPart> parts, int start, int length)
    {
        for (var i = 0; i < parts.Count; i++)
        {
            int from = Math.Clamp(parts[i].Start - start, 0, length), to = Math.Clamp(parts[i].Start + parts[i].Length - start, from, length);
            parts[i] = parts[i] with { Start = from, Length = to - from };
        }
        return parts;
    }
}

/// <summary>What was found in a cell before anybody decided how it looks.</summary>
internal record struct CellValue()
{
    /// <summary>The text, or for a number what the file itself says is shown, when it does.</summary>
    public string? Text { get; set; }
    public IReadOnlyList<TextSpan> Spans { get; set; } = [];
    /// <summary>The parts of the text, when some of them may be seen and some not.</summary>
    public List<TextPart>? Parts { get; set; }
    public double? Number { get; set; }
    /// <summary>See <see cref="TableCell.Exact"/>.</summary>
    public object? Exact { get; set; }
    public string? Formula { get; set; }
    /// <summary>Whether <see cref="Text"/> is already as people see it, so that no format is put on it.</summary>
    public bool IsShown { get; set; }
    /// <summary>Whether the characters of the text were counted while it was read.</summary>
    public bool IsCounted { get; set; }
    /// <summary>Whether the file says that the result of the formula is an empty text, which differs from saying nothing.</summary>
    public bool IsEmptyText { get; set; }
}

/// <summary>The cells of one sheet while it is being read, from whatever format: what they show, which of them people do not see, and the tables they make.</summary>
internal sealed class SheetCells(ReadContext context, int number)
{
    public const int LastColumn = 16_384, LastRow = 1_048_576;
    private const int MostMerged = 100_000;

    /// <summary>What a cell costs of the work a document may take: many times what its bytes do, because it stays in memory.</summary>
    private const int CellWork = 40;

    private PieceList<SheetTables.Cell> _cells = new();
    private readonly List<SheetTables.Area> _merged = [], _headers = [];
    private readonly List<(SheetTables.Area Area, string Link)> _links = [];
    private readonly bool[] _hiddenColumns = new bool[LastColumn + 1];
    private readonly HashSet<int> _hiddenRows = [];
    private readonly Dictionary<(int Row, int Column), (List<TextPart> Parts, XlsxStyles.Style Style)> _parts = [];
    private readonly StringBuilder _unseen = new();
    private Dictionary<(int, int), object>? _exact; // apart from the cells, because hardly any has one
    private bool _sorted = true, _anyHiddenColumn, _anyUnseen;

    /// <summary>Whether rules of the sheet may give cells other colours than their own.</summary>
    public bool PaintedByRules { get; set; }

    /// <summary>How many rows at the top stay in view.</summary>
    public int Frozen { get; set; }

    public void HideRow(int row) => _hiddenRows.Add(row);

    public void HideColumns(int from, int to)
    {
        (from, to) = (Math.Max(1, from), Math.Min(LastColumn, to));
        if (from > to) return;
        _hiddenColumns.AsSpan(from, to - from + 1).Fill(true);
        _anyHiddenColumn = true;
        context.Work((to - from) / 64 + 1);
    }

    public void Merge(SheetTables.Area area)
    {
        if (area.Bottom < area.Top || area.Right < area.Left || area.Bottom == area.Top && area.Right == area.Left) return;
        if (_merged.Count >= MostMerged) throw new ReadStopped(ReadRejection.TooLarge, $"A sheet has more than {MostMerged} merged cells.");
        _merged.Add(area);
    }

    public void Link(SheetTables.Area area, string link)
    {
        // An address that was completed is a text of its own in each place.
        context.Held(40 + (_links.Count > 0 && ReferenceEquals(_links[^1].Link, link) ? 0 : 2L * link.Length));
        _links.Add((area, link));
    }

    /// <summary>Names rows that the file says are the header of a table.</summary>
    public void Header(SheetTables.Area area) => _headers.Add(area);

    public void Add(int row, int column, in CellValue cell, XlsxStyles.Style style, bool since1904)
    {
        context.Work(CellWork + style.Format.Length / 2);
        var (text, spans, parts, value, formula) = (cell.Text, cell.Spans, cell.Parts, cell.Number, cell.Formula);
        var counted = cell.IsCounted ? text?.Length ?? 0 : 0;
        if (!cell.IsShown && value is null && text is not null && style.Format.Repeats is > 1 and var times)
        {
            var more = (int)Math.Min((times - 1L) * text.Length, int.MaxValue); // before it is made
            context.Characters(more);
            counted += more;
        }
        var places = parts is not null && value is null ? new List<int>() : null;
        var shown = cell.IsShown || value is null && (text is null || style.Format.IsPlain) ? text : value is { } v ? style.Format.Text(v, since1904) : style.Format.Text(text!, places);
        if (string.IsNullOrEmpty(shown))
        {
            // A format may show nothing, as ;;; does. A zero left out this way is a habit of accountants and not worth a word.
            if (value is not (null or 0) || !string.IsNullOrWhiteSpace(text))
            {
                var hidden = value is { } unseenValue ? NumberFormat.General(unseenValue) : text!;
                if (!cell.IsCounted) context.Characters(hidden.Length); // a million cells may hide one long text
                context.Hide(hidden, HiddenReason.Invisible, number);
            }
            if (value is not null || text is { Length: > 0 }) { if (!context.KeepHidden) return; shown = value is { } kept ? NumberFormat.General(kept) : text; }
            else if (formula is null) return;
            else if (cell.IsEmptyText)
            {
                // Forms are filled with these to their last row, and a table of blank rows helps nobody.
                context.Warn(WarningKind.LeftOut, "Some formulas have an empty text as their result; they are left out.", number);
                return;
            }
            else
            {
                shown = formula;
                context.Warn(WarningKind.LeftOut, "Some formulas have no result in the file, because the program that wrote it did not calculate; the formula stands in its place.", number);
            }
        }
        context.Characters(Math.Max(0, shown!.Length - counted));
        if (!ReferenceEquals(shown, text)) (spans, parts) = ([], parts is null || places is null ? null : Around(parts, places, text!.Length, shown, context));
        // Only letters too small to read in the cell make it matter that a part has larger ones. Many cells may have the same text, with as many parts.
        if (parts is not null) context.Work(parts.Count / 4);
        if (parts is not null && style.Look.Size is not <= 2 && !parts.Exists(p => p.Look.Colour is not null || p.Look.Size is <= 2)) parts = null;
        if (style.Look.Strike == true && shown.Length > 0) spans = [new(0, shown.Length, TextStyle.Strikethrough)];
        if (_cells.Count > 0 && Key(_cells[_cells.Count - 1]) >= Key(row, column)) _sorted = false;
        if (parts is not null) _parts[(row, column)] = (parts, style); else if (_parts.Count > 0) _parts.Remove((row, column));
        var unseen = style.Look.Unseen(0xFFFFFF);
        _anyUnseen |= unseen is not null;
        _cells.Add(new(row, column, shown, spans, value, formula, unseen));
        if (cell.Exact is not null) (_exact ??= [])[(row, column)] = cell.Exact;
    }

    /// <summary>The parts of a text where a format has put it, with what the format writes around it.</summary>
    private static List<TextPart> Around(List<TextPart> parts, List<int> places, int length, string shown, ReadContext context)
    {
        // A format may put the text in a thousand places, each with all the parts.
        var most = (long)places.Count * (parts.Count + 1) + 1;
        context.Held(most * TextPart.Size);
        var all = new List<TextPart>((int)Math.Min(most, Array.MaxLength));
        var end = 0;
        foreach (var at in places)
        {
            context.Work(1 + parts.Count);
            if (at > end) all.Add(new(end, at - end, default));
            foreach (var part in parts)
            {
                // The spaces at both ends of what the format makes are gone.
                int from = Math.Clamp(part.Start + at, 0, shown.Length), to = Math.Clamp(part.Start + part.Length + at, from, shown.Length);
                if (to > from) all.Add(part with { Start = from, Length = to - from });
            }
            end = Math.Clamp(at + length, end, shown.Length);
        }
        if (end < shown.Length) all.Add(new(end, shown.Length - end, default));
        return all;
    }

    /// <summary>The tables of the sheet, when all of it was read.</summary>
    public IEnumerable<Table> Tables(string name)
    {
        Judge();
        return SheetTables.Make(_cells, _merged, _headers, Frozen, _exact, name, number, context);
    }

    /// <summary>Puts the cells in order and takes out those people would not see.</summary>
    private void Judge()
    {
        if (!_sorted)
        {
            // A cell written twice counts as it was written last.
            // The place takes 36 bits and the number of the cell the 27 below them, so that numbers are sorted and not cells.
            const int bits = 27;
            if (_cells.Count >= 1 << bits) throw new ReadStopped(ReadRejection.TooLarge, "A sheet has too many cells.");
            var order = new long[_cells.Count];
            for (var i = 0; i < order.Length; i++) order[i] = Key(_cells[i]) << bits | (uint)i;
            Array.Sort(order);
            context.Work(order.Length);
            var sorted = new PieceList<SheetTables.Cell>();
            foreach (var place in order)
            {
                ref var cell = ref _cells[(int)(place & (1 << bits) - 1)];
                if (sorted.Count > 0 && Key(sorted[sorted.Count - 1]) == Key(cell)) sorted[sorted.Count - 1] = cell; else sorted.Add(cell);
            }
            _cells = sorted;
        }
        foreach (var (area, link) in _links) // most lead from one cell
            for (var i = First(area.Top, area.Left); i < _cells.Count && _cells[i].Row <= area.Bottom; i++)
            {
                context.Work();
                ref var cell = ref _cells[i];
                if (cell.Column < area.Left || cell.Column > area.Right) continue;
                context.Work(16); // it makes something new, and a hundred thousand links may lead from the same cells
                cell = cell with { Spans = [new(0, cell.Text.Length, TextStyle.None) { Link = link }] };
            }
        var covered = Covered();
        if (covered is null && _parts.Count == 0 && _hiddenRows.Count == 0 && !_anyHiddenColumn && !_anyUnseen) return;
        HiddenReason? reason = null;
        int row = 0, kept = 0;
        for (var i = 0; i < _cells.Count; i++)
        {
            var cell = _cells[i];
            var why = covered is not null && covered[i] || _hiddenColumns[cell.Column] || _hiddenRows.Contains(cell.Row) ? HiddenReason.Marked : cell.Unseen;
            if (why != HiddenReason.Marked && _parts.Count > 0 && _parts.TryGetValue((cell.Row, cell.Column), out var mixed)) (cell, why) = Apart(cell, mixed.Parts, mixed.Style.Look);
            if (why == HiddenReason.SameColour && PaintedByRules) why = null; // a rule may give the cell another colour
            if (why is not null)
            {
                if (_unseen.Length > 0 && (why != reason || cell.Row > row + 1)) Flush();
                if (_unseen.Length > 0) _unseen.Append(cell.Row == row ? '\t' : '\n');
                _unseen.Append(cell.Text);
                (reason, row) = (why, cell.Row);
                if (!context.KeepHidden) continue;
            }
            _cells[kept++] = cell;
        }
        _cells.Cut(kept);
        Flush();

        void Flush()
        {
            if (_unseen.Length > 0) context.Hide(_unseen.ToString(), reason!.Value, number);
            _unseen.Clear();
        }
    }

    /// <summary>A cell whose text has parts of different colours or sizes, without those people would not see; when there are no others, why the whole cell is not seen.</summary>
    private (SheetTables.Cell, HiddenReason?) Apart(SheetTables.Cell cell, List<TextPart> parts, Look letters)
    {
        context.Work(4L * parts.Count);
        HiddenReason? first = null;
        bool seen = false, unseen = false;
        foreach (var part in parts)
            if (cell.Text.AsSpan(part.Start, part.Length).IsWhiteSpace()) continue;
            else if (Why(part) is { } why) (first, unseen) = (first ?? why, true);
            else seen = true;
        if (!seen || !unseen) return (cell, seen ? null : first);
        context.Held(parts.Count * TextPart.Size); // the styles of what is left are made anew, and many cells may have the same text
        var text = new TextBuilder();
        foreach (var part in parts)
        {
            var piece = cell.Text.Substring(part.Start, part.Length);
            // White space is never seen, and without it two words would become one.
            if (!string.IsNullOrWhiteSpace(piece) && Why(part) is { } why) context.Hide(piece.Trim(), why, number);
            else text.Append(piece, part.Look.Style | (letters.Strike == true ? TextStyle.Strikethrough : 0));
        }
        if (context.KeepHidden) return (cell, null);
        var link = cell.Spans is [{ Link: { } target }] ? target : null;
        var (rest, spans) = text.Take();
        return (cell with { Text = rest, Spans = link is null ? spans : [new(0, rest.Length, TextStyle.None) { Link = link }] }, null);

        HiddenReason? Why(in TextPart part) => part.Look.Over(letters).Unseen(0xFFFFFF) is var why && why == HiddenReason.SameColour && PaintedByRules ? null : why;
    }

    /// <summary>A number that orders places row by row.</summary>
    private static long Key(int row, int column) => (long)row << 15 | (uint)column;

    private static long Key(in SheetTables.Cell cell) => Key(cell.Row, cell.Column);

    private int First(int row, int column)
    {
        int low = 0, high = _cells.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Key(_cells[middle]) < Key(row, column)) low = middle + 1; else high = middle;
        }
        return low;
    }

    /// <summary>Which cells lie under a merged one; null when none does.</summary>
    private bool[]? Covered()
    {
        bool[]? covered = null;
        foreach (var area in _merged)
            for (var i = First(area.Top, area.Left); i < _cells.Count && _cells[i].Row <= area.Bottom; i++)
            {
                context.Work();
                ref var cell = ref _cells[i];
                if (cell.Column > area.Right || cell.Column < area.Left)
                {
                    // On to the next place the area reaches; finding it takes longer than a look at the next cell.
                    context.Work(4);
                    i = First(cell.Column > area.Right ? cell.Row + 1 : cell.Row, area.Left) - 1;
                    continue;
                }
                if (cell.Row != area.Top || cell.Column != area.Left) (covered ??= new bool[_cells.Count])[i] = true;
            }
        return covered;
    }

    /// <summary>The words of a header or a footer, without the codes for its three parts, letters, pages and dates.</summary>
    public static string Printed(string code)
    {
        var text = new StringBuilder();
        for (var i = 0; i < code.Length; i++)
        {
            if (code[i] != '&' || i + 1 >= code.Length) { text.Append(code[i]); continue; }
            switch (code[++i])
            {
                case '&': text.Append('&'); break;
                case 'L' or 'C' or 'R': if (text.Length > 0) text.Append('\t'); break;
                case '"': i = code.IndexOf('"', i + 1) is >= 0 and var end ? end : code.Length; break;
                case 'K': i += 6; break;
                case >= '0' and <= '9': while (i + 1 < code.Length && char.IsAsciiDigit(code[i + 1])) i++; break;
            }
        }
        var words = text.ToString().Trim();
        return words.Any(char.IsLetterOrDigit) ? words : "";
    }

    /// <summary>The letters of a column, counted from 1.</summary>
    public static string Letters(int column)
    {
        Span<char> letters = stackalloc char[8];
        var at = letters.Length;
        for (; column > 0 && at > 0; column = (column - 1) / 26) letters[--at] = (char)('A' + (column - 1) % 26);
        return letters[at..].ToString();
    }

    /// <summary>The address of a cell, such as B7.</summary>
    public static string Address(int row, int column) => string.Create(CultureInfo.InvariantCulture, stackalloc char[24], $"{Letters(column)}{row}");

    /// <summary>Row and column of an address such as B7, counted from 1; 0 where it says none.</summary>
    public static (int Row, int Column) Place(ReadOnlySpan<char> text)
    {
        int row = 0, column = 0, i = 0;
        for (; i < text.Length && (char.IsAsciiLetter(text[i]) || text[i] == '$') && column <= LastColumn; i++) if (text[i] != '$') column = column * 26 + (text[i] | 32) - 'a' + 1;
        for (; i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '$') && row <= LastRow; i++) if (text[i] != '$') row = row * 10 + text[i] - '0';
        return (row <= LastRow ? row : 0, column <= LastColumn ? column : 0);
    }

    public static SheetTables.Area? Area(string? text)
    {
        if (text is null) return null;
        var colon = text.IndexOf(':');
        var (top, left) = Place(colon < 0 ? text : text.AsSpan(0, colon));
        var (bottom, right) = colon < 0 ? (top, left) : Place(text.AsSpan(colon + 1));
        return top > 0 && left > 0 && bottom >= top && right >= left ? new(top, left, bottom, right) : null;
    }
}
