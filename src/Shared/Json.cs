using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Skan.Answering;

/// <summary>JSON written by hand: it works in NativeAOT, and the names are chosen and not taken from the code.</summary>
internal static class Json
{
    // Without the escapes meant for web pages, which would turn every Polish letter into six characters.
    private static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One value in one line.</summary>
    public static byte[] Bytes(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, Plain)) write(writer);
        return buffer.WrittenSpan.ToArray();
    }

    public static string Line(Action<Utf8JsonWriter> write) => Encoding.UTF8.GetString(Bytes(write));

    /// <summary>An enum in the way of JSON: SameColour is "sameColour".</summary>
    public static string Name<T>(T value) where T : struct, Enum => value.ToString() is var name ? char.ToLowerInvariant(name[0]) + name[1..] : "";

    public static void Write(Utf8JsonWriter to, QuoteMatch match, Action<Utf8JsonWriter>? more = null)
    {
        to.WriteStartObject();
        to.WriteString("match", Name(match.Kind));
        if (match.IsRecognized) to.WriteBoolean("recognized", true);
        Pages(to, match.Page, match.LastPage);
        to.WriteString("text", match.Text);
        WriteScale(to, match.Scale);
        more?.Invoke(to);
        Areas(to, match.Areas);
        to.WriteEndObject();
    }

    public static void Write(Utf8JsonWriter to, Chunk chunk)
    {
        to.WriteStartObject();
        to.WriteNumber("index", chunk.Index);
        to.WriteStartArray("headings");
        foreach (var heading in chunk.Headings) to.WriteStringValue(heading);
        to.WriteEndArray();
        if (chunk.Address is { } address) to.WriteString("address", address);
        if (chunk.LastAddress is { } last && last != chunk.Address) to.WriteString("lastAddress", last);
        if (chunk.Role != BlockRole.Body) to.WriteString("role", Name(chunk.Role));
        if (chunk.IsRecognized) to.WriteBoolean("recognized", true);
        WriteScale(to, chunk.Scale);
        Pages(to, chunk.Page, chunk.LastPage);
        to.WriteNumber("tokens", chunk.Tokens);
        if (chunk.Repeated > 0) to.WriteNumber("repeated", chunk.Repeated);
        to.WriteString("text", chunk.Text);
        Areas(to, chunk.Areas);
        to.WriteEndObject();
    }

    /// <summary>By what a number is to be multiplied; "unsure" when that is only likely.</summary>
    public static void WriteScale(Utf8JsonWriter to, decimal? scale)
    {
        if (scale is null) to.WriteString("scale", "unsure"); else if (scale != 1) to.WriteNumber("scale", scale.Value);
    }

    public static void Write(Utf8JsonWriter to, HiddenText hidden, int most = int.MaxValue)
    {
        to.WriteStartObject();
        if (hidden.Page is { } page) to.WriteNumber("page", page);
        to.WriteString("reason", Name(hidden.Reason));
        to.WriteString("text", Short(hidden.Text, most));
        to.WriteEndObject();
    }

    /// <summary>The start of a text, with a mark when it is not all of it.</summary>
    public static string Short(string text, int most) =>
        text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)] + "…";

    /// <summary>The string; null when it is none, or holds half of a character.</summary>
    public static string? String(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static void Pages(Utf8JsonWriter to, int? first, int? last)
    {
        if (first is not { } page) return;
        to.WriteNumber("page", page);
        if (last is { } end && end != page) to.WriteNumber("lastPage", end);
    }

    private static void Areas(Utf8JsonWriter to, IReadOnlyList<PageArea> areas)
    {
        if (areas.Count == 0) return;
        to.WriteStartArray("areas");
        foreach (var (page, bounds) in areas)
        {
            to.WriteStartObject();
            to.WriteNumber("page", page);
            to.WriteNumber("left", Math.Round(bounds.Left, 1));
            to.WriteNumber("top", Math.Round(bounds.Top, 1));
            to.WriteNumber("right", Math.Round(bounds.Right, 1));
            to.WriteNumber("bottom", Math.Round(bounds.Bottom, 1));
            to.WriteEndObject();
        }
        to.WriteEndArray();
    }
}
