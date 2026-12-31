namespace Skan;

/// <summary>What <see cref="Document.ToJson(JsonOptions)"/> writes. The shape is described in docs/json.md.</summary>
public sealed record JsonOptions
{
    /// <summary>The defaults: everything but the bytes of pictures and attachments.</summary>
    public static JsonOptions Default { get; } = new();

    /// <summary>Whether to write it in lines with indents, for people.</summary>
    public bool Indented { get; init; }

    /// <summary>Whether to write the bytes of pictures and attachments (as Base64). Without it only their size is written, and mails inside a mail are left out as other attachments are.</summary>
    public bool Data { get; init; }

    /// <summary>Whether to write the words of the pages with their places. They are most of the JSON of a PDF, and only <see cref="Document.Locate"/> needs them.</summary>
    public bool Words { get; init; } = true;
}
