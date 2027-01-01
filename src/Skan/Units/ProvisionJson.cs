using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Skan.Units;

/// <summary>Writes a tree of provisions as JSON.</summary>
internal static class ProvisionJson
{
    // Written out, so that renaming something in the code cannot change files that others have saved.
    private static string Name(ProvisionKind kind) => kind switch
    {
        ProvisionKind.Annex => "annex", ProvisionKind.Part => "part", ProvisionKind.Book => "book", ProvisionKind.Title => "title", ProvisionKind.Division => "division", ProvisionKind.Chapter => "chapter",
        ProvisionKind.Subchapter => "subchapter", ProvisionKind.Article => "article", ProvisionKind.Section => "section", ProvisionKind.Clause => "clause", ProvisionKind.Paragraph => "paragraph",
        ProvisionKind.Point => "point", ProvisionKind.Letter => "letter", ProvisionKind.Item => "item", ProvisionKind.Indent => "indent",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private const int Version = 1;

    public static string Write(ProvisionTree tree, bool indented)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var to = new Utf8JsonWriter(buffer, new() { Indented = indented, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            to.WriteStartObject();
            to.WriteNumber("skanProvisions", Version);
            to.WriteStartArray("provisions");
            foreach (var unit in tree.Roots) Write(to, unit);
            to.WriteEndArray();
            to.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>One and what lies in it. The tree has at most <see cref="UnitBuilder.MostDepth"/> levels.</summary>
    private static void Write(Utf8JsonWriter to, Provision unit)
    {
        to.WriteStartObject();
        to.WriteString("kind", Name(unit.Kind));
        if (unit.Number.Length > 0) to.WriteString("number", unit.Number);
        var (address, path) = (unit.Address, unit.Path);
        to.WriteString("address", address);
        if (path != address) to.WriteString("path", path);
        if (unit.Title is { } title) to.WriteString("title", title);
        if (unit.IsQuoted) to.WriteBoolean("quoted", true);
        to.WriteNumber("firstBlock", unit.FirstBlock);
        if (unit.Start != 0) to.WriteNumber("start", unit.Start);
        to.WriteNumber("lastBlock", unit.LastBlock);
        if (unit.End != 0) to.WriteNumber("end", unit.End);
        if (unit.Page is { } page) to.WriteNumber("page", page);
        if (unit.LastPage is { } last && last != unit.Page) to.WriteNumber("lastPage", last);
        if (unit.Inside.Count > 0)
        {
            to.WriteStartArray("children");
            foreach (var part in unit.Inside) Write(to, part);
            to.WriteEndArray();
        }
        to.WriteEndObject();
        if (to.BytesPending > 1 << 20) to.Flush();
    }
}
