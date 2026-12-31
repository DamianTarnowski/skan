using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using Skan.Envelopes;
using Skan.Mail;
using Skan.Office;

namespace Skan.Reading;

/// <summary>Recognises what a file is, first by its contents, then, among kinds of plain text, by its name.</summary>
internal static class Formats
{
    /// <summary>The sentence for an Office file that only a password opens.</summary>
    public const string Encrypted = "The Office file is encrypted with a password; save it without one.";

    /// <summary>The format, or for a known relative that is not read a sentence that says what to do.</summary>
    public static (DocumentFormat? Format, string? Unsupported) Detect(ReadOnlyMemory<byte> data, string? fileName)
    {
        var d = data.Span;
        if (d.StartsWith("PK"u8) && d.Length > 2 && d[2] < 9) return Zip(data); // a text may begin with these letters too
        if (d.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1])) return Compound(data);
        // Before all others, because a document inside may begin so near the start that it would be taken for the file.
        if (Cms.KindOf(d) is not CmsKind.None and var kind)
            return kind switch { CmsKind.Signed => (DocumentFormat.Signed, null), CmsKind.Encrypted => (null, Cms.Encrypted), _ => (null, "Of the files of CMS (PKCS #7) only signed ones are read.") };
        // Some programs write the records of a workbook without a container around them: the first one, its length, and the version of the format.
        if (d.Length > 8 && d[0] == 9 && d[1] is 0 or 2 or 4 or 8 && d[2] is >= 4 and <= 16 && d[3] == 0 && d[5] is 0 or 2 or 3 or 4 or 5 or 6) return (DocumentFormat.Xls, null);
        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (IsRtf(d, extension)) return (DocumentFormat.Rtf, null);
        if (IsPdf(d, extension)) return (DocumentFormat.Pdf, null);
        if (extension is ".eml") return (DocumentFormat.Eml, null); // before the look at its bytes: old mails have some that no text should
        var head = Head(d);
        // The page that says "not found" is often saved under the name of the file that was not. Of all others with this name the reader looks for objects, and says so when there are none.
        if (extension is ".pdf") return (head is not null && IsPage(head.AsSpan().TrimStart(Blank)) ? DocumentFormat.Html : DocumentFormat.Pdf, null);
        if (head is null) return (null, null);
        if (extension is ".html" or ".htm" or ".xhtml") return (DocumentFormat.Html, null);
        if (extension is ".csv" or ".tsv") return (DocumentFormat.Csv, null);
        var start = head.AsSpan().TrimStart(Blank);
        if (IsPage(start)) return (DocumentFormat.Html, null);
        if (extension is ".md" or ".markdown" or ".mdown" or ".mkd") return (DocumentFormat.Text, null); // may begin with comments and elements of HTML, or with lines that look like those of a mail
        if (IsHtml(start, extension is ".txt" or ".xml")) return (DocumentFormat.Html, null);
        if (OldXml(start) is { } advice) return (null, advice);
        if (IsXml(start, extension)) return (DocumentFormat.Xml, null);
        if (!d.TrimStart("\uFEFF \t\r\n"u8).StartsWith("<!--"u8) && IsMail(start, d.Length > Shown) && !(start.StartsWith("From ") && HasMore(d))) return (DocumentFormat.Eml, null); // a mailbox of several mails is not one mail
        return (DocumentFormat.Text, null);
    }

    /// <summary>How many bytes at the start of a text are looked at, not counting comments of HTML.</summary>
    private const int Shown = 4_096;

    private const string Blank = " \t\r\n\uFEFF";

    private static bool IsRtf(ReadOnlySpan<byte> d, string extension)
    {
        var start = d[..Math.Min(d.Length, 64)].TrimStart("\uFEFF \t\r\n"u8);
        return start.StartsWith("{\\rtf"u8) && (extension is ".rtf" || !(start.Length > 6 && start[5] == ' ' && char.IsAsciiLetter((char)start[6]))); // "{\rtf is how such files begin" is a sentence
    }

    /// <summary>Whether a text says of itself that it is a web page.</summary>
    private static bool IsPage(ReadOnlySpan<char> start) => start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a text is HTML that may begin with comments, or be only a piece of a page.</summary>
    private static bool IsHtml(ReadOnlySpan<char> start, bool isNamedText)
    {
        if (!start.StartsWith('<')) return false;
        var isXml = start.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase);
        while (start.StartsWith("<!--") || start.StartsWith("<?"))
        {
            var end = start.IndexOf(start[1] == '!' ? "-->" : ">");
            if (end < 0) return false;
            start = start[(end + 1)..].TrimStart("-> \t\r\n");
        }
        if (IsPage(start)) return true;
        // An XML may quote a page or make one, as feeds and stylesheets do.
        if (isXml || !start.StartsWith('<')) return false;
        var length = start[1..].IndexOfAny(" \t\r\n/>");
        var name = length < 0 ? start[1..] : start[1..(length + 1)];
        if (name.Contains(':')) return false;
        if (start.Contains("<html", StringComparison.OrdinalIgnoreCase)) return true;
        if (isNamedText) return false;
        // The elements by which browsers know a page (WHATWG MIME Sniffing, 7.1), and a few more with which pieces of pages begin.
        foreach (var known in (ReadOnlySpan<string>)["head", "script", "iframe", "h1", "h2", "h3", "div", "font", "table", "a", "style", "title", "b", "body", "br", "p", "meta", "link", "span", "ul", "ol", "img", "center", "strong", "section", "article"])
            if (length > 0 && name.Equals(known, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Whether a text is XML: it says so in its first line or by its name, or its outermost element names a namespace.</summary>
    private static bool IsXml(ReadOnlySpan<char> start, string extension)
    {
        var says = start.StartsWith("<?xml") && start.Length > 5 && Blank.Contains(start[5]) || extension is ".xml";
        while (start.StartsWith("<?") || start.StartsWith("<!"))
        {
            var end = start.IndexOf(start.StartsWith("<!--") ? "-->" : ">");
            if (end < 0) return says;
            start = start[(end + 1)..];
            start = start[Math.Max(0, start.IndexOf('<'))..];
        }
        if (start.Length < 2 || start[0] != '<' || !(char.IsLetter(start[1]) || start[1] == '_')) return false;
        var root = start.IndexOf('>') is >= 0 and var close ? start[..close] : start;
        return says || root.Contains(" xmlns=", StringComparison.Ordinal) || root.Contains(" xmlns:", StringComparison.Ordinal);
    }

    /// <summary>What to do with a document that Office 2003 or LibreOffice wrote as one file of XML; null for every other text. Only what stands up to the outermost element counts: other XML may well mention such files.</summary>
    private static string? OldXml(ReadOnlySpan<char> start)
    {
        const string word = "Word documents saved as XML are not read; save it as .docx.", excel = "Workbooks saved as XML are not read; save it as .xlsx.";
        while (start.StartsWith("<?") || start.StartsWith("<!"))
        {
            var end = start.IndexOf(start.StartsWith("<!--") ? "-->" : ">");
            if (end < 0) return null;
            if (start.StartsWith("<?mso-application"))
            {
                if (start[..end].Contains("\"Word.Document\"", StringComparison.Ordinal)) return word;
                if (start[..end].Contains("\"Excel.Sheet\"", StringComparison.Ordinal)) return excel;
            }
            start = start[(end + 1)..];
            start = start[Math.Max(0, start.IndexOf('<'))..];
        }
        if (!start.StartsWith('<')) return null;
        var root = start.IndexOf('>') is >= 0 and var close ? start[..close] : start;
        if (root.StartsWith("<w:wordDocument") && root.Contains("http://schemas.microsoft.com/office/word/2003/wordml", StringComparison.Ordinal)) return word;
        if (root.StartsWith("<office:document") && root.Contains("urn:oasis:names:tc:opendocument:xmlns:office:1.0", StringComparison.Ordinal)) return "OpenDocument files saved as XML are not read; save it as .odt, .ods or .odp.";
        return (root.StartsWith("<Workbook") || root.StartsWith("<ss:Workbook")) && root.Contains("urn:schemas-microsoft-com:office:spreadsheet", StringComparison.Ordinal) ? excel : null;
    }

    /// <summary>
    /// The mark may have something before it, and some files have lost it but not their objects. But a text or a mail may speak of the mark, and even show a whole small PDF, so a mark
    /// that is not at the very start counts only with an object after it, and not in what is a text from its start to its end.
    /// </summary>
    private static bool IsPdf(ReadOnlySpan<byte> d, string extension)
    {
        var head = d[..Math.Min(d.Length, 1024)];
        var mark = head.IndexOf("%PDF-"u8);
        if (mark < 0) return (head.StartsWith("%"u8) || char.IsAsciiDigit((char)(head.IsEmpty ? 0 : head[0]))) && head.IndexOf(" 0 obj"u8) >= 0 && d[Math.Max(0, d.Length - 1024)..].IndexOf("startxref"u8) >= 0;
        var before = head[..mark].Trim("\uFEFF \t\r\n"u8);
        if (before.IsEmpty)
        {
            // "%PDF-1.7 is the first line of most files."
            var line = head[(mark + 5)..];
            if (line.IndexOfAny((byte)'\r', (byte)'\n') is >= 0 and var end) line = line[..end];
            var isSentence = line.TrimStart("0123456789."u8).TrimStart((byte)' ').IndexOfAnyInRange((byte)'a', (byte)'z') == 0;
            return !isSentence || HasObject(d[mark..]);
        }
        if (!HasObject(d[mark..])) return false;
        if (extension is ".pdf") return true;
        // A mail may carry a PDF as it is, without any code.
        if (Head(head[..mark]) is { } text && (extension is ".eml" || text.Contains("From:", StringComparison.OrdinalIgnoreCase)) && IsMail(text.AsSpan().TrimStart(Blank), false)) return false;
        var part = d[..Math.Min(d.Length, 1 << 16)];
        if (part.EndsWith("\x1A"u8)) part = part[..^1]; // with which DOS ended its texts
        if (part.IndexOfAnyExceptInRange((byte)9, (byte)255) >= 0 || part.IndexOfAnyInRange((byte)14, (byte)26) >= 0) return true;
        var isNamedText = extension is ".txt" or ".md" or ".markdown" or ".mdown" or ".mkd" or ".html" or ".htm" or ".xhtml" or ".csv" or ".tsv";
        // The line after the mark, a few bytes that are no letters, by which other programs shall see that the file is not a text (7.5.2). An article that shows the line has it as letters.
        var next = d[(mark + 5)..];
        next = next[(next.IndexOfAny((byte)'\r', (byte)'\n') + 1)..].TrimStart("\r\n"u8);
        var bytes = next[..(next.IndexOfAny((byte)'\r', (byte)'\n') is >= 0 and var stop ? stop : next.Length)];
        if (next.Length > 4 && next[0] == '%' && next[1..4].IndexOfAnyInRange((byte)0, (byte)127) < 0 && !(isNamedText && Utf8.IsValid(bytes))) return true;
        // Only text: an example in some article, unless the file ends as a PDF does.
        if (isNamedText) return false;
        var tail = d[^Math.Min(d.Length, 1024)..].TrimEnd("\0 \t\r\n"u8);
        if (tail.EndsWith("%%EOF"u8)) return true;
        return tail.LastIndexOf("startxref"u8) is >= 0 and var last && tail[(last + 9)..].Trim("0123456789 \r\n"u8).IsEmpty;
    }

    /// <summary>Whether an object begins somewhere, as "12 0 obj" does.</summary>
    private static bool HasObject(ReadOnlySpan<byte> d)
    {
        for (int at; (at = d.IndexOf(" obj"u8)) >= 0; d = d[(at + 4)..]) if (at > 2 && char.IsAsciiDigit((char)d[at - 1]) && d[..at].TrimEnd("0123456789"u8).EndsWith(" "u8)) return true;
        return false;
    }

    private static (DocumentFormat?, string?) Zip(ReadOnlyMemory<byte> data)
    {
        // The names of the parts tell the formats apart. Their contents would mislead: a presentation may carry whole workbooks.
        HashSet<string> names;
        try
        {
            var package = Package.Open(data, new(new(), new(), default));
            if (package.Has("mimetype") && package.Start("mimetype") is { } kind)
            {
                if (kind.AsSpan().StartsWith("application/vnd.oasis.opendocument.text"u8)) return (DocumentFormat.Odt, null);
                if (kind.AsSpan().StartsWith("application/vnd.oasis.opendocument.spreadsheet"u8)) return (DocumentFormat.Ods, null);
                if (kind.AsSpan().StartsWith("application/vnd.oasis.opendocument.presentation"u8)) return (DocumentFormat.Odp, null);
                if (kind.AsSpan().StartsWith("application/vnd.oasis.opendocument."u8)) return (null, "Of the OpenDocument files only texts, spreadsheets and presentations are read; save it as .odt or .pdf.");
                if (kind.AsSpan().StartsWith("application/epub"u8)) return (DocumentFormat.Epub, null);
                if (kind.AsSpan().StartsWith("application/vnd.etsi.asic-"u8)) return (DocumentFormat.Signed, null);
            }
            names = [.. package.Paths.Select(p => p.ToLowerInvariant())];
        }
        catch (ReadStopped)
        {
            // A damaged list of parts: what the bytes look like decides who gets to say what is wrong with the file.
            return Damaged(data.Span);
        }
        if (names.Contains("meta-inf/container.xml")) return (DocumentFormat.Epub, null); // a book whose first part is not where it should be
        if (names.Contains("word/document.xml")) return (DocumentFormat.Docx, null);
        if (names.Contains("ppt/presentation.xml")) return (DocumentFormat.Pptx, null);
        if (names.Contains("xl/workbook.xml")) return (DocumentFormat.Xlsx, null);
        if (names.Contains("xl/workbook.bin")) return (null, "The binary .xlsb is not read; save it as .xlsx.");
        // A main part may have any name, but its folder is the same in every file seen so far.
        foreach (var (folder, format) in (ReadOnlySpan<(string, DocumentFormat)>)[("word/", DocumentFormat.Docx), ("ppt/", DocumentFormat.Pptx), ("xl/", DocumentFormat.Xlsx)])
            if (names.Any(n => n.StartsWith(folder, StringComparison.Ordinal))) return (format, null);
        return (SignedReader.IsContainer(names) ? DocumentFormat.Signed : null, null);

        static (DocumentFormat?, string?) Damaged(ReadOnlySpan<byte> d) =>
            d.IndexOf("mimetypeapplication/vnd.oasis.opendocument.text"u8) is >= 0 and < 100 ? (DocumentFormat.Odt, null)
            : d.IndexOf("mimetypeapplication/vnd.oasis.opendocument.spreadsheet"u8) is >= 0 and < 100 ? (DocumentFormat.Ods, null)
            : d.IndexOf("mimetypeapplication/vnd.oasis.opendocument.presentation"u8) is >= 0 and < 100 ? (DocumentFormat.Odp, null)
            : d.IndexOf("mimetypeapplication/epub+zip"u8) is >= 0 and < 100 ? (DocumentFormat.Epub, null)
            : d.IndexOf("mimetypeapplication/vnd.etsi.asic-"u8) is >= 0 and < 100 ? (DocumentFormat.Signed, null)
            : d.IndexOf("word/"u8) >= 0 ? (DocumentFormat.Docx, null)
            : d.IndexOf("ppt/"u8) >= 0 ? (DocumentFormat.Pptx, null)
            : d.IndexOf("xl/"u8) >= 0 ? (DocumentFormat.Xlsx, null)
            : (null, null);
    }

    private static (DocumentFormat?, string?) Compound(ReadOnlyMemory<byte> data)
    {
        // Names lie at even places, two bytes a letter, may be written in large or small letters ([MS-CFB] 2.6.4), and are kept with a zero at their end, which tells a book from a bookmark.
        var text = MemoryMarshal.Cast<byte, char>(data.Span);
        bool isMail = Has(text, "__properties_version1.0"), isWord = Has(text, "WordDocument"), isExcel = Has(text, "Workbook") || Has(text, "Book"), isPowerPoint = Has(text, "PowerPoint Document"), isLocked = Has(text, "EncryptedPackage");
        if ((isMail ? 1 : 0) + (isWord ? 1 : 0) + (isExcel ? 1 : 0) + (isPowerPoint ? 1 : 0) + (isLocked ? 1 : 0) > 1)
        {
            // One carries another. What lies at the top is the file itself.
            try
            {
                var file = new CompoundFile(data, new(new(), new(), default));
                var names = file.Children(file.Root).Where(e => e.IsStream).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                (isMail, isWord, isExcel, isPowerPoint, isLocked) = (names.Contains("__properties_version1.0"), names.Contains("WordDocument"), names.Contains("Workbook") || names.Contains("Book"), names.Contains("PowerPoint Document"), names.Contains("EncryptedPackage"));
            }
            catch (ReadStopped) { } // the reader of the likeliest format says what is wrong
        }
        if (isMail) return (DocumentFormat.Msg, null);
        if (isWord) return (DocumentFormat.Doc, null);
        if (isLocked) return (null, Encrypted);
        if (isExcel) return (DocumentFormat.Xls, null);
        if (isPowerPoint) return (null, "The old .ppt is not read; save it as .pptx.");
        return (null, null);

        static bool Has(ReadOnlySpan<char> text, string name) => text.IndexOf(name + "\0", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>A text without the sign with which DOS ended its files.</summary>
    public static ReadOnlyMemory<byte> WithoutEnd(ReadOnlyMemory<byte> data) => data.Span is [not (0xFE or 0xFF), .., 0x1A] ? data[..^1] : data;

    /// <summary>The start of the file as text, or null when it is not text.</summary>
    private static string? Head(ReadOnlySpan<byte> d)
    {
        // Many pages begin with a long comment about who made them, and only what stands after it says what they are.
        var from = 0;
        for (var rest = d.TrimStart("\uFEFF \t\r\n"u8); rest.StartsWith("<!--"u8) && rest.IndexOf("-->"u8) is >= 0 and var end; rest = rest[(end + 3)..].TrimStart(" \t\r\n"u8)) from = d.Length - rest.Length + end + 3;
        if (d[..from].IndexOfAnyInRange((byte)0, (byte)8) >= 0) return null;
        var part = d[from..Math.Min(d.Length, from + Shown)];
        if (part.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(part[2..]);
        if (part.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(part[2..]);
        if (from + part.Length == d.Length && part.EndsWith("\x1A"u8)) part = part[..^1];
        foreach (var b in part) if (b < 32 && b is not (9 or 10 or 12 or 13 or 27)) return null;
        return Encoding.UTF8.GetString(part);
    }

    /// <summary>Whether a line is the one that a mailbox puts before a mail: from whom, and a date with its hour and its year.</summary>
    private static bool IsPostmark(ReadOnlySpan<char> line) => line.StartsWith("From ") && line.Contains(':') && char.IsAsciiDigit(line.TrimEnd()[^1]);

    /// <summary>Whether another mail begins after an empty line, as in a mailbox. People begin paragraphs with "From" too, even such as "From Monday we meet at 10:00", so a header has to follow.</summary>
    private static bool HasMore(ReadOnlySpan<byte> d)
    {
        for (int at; (at = d.IndexOf("\nFrom "u8)) >= 0; d = d[(at + 6)..])
        {
            var before = d[..at];
            if (before.EndsWith("\r"u8)) before = before[..^1];
            if (!before.EndsWith("\n"u8)) continue;
            var line = d[(at + 1)..];
            var end = line.IndexOf((byte)'\n');
            if (end < 0) return false;
            var next = line[(end + 1)..];
            if (end < 1_000 && IsPostmark(Encoding.Latin1.GetString(line[..end])) && next[..Math.Min(next.Length, 100)].IndexOfAnyExceptInRange((byte)'!', (byte)'~') is var stop && next[..(stop < 0 ? Math.Min(next.Length, 100) : stop)].Contains((byte)':')) return true;
        }
        return false;
    }

    /// <summary>Whether a text begins with the headers of a mail. When it is cut, because the file goes on, its last line may be only a half of one.</summary>
    private static bool IsMail(ReadOnlySpan<char> head, bool isCut)
    {
        if (isCut) head = head[..Math.Max(0, head.LastIndexOf('\n'))];
        if (head.IndexOf('\n') is > 0 and var end && IsPostmark(head[..end])) head = head[(end + 1)..];
        var names = 0;
        var isSent = false; // people begin notes with "Date:" and "To:" as well
        foreach (var line in head.EnumerateLines())
        {
            if (line.IsEmpty) break;
            if (line[0] is ' ' or '\t') continue;
            var colon = line.IndexOf(':');
            if (colon <= 0 || line[..colon].ContainsAnyExceptInRange('!', '~')) return false;
            foreach (var known in (ReadOnlySpan<string>)["From", "To", "Subject", "Date", "Received", "Message-ID", "MIME-Version", "Return-Path", "Content-Type", "Delivered-To"])
                if (line[..colon].Equals(known, StringComparison.OrdinalIgnoreCase))
                {
                    names++;
                    isSent |= line.Contains('@') || known is "Received" or "Message-ID" or "MIME-Version" or "Content-Type";
                }
        }
        return names >= 2 && isSent;
    }
}
