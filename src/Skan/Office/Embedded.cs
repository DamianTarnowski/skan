using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>What the Office formats share and keep in parts of their own: pictures, charts and diagrams.</summary>
internal sealed class Embedded(Package package, ReadContext context)
{
    private const int MostPoints = 100_000;

    private readonly Dictionary<string, byte[]?> _pictures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A picture; its bytes only when they were asked for. One in a file somewhere else is only mentioned: nothing is fetched.</summary>
    public Picture Picture(Relation? source, string? description, int? page = null, BlockRole role = BlockRole.Body, Bounds? bounds = null)
    {
        if (description is not null) context.Characters(description.Length);
        var picture = new Picture { Description = description, Page = page, Role = role, Bounds = bounds };
        if (!context.Options.PictureData || source is not { External: false, Target: { } path }) return picture;
        if (!_pictures.TryGetValue(path, out var bytes)) _pictures[path] = bytes = package.Bytes(path);
        if (bytes is null) return picture;
        var (type, width, height) = Kind(bytes);
        return picture with { Data = bytes, ContentType = type ?? OfExtension(path), PixelWidth = width, PixelHeight = height };
    }

    /// <summary>Puts what people would not see apart from the rest, as text; it stays in its place too when it was asked for.</summary>
    public void Conceal(List<Block> blocks, HiddenReason reason, List<Block> to, int? page = null, Bounds? bounds = null)
    {
        context.Hide(Skan.Output.MarkdownWriter.Plain(blocks, new() { PageHeadersAndFooters = true }).Trim(), reason, page, bounds);
        if (context.KeepHidden) to.AddRange(blocks);
    }

    /// <summary>What kind of picture some bytes are, and its size, for the kinds that say it plainly.</summary>
    public static (string? Type, int? Width, int? Height) Kind(ReadOnlySpan<byte> d)
    {
        if (d.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']) && d.Length >= 24)
            return ("image/png", Positive(BinaryPrimitives.ReadInt32BigEndian(d[16..])), Positive(BinaryPrimitives.ReadInt32BigEndian(d[20..])));
        if (d.StartsWith("GIF8"u8) && d.Length >= 10) return ("image/gif", BinaryPrimitives.ReadUInt16LittleEndian(d[6..]), BinaryPrimitives.ReadUInt16LittleEndian(d[8..]));
        if (d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            // The size stands in the frame header, after segments that each say how long they are.
            for (var at = 2; at + 9 < d.Length && d[at] == 0xFF;)
            {
                if (d[at + 1] is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                    return ("image/jpeg", BinaryPrimitives.ReadUInt16BigEndian(d[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(d[(at + 5)..]));
                at += 2 + BinaryPrimitives.ReadUInt16BigEndian(d[(at + 2)..]);
            }
            return ("image/jpeg", null, null);
        }
        return (null, null, null);

        static int? Positive(int value) => value > 0 ? value : null;
    }

    public static string? OfExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".bmp" => "image/bmp", ".tif" or ".tiff" => "image/tiff",
        ".emf" => "image/emf", ".wmf" => "image/wmf", ".svg" => "image/svg+xml", ".webp" => "image/webp",
        _ => null,
    };

    /// <summary>The texts of a diagram (SmartArt), as a list.</summary>
    public void Diagram(Relation? source, List<Block> to, int? page = null, BlockRole role = BlockRole.Body, Bounds? bounds = null)
    {
        if (source is not { External: false, Target: { } path }) return;
        using var xml = package.Xml(path);
        if (xml is null || !xml.Root()) return;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "ptLst")
                for (var points = xml.Enter(); xml.Next(points);)
                {
                    // The other kinds of points are lines between the boxes, and how a box is drawn.
                    if (xml.Name != "pt" || xml["type"] is not (null or "node" or "asst")) continue;
                    for (var point = xml.Enter(); xml.Next(point);)
                        if (xml.Name == "t" && Paragraphs(xml) is { Length: > 0 } text) to.Add(new ListItem(text) { Page = page, Role = role, Bounds = bounds });
                }
    }

    /// <summary>Text of a body of DrawingML in one line.</summary>
    private static string Paragraphs(XmlPart xml)
    {
        var text = new StringBuilder();
        Words(xml, text);
        return text.ToString().Trim();
    }

    private static void Words(XmlPart xml, StringBuilder to)
    {
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name is "t" or "v") xml.CopyText(to); // a title taken from a cell has its text as a value
            else if (xml.Name is "br") to.Append(' ');
            else
            {
                if (xml.Name == "p" && to.Length > 0) to.Append(' ');
                Words(xml, to);
            }
    }

    private sealed record Series(string? Name, SortedDictionary<int, string> Labels, SortedDictionary<int, (string Text, double? Number)> Values);

    /// <summary>A chart as the table of its numbers, which the file keeps next to the drawing, with its title for a name.</summary>
    public void Chart(Relation? source, List<Block> to, int? page = null, BlockRole role = BlockRole.Body, Bounds? bounds = null)
    {
        if (source is not { External: false, Target: { } path }) return;
        using var xml = package.Xml(path);
        if (xml is null || !xml.Root()) return;
        string? title = null;
        var series = new List<Series>();
        var axes = new List<string>();
        var points = 0;
        Walk(xml);
        if (points > MostPoints) context.Warn(WarningKind.LeftOut, $"A chart has more than {MostPoints} numbers; the others were left out.", page);
        if (series.Exists(s => s.Values.Count > 0))
        {
            // The labels are written out with every series; a series with labels of its own, as in a scatter chart, gets a table of its own.
            for (var first = 0; first < series.Count;)
            {
                var last = first + 1;
                while (last < series.Count && (series[last].Labels.Count == 0 || series[last].Labels.SequenceEqual(series[first].Labels))) last++;
                if (Numbers(series[first..last]) is { } part) to.Add(part);
                first = last;
            }
        }
        else if (title is not null) to.Add(new Paragraph(title) { Page = page, Role = role, Bounds = bounds });
        foreach (var axis in axes) to.Add(new Paragraph(axis) { Page = page, Role = role, Bounds = bounds });

        void Walk(XmlPart chart)
        {
            for (var at = chart.Enter(); chart.Next(at);)
                switch (chart.Name)
                {
                    case "title" when Paragraphs(chart) is { Length: > 0 } text:
                        if (title is null && series.Count == 0) title = text; else axes.Add(text);
                        break;
                    case "ser": series.Add(Read(chart)); break;
                    case "chart" or "plotArea" or "catAx" or "valAx" or "dateAx" or "serAx": Walk(chart); break;
                    case var name when name.EndsWith("Chart", StringComparison.Ordinal): Walk(chart); break;
                }
        }

        Series Read(XmlPart chart)
        {
            string? name = null;
            SortedDictionary<int, string> labels = [];
            SortedDictionary<int, (string, double?)> values = [];
            for (var at = chart.Enter(); chart.Next(at);)
                switch (chart.Name)
                {
                    case "tx": Points(chart, (_, text) => name ??= text); break;
                    case "cat" or "xVal": Points(chart, Label); break; // labels of several levels are put together
                    case "val" or "yVal": Points(chart, (i, text) => values[i] = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? (NumberFormat.General(number), number) : (text, null)); break;
                }
            return new(name, labels, values);

            void Label(int index, string text)
            {
                if (labels.TryGetValue(index, out var other)) context.Characters(other.Length); // every level copies the ones before
                labels[index] = other is null ? text : other + " " + text;
            }
        }

        void Points(XmlPart chart, Action<int, string> found)
        {
            for (var at = chart.Enter(); chart.Next(at);)
                switch (chart.Name)
                {
                    case "pt" when chart.Int("idx") is { } index and >= 0:
                        for (var inner = chart.Enter(); chart.Next(inner);)
                            if (chart.Name == "v" && ++points <= MostPoints && chart.Value() is { } text) found(index, text);
                        break;
                    case "v":
                        if (++points <= MostPoints && chart.Value() is { } plain) found(0, plain);
                        break;
                    case "f" or "formatCode" or "extLst": break;
                    default: Points(chart, found); break;
                }
        }

        Table? Numbers(List<Series> group)
        {
            var labels = group[0].Labels;
            var rows = group.SelectMany(s => s.Values.Keys).Concat(labels.Keys).Distinct().Order().ToList();
            context.Work((long)rows.Count * group.Count);
            var cells = new List<TableCell>();
            for (var i = 0; i < group.Count; i++) if (group[i].Name is { } name) cells.Add(new(0, i + 1, name));
            for (var row = 0; row < rows.Count; row++)
            {
                if (labels.TryGetValue(rows[row], out var label)) cells.Add(new(row + 1, 0, label));
                for (var i = 0; i < group.Count; i++)
                    if (group[i].Values.TryGetValue(rows[row], out var value)) cells.Add(new(row + 1, i + 1, value.Text) { Number = value.Number });
            }
            return cells.Count == 0 ? null : new Table(rows.Count + 1, group.Count + 1, cells) { Name = title, HeaderRows = 1, Page = page, Role = role, Bounds = bounds };
        }
    }
}
