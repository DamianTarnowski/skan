using System.Globalization;
using System.Text;
using Skan.Office;
using Skan.Reading;

namespace Skan.Web;

/// <summary>
/// Reads electronic books, EPUB 2 and 3: a ZIP file with web pages, a list of them in the order of reading, and what the book says about itself. Every part of that order is a page here, with the name
/// the table of contents gives it.
/// </summary>
internal sealed class EpubReader
{
    private const int LongestName = 1_000;

    private sealed record Item(string Path, string Type, string? Properties, string? Fallback);

    private readonly Package _package;
    private readonly ReadContext _context;
    private readonly Dictionary<string, Item> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _locked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HtmlStyleSheet> _styles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Picture?> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = [];
    private readonly HashSet<string> _fallbacks = new(StringComparer.OrdinalIgnoreCase);
    private DocumentInfo _info = new();
    private string? _contents;

    private EpubReader(Package package, ReadContext context) => (_package, _context) = (package, context);

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => new EpubReader(Package.Open(data, context), context).Read();

    private Document Read()
    {
        Locks();
        var root = Root();
        using (var xml = _package.Xml(root))
        {
            if (xml is null || !xml.Root()) throw ReadStopped.Damaged("The list of the parts of the book is missing or damaged.");
            Packaged(xml, Folder(root!));
        }
        if (_items.Values.FirstOrDefault(static i => i.Properties?.Split(' ').Contains("nav") == true) is { } nav) Contents(nav.Path);
        if (_names.Count == 0 && (_contents is not null && _items.TryGetValue(_contents, out var old) ? old : _items.Values.FirstOrDefault(static i => i.Type == "application/x-dtbncx+xml")) is { } ncx) OldContents(ncx.Path);

        var parts = new List<Item>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in _order)
        {
            _context.Work();
            if (!_items.TryGetValue(id, out var item)) _context.Warn(WarningKind.Damaged, "The order of the book names a part that is not in its list.");
            // The standard allows each part once; a book that repeats one is not longer for it.
            else if (seen.Add(item.Path)) parts.Add(item);
            else _context.Warn(WarningKind.Damaged, "The order of the book names a part more than once; it was read once.");
        }
        _context.Pages(parts.Count);
        var blocks = new List<Block>();
        var pages = new List<DocumentPage>();
        for (var number = _context.Options.FirstPage; number <= parts.Count && _context.Options.Wants(number); number++)
        {
            var part = parts[number - 1];
            var read = Part(part, number);
            foreach (var block in read) blocks.Add(block with { Page = number });
            pages.Add(new(number) { Name = _names.GetValueOrDefault(part.Path), Content = read.Count == 0 ? PageContent.Empty : PageContent.Text });
        }
        if (blocks.Count == 0 && _context.Warnings.Exists(static w => w.Kind == WarningKind.Damaged)) throw ReadStopped.Damaged("The parts of the book are missing or damaged.");
        return new() { Format = DocumentFormat.Epub, Blocks = blocks, Pages = pages, PageCount = parts.Count, Info = _info };
    }

    private static string Folder(string path) => path[..(path.LastIndexOf('/') + 1)];

    /// <summary>Path of a part by the address another one gives, without the place in it; null when it leads out of the book.</summary>
    private string? PathOf(string folder, string address)
    {
        address = address.Trim();
        if (address.IndexOf('#') is >= 0 and var place) address = address[..place];
        if (address.Length is 0 or > 4096 || address.IndexOf(':') is >= 0 and var colon && address.AsSpan(0, colon).IndexOfAny("/.") < 0) return null;
        _context.Work(4L * (folder.Length + address.Length)); // the folder is written once and stands before every address
        return Package.Resolve(folder, address);
    }

    /// <summary>Which parts are encrypted. Fonts are often only veiled, which takes nothing away from the text.</summary>
    private void Locks()
    {
        using var xml = _package.Xml("META-INF/encryption.xml");
        if (xml is null || !xml.Root()) return;
        for (var at = xml.Enter(); xml.Next(at);)
        {
            if (xml.Name != "EncryptedData") continue;
            string? way = null, path = null;
            for (var inner = xml.Enter(); xml.Next(inner);)
                if (xml.Name == "EncryptionMethod") way = xml["Algorithm"];
                else if (xml.Name == "CipherData")
                    for (var data = xml.Enter(); xml.Next(data);) if (xml.Name == "CipherReference") path = xml["URI"];
            if (path is not null && way is not ("http://www.idpf.org/2008/embedding" or "http://ns.adobe.com/pdf/enc#RC") && PathOf("", path) is { } part) _locked.Add(part);
        }
    }

    private string? Root()
    {
        using (var xml = _package.Xml("META-INF/container.xml"))
            if (xml is not null && xml.Root())
                for (var at = xml.Enter(); xml.Next(at);)
                    if (xml.Name == "rootfiles")
                        for (var inner = xml.Enter(); xml.Next(inner);)
                            if (xml.Name == "rootfile" && xml["full-path"] is { } path && xml["media-type"] is null or "application/oebps-package+xml" && _package.Has(Package.Resolve("", path))) return Unlocked(Package.Resolve("", path));
        return _package.Paths.Where(static p => p.EndsWith(".opf", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).FirstOrDefault() is { } found ? Unlocked(found) : null;
    }

    private string Unlocked(string path) =>
        !_locked.Contains(path) ? path : throw new ReadStopped(ReadRejection.Password, "The book is encrypted, so only the reading program it was sold for can open it.");

    private void Packaged(XmlPart xml, string folder)
    {
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "metadata": About(xml, []); break;
                case "manifest":
                    for (var inner = xml.Enter(); xml.Next(inner);)
                        if (xml.Name == "item" && xml["id"] is { } id && xml["href"] is { } address && PathOf(folder, address) is { } path)
                        {
                            _context.Held(2L * path.Length + 100);
                            _items.TryAdd(id, new(path, xml["media-type"] ?? "", xml["properties"], xml["fallback"]));
                        }
                    break;
                case "spine":
                    _contents = xml["toc"];
                    for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "itemref" && xml["idref"] is { } part) _order.Add(part);
                    break;
            }
    }

    private void About(XmlPart xml, List<string> authors)
    {
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "dc-metadata" or "x-metadata": About(xml, authors); break; // the oldest books
                case "title": _info = _info with { Title = _info.Title ?? Line(xml.Value()) }; break;
                case "creator":
                    if (Line(xml.Value()) is { } author && authors.Count < 20 && !authors.Contains(author)) authors.Add(author);
                    break;
                case "language": _info = _info with { Language = _info.Language ?? xml.Value() }; break;
                case "description": _info = _info with { Subject = _info.Subject ?? Plain(xml.Value()) }; break;
                case "subject":
                    if (Line(xml.Value()) is { } word && _info.Keywords is not { Length: > 10_000 }) _info = _info with { Keywords = _info.Keywords is { } others ? others + ", " + word : word };
                    break;
                case "date":
                    var what = xml["event"];
                    var date = Date(xml.Value());
                    if (what is "modification") _info = _info with { Modified = _info.Modified ?? date }; else if (what is null or "publication" or "creation") _info = _info with { Created = _info.Created ?? date };
                    break;
                case "meta" when xml["property"] is "dcterms:modified": _info = _info with { Modified = Date(xml.Value()) ?? _info.Modified }; break;
                case "meta" when xml["name"] is "generator": _info = _info with { Producer = xml["content"] }; break;
            }
        if (authors.Count > 0) _info = _info with { Author = string.Join(", ", authors) };
    }

    private static string? Line(string? text) => text is null ? null : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A description, which shops like to write as a piece of a web page.</summary>
    private string? Plain(string? text) =>
        text is null || !text.Contains('<') ? Line(text) : string.Join('\n', new HtmlPage(_context).Read(text).OfType<TextBlock>().Select(static b => b.Text)) is { Length: > 0 } plain ? plain : null;

    // A year alone is no day, and one with parts missing would be filled up from today.
    private static DateTimeOffset? Date(string? text) =>
        text is { Length: >= 10 } && text[4] == '-' && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    /// <summary>Names of the parts from the table of contents of EPUB 3, which is a web page.</summary>
    private void Contents(string path)
    {
        if (_locked.Contains(path) || _package.Bytes(path) is not { } bytes) return;
        var folder = Folder(path);
        var tokens = new HtmlTokens(HtmlReader.Decode(bytes, null), _context, xml: true);
        var name = new InlineText();
        string? target = null;
        var inside = false;
        while (true)
            switch (tokens.Next())
            {
                case HtmlToken.End: return;
                case HtmlToken.Open when tokens.Tag == HtmlTag.Nav: inside = tokens.Raw(HtmlAttribute.EpubType).Contains("toc", StringComparison.Ordinal) || tokens.Raw(HtmlAttribute.Role) is "doc-toc"; break;
                case HtmlToken.Close when tokens.Tag == HtmlTag.Nav: inside = false; break;
                case HtmlToken.Open when tokens.Tag == HtmlTag.A && inside && !tokens.SelfClosing:
                    target = tokens[HtmlAttribute.Href];
                    name.Take();
                    break;
                case HtmlToken.Close when tokens.Tag == HtmlTag.A && target is not null:
                    Name(folder, target, name.Take().Text);
                    target = null;
                    break;
                case HtmlToken.Text when target is not null && name.Length < LongestName: name.Append(HtmlEntities.Decode(tokens.Span[..Math.Min(tokens.Span.Length, LongestName)])); break;
                case HtmlToken.Open when HtmlTags.Traits(tokens.Tag).HasFlag(HtmlTraits.Raw) && !tokens.SelfClosing: tokens.RawText(); break;
            }
    }

    /// <summary>Names of the parts from the table of contents of EPUB 2.</summary>
    private void OldContents(string path)
    {
        if (_locked.Contains(path)) return;
        using var xml = _package.Xml(path);
        if (xml is null || !xml.Root()) return;
        var folder = Folder(path);
        for (var at = xml.Enter(); xml.Next(at);) if (xml.Name == "navMap") Points(xml);

        void Points(XmlPart xml)
        {
            string? name = null;
            for (var at = xml.Enter(); xml.Next(at);)
                switch (xml.Name)
                {
                    case "navPoint": Points(xml); break;
                    case "navLabel":
                        for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "text") name = Line(xml.Value());
                        break;
                    case "content" when name is not null && xml["src"] is { } target: Name(folder, target, name); break;
                }
        }
    }

    // Many entries may lead into one part; the first is the chapter, the others are its sections.
    private void Name(string folder, string address, string name)
    {
        if (name.Length == 0 || PathOf(folder, address) is not { } path) return;
        name = name.ReplaceLineEndings(" ");
        if (_names.TryAdd(path, name.Length > LongestName ? name[..LongestName] : name)) _context.Characters(Math.Min(name.Length, LongestName));
    }

    private IReadOnlyList<Block> Part(Item part, int number)
    {
        // A part of a kind not every program reads names another one that says the same.
        var other = part;
        for (var i = 0; i < 16 && !IsPage(other) && other.Fallback is { } next && _items.TryGetValue(next, out var found); i++) other = found;
        // One page of text may stand for all the pictures of a comic; it is read once.
        if (IsPage(other) && (other == part || _fallbacks.Add(other.Path))) part = other;
        Unlocked(part.Path);
        if (part.Type.StartsWith("image/", StringComparison.Ordinal) && part.Type != "image/svg+xml") return [Picture(new(), part.Path)];
        if (!IsPage(part) && part.Type != "image/svg+xml")
        {
            _context.Warn(WarningKind.LeftOut, "A part of the book is neither a web page nor a picture and was left out.", number);
            return [];
        }
        if (_package.Bytes(part.Path) is not { } bytes)
        {
            _context.Warn(WarningKind.Damaged, "A part of the book is missing from the file.", number);
            return [];
        }
        var folder = Folder(part.Path);
        var page = new HtmlPage(_context)
        {
            Book = new(number, (picture, address) => PathOf(folder, address) is { } path ? Picture(picture, path) : picture, (addresses, own) => Styles(folder, addresses, own)),
        };
        return page.Read(HtmlReader.Decode(bytes, null));
    }

    private static bool IsPage(Item part) => part.Type is "application/xhtml+xml" or "text/html" or "text/x-oeb1-document" or "application/x-dtbook+xml" or "application/xml" or "text/xml" or "";

    /// <summary>Hundreds of pages mostly share the same sheets, so they are read once for all of them.</summary>
    private HtmlStyleSheet Styles(string folder, IReadOnlyList<string> addresses, bool own)
    {
        var paths = addresses.Select(a => PathOf(folder, a) ?? "").ToList();
        var key = string.Join('\n', paths);
        if (!own && _styles.TryGetValue(key, out var known)) return known;
        var sheet = new HtmlStyleSheet();
        foreach (var path in paths)
        {
            if (path.Length == 0 || _locked.Contains(path) || _package.Bytes(path) is not { } bytes) { sheet.Incomplete = true; continue; }
            _context.Work(1 + bytes.Length / 4);
            sheet.Read(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), _context);
        }
        if (own) return sheet;
        _context.Held(200L * sheet.Count + 2L * key.Length); // kept to the end, and pages may name the same sheets in a thousand ways
        return _styles[key] = sheet;
    }

    private Picture Picture(Picture picture, string path)
    {
        if (!_context.Options.PictureData) return picture;
        if (_locked.Contains(path))
        {
            _context.Warn(WarningKind.LeftOut, "Pictures of the book are encrypted and were left out.");
            return picture;
        }
        if (!_pictures.TryGetValue(path, out var known))
        {
            // Looked at once: to find its size a program may have to go through all of it, and a book may show it a million times.
            if (_package.Bytes(path) is { } bytes && Embedded.Kind(bytes) is var (type, width, height)) known = new() { Data = bytes, ContentType = type ?? Embedded.OfExtension(path), PixelWidth = width, PixelHeight = height };
            _pictures[path] = known;
        }
        return known is null ? picture : picture with { Data = known.Data, ContentType = known.ContentType, PixelWidth = known.PixelWidth ?? picture.PixelWidth, PixelHeight = known.PixelHeight ?? picture.PixelHeight };
    }
}
