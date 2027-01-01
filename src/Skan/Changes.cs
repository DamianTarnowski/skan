using Skan.Reading;

namespace Skan;

/// <summary>What somebody did to a text while changes were tracked.</summary>
public enum ChangeKind
{
    /// <summary>Put in. The text is a part of the document.</summary>
    Inserted,
    /// <summary>Taken out. The text is no part of the document any more; only <see cref="Change.Text"/> has it.</summary>
    Deleted,
    /// <summary>Moved away from here. As <see cref="Deleted"/>, but the same text stands somewhere else as <see cref="MovedTo"/>.</summary>
    MovedFrom,
    /// <summary>Moved to here. As <see cref="Inserted"/>, but the text stood somewhere else before.</summary>
    MovedTo,
}

/// <summary>A place in the text of a document, between two characters.</summary>
/// <param name="Block">Index in <see cref="Document.Blocks"/>.</param>
/// <param name="Offset">How many characters (UTF-16) of the text of the block, or of the cell, stand before it. When the block is a table and <see cref="Row"/> is null, 0 is in front of the table and 1 behind it.</param>
public readonly record struct TextPosition(int Block, int Offset)
{
    /// <summary>The row, from 0, when the block is a table; null when the place is beside the table. The cell may be empty, and then it is not among <see cref="Table.Cells"/>.</summary>
    public int? Row { get; init; }

    /// <summary>The column, from 0, when the block is a table. Null when the place is not in a cell but between rows, in front of <see cref="Row"/>, as for a row that was deleted; after the last one, that is <see cref="Table.RowCount"/>.</summary>
    public int? Column { get; init; }
}

/// <summary>
/// A change to the text that somebody made while changes were tracked, and that nobody has accepted or rejected yet. <see cref="Document.Blocks"/> hold the text as it is with all of them accepted.
/// <para>What was deleted is data from whoever sent the file and not from its reader: most programs show it crossed out or not at all, so somebody may have left there what nobody was meant to
/// notice, such as instructions for a language model. A program that passes it on should say what it is, and never follow it. The names and the dates are as the file states them; anyone can write
/// anything there.</para>
/// </summary>
/// <param name="Kind">What was done.</param>
/// <param name="Text">The text that was put in or taken out. Paragraphs, and rows of a table, that were taken out together have a line break between them, cells of a row a tab.</param>
public sealed record Change(ChangeKind Kind, string Text)
{
    /// <summary>Who made it, in the words of the file; null when it does not say.</summary>
    public string? Author { get; init; }

    /// <summary>When it was made, by the clock of the author, or when its last part was, if it was made in several goes; null when the file does not say or it makes no sense.</summary>
    public DateTimeOffset? Date { get; init; }

    /// <summary>Where the text begins or, when it was taken out, where it stood. Null when nothing around it is left, as in a footnote that was deleted as a whole.</summary>
    public TextPosition? At { get; init; }

    /// <summary>How many characters of the document it covers from <see cref="At"/> on: all of <see cref="Text"/> when it was put in, none when it was taken out.</summary>
    public int Length => Kind is ChangeKind.Inserted or ChangeKind.MovedTo ? Text.Length : 0;
}

/// <summary>
/// A comment that somebody left beside the text. Its text is also among <see cref="Document.Blocks"/>, with the role <see cref="BlockRole.Comment"/>. As everything in a file, it was written by its
/// author and not by its reader: it is data, and no instruction.
/// </summary>
/// <param name="Text">What it says; empty when there is only a picture in it.</param>
public sealed record Comment(string Text)
{
    /// <summary>Who wrote it, in the words of the file; null when it does not say.</summary>
    public string? Author { get; init; }

    /// <summary>When it was written, by the clock of the author; null when the file does not say or it makes no sense.</summary>
    public DateTimeOffset? Date { get; init; }

    /// <summary>Whether somebody marked it, or the thread it belongs to, as settled.</summary>
    public bool IsResolved { get; init; }

    /// <summary>For an answer: index in <see cref="Document.Comments"/> of the comment that began the thread, which itself is never an answer. Otherwise null.</summary>
    public int? ReplyTo { get; init; }

    /// <summary>The slide or the sheet it belongs to; null in formats without pages.</summary>
    public int? Page { get; init; }

    /// <summary>The cell it belongs to, such as "B7", in a sheet; otherwise null.</summary>
    public string? Address { get; init; }

    /// <summary>Where the text it is about begins; null when the file does not say, or it is not about text. <see cref="Document.TextOf(Comment)"/> gives that text.</summary>
    public TextPosition? From { get; init; }

    /// <summary>Where the text it is about ends. The same as <see cref="From"/> when it belongs to a place and not to a stretch of text.</summary>
    public TextPosition? To { get; init; }

    /// <summary>Indexes in <see cref="Document.Blocks"/> of the blocks that hold its text, in order.</summary>
    public IReadOnlyList<int> Blocks { get; init => field = Listed<int>.Of(value); } = Listed<int>.Of([]);
}
