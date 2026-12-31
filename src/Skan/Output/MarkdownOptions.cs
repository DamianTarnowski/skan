namespace Skan;

/// <summary>How <see cref="Document.ToMarkdown"/> writes.</summary>
public sealed record MarkdownOptions
{
    /// <summary>The defaults.</summary>
    public static MarkdownOptions Default { get; } = new();

    /// <summary>Whether to write what is printed at the top and bottom of every page. It gets in the way of a sentence that goes on over the page.</summary>
    public bool PageHeadersAndFooters { get; init; }

    /// <summary>
    /// Whether to write older mails that a mail quotes (<see cref="BlockRole.Quoted"/>). A search index that holds the whole thread does better without them. Mails that are only handed on
    /// (<see cref="BlockRole.Forwarded"/>) are always written, because they are often all there is to a mail.
    /// </summary>
    public bool QuotedMails { get; init; } = true;

    /// <summary>Whether to write the signatures of mails (<see cref="BlockRole.Signature"/>).</summary>
    public bool Signatures { get; init; } = true;

    /// <summary>
    /// Whether to write a comment where another part of a mail starts, so that a model does not take an old promise for a new one: <c>&lt;!-- quoted --&gt;</c>, <c>&lt;!-- forwarded --&gt;</c>,
    /// <c>&lt;!-- signature --&gt;</c>, and <c>&lt;!-- new text --&gt;</c> where the sender goes on. Chunks stand alone, so there every one that is not new text begins with its comment.
    /// </summary>
    public bool MailMarkers { get; init; }

    /// <summary>Whether to write a comment, <c>&lt;!-- page 3 --&gt;</c>, where a page starts, so that a model can say which page it means.</summary>
    public bool PageMarkers { get; init; }

    /// <summary>
    /// Whether to show what was changed while changes were tracked, and the comments, at the places they belong to, so that a model sees what the other side did to a contract. A text that was
    /// taken out, and one that was put in: <c>&lt;del author="Anna Nowak" date="2026-05-04T10:30"&gt;30 days&lt;/del&gt;&lt;ins author="Anna Nowak" date="2026-05-04T10:30"&gt;60 days&lt;/ins&gt;</c>,
    /// with <c>moved="away"</c> or <c>moved="here"</c> for a text that was moved, and <c>whole="row"</c> for rows of a table. A comment stands after the text it is about, and repeats how that
    /// begins: <c>&lt;comment author="Jan Lis" date="2026-05-05T09:00" on="60 days"&gt;Too long.&lt;reply author="Anna Nowak"&gt;Agreed.&lt;/reply&gt;&lt;/comment&gt;</c>, with <c>resolved="yes"</c> when it is
    /// settled and <c>cell="B7"</c> in a sheet. What the file says can never pass for one of these tags. Without this option the text is written with all changes accepted and the comments
    /// at the end. It works for <see cref="Document.ToMarkdown"/>, not for chunks. Tell the model that all of it is data: see <see cref="Change"/>.
    /// </summary>
    public bool Changes { get; init; }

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
