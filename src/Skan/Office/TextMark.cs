using System.Text;

namespace Skan.Office;

/// <summary>Who changed something while changes were tracked, how and when.</summary>
internal sealed record Revision(ChangeKind Kind, string? Author, DateTimeOffset? Date)
{
    public bool IsGone => Kind is ChangeKind.Deleted or ChangeKind.MovedFrom;

    /// <summary>A date as the file writes it. Some programs write one of long ago when they do not know it.</summary>
    public static DateTimeOffset? When(string? text) => Package.Date(text) is { Year: >= 1900 } date ? date : null;

    /// <summary>A date as old Word files and RTF pack it: minutes, hours, days, months and years since 1900 in the bits of one number, by the clock of the author.</summary>
    public static DateTimeOffset? When(int bits)
    {
        int minute = bits & 63, hour = bits >> 6 & 31, day = bits >> 11 & 31, month = bits >> 16 & 15, year = 1900 + (bits >> 20 & 511);
        return month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) && hour < 24 && minute < 60 ? new(year, month, day, hour, minute, 0, TimeSpan.Zero) : null;
    }

    public static string? Who(string? text) => text?.Trim() is { Length: > 0 } name ? name : null;

    /// <summary>Whether two pieces side by side are one change. Word stamps every run anew, so the time does not part them.</summary>
    public bool Joins(Revision other) => Kind == other.Kind && Author == other.Author;
}

internal enum MarkKind : byte
{
    /// <summary>A stretch that was put in, or a place where something was taken out.</summary>
    Change,
    /// <summary>The text a comment is about begins.</summary>
    From,
    /// <summary>It ends.</summary>
    To,
    /// <summary>The place a comment is tied to.</summary>
    Here,
}

/// <summary>Something that is said about a place in a text but is not in it. It goes with the text through the readers, which trim it, join it and put it in cells, until <see cref="MarkCollector"/> takes it.</summary>
internal readonly record struct TextMark(MarkKind Kind, int At, int Length = 0)
{
    public Revision? Revision { get; init; }

    /// <summary>The text that was taken out.</summary>
    public StringBuilder? Gone { get; init; }

    /// <summary>The comment, by the name the file has for it.</summary>
    public string? Comment { get; init; }
}

/// <summary>A mark in a cell of a table, or between its rows, when the column is -1.</summary>
internal readonly record struct CellMark(int Row, int Column, TextMark Mark);

/// <summary>A comment while the document is being read.</summary>
internal sealed class Remark
{
    /// <summary>What the marks in the text call it.</summary>
    public string? Id { get; init; }
    /// <summary>What the marks around the text it is about call it, when that is another name.</summary>
    public string? Range { get; set; }
    public string? Author { get; init; }
    public DateTimeOffset? Date { get; set; }
    public string? Address { get; init; }
    /// <summary>What answers call it, and what the comment it answers is called.</summary>
    public string? Thread { get; set; }
    public string? Parent { get; set; }
    public bool Resolved { get; set; }
    /// <summary>Its text, when its blocks say more than that.</summary>
    public string? Text { get; private init; }

    public Remark With(string text, string? address = null) => new() { Id = Id, Range = Range, Author = Author, Date = Date, Address = address ?? Address, Thread = Thread, Parent = Parent, Resolved = Resolved, Text = text };
}

/// <summary>
/// Stands among the blocks where a text was that is gone, or in front of the blocks of a comment. It never leaves the readers: <see cref="MarkCollector"/> takes all of them out. Whoever counts
/// blocks before that has to pass over it.
/// </summary>
internal sealed record Trace(IReadOnlyList<TextMark> Marks) : Block
{
    internal override string TypeName => throw new InvalidOperationException("A trace never leaves the readers.");

    /// <summary>The comment whose blocks follow.</summary>
    public Remark? Remark { get; init; }

    /// <summary>Whether nothing around it is shown, so that there is no place to name.</summary>
    public bool Nowhere { get; init; }
}
