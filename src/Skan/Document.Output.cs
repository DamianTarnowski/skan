using Skan.Output;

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
}
