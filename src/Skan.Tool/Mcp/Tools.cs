using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace Skan.Tool.Mcp;

/// <summary>The tools of the server. Their descriptions are written for a model that has never heard of Skan.</summary>
internal sealed class Tools(Folders folders)
{
    private const string Attachments = "list_attachments", Older = "older", Newer = "newer";

    private static readonly ToolParameter Path = new("path", "string", "Path of the file, absolute or relative to the folder of the server.", Required: true);
    private static readonly ToolParameter Inside = new("attachment", "string", "To open a file inside the document instead: its number from list_attachments, such as \"2\", or \"2/1\" for an attachment of an attachment.") { IsNumber = true };
    private static readonly ToolParameter Password = new("password", "string", "Password of an encrypted file, when the user gave one.");

    private static readonly ToolDefinition[] All =
    [
        .. Answers.Definitions.Select(d => d with { Parameters = [Path, .. d.Parameters, Inside, Password] }),
        new(Attachments, "List attachments",
            "Lists the files inside a mail, a PDF or a signed file (.p7m, .asice) with their numbers, names, types and sizes. Read one by passing its number as \"attachment\" to read_document.",
            [Path, Inside, Password]),
        Answers.Comparison with
        {
            Parameters =
            [
                new(Older, "string", "Path of the older document.", Required: true), new(Newer, "string", "Path of the newer document.", Required: true), .. Answers.Comparison.Parameters,
                new(Older + "_attachment", "string", "To take a file inside the older document instead: its number from list_attachments."),
                new(Newer + "_attachment", "string", "The same for the newer one."),
                new("password", "string", "Password of the encrypted files, when the user gave one."),
            ],
        },
        new(ScannedPages.Name, "Look at scanned pages",
            "Shows the pages of a PDF that are only pictures, so that you can read a scan yourself: read_document has no text for them. Pages that have such a picture beside their text are shown too. Without a page range it starts at the first such page. "
            + "One answer holds a few pages; it says which were left out and how to ask for them.",
            [
                Path,
                new("first_page", "integer", "First page to look at, from 1. When it is given, scans that have recognised text under them are shown too, so that the text can be checked.", Least: 1),
                new("last_page", "integer", "Last page to look at.", Least: 1),
                Inside, Password,
            ]),
    ];

    public static FrozenSet<string> Names { get; } = All.Select(t => t.Name).ToFrozenSet(StringComparer.Ordinal);

    private readonly Answers _answers = new(ScannedPages.Name, Attachments, ScannedPages.Unreadable);
    private readonly Library _library = new(folders);

    public static void WriteList(Utf8JsonWriter to)
    {
        to.WriteStartArray("tools");
        foreach (var tool in All)
        {
            to.WriteStartObject();
            to.WriteString("name", tool.Name);
            to.WriteString("title", tool.Title);
            to.WriteString("description", tool.Description);
            to.WritePropertyName("inputSchema");
            tool.WriteSchema(to);
            to.WriteStartObject("annotations");
            to.WriteBoolean("readOnlyHint", true);
            to.WriteBoolean("destructiveHint", false);
            to.WriteBoolean("idempotentHint", true);
            to.WriteBoolean("openWorldHint", false);
            to.WriteEndObject();
            to.WriteEndObject();
        }
        to.WriteEndArray();
    }

    /// <summary>Runs a tool that exists. What is wrong with the arguments or the file is told to the model, which can then do better.</summary>
    public async Task<ToolResult> CallAsync(string name, JsonElement arguments, CancellationToken cancel)
    {
        if (ToolValues.Read(arguments, All.First(t => t.Name == name).Parameters, out var values) is { } wrong) return ToolResult.Problem(wrong);
        if (name == Answers.Comparison.Name) return await CompareAsync(values, cancel).ConfigureAwait(false);
        var (document, problem) = await _library.ReadAsync(values.Text("path")!, values.Text("attachment"), values.Text("password"), cancel).ConfigureAwait(false);
        if (document is null) return ToolResult.Problem(problem!);
        cancel.ThrowIfCancellationRequested();
        return name switch
        {
            ScannedPages.Name => await ScannedPages.ShowAsync(document, values.Number("first_page"), values.Number("last_page"),
                pages => _library.PicturesAsync(values.Text("path")!, values.Text("attachment"), values.Text("password"), pages, cancel)).ConfigureAwait(false),
            Attachments => ListAttachments(document),
            _ => _answers.Give(name, document, values),
        };
    }

    private async Task<ToolResult> CompareAsync(ToolValues values, CancellationToken cancel)
    {
        var both = new Document[2];
        for (var i = 0; i < 2; i++)
        {
            var which = i == 0 ? Older : Newer;
            var (document, problem) = await _library.ReadAsync(values.Text(which)!, values.Text(which + "_attachment"), values.Text("password"), cancel).ConfigureAwait(false);
            if (document is null) return ToolResult.Problem($"The {which} document: {problem}");
            both[i] = document;
        }
        return Answers.Compared(both[0], both[1], values, cancel);
    }

    private static ToolResult ListAttachments(Document document) => ToolResult.Of(to =>
    {
        to.WriteStartObject();
        to.WriteNumber("count", document.Attachments.Count);
        to.WriteStartArray("attachments");
        for (var i = 0; i < Math.Min(document.Attachments.Count, Answers.MostListed); i++)
        {
            var attachment = document.Attachments[i];
            to.WriteStartObject();
            to.WriteString("attachment", (i + 1).ToString(CultureInfo.InvariantCulture));
            to.WriteString("name", Json.Short(attachment.Name, Answers.TitleLength));
            Answers.Text(to, "contentType", attachment.ContentType);
            Answers.Text(to, "description", attachment.Description);
            to.WriteNumber("bytes", attachment.Data.Length);
            if (attachment.IsInline) to.WriteBoolean("shownInText", true);
            if (attachment.IsElectronicInvoice) to.WriteBoolean("electronicInvoice", true);
            to.WriteEndObject();
        }
        to.WriteEndArray();
        if (document.Attachments.Count > 0) to.WriteString("note", Answers.FromFile);
        to.WriteEndObject();
    });

    /// <summary>The answer in the shape of the protocol.</summary>
    public static void Write(Utf8JsonWriter to, ToolResult result)
    {
        to.WriteStartArray("content");
        foreach (var content in result.Contents)
        {
            to.WriteStartObject();
            if (content.PictureType is { } type)
            {
                to.WriteString("type", "image");
                to.WriteBase64String("data", content.Picture.Span);
                to.WriteString("mimeType", type);
            }
            else
            {
                to.WriteString("type", "text");
                to.WriteString("text", content.Text);
            }
            to.WriteEndObject();
        }
        to.WriteEndArray();
        if (result.Data is not null)
        {
            to.WritePropertyName("structuredContent");
            to.WriteRawValue(result.Data);
        }
        to.WriteBoolean("isError", result.IsError);
    }
}
