using System.Buffers;
using System.Globalization;
using System.Text;

namespace Skan.Tool;

/// <summary>Saves the files inside a document. Their names come from a stranger, so they never choose the folder, a device or a file that exists.</summary>
internal static class AttachmentFiles
{
    private const int LongestName = 120;

    // What Windows forbids is taken out everywhere, because the folder may be carried there. A colon would open a hidden stream of the file.
    private static readonly SearchValues<char> Forbidden = SearchValues.Create("\\/:*?\"<>|");

    /// <summary>Saves them and tells, line by line, what was saved.</summary>
    public static IEnumerable<string> Save(Document document, string folder)
    {
        var root = Directory.CreateDirectory(folder).FullName;
        foreach (var attachment in document.Attachments)
        {
            var data = attachment.Data;
            var name = SafeName(attachment.Name);
            if (data.IsEmpty && attachment.Read() is ReadResult.Done { Document: var inner })
            {
                // A mail inside an Outlook mail is not kept as a file, so what can be read of it is saved.
                data = Encoding.UTF8.GetBytes(inner.ToMarkdown());
                name += ".md";
            }
            var path = Create(root, name, data.Span);
            yield return path is null ? "An attachment was not saved, because too many files have its name." : string.Create(CultureInfo.InvariantCulture, $"Saved {path} ({data.Length} bytes).");
        }
    }

    private static string? Create(string root, string name, ReadOnlySpan<byte> data)
    {
        var (stem, extension) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
        for (var n = 1; n < 10_000; n++)
        {
            var path = Path.Combine(root, n == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{stem} ({n}){extension}"));
            if (Path.Exists(path)) continue;
            try
            {
                // CreateNew also refuses a link that waits there under this name.
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                file.Write(data);
                return path;
            }
            catch (IOException) when (Path.Exists(path) || new FileInfo(path).LinkTarget is not null) { }
        }
        return null;
    }

    /// <summary>A name that means the same file, in this folder, on every system.</summary>
    internal static string SafeName(string name)
    {
        var kept = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            if (kept.Length >= LongestName * 2) break;
            // Marks that turn the direction of writing make "exe.fdp" look like "pdf.exe"; an unpaired surrogate is no character.
            if (Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator || rune == Rune.ReplacementChar) continue;
            if (rune.IsBmp && Forbidden.Contains((char)rune.Value)) kept.Append('_'); else kept.Append(rune);
        }
        // Windows drops dots and spaces at the end, so "..", "a." and "CON ." would be other files than they look.
        var clean = kept.ToString().Trim(' ').TrimEnd('.', ' ');
        if (clean.StartsWith('.')) clean = "_" + clean; // hidden, or read by some program, on Unix
        if (clean.Length > LongestName)
        {
            var extension = Path.GetExtension(clean) is { Length: <= 12 } short_ ? short_ : "";
            var stem = clean[..(LongestName - extension.Length)];
            clean = (char.IsHighSurrogate(stem[^1]) ? stem[..^1] : stem).TrimEnd('.', ' ') + extension;
        }
        if (clean.Length == 0) return "attachment";
        var device = clean.Split('.')[0].TrimEnd(' ');
        var isDevice = device.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$"
            || device.Length == 4 && device[..3].ToUpperInvariant() is "COM" or "LPT" && (char.IsAsciiDigit(device[3]) || device[3] is '¹' or '²' or '³');
        return isDevice ? "_" + clean : clean;
    }
}
