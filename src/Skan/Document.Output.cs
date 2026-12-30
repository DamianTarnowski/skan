using Skan.Output;
using Skan.Quotes;

namespace Skan;

public sealed partial record Document
{
    /// <summary>
    /// The document as Markdown, meant for a language model: headings, lists and tables as such, without what is printed on every page. Letters that Markdown would take for
    /// its own marks are only guarded where they would change the structure, so it is not meant to be turned back into the same document.
    /// </summary>
    public string ToMarkdown(MarkdownOptions? options = null) => MarkdownWriter.Write(Blocks, options ?? MarkdownOptions.Default);

    /// <summary>The document as plain text: a line for each block and each row of a table, with tabs between its columns.</summary>
    /// <param name="pageHeadersAndFooters">Whether to write what is printed at the top and bottom of every page.</param>
    public string ToText(bool pageHeadersAndFooters = false) => MarkdownWriter.Plain(Blocks, pageHeadersAndFooters);

    /// <summary>
    /// Finds where a quotation stands in the document, so that a program can check whether what a model quotes is really there, and show it on the page. An empty list means
    /// that it is not there: a text that is only similar is never given. Differences that come from typesetting and not from the author are forgiven, and
    /// <see cref="QuoteMatch.Kind"/> says so. The best matches come first, equal ones in the order of the document.
    /// <para>It searches <see cref="Blocks"/>, so text people would not see (<see cref="Hidden"/>) does not confirm anything. A quotation with a part left out ("first … last")
    /// is two quotations. The first call prepares an index, kept in memory together with the document; the next ones are fast.</para>
    /// </summary>
    /// <param name="quote">The quotation, as plain text or as a part of what <see cref="ToMarkdown"/> gave.</param>
    /// <param name="options">How to search.</param>
    public IReadOnlyList<QuoteMatch> Locate(string quote, LocateOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(quote);
        options ??= LocateOptions.Default;
        options.Validate();
        return QuoteIndex.Of(this).Locate(quote, options);
    }
}
