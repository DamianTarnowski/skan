using System.Globalization;
using System.Text;
using System.Xml;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>What the document says about itself outside of its pages: title and dates, files inside, the numbers printed on the pages, the outline.</summary>
internal sealed class PdfCatalogue(PdfFile file, ReadContext context)
{
    private const int MostNodes = 1 << 18, MostAttachments = 10_000, MostTitles = 100_000, LongestMetadata = 4 << 20;

    // ---- title, author, dates (14.3) ----

    public DocumentInfo Info()
    {
        var own = file.DictOf(file.Trailer["Info"]);
        string? Own(string key) => Kept(file.TextOf(own?[key]));
        var info = new DocumentInfo
        {
            Title = Own("Title"), Author = Own("Author"), Subject = Own("Subject"), Keywords = Own("Keywords"), Producer = Own("Producer") ?? Own("Creator"), Language = Kept(file.TextOf(file.Root?["Lang"])),
            Created = Date(file.TextOf(own?["CreationDate"])), Modified = Date(file.TextOf(own?["ModDate"])),
        };
        // PDF 2.0 moved all of it into XMP; older files say the same in both places.
        if (info is not { Title: not null, Author: not null, Created: not null } && file.Get(file.Root?["Metadata"]) is PdfStream metadata) info = Xmp(file.Data(metadata), info);
        return info;
    }

    private string? Kept(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Length > 10_000 ? text[..10_000] : text;
        context.Characters(text.Length);
        return text;
    }

    /// <summary>"D:20260131120000+01'00'", of which everything after the year may be missing (7.9.4).</summary>
    private static DateTimeOffset? Date(string? text)
    {
        if (text is null) return null;
        var s = text.AsSpan().Trim();
        if (s.StartsWith("D:")) s = s[2..];
        Span<int> parts = [0, 1, 1, 0, 0, 0];
        for (var i = 0; i < 6; i++)
        {
            var length = i == 0 ? 4 : 2;
            if (s.Length < length || !int.TryParse(s[..length], NumberStyles.None, CultureInfo.InvariantCulture, out var value)) break;
            parts[i] = value;
            s = s[length..];
        }
        var offset = 0;
        if (s.Length >= 3 && s[0] is '+' or '-' && int.TryParse(s.Slice(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hours))
        {
            var rest = s[3..].TrimStart('\'');
            var minutes = rest.Length >= 2 && int.TryParse(rest[..2], NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : 0;
            offset = (s[0] == '-' ? -1 : 1) * (hours * 60 + minutes);
        }
        if (parts[0] is < 1900 or > 9998 || parts[1] is < 1 or > 12 || parts[2] < 1 || parts[2] > DateTime.DaysInMonth(parts[0], parts[1]) || parts[3] > 23 || parts[4] > 59 || parts[5] > 59 || Math.Abs(offset) > 14 * 60) return null;
        return new(parts[0], parts[1], parts[2], parts[3], parts[4], parts[5], TimeSpan.FromMinutes(offset));
    }

    /// <summary>Fills in what is missing from the XMP packet, which is XML.</summary>
    private DocumentInfo Xmp(ReadOnlyMemory<byte> data, DocumentInfo info)
    {
        const string Core = "http://purl.org/dc/elements/1.1/", Basic = "http://ns.adobe.com/xap/1.0/", Pdf = "http://ns.adobe.com/pdf/1.3/";
        if (data.Length is 0 or > LongestMetadata) return info;
        context.Work(data.Length / 32);
        var found = new Dictionary<string, string>();
        void Note(string space, string name, string value)
        {
            var key = space switch { Core => "dc:" + name, Basic => "xmp:" + name, Pdf => "pdf:" + name, _ => null };
            if (key is not null && !string.IsNullOrWhiteSpace(value)) found[key] = found.TryGetValue(key, out var before) && name == "creator" ? before + "; " + value.Trim() : found.GetValueOrDefault(key) ?? value.Trim();
        }
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(PdfFile.Segment(data) is var s ? s.Array! : [], 0, data.Length), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true });
            var property = (Space: "", Name: "");
            var depth = -1;
            while (reader.Read())
            {
                context.Work();
                if (reader.Depth <= depth && reader.NodeType == XmlNodeType.EndElement) depth = -1;
                if (reader.NodeType == XmlNodeType.Text && depth >= 0) Note(property.Space, property.Name, reader.Value);
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (depth < 0 && reader.NamespaceURI is Core or Basic or Pdf && !reader.IsEmptyElement) (property, depth) = ((reader.NamespaceURI, reader.LocalName), reader.Depth);
                while (reader.MoveToNextAttribute()) Note(reader.NamespaceURI, reader.LocalName, reader.Value); // the short form
                reader.MoveToElement();
            }
        }
        catch (XmlException)
        {
            // What came before the damage is kept.
        }
        DateTimeOffset? When(string key) => found.TryGetValue(key, out var text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
        return info with
        {
            Title = info.Title ?? Kept(found.GetValueOrDefault("dc:title")), Author = info.Author ?? Kept(found.GetValueOrDefault("dc:creator")), Subject = info.Subject ?? Kept(found.GetValueOrDefault("dc:description")),
            Keywords = info.Keywords ?? Kept(found.GetValueOrDefault("pdf:Keywords")), Producer = info.Producer ?? Kept(found.GetValueOrDefault("pdf:Producer")),
            Created = info.Created ?? When("xmp:CreateDate"), Modified = info.Modified ?? When("xmp:ModifyDate"),
        };
    }

    // ---- files inside (7.11.4) ----

    public List<Attachment> Attachments(List<PdfPage> pages)
    {
        var output = new List<Attachment>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var (key, value) in Leaves(file.DictOf(file.Root?["Names"])?["EmbeddedFiles"], "Names")) Add(value, key as byte[]);
        if (file.Get(file.Root?["AF"]) is List<object?> associated) foreach (var one in associated) Add(one, null);
        foreach (var page in pages)
        {
            if (file.Get(page.Dict["Annots"]) is not List<object?> annotations) continue;
            context.Work(annotations.Count);
            foreach (var one in annotations) if (file.Get(one) is Dict annotation && file.NameOf(annotation["Subtype"]) == "FileAttachment") Add(annotation["FS"], null, file.TextOf(annotation["Contents"]));
        }
        return output;

        void Add(object? specification, byte[]? key, string? note = null)
        {
            if (output.Count >= MostAttachments || file.Get(specification) is not Dict spec || file.DictOf(spec["EF"]) is not { } files) return;
            if (file.Get(files["UF"] ?? files["F"] ?? files["DOS"]) is not PdfStream stream || !seen.Add(stream)) return;
            var name = file.TextOf(spec["UF"]) ?? file.TextOf(spec["F"]) ?? (key is null ? null : PdfText.Decode(key));
            output.Add(new(Plain(name), file.Data(stream).ToArray()) // a copy, so that the whole PDF is not kept alive by it
            {
                ContentType = file.NameOf(stream.Dict["Subtype"]) is { Length: > 0 and < 200 } type ? type : null, Description = Kept(file.TextOf(spec["Desc"]) ?? note), Relationship = file.NameOf(spec["AFRelationship"]),
            });
        }
    }

    /// <summary>The name without folders and without signs that mean something to a file system.</summary>
    private static string Plain(string? name)
    {
        if (name is null) return "attachment";
        name = name[(name.LastIndexOfAny(['/', '\\', ':']) + 1)..];
        var to = new StringBuilder(Math.Min(name.Length, 255));
        foreach (var c in name) if (to.Length < 255 && !char.IsControl(c) && !"<>\"|?*\u202A\u202B\u202C\u202D\u202E\u2066\u2067\u2068\u2069\u200E\u200F".Contains(c)) to.Append(c); // the marks of direction can make "exe.pdf" out of "fdp.exe"
        var plain = to.ToString().Trim(' ', '.');
        return plain.Length == 0 ? "attachment" : plain;
    }

    /// <summary>The pairs in the leaves of a name tree or a number tree (7.9.6, 7.9.7).</summary>
    private IEnumerable<(object? Key, object? Value)> Leaves(object? root, string list)
    {
        var seen = new HashSet<Dict>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<object?>([root]);
        while (stack.TryPop(out var top) && seen.Count < MostNodes)
        {
            context.Work();
            if (file.Get(top) is not Dict node || !seen.Add(node)) continue;
            if (file.Get(node[list]) is List<object?> pairs) for (var i = 0; i + 1 < pairs.Count; i += 2) yield return (file.Get(pairs[i]), pairs[i + 1]);
            if (file.Get(node["Kids"]) is List<object?> kids) for (var i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
        }
    }

    // ---- numbers printed on the pages (12.4.2) ----

    /// <summary>For each page the number printed on it, when it is another than its place in the file.</summary>
    public string?[] Labels(int count)
    {
        var labels = new string?[count];
        if (file.Root?["PageLabels"] is not { } root) return labels;
        var ranges = Leaves(root, "Nums").Where(l => l.Key is double and >= 0 && (double)l.Key < count).Select(l => (From: (int)(double)l.Key!, Style: file.DictOf(l.Value))).OrderBy(r => r.From).Take(count).ToList();
        for (var i = 0; i < ranges.Count; i++)
        {
            var (from, style) = ranges[i];
            if (style is null) continue;
            var prefix = file.TextOf(style["P"]) is { Length: < 50 } p ? p : "";
            var kind = file.NameOf(style["S"]);
            var first = Math.Clamp(file.IntOf(style["St"], 1), 1, 1 << 20);
            for (var page = from; page < (i + 1 < ranges.Count ? ranges[i + 1].From : count); page++)
            {
                context.Work();
                var number = first + page - from;
                var label = prefix + kind switch
                {
                    "D" => number.ToString(CultureInfo.InvariantCulture),
                    "R" => Roman(number), "r" => Roman(number).ToLowerInvariant(),
                    "A" => new string((char)('A' + (number - 1) % 26), Math.Min((number - 1) / 26 + 1, 20)), "a" => new string((char)('a' + (number - 1) % 26), Math.Min((number - 1) / 26 + 1, 20)),
                    _ => "",
                };
                if (label.Length > 0 && label != (page + 1).ToString(CultureInfo.InvariantCulture)) labels[page] = label;
            }
        }
        return labels;
    }

    private static string Roman(int number)
    {
        if (number > 3999) return number.ToString(CultureInfo.InvariantCulture);
        var to = new StringBuilder();
        foreach (var (value, sign) in (ReadOnlySpan<(int, string)>)[(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")])
            for (; number >= value; number -= value) to.Append(sign);
        return to.ToString();
    }

    // ---- outline (12.3.3) ----

    /// <summary>The titles of the outline and how deep each lies, from 1. The same title at several depths keeps the first.</summary>
    public Dictionary<string, int> Titles()
    {
        var titles = new Dictionary<string, int>();
        var seen = new HashSet<Dict>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(object? Item, int Depth)>([(file.DictOf(file.Root?["Outlines"])?["First"], 1)]);
        while (stack.TryPop(out var top) && titles.Count < MostTitles)
        {
            context.Work();
            if (file.Get(top.Item) is not Dict item || !seen.Add(item)) continue;
            if (file.TextOf(item["Title"]) is { Length: < 1000 } title && Letters(title) is { Length: > 1 } letters) titles.TryAdd(letters, top.Depth);
            stack.Push((item["Next"], top.Depth));
            stack.Push((item["First"], top.Depth + 1));
        }
        return titles;
    }

    /// <summary>Only the letters and digits of a title, so that spaces and line breaks do not matter.</summary>
    public static string Letters(string text)
    {
        var to = new StringBuilder(text.Length);
        foreach (var c in text) if (char.IsLetterOrDigit(c)) to.Append(char.ToLowerInvariant(c));
        return to.ToString();
    }
}
