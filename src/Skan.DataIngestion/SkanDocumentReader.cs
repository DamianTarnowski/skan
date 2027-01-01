using Microsoft.Extensions.DataIngestion;

namespace Skan.DataIngestion;

/// <summary>
/// Reads documents for a pipeline of Microsoft.Extensions.DataIngestion. Every page that has something to read becomes a section with its number, headings keep their levels and tables their cells.
/// Safe to use from many threads.
/// </summary>
/// <param name="options">What to read and how. The file name is taken from the identifier of the document unless it is given here.</param>
/// <param name="limits">How much one document may cost.</param>
public sealed class SkanDocumentReader(ReadOptions? options = null, ReadLimits? limits = null) : IngestionDocumentReader
{
    // A sheet with one value in its last corner has seventeen billion cells. Above this a table comes row by row, with nothing for the empty places.
    private const long MostCells = 5_000_000;

    /// <summary>
    /// Called with the identifier and the document as Skan read it, before it is handed to the pipeline, which has no place for warnings, hidden text and attachments.
    /// </summary>
    public Action<string, Document>? OnRead { get; init; }

    /// <summary>
    /// Whether to keep what is printed at the top and bottom of every page, as <see cref="IngestionDocumentFooter"/>. The chunkers of the pipeline do not tell it from the text,
    /// so it would stand in the middle of sentences.
    /// </summary>
    public bool PageHeadersAndFooters { get; init; }

    /// <summary>
    /// Whether to keep older mails that a mail quotes. The chunkers of the pipeline do not tell them from what is new, and in a whole thread they come again with every answer.
    /// Mails that are only handed on are always kept. Elements of all of them have the metadata <c>role</c>: <c>quoted</c>, <c>forwarded</c>.
    /// </summary>
    public bool QuotedMails { get; init; } = true;

    /// <summary>Whether to keep the signatures of mails, whose metadata <c>role</c> is <c>signature</c>.</summary>
    public bool Signatures { get; init; } = true;

    /// <summary>Reads a document from a stream.</summary>
    /// <param name="source">The stream, read to its end.</param>
    /// <param name="identifier">What the document is known by, such as its path. Its ending tells apart formats that are plain text.</param>
    /// <param name="mediaType">Type of the file. Used only when neither the contents nor the identifier tell the format.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <exception cref="DocumentRejectedException">The document cannot be read, or goes over a limit.</exception>
    public override async Task<IngestionDocument> ReadAsync(Stream source, string identifier, string mediaType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        var own = options ?? ReadOptions.Default;
        var result = await Document.ReadAsync(source, own.FileName is null ? own with { FileName = NameOf(identifier, mediaType) } : own, limits, cancellationToken).ConfigureAwait(false);
        if (result is not ReadResult.Done { Document: var document })
        {
            var rejected = (ReadResult.Rejected)result;
            throw new DocumentRejectedException(rejected.Reason, rejected.Message);
        }
        OnRead?.Invoke(identifier, document);
        return Convert(document, identifier, new() { PageHeadersAndFooters = PageHeadersAndFooters, QuotedMails = QuotedMails, Signatures = Signatures });
    }

    /// <summary>Gives a document that was read already the shape a pipeline takes.</summary>
    /// <param name="document">The document.</param>
    /// <param name="identifier">What it is known by.</param>
    /// <param name="options">What to keep.</param>
    public static IngestionDocument Convert(Document document, string identifier, TextOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        options ??= TextOptions.Default;
        var made = new IngestionDocument(identifier);
        IngestionDocumentSection? section = null;
        foreach (var block in document.Blocks)
        {
            if (!options.PageHeadersAndFooters && block.Role is BlockRole.PageHeader or BlockRole.PageFooter || !options.QuotedMails && block.Role == BlockRole.Quoted || !options.Signatures && block.Role == BlockRole.Signature) continue;
            // A block without a page belongs with the one before it.
            if (section is null || block.Page is { } page && page != section.PageNumber)
            {
                section = new() { PageNumber = block.Page };
                Describe(section, document);
                made.Sections.Add(section);
            }
            foreach (var element in Elements(block))
            {
                element.PageNumber = block.Page;
                if (block.Bounds is { } bounds) element.Metadata["bounds"] = (double[])[bounds.Left, bounds.Top, bounds.Right, bounds.Bottom];
                if (block switch { TextBlock { Parts: [.., var part] } => part.Area.Page, Table table => table.LastPage, _ => null } is { } last && last != block.Page) element.Metadata["lastPage"] = last;
                if (block.Role != BlockRole.Body) element.Metadata["role"] = Name(block.Role);
                if (block is Table counted && Scale(document, counted) is { } scale) element.Metadata["scale"] = (double)scale;
                section.Elements.Add(element);
            }
        }
        return made;
    }

    /// <summary>By what the numbers of a table are to be multiplied, when it says that they are in thousands or millions, all of them.</summary>
    private static decimal? Scale(Document document, Table table)
    {
        var (scales, values) = (document.ScalesOf(table), table.Values(document.FindDecimalMark()));
        decimal? all = null;
        for (var i = 0; i < scales.Count; i++)
        {
            if (values[i] is null || table.Cells[i].Row < table.HeaderRows || table.Cells[i].Text.Contains('%')) continue;
            if (scales[i] is not { } own || all is { } other && other != own) return null;
            all = own;
        }
        return all is 1 ? null : all;
    }

    private static string? NameOf(string identifier, string? mediaType)
    {
        var name = identifier[(identifier.LastIndexOfAny(['/', '\\']) + 1)..];
        if (Path.HasExtension(name)) return name;
        return name + mediaType?.Split(';')[0].Trim().ToLowerInvariant() switch
        {
            "text/html" or "application/xhtml+xml" => ".html",
            "text/csv" => ".csv",
            "text/tab-separated-values" => ".tsv",
            "text/markdown" => ".md",
            "text/plain" => ".txt",
            "message/rfc822" => ".eml",
            _ => "",
        };
    }

    // A pipeline has no metadata for a whole document, so each section has it.
    private static void Describe(IngestionDocumentSection section, Document document)
    {
        void Add(string name, object? value)
        {
            if (value is not null and not "") section.Metadata[name] = value;
        }
        Add("title", document.Info.Title);
        Add("author", document.Info.Author);
        Add("language", document.Info.Language);
        Add("created", document.Info.Created);
        Add("modified", document.Info.Modified);
        if (document.Mail is not { } mail) return;
        Add("subject", mail.Subject);
        Add("from", mail.From);
        Add("to", mail.To);
        Add("cc", mail.Cc);
        Add("date", mail.Date);
    }

    private static IEnumerable<IngestionDocumentElement> Elements(Block block)
    {
        if (block is Table { Cells.Count: > 0 } large && (long)large.RowCount * large.ColumnCount > MostCells)
        {
            foreach (var row in large.Cells.GroupBy(c => c.Row))
                if (string.Join('\t', row.Select(c => c.Text)) is var line && !string.IsNullOrWhiteSpace(line)) yield return new IngestionDocumentParagraph(line) { Text = line };
            yield break;
        }
        var markdown = new Document { Format = DocumentFormat.Text, Blocks = [block with { Role = BlockRole.Body }] }.ToMarkdown().Trim('\n');
        if (string.IsNullOrWhiteSpace(markdown) && block is not Picture) yield break;
        if (block.Role is BlockRole.PageHeader or BlockRole.PageFooter)
        {
            yield return new IngestionDocumentFooter(markdown) { Text = TextOf(block) };
            yield break;
        }
        yield return block switch
        {
            Heading heading => new IngestionDocumentHeader(markdown) { Text = heading.Text, Level = heading.Level },
            Table table => new IngestionDocumentTable(markdown, Cells(table)) { Text = TextOf(table) },
            Picture picture => new IngestionDocumentImage(string.IsNullOrWhiteSpace(markdown) ? "![]()" : markdown)
            {
                AlternativeText = picture.Description, MediaType = picture.ContentType, Content = picture.Data.IsEmpty ? null : picture.Data, Text = picture.Description,
            },
            _ => new IngestionDocumentParagraph(markdown) { Text = TextOf(block) },
        };
    }

    /// <summary>The cells in their places. A merged cell stands in its first place and the rest of it is null, as is every place without a cell.</summary>
    private static IngestionDocumentElement?[,] Cells(Table table)
    {
        var cells = new IngestionDocumentElement?[table.RowCount, table.ColumnCount];
        foreach (var cell in table.Cells)
        {
            if (cell.Text.Length == 0 || cell.Row < 0 || cell.Row >= table.RowCount || cell.Column < 0 || cell.Column >= table.ColumnCount) continue;
            var markdown = new Document { Format = DocumentFormat.Text, Blocks = [new Paragraph(cell.Text) { Spans = cell.Spans }] }.ToMarkdown().Trim('\n');
            if (string.IsNullOrWhiteSpace(markdown)) continue;
            cells[cell.Row, cell.Column] = new IngestionDocumentParagraph(markdown) { Text = cell.Text, PageNumber = cell.Page ?? table.Page };
        }
        return cells;
    }

    private static string TextOf(Block block) => new Document { Format = DocumentFormat.Text, Blocks = [block with { Role = BlockRole.Body }] }.ToText().Trim('\n');

    private static string Name(BlockRole role) => role.ToString() is var name ? char.ToLowerInvariant(name[0]) + name[1..] : "";
}
