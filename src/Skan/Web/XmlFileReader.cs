using System.Text;
using System.Text.Unicode;
using Skan.Reading;

namespace Skan.Web;

/// <summary>
/// Any XML file as people would write it down: an element with others in it is a heading, one with a value is a line "Name: value", or "Address/City: value" when little stands beside it, and
/// elements of one name that come one after another, such as the lines of an invoice, are a table whose columns are what is in them. Nothing is known about any schema, so names stay as they
/// are in the file.
/// </summary>
internal sealed class XmlFileReader(ReadContext context)
{
    private const int MostColumns = 64, LongestCell = 400, MostLevels = 3, FewLines = 8, NamesNear = 16;

    /// <summary>From how many letters a value may be a file in Base64, and from how many it is one for sure and not some long word or a sum of a file.</summary>
    private const int ShortestFile = 64, SurelyBinary = 200, ShortestLine = 48;

    private readonly List<Block> _blocks = [];
    private readonly List<Attachment> _attachments = [];

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var reader = new XmlFileReader(context);
        if (XmlTree.Read(data, context, out var signatures) is { } root) reader.Write(root, root.Name, 1);
        return new Document { Format = DocumentFormat.Xml, Blocks = reader._blocks, Attachments = reader._attachments, Signatures = signatures };
    }

    private void Write(XmlNode node, string name, int level)
    {
        context.Work();
        if (node.IsLeaf) { Line(name, Shown(node), node.Attributes); return; }
        if (node.IsMixed) { Line(name.Length == 0 || node.Name is "p" or "para" ? "" : name, Words(node), node.Attributes); return; }
        var heading = new Heading(name, Math.Min(level, 6));
        Add(heading);
        foreach (var (attribute, value) in node.Attributes) Line(attribute, value, []);
        var isBelow = false; // whether another heading stands above what comes next
        for (var child = node.First; child is not null;)
        {
            var (end, count) = (child, 0);
            for (; end is not null && end.Name == child.Name; end = end.Next) count++;
            context.Work(count);
            if (count > 1 && Rows(child, count) is { } table)
            {
                Add(new Heading(child.Name, Math.Min(level + 1, 6)));
                _blocks.Add(table);
                (child, isBelow) = (end, true);
                continue;
            }
            for (var i = 1; child != end; child = child.Next, i++)
            {
                // Records too rich for a table keep their number, by which one is told from the next.
                var own = count > 1 && !child!.IsLeaf && !child.IsMixed ? $"{child.Name} ({i})" : child!.Name;
                var isLine = child.IsLeaf || child.IsMixed || Lines(child, 1) <= FewLines;
                if (isLine && isBelow) Add(heading); // what belongs to this element must not seem to belong to the last one in it
                isBelow = !isLine;
                if (isLine) Small(child, own); else Write(child, own, level + 1);
            }
        }
    }

    /// <summary>How many lines an element takes without headings; more than <see cref="FewLines"/> when it is better off with one.</summary>
    private int Lines(XmlNode node, int depth)
    {
        if (depth > MostLevels) return FewLines + 1;
        var lines = node.Attributes.Length > 0 ? 1 : 0;
        for (var child = node.First; child is not null && lines <= FewLines; child = child.Next)
        {
            context.Work();
            if (child.Next is { } next && next.Name == child.Name && !(IsValue(child) && IsValue(next))) return FewLines + 1; // records
            lines += child.IsLeaf || child.IsMixed ? 1 : Lines(child, depth + 1);
        }
        return lines;
    }

    private static bool IsValue(XmlNode node) => node.IsLeaf && node.Attributes.Length == 0;

    private void Small(XmlNode node, string path)
    {
        if (node.IsLeaf || node.IsMixed) { Write(node, path, 0); return; }
        if (node.Attributes.Length > 0) Line(path, "", node.Attributes);
        for (var child = node.First; child is not null; child = child.Next) Small(child, child.Name.Length == 0 ? path : $"{path}/{child.Name}");
    }

    private void Line(string name, string text, (string Name, string Value)[] attributes)
    {
        var line = new StringBuilder(name);
        if (name.Length > 0) line.Append(':');
        var isFirst = true;
        foreach (var part in text.AsSpan().EnumerateLines())
        {
            if (part.IsWhiteSpace()) continue;
            if (!isFirst) line.Append('\n');
            isFirst = false;
            Append(line, part);
        }
        Append(line, attributes);
        if (line.Length > 0) Add(new ListItem(line.ToString()));
    }

    private void Append(StringBuilder to, (string Name, string Value)[] attributes)
    {
        if (attributes.Length == 0) return;
        to.Append(to.Length > 0 && !char.IsWhiteSpace(to[^1]) ? " (" : "(");
        for (var i = 0; i < attributes.Length; i++)
        {
            if (i > 0) to.Append(", ");
            to.Append(attributes[i].Name).Append(':');
            Append(to, attributes[i].Value);
        }
        to.Append(')');
    }

    /// <summary>Appends words with one space between them and in front of them.</summary>
    private void Append(StringBuilder to, ReadOnlySpan<char> text)
    {
        context.Work(text.Length / 16);
        while (!(text = text.TrimStart()).IsEmpty)
        {
            var end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
            if (to.Length > 0 && to[^1] != '\n') to.Append(' ');
            to.Append(text[..end]);
            text = text[end..];
        }
    }

    private void Add(TextBlock block)
    {
        context.Characters(block.Text.Length);
        context.Held(120);
        _blocks.Add(block);
    }

    /// <summary>All the words of an element that has some between its elements.</summary>
    private string Words(XmlNode node)
    {
        var text = new StringBuilder();
        Collect(node, text);
        return text.ToString();
    }

    private void Collect(XmlNode node, StringBuilder to)
    {
        for (var child = node.First; child is not null; child = child.Next)
        {
            context.Work();
            // <b>H</b><sub>2</sub>O is one word, but <term>Variable</term><description>Name</description> and "Note<td>12</td>" are several.
            if (child.Previous is { } before && !(before.IsLook && child.IsLook) && (before.Name.Length > 0 && child.Name.Length > 0 || AreLetters(to, child))) to.Append(' ');
            if (child is { IsLeaf: true, Text.Length: 0, Attributes.Length: 0 }) to.Append(' '); // a line break, or something like it
            else if (child.IsLeaf) to.Append(child.Name.Length > 0 ? Shown(child) : child.Text);
            else Collect(child, to);
            Append(to, child.Attributes);
            if (child.HasSpace) to.Append(' ');
        }

        static bool AreLetters(StringBuilder to, XmlNode next)
        {
            while (next.First is { } first) next = first;
            return to.Length > 0 && char.IsLetterOrDigit(to[^1]) && next.Text.Length > 0 && char.IsLetterOrDigit(next.Text[0]);
        }
    }

    // ---- tables ----

    /// <summary>What may stand in a column: an element, one inside of it, or an attribute. The same place in every record is the same column.</summary>
    private sealed class Columns
    {
        private readonly Dictionary<(int Parent, string Name), int> _known = [];
        private readonly List<string> _names = [];
        private readonly List<int> _rows = []; // the last row in which each was seen
        private readonly List<int> _numbers = []; // the column, or -1 while nothing stood in it
        private readonly HashSet<int> _described = []; // whose attributes have columns of their own

        public List<string> Headers { get; } = [];

        public int Place(int parent, string name)
        {
            if (_known.TryGetValue((parent, name), out var place)) return place;
            _known[(parent, name)] = place = _names.Count;
            _names.Add(parent < 0 ? name : _names[parent].Length == 0 ? name : $"{_names[parent]}/{name}");
            _rows.Add(-1);
            _numbers.Add(-1);
            return place;
        }

        /// <summary>Whether a value may stand beside another in one cell: not when it has attributes, or nobody could tell which of them belongs to which.</summary>
        public bool CanJoin(int place, bool isDescribed) => !isDescribed && !_described.Contains(place);

        public void Describe(int place) => _described.Add(place);

        public bool IsNew(int place, int row) => _rows[place] != row && (_rows[place] = row) == row;

        public int Number(int place)
        {
            if (_numbers[place] >= 0) return _numbers[place];
            Headers.Add(_names[place]);
            return _numbers[place] = Headers.Count - 1;
        }
    }

    /// <summary>The records as a table; null when they are too different from each other, or too rich.</summary>
    private Table? Rows(XmlNode first, int count)
    {
        if (IsValue(first) && IsValue(first.Next!)) return null; // a list of values
        var columns = new Columns();
        var cells = new List<TableCell>();
        var row = new SortedDictionary<int, string>();
        var number = 1;
        bool? areLeaves = null;
        for (var node = first; number <= count; node = node.Next!, number++)
        {
            row.Clear();
            if (node.IsLeaf && node.Attributes.Length == 0 && node.Text.AsSpan().IsWhiteSpace()) continue; // an empty record stays an empty row
            if ((areLeaves ??= node.IsLeaf) != node.IsLeaf) return null;
            if (!Fill(node, -1, node.IsLeaf ? node.Name : "", 0)) return null;
            foreach (var (column, text) in row) cells.Add(new(number, column, text) { Number = Numbers.Read(text) });
        }
        var width = columns.Headers.Count;
        if (width == 0 || cells.Count * 10L < 3L * width * count) return null; // mostly holes
        foreach (var header in columns.Headers) context.Characters(header.Length);
        foreach (var cell in cells) context.Characters(cell.Text.Length);
        return new Table(count + 1, width, [.. columns.Headers.Select((h, i) => new TableCell(0, i, h)), .. cells]) { HeaderRows = 1 };

        bool Fill(XmlNode node, int parent, string name, int depth)
        {
            context.Work();
            if (node.IsMixed || depth > MostLevels || node.Name.Length == 0) return false;
            var place = columns.Place(parent, name);
            // A value that comes twice in a record can stand in one cell; what holds several values cannot.
            if (!columns.IsNew(place, number) && !(node.IsLeaf && columns.CanJoin(place, node.Attributes.Length > 0))) return false;
            if (node.Attributes.Length > 0) columns.Describe(place);
            var holder = depth == 0 && node.Attributes.Length > 0 ? columns.Place(-1, "") : place; // what a record says of itself needs no name in front
            foreach (var (attribute, value) in node.Attributes) if (!Put(columns.Place(holder, "@" + attribute), value)) return false;
            if (node.IsLeaf) return (node.Text.AsSpan().IsWhiteSpace() && node.Attributes.Length > 0) || Put(place, Shown(node));
            for (var child = node.First; child is not null; child = child.Next) if (!Fill(child, place, child.Name, depth + 1)) return false;
            return true;
        }

        bool Put(int place, string text)
        {
            if (text.Length > LongestCell) return false;
            var column = columns.Number(place);
            if (column >= MostColumns) return false;
            context.Held(40);
            var tidy = new StringBuilder();
            Append(tidy, text);
            row[column] = !row.TryGetValue(column, out var before) || before.Length == 0 ? tidy.ToString() : tidy.Length == 0 ? before : $"{before}; {tidy}";
            return row[column].Length <= LongestCell;
        }
    }

    /// <summary>XML writes numbers with a point, whatever the country.</summary>
    private static readonly CsvNumbers Numbers = new('.');

    // ---- files in the file ----

    private readonly Dictionary<XmlNode, string> _files = [];

    /// <summary>The text of an element as it is shown: a file that was written into it in Base64 becomes an attachment, and only its name stays.</summary>
    private string Shown(XmlNode node)
    {
        var text = node.Text;
        if (text.Length < ShortestFile) return text;
        if (_files.TryGetValue(node, out var known)) return known;
        context.Work(text.Length / 16);
        if (Decode(text) is not { } data) return text;
        var (name, isKnown, from) = FileName(node, data);
        if (name is null)
        {
            if (text.Length < SurelyBinary) return _files[node] = text;
            context.Warn(WarningKind.LeftOut, "Bytes that are written as text (Base64) and are no document were left out.");
            return _files[node] = $"[{data.Length} bytes]";
        }
        if (!isKnown && text.Length < SurelyBinary) return _files[node] = text;
        if (from is not null) _named.Add(from);
        context.Unpacked(data.Length);
        _attachments.Add(new(name, data));
        return _files[node] = $"[{name}]";
    }

    private byte[]? Decode(string text)
    {
        if (text.AsSpan().ContainsAnyExcept(Base64)) return null;
        // Bytes are written in lines of one length. Words with spaces between them are words, however few signs they use.
        var lines = text.AsSpan().Trim();
        while (lines.IndexOfAny(" \t\r\n") is >= 0 and var end)
        {
            if (end < ShortestLine) return null;
            lines = lines[end..].TrimStart();
        }
        var buffer = new byte[text.Length / 4 * 3 + 3];
        if (!Convert.TryFromBase64String(text, buffer, out var length) || length == 0) return null;
        return buffer[..length];
    }

    private static readonly System.Buffers.SearchValues<char> Base64 = System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/= \t\r\n");

    private readonly HashSet<XmlNode> _named = []; // elements whose text was taken as the name of a file

    /// <summary>What the file is called, by a name that stands next to it, whether its bytes say what it is, and the element that gave the name and may give it to no other file.</summary>
    private (string? Name, bool IsKnown, XmlNode? From) FileName(XmlNode node, byte[] data)
    {
        var ending = Ending(data);
        if (Among(node) is { } own) return (own, ending is not null, null);
        // Of several files side by side each has its name in front of it, or each has it behind.
        var isBehind = node.Parent?.First?.Name == node.Name;
        if ((Beside(isBehind) ?? Beside(!isBehind)) is var (beside, from)) return (beside, ending is not null, from);
        if (node.Parent is { } parent && !_named.Contains(parent) && Among(parent) is { } outer) return (outer, ending is not null, parent);
        return (ending is null ? null : $"{node.Name}-{_attachments.Count + 1}{ending}", ending is not null, null);

        string? Among(XmlNode one)
        {
            foreach (var (_, value) in one.Attributes.AsSpan(0, Math.Min(one.Attributes.Length, NamesNear))) if (Called(value) is { } name) return name;
            return null;
        }

        (string, XmlNode)? Beside(bool behind)
        {
            var next = behind ? node.Next : node.Previous;
            for (var i = 0; i < NamesNear && next is not null && next.Name != node.Name; i++, next = behind ? next.Next : next.Previous)
                if (next.IsLeaf && !_named.Contains(next) && Called(next.Text) is { } name) return (name, next);
            return null;
        }

        // The value, when it looks like the name of a file that holds these bytes. A key or a signature that stands beside "decision.pdf" is not that PDF.
        string? Called(string value)
        {
            context.Work();
            if (value.Length is < 4 or > 1_000) return null;
            value = value.Trim();
            value = value[(value.AsSpan().LastIndexOfAny('/', '\\') + 1)..];
            if (value.Length is < 4 or > 200 || value.AsSpan().ContainsAny("\r\n\t:*?\"<>|")) return null;
            var called = Path.GetExtension(value).ToLowerInvariant();
            if (!Endings.Contains(called)) return null;
            // A PDF and a picture are easy to tell, and nobody gives them another ending. An RTF that is called ".doc" is common.
            return ending is null ? Recognised.Contains(called) ? null : value : Sure(called) == Sure(ending) ? value : null;
        }

        static string Sure(string ending) => ending switch { ".jpeg" => ".jpg", ".tiff" => ".tif", ".pdf" or ".png" or ".jpg" or ".gif" or ".tif" => ending, _ => "" };
    }

    /// <summary>Those whose files say what they are in their first bytes.</summary>
    private static readonly HashSet<string> Recognised =
    [
        ".pdf", ".doc", ".docx", ".docm", ".rtf", ".odt", ".xls", ".xlsx", ".xlsm", ".xlsb", ".ods", ".ppt", ".pptx", ".odp", ".epub", ".msg", ".jpg", ".jpeg", ".png", ".gif", ".tif", ".tiff", ".zip", ".asice", ".asics", ".sce",
    ];

    private static readonly HashSet<string> Endings =
    [
        ".pdf", ".doc", ".docx", ".docm", ".rtf", ".odt", ".xls", ".xlsx", ".xlsm", ".xlsb", ".ods", ".ppt", ".pptx", ".odp", ".txt", ".csv", ".xml", ".html", ".htm", ".eml", ".msg", ".epub", ".md",
        ".jpg", ".jpeg", ".png", ".gif", ".tif", ".tiff", ".bmp", ".svg", ".webp", ".zip", ".7z", ".rar", ".p7m", ".p7s", ".asice", ".asics", ".sce", ".xades", ".dwg", ".json",
    ];

    /// <summary>The ending that fits the first bytes of a file; null when they say nothing.</summary>
    public static string? Ending(byte[] data)
    {
        ReadOnlySpan<byte> d = data;
        if (d.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])) return ".png";
        if (d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ".jpg";
        if (d.StartsWith("GIF8"u8)) return ".gif";
        if (d.StartsWith("II*\0"u8) || d.StartsWith("MM\0*"u8)) return ".tif";
        return Formats.Detect(data, null).Format switch
        {
            null => d.StartsWith("PK\x03\x04"u8) ? ".zip" : null,
            DocumentFormat.Text => Utf8.IsValid(d) ? ".txt" : null,
            DocumentFormat.Signed => d.StartsWith("PK"u8) ? ".asice" : ".p7m",
            var format => "." + format.Value.ToString().ToLowerInvariant(),
        };
    }
}
