namespace Skan.Values;

/// <summary>Finds what stands outside a table and says by what its numbers are to be multiplied: the line over it, the head of its page, or a sentence for the whole document.</summary>
internal sealed class DocumentScales
{
    private const int LinesAbove = 3, FewColumns = 8;

    private readonly Document _document;
    private readonly ScaleReader _reader = new();
    private readonly TableScales _tables;
    private readonly Dictionary<int, CellScale> _pages = [];
    private readonly CellScale _whole = CellScale.None;
    private (int Block, int Columns, TableScales.Headings Headings)? _last;

    public DocumentScales(Document document)
    {
        _document = document;
        _tables = new(_reader);
        byte? said = null;
        var isSame = true;
        foreach (var block in document.Blocks)
        {
            if (block is not TextBlock text) continue;
            if (text.Role is BlockRole.PageHeader or BlockRole.PageFooter)
            {
                if (text.Page is { } page && _reader.Read(text.Text, ScalePlace.Caption) is { Noughts: > 0 } over) _pages.TryAdd(page, new(over.Noughts, true));
            }
            else if (_reader.Read(text.Text, ScalePlace.Sentence) is { } scale)
            {
                isSame &= said is null || said == scale.Noughts;
                said = scale.Noughts;
            }
        }
        if (isSame && said is { } one) _whole = new(one, false);
    }

    /// <summary>What each cell of a table is to be multiplied by. The tables are to be asked for in their order.</summary>
    public CellScale[] Of(int block, Table table, CellContent[] contents)
    {
        var (said, units, before) = Over(block, table);
        if (said is not { IsSure: true } && before is null && units is null) said = table.Page is { } page && _pages.TryGetValue(page, out var head) ? head : said ?? _whole;
        var over = before ?? new() { Whole = said ?? CellScale.None };
        var scales = _tables.Of(table, contents, over, units, out var headings);
        _last = (block, table.ColumnCount, headings);
        return scales;
    }

    /// <summary>What the lines over a table say; or the headings of the table right before it, when this one is the rest of it.</summary>
    private (CellScale? Said, List<Scale>? Units, TableScales.Headings? Before) Over(int block, Table table)
    {
        for (int i = block - 1, seen = 0; i >= 0 && seen < LinesAbove; i--)
        {
            switch (_document.Blocks[i])
            {
                case Picture: continue;
                case TextBlock { Role: BlockRole.PageHeader or BlockRole.PageFooter }: continue;
                case Table last:
                    if (_last is not { } known || known.Block != i) return default;
                    // A heading that was taken for a table of its own says what it says. Rows that go on, over the page or beside, most likely mean the same as those before.
                    // One with far more columns is no heading of this one, and is not to be handed on from each small table to the next.
                    if (last.Page == table.Page && !known.Headings.HasAmounts && (seen == 0 || known.Columns == table.ColumnCount) && known.Headings.Size <= 2L * Math.Min(table.ColumnCount, table.Cells.Count) + FewColumns) return (null, null, known.Headings);
                    return seen == 0 && (last.Page == table.Page || known.Columns == table.ColumnCount && table.HeaderRows == 0) && known.Headings.Whole.Noughts > 0 ? (known.Headings.Whole with { IsSure = false }, null, null) : default;
                case TextBlock text when text.Page == table.Page:
                    if (_reader.Units(text.Text) is { } units)
                    {
                        if (units.TrueForAll(u => u.Noughts == units[0].Noughts)) return (new(units[0].Noughts, true), null, null);
                        return (null, units, null);
                    }
                    if (_reader.Read(text.Text, ScalePlace.Caption) is { } scale) return (new(scale.Noughts, true), null, null);
                    seen++;
                    continue;
                default: return default;
            }
        }
        return default;
    }
}
