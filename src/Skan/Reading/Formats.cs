using System.Text;

namespace Skan.Reading;

/// <summary>Recognises what a file is, first by its contents, then, among kinds of plain text, by its name.</summary>
internal static class Formats
{
    /// <summary>The format, or for a known relative that is not read a sentence that says what to do.</summary>
    public static (DocumentFormat? Format, string? Unsupported) Detect(ReadOnlyMemory<byte> data, string? fileName)
    {
        var d = data.Span;
        if (d.StartsWith("PK"u8)) return Zip(d);
        if (d.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1])) return Compound(d);
        if (d[..Math.Min(d.Length, 1024)].IndexOf("%PDF-"u8) >= 0) return (DocumentFormat.Pdf, null);
        if (d.StartsWith("{\\rtf"u8)) return (null, "RTF is not read; save it as .docx.");
        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (extension is ".eml") return (DocumentFormat.Eml, null); // before the look at its bytes: old mails have some that no text should
        var head = Head(d);
        if (head is null) return (null, null);
        if (extension is ".html" or ".htm" or ".xhtml") return (DocumentFormat.Html, null);
        if (extension is ".csv" or ".tsv") return (DocumentFormat.Csv, null);
        var start = head.AsSpan().TrimStart(" \t\r\n\uFEFF");
        if (start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
            || start.StartsWith('<') && start.Contains("<html", StringComparison.OrdinalIgnoreCase)) return (DocumentFormat.Html, null);
        if (IsMail(head)) return (DocumentFormat.Eml, null);
        return (DocumentFormat.Text, null);
    }

    private static (DocumentFormat?, string?) Zip(ReadOnlySpan<byte> d)
    {
        // The names of the parts are written in the central directory at the end; looking for them as bytes is enough to tell the formats apart.
        var tail = d[Math.Max(0, d.Length - (1 << 20))..];
        if (d.IndexOf("mimetypeapplication/vnd.oasis.opendocument.text"u8) is >= 0 and < 100) return (DocumentFormat.Odt, null);
        if (d.IndexOf("mimetypeapplication/vnd.oasis.opendocument."u8) is >= 0 and < 100) return (null, "Of the OpenDocument files only text (.odt) is read; save it as .xlsx or .pptx.");
        if (tail.IndexOf("word/"u8) >= 0) return (DocumentFormat.Docx, null);
        if (tail.IndexOf("xl/workbook.bin"u8) >= 0) return (null, "The binary .xlsb is not read; save it as .xlsx.");
        if (tail.IndexOf("xl/"u8) >= 0) return (DocumentFormat.Xlsx, null);
        if (tail.IndexOf("ppt/"u8) >= 0) return (DocumentFormat.Pptx, null);
        return (null, null);
    }

    private static (DocumentFormat?, string?) Compound(ReadOnlySpan<byte> d)
    {
        static byte[] Wide(string name) => Encoding.Unicode.GetBytes(name);
        if (d.IndexOf(Wide("__properties_version1.0")) >= 0) return (DocumentFormat.Msg, null);
        if (d.IndexOf(Wide("WordDocument")) >= 0) return (DocumentFormat.Doc, null);
        if (d.IndexOf(Wide("EncryptedPackage")) >= 0) return (null, "The Office file is encrypted with a password; save it without one.");
        if (d.IndexOf(Wide("Workbook")) >= 0 || d.IndexOf(Wide("Book")) >= 0) return (null, "The old .xls is not read; save it as .xlsx.");
        if (d.IndexOf(Wide("PowerPoint Document")) >= 0) return (null, "The old .ppt is not read; save it as .pptx.");
        return (null, null);
    }

    /// <summary>The start of the file as text, or null when it is not text.</summary>
    private static string? Head(ReadOnlySpan<byte> d)
    {
        var part = d[..Math.Min(d.Length, 4096)];
        if (part.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(part[2..]);
        if (part.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(part[2..]);
        foreach (var b in part) if (b < 32 && b is not (9 or 10 or 12 or 13 or 27)) return null;
        return Encoding.UTF8.GetString(part);
    }

    private static bool IsMail(string head)
    {
        var names = 0;
        foreach (var line in head.AsSpan().EnumerateLines())
        {
            if (line.IsEmpty) break;
            if (line[0] is ' ' or '\t') continue;
            var colon = line.IndexOf(':');
            if (colon <= 0 || line[..colon].ContainsAnyExceptInRange('!', '~')) return false;
            foreach (var known in (ReadOnlySpan<string>)["From", "To", "Subject", "Date", "Received", "Message-ID", "MIME-Version", "Return-Path", "Content-Type", "Delivered-To"])
                if (line[..colon].Equals(known, StringComparison.OrdinalIgnoreCase)) names++;
        }
        return names >= 2;
    }
}
