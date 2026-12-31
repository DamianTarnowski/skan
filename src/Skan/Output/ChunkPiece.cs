namespace Skan.Output;

/// <summary>The headings above a place, from the innermost to the outermost.</summary>
internal sealed class Section(Section? parent, int level, Heading heading, string title)
{
    public Section? Parent => parent;
    public int Level => level;
    public Heading Heading => heading;
    public string Title => title;
}

/// <summary>
/// The smallest part a document is cut into before chunks are put together: characters <see cref="From"/> to <see cref="To"/> of a text, or cells of a table.
/// Pieces of one block that stay together are written as one text again, so the cuts between them leave no trace.
/// </summary>
internal sealed record ChunkPiece(int Block, int From, int To)
{
    public int Tokens { get; init; }

    /// <summary>The headings it lies under, itself included when it is one.</summary>
    public Section? Section { get; init; }

    public bool IsHeading { get; init; }

    /// <summary>Whether it must not be the last in a chunk: a heading, or "The tenant pays:" before a list.</summary>
    public bool KeepWithNext { get; init; }

    /// <summary>The name of a table, when it does not go with its rows.</summary>
    public bool IsName { get; init; }

    /// <summary>Set for rows of a table.</summary>
    public TablePlan? Table { get; init; }

    /// <summary>A part of a row too long for one chunk: it is written as a table of its own, with only the columns it has.</summary>
    public bool Narrow { get; init; }

    /// <summary>For a narrow one, whether the header of its columns fits above it.</summary>
    public bool Header { get; init; }

    /// <summary>For a narrow one of a single cell, the characters of its text; null for the whole.</summary>
    public (int From, int To)? Characters { get; init; }

    public bool Continues(ChunkPiece before) => Block == before.Block && From == before.To && !Narrow && !before.Narrow && IsName == before.IsName;
}

/// <summary>What is known about a table that is being cut.</summary>
internal sealed class TablePlan(Table table, int headerCells, int headerRows, int columns)
{
    private readonly int _cells = headerCells;
    private bool? _isMerged; // asked for once, because a plan is also made for each few rows that are counted

    public Table Table => table;
    public int Columns => columns;

    /// <summary>Which rows and columns are written.</summary>
    public TableShape Shape => field ??= new(table);

    /// <summary>Whether it has cells that take more than one place.</summary>
    public bool IsMerged => (_isMerged ??= table.Cells.Any(c => c.RowSpan > 1 || c.ColumnSpan > 1)).Value;

    /// <summary>Whether the header, with the name of the table, is short enough to be repeated in each chunk.</summary>
    public bool Repeats { get; set; } = true;

    /// <summary>How many cells at the start make the header that is repeated.</summary>
    public int HeaderCells => Repeats ? _cells : 0;
    public int HeaderRows => Repeats ? headerRows : 0;
    public int HeaderTokens { get; set; }

    /// <summary>Cells of the header by each column they stand over, for the parts of long rows. A heading over more than 64 columns says little about the last of them.</summary>
    public ILookup<int, TableCell> Header => field ??= table.Cells.Take(_cells).SelectMany(c => Enumerable.Range(c.Column, Math.Clamp(c.ColumnSpan, 1, 64)).Select(column => (column, c))).ToLookup(p => p.column, p => p.c);
}
