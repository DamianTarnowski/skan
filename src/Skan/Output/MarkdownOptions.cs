namespace Skan;

/// <summary>How <see cref="Document.ToMarkdown"/> writes.</summary>
public sealed record MarkdownOptions
{
    /// <summary>The defaults.</summary>
    public static MarkdownOptions Default { get; } = new();

    /// <summary>Whether to write what is printed at the top and bottom of every page. It gets in the way of a sentence that goes on over the page.</summary>
    public bool PageHeadersAndFooters { get; init; }

    /// <summary>Whether to write a comment, <c>&lt;!-- page 3 --&gt;</c>, where a page starts, so that a model can say which page it means.</summary>
    public bool PageMarkers { get; init; }

    /// <summary>Whether to write bold, italic and crossed out text and links as such. Raised and lowered text is always marked, because without it 109² reads 1092.</summary>
    public bool Styles { get; init; } = true;

    /// <summary>How to write tables. Merged cells keep their meaning only in HTML, so tables that have them are written that way by default.</summary>
    public TableStyle Tables { get; init; } = TableStyle.HtmlWhenMerged;
}

/// <summary>How tables are written in Markdown.</summary>
public enum TableStyle
{
    /// <summary>With <c>|</c> between columns. The text of a merged cell stands in its first column and row, and the rest of it is empty.</summary>
    Pipes,

    /// <summary>As HTML, which keeps merged cells.</summary>
    Html,

    /// <summary>As HTML where cells are merged, with <c>|</c> otherwise.</summary>
    HtmlWhenMerged,
}
