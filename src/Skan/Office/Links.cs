namespace Skan.Office;

/// <summary>Decides which addresses a document from a stranger may lead to.</summary>
internal static class Links
{
    private const int Longest = 2_048;

    /// <summary>The address, when it is one of the web or of mail; otherwise null.</summary>
    public static string? Safe(string? address)
    {
        if (address is null || address.Length > Longest) return null;
        address = address.Trim();
        foreach (var start in (ReadOnlySpan<string>)["http://", "https://", "mailto:"])
            if (address.Length > start.Length && address.StartsWith(start, StringComparison.OrdinalIgnoreCase) && !address.AsSpan().ContainsAnyInRange('\0', ' ')) return address;
        return null;
    }

    /// <summary>The address in the code of a field, such as <c>HYPERLINK "https://example.com" \o "tip"</c>.</summary>
    public static string? OfField(string code)
    {
        var text = code.AsSpan().TrimStart();
        if (!text.StartsWith("HYPERLINK", StringComparison.OrdinalIgnoreCase)) return null;
        text = text[9..].TrimStart();
        if (text.IsEmpty || text[0] == '\\') return null; // \l leads to a place in the same document
        var quoted = text[0] == '"';
        if (quoted) text = text[1..];
        var end = text.IndexOf(quoted ? '"' : ' ');
        return Safe((end < 0 ? text : text[..end]).ToString());
    }
}
