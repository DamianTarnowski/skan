using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>The styles of an OpenDocument text: how letters look, which styles stand for headings, and how lists are numbered.</summary>
internal sealed class OdtStyles
{
    private const int MostBased = 32;
    public const int Levels = 10;

    /// <summary>A style with everything it takes from those below it.</summary>
    /// <param name="Look">How its letters look.</param>
    /// <param name="Behind">Colour behind a paragraph.</param>
    /// <param name="Heading">Level of the headings made with it.</param>
    public sealed record Style(Look Look, int? Behind, int? Heading);

    /// <summary>How one level of a list is numbered.</summary>
    /// <param name="Format">1, a, A, i, I, or nothing for no number; null for a bullet.</param>
    /// <param name="Before">What stands in front of the number.</param>
    /// <param name="After">What stands after it.</param>
    /// <param name="Start">The first number.</param>
    /// <param name="Shown">How many levels are shown together, as in 1.2.3.</param>
    public sealed record Level(string? Format, string Before, string After, int Start, int Shown);

    private sealed record Written(string? Below, Look Look, int? Behind, int? Heading, string Name);

    private static readonly Style Plain = new(default, null, null);

    private readonly Dictionary<string, Written> _written = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Style> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double Width, double Height)> _sizes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Level?[]> _lists = new(StringComparer.Ordinal);

    /// <summary>How the headings of the document are numbered.</summary>
    public const string Outline = "\0outline";

    public Style OfParagraph(string? name) => Get("p:", name);
    public Look OfCell(string? name) => Get("c:", name) is var style ? style.Look with { Behind = style.Look.Behind ?? style.Behind } : default;
    public bool IsHidden(string? name) => Get("s:", name).Look.Hidden == true;
    public Look OfText(string? name) => Get("t:", name).Look;
    public (double Width, double Height) Size(string? layout) => layout is null ? default : _sizes.GetValueOrDefault(layout);
    public Level?[]? List(string? name) => name is not null && _lists.TryGetValue(name, out var levels) ? levels : null;

    private Style Get(string family, string? name)
    {
        var key = family + name;
        if (_styles.TryGetValue(key, out var known)) return known;
        var style = Plain;
        for (var (at, steps) = (key, 0); steps < MostBased && _written.TryGetValue(at, out var written); steps++)
        {
            style = new(style.Look.Over(written.Look), style.Behind ?? written.Behind, style.Heading ?? written.Heading);
            if (written.Below is null) break;
            at = family + written.Below;
        }
        if (_written.TryGetValue(family, out var usual)) style = new(style.Look.Over(usual.Look), style.Behind ?? usual.Behind, style.Heading);
        return _styles[key] = style;
    }

    /// <summary>Reads the styles under the current element.</summary>
    public void Read(XmlPart xml, ReadContext context)
    {
        _styles.Clear(); // the part with the text gives other styles the names that headers and footers have used
        for (var at = xml.Enter(); xml.Next(at);)
        {
            context.Work(8);
            switch (xml.Name)
            {
                case "style" or "default-style": One(xml); break;
                case "list-style" when xml["name"] is { } name: _lists[name] = Numbers(xml); break;
                case "page-layout" when xml["name"] is { } layout:
                    for (var inner = xml.Enter(); xml.Next(inner);)
                        if (xml.Name == "page-layout-properties") _sizes[layout] = (Points(xml["page-width"]) ?? 0, Points(xml["page-height"]) ?? 0);
                    break;
                case "outline-style": _lists[Outline] = Numbers(xml); break;
            }
        }
    }

    private void One(XmlPart xml)
    {
        var usual = xml.Name == "default-style";
        var family = xml["family"] switch { "paragraph" => "p:", "text" => "t:", "table-cell" => "c:", "table" or "drawing-page" => "s:", _ => null };
        if (family is null || !usual && xml["name"] is null) return;
        var (name, below, look, behind) = (xml["name"] ?? "", xml["parent-style-name"], default(Look), (int?)null);
        var heading = xml.Int("default-outline-level") is >= 1 and <= Levels and var level ? level : name == "Title" ? 1 : (int?)null;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "text-properties") look = Letters(xml);
            else if (xml.Name == "paragraph-properties" && family == "p:" || xml.Name == "table-cell-properties") behind = Fill(xml["background-color"]);
            else if (xml.Name is "table-properties" or "drawing-page-properties") look.Hidden = xml["display"] is "false" || xml["visibility"] is "hidden";
            else if (xml.Name == "map") behind = Look.Unknown; // the cell looks otherwise when some rule holds
        _written[family + name] = new(below, look, behind, heading, name);
    }

    private static Look Letters(XmlPart xml) => new()
    {
        Bold = xml["font-weight"] is { } weight ? weight == "bold" || int.TryParse(weight, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 600 : null,
        Italic = xml["font-style"] is { } slant ? slant != "normal" : null,
        Strike = xml["text-line-through-style"] is { } line ? line != "none" : null,
        Raised = Raised(xml["text-position"]),
        Hidden = xml["display"] is { } display ? display == "none" : null,
        // Letters drawn as outlines are seen in front of their own colour too.
        Colour = xml.Is("use-window-font-color") || xml.Is("text-outline") ? Look.Unknown : Colour(xml["color"]),
        Behind = Fill(xml["background-color"]),
        Size = Points(xml["font-size"]),
    };

    // Either a word or by how much of the size of the letters, as in "33% 58%".
    private static TextStyle? Raised(string? position) => position switch
    {
        null => null,
        ['s', 'u', 'p', ..] => TextStyle.Superscript,
        ['s', 'u', 'b', ..] or ['-', ..] => TextStyle.Subscript,
        [>= '1' and <= '9', ..] => TextStyle.Superscript,
        _ => TextStyle.None,
    };

    /// <summary>A length such as 1.5cm in points; null for a part of another, such as "58%".</summary>
    public static double? Points(string? length)
    {
        if (length is not { Length: > 2 } || !double.TryParse(length.AsSpan(0, length.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return null;
        var unit = length.AsSpan(length.Length - 2) switch { "cm" => 72 / 2.54, "mm" => 72 / 25.4, "in" => 72, "pt" => 1, "pc" => 12, "px" => 0.75, _ => 0.0 };
        return unit > 0 && double.IsFinite(number) ? number * unit : null;
    }

    private static int? Colour(string? text) => text is ['#', .. var digits] ? Look.Rgb(digits) : null;

    private static int? Fill(string? text) => text is "transparent" ? Look.Clear : Colour(text);

    private static Level?[] Numbers(XmlPart xml)
    {
        var levels = new Level?[Levels];
        for (var at = xml.Enter(); xml.Next(at);)
        {
            if (xml.Int("level") is not (>= 1 and <= Levels and var level)) continue;
            var bullet = xml.Name is "list-level-style-bullet" or "list-level-style-image";
            levels[level - 1] = new(bullet ? null : xml["num-format"] ?? "", xml["num-prefix"] ?? "", xml["num-suffix"] ?? "", xml.Int("start-value") ?? 1, Math.Clamp(xml.Int("display-levels") ?? 1, 1, Levels));
        }
        return levels;
    }

    /// <summary>The mark in front of a paragraph; null for a bullet and for nothing.</summary>
    public static string? Mark(Level?[] levels, int level, int?[] counts)
    {
        if (levels[level] is not { Format: { Length: > 0 } } own) return null;
        var text = new StringBuilder(own.Before);
        for (var i = Math.Max(0, level - own.Shown + 1); i <= level; i++)
        {
            if (levels[i]?.Format is not { Length: > 0 } format) continue;
            if (text.Length > own.Before.Length) text.Append('.');
            text.Append(DocxNumbering.Format(counts[i] ?? levels[i]!.Start, format switch { "a" => "lowerLetter", "A" => "upperLetter", "i" => "lowerRoman", "I" => "upperRoman", _ => "decimal" }));
        }
        return text.Append(own.After).ToString().Trim();
    }
}
