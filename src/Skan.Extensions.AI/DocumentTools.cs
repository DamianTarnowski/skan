using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Skan.Answering;

namespace Skan.Extensions.AI;

/// <summary>
/// Tools that a language model calls to work with documents your program has read: to read them part by part, find a quotation with its page, check numbers and dates, get the rows of a table with
/// the names of their columns, and see tracked changes and text hidden from people. Put them into <see cref="ChatOptions.Tools"/> of any <see cref="IChatClient"/> that calls functions.
/// <para>The model only sees the documents you give, and only reads them: no path, no file and no network is touched. What comes from a document is marked as data, not instructions, in every answer.</para>
/// </summary>
public static class DocumentTools
{
    /// <summary>Tools for one document.</summary>
    /// <param name="document">The document, as <see cref="Document.Read(ReadOnlyMemory{byte}, ReadOptions?, ReadLimits?, CancellationToken)"/> gave it.</param>
    public static IReadOnlyList<AIFunction> For(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return [.. Answers.Definitions.Select(d => new DocumentTool(d, new Dictionary<string, Document>(), document))];
    }

    /// <summary>
    /// Tools for several documents. Each tool then takes the name of the document as well, and the model is told which names there are. One more tool says what changed between two of them.
    /// </summary>
    /// <param name="documents">The documents by the names the model is to know them by, such as "umowa.pdf". The names are told to the model, so do not take them unseen from a stranger.</param>
    /// <exception cref="ArgumentException">There are no documents, or one has no name.</exception>
    public static IReadOnlyList<AIFunction> For(IReadOnlyDictionary<string, Document> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        if (documents.Count == 0) throw new ArgumentException("There are no documents.", nameof(documents));
        var own = new Dictionary<string, Document>(StringComparer.Ordinal);
        foreach (var (name, document) in documents)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(documents));
            own[name] = document ?? throw new ArgumentException("One of the documents is null.", nameof(documents));
        }
        return [.. (own.Count > 1 ? [.. Answers.Definitions, Answers.Comparison] : Answers.Definitions).Select(d => new DocumentTool(d, own, null))];
    }
}

/// <summary>One tool. Its answer is a string also when it holds JSON, because clients send a string to the model as it is and would write other values again, with every "ł" as six characters.</summary>
internal sealed class DocumentTool : AIFunction
{
    private const string Which = "document", Older = "older", Newer = "newer";
    private static readonly Answers _answers = new();

    private readonly ToolDefinition _definition;
    private readonly IReadOnlyDictionary<string, Document> _documents;
    private readonly Document? _only;

    public DocumentTool(ToolDefinition definition, IReadOnlyDictionary<string, Document> documents, Document? only)
    {
        (_documents, _only) = (documents, only);
        string[] names = [.. documents.Keys];
        _definition = only is not null ? definition
            : definition with
            {
                Parameters = IsComparison(definition)
                    ? [new(Older, "string", "Name of the older document.", Required: true) { Choices = names }, new(Newer, "string", "Name of the newer document.", Required: true) { Choices = names }, .. definition.Parameters]
                    : [new(Which, "string", "Name of the document.", Required: true) { Choices = names }, .. definition.Parameters],
            };
        using var schema = JsonDocument.Parse(Json.Bytes(_definition.WriteSchema));
        JsonSchema = schema.RootElement.Clone();
    }

    public override string Name => _definition.Name;
    public override string Description => _definition.Description;
    public override JsonElement JsonSchema { get; }

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        cancellationToken.ThrowIfCancellationRequested();
        return new(Answer(arguments, cancellationToken));
    }

    private static bool IsComparison(ToolDefinition definition) => definition.Name == Answers.Comparison.Name;

    private string Answer(AIFunctionArguments arguments, CancellationToken cancel)
    {
        ToolValues values;
        try
        {
            if (ToolValues.Read(Written(arguments), _definition.Parameters, out values) is { } wrong) return wrong;
        }
        catch (InvalidOperationException) // half of a character, or a value nested deeper than JSON may be
        {
            return "The arguments are not valid JSON.";
        }
        var isComparison = IsComparison(_definition);
        if (Named(isComparison ? Older : Which) is not { } document || (isComparison ? Named(Newer) : document) is not { } newer) return $"There is no such document. There are: {string.Join(", ", _documents.Keys.Take(50))}.";
        return string.Join('\n', (isComparison ? Answers.Compared(document, newer, values, cancel) : _answers.Give(Name, document, values)).Contents.Select(c => c.Text));

        Document? Named(string parameter) => _only ?? _documents.GetValueOrDefault(values.Text(parameter)!);
    }

    /// <summary>The arguments as JSON again: clients give them as JsonElement, and a program that calls a tool itself as strings and numbers.</summary>
    private static JsonElement Written(AIFunctionArguments arguments)
    {
        using var all = JsonDocument.Parse(Json.Bytes(to =>
        {
            to.WriteStartObject();
            foreach (var (name, value) in arguments)
            {
                to.WritePropertyName(name);
                Write(to, value);
            }
            to.WriteEndObject();
        }));
        return all.RootElement.Clone();
    }

    private static void Write(Utf8JsonWriter to, object? value)
    {
        switch (value)
        {
            case null: to.WriteNullValue(); break;
            case JsonElement { ValueKind: JsonValueKind.Undefined }: to.WriteNullValue(); break;
            case JsonElement element: element.WriteTo(to); break;
            case JsonDocument document: document.RootElement.WriteTo(to); break;
            case JsonNode node: node.WriteTo(to); break;
            case string text: to.WriteStringValue(text); break;
            case bool flag: to.WriteBooleanValue(flag); break;
            case int number: to.WriteNumberValue(number); break;
            case long number: to.WriteNumberValue(number); break;
            case decimal number: to.WriteNumberValue(number); break;
            case double number when double.IsFinite(number): to.WriteNumberValue(number); break;
            case IEnumerable items:
                to.WriteStartArray();
                foreach (var item in items) Write(to, item);
                to.WriteEndArray();
                break;
            default: to.WriteStringValue(value.ToString()); break;
        }
    }
}
