namespace Skan.Reading;

/// <summary>Addresses from files of strangers.</summary>
internal static class Links
{
    /// <summary>The address when it leads to a web page or a mailbox; null for anything else, such as a program or a file on the disk.</summary>
    public static string? Safe(string? address)
    {
        if (address is null || address.Length > 4096) return null;
        address = address.Trim();
        foreach (var c in address) if (c < ' ' || c == '\u007F') return null;
        foreach (var kind in (ReadOnlySpan<string>)["https://", "http://", "mailto:"]) if (address.Length > kind.Length && address.StartsWith(kind, StringComparison.OrdinalIgnoreCase)) return address;
        return address.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && address.Length > 7 ? "https://" + address : null;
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
