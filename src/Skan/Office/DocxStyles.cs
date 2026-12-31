using Skan.Reading;

namespace Skan.Office;

/// <summary>What the properties of a paragraph say, as far as it matters.</summary>
internal record struct ParagraphLook
{
    public string? Style { get; set; }
    /// <summary>Level in the outline from 0; 9 is ordinary text.</summary>
    public int? Outline { get; set; }
    public string? List { get; set; }
    public int? Level { get; set; }
    public int? Behind { get; set; }
    /// <summary>Whether its end was deleted while changes were tracked.</summary>
    public bool Deleted { get; set; }
    public bool PageBreak { get; set; }
}

/// <summary>The styles of a Word document.</summary>
internal sealed class DocxStyles
{
    private const int LongestChain = 32;

    /// <summary>A style with everything it takes from those it is based on.</summary>
    public sealed record Style(int? Heading, string? List, int? Level, int? Behind, Look Look);

    private sealed record Written(string Type, string? Name, string? BasedOn, ParagraphLook Paragraph, Look Look);

    private static readonly Style Plain = new(null, null, null, null, default);

    private readonly Dictionary<string, Written> _written = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Id, string Type), Style> _whole = [];
    private Look _defaults;
    private string? _usual;

    /// <summary>Language of the document, when its defaults say it.</summary>
    public string? Language { get; private set; }

    /// <summary>For each style of a list the list that defines it.</summary>
    public Dictionary<string, string> Lists { get; } = new(StringComparer.Ordinal);

    public static DocxStyles Read(XmlPart? xml)
    {
        var styles = new DocxStyles();
        if (xml is null || !xml.Root()) return styles;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "docDefaults") styles.Defaults(xml);
            else if (xml.Name == "style" && xml["styleId"] is { } id) styles.Add(id, xml);
        return styles;
    }

    private void Defaults(XmlPart xml)
    {
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "rPrDefault")
                for (var inner = xml.Enter(); xml.Next(inner);)
                    if (xml.Name == "rPr") _defaults = Run(xml, out _, language => Language ??= language);
    }

    private void Add(string id, XmlPart xml)
    {
        var type = xml["type"] ?? "paragraph";
        if (type == "paragraph" && xml.Is("default")) _usual ??= id;
        string? name = null, basedOn = null;
        var paragraph = default(ParagraphLook);
        var look = default(Look);
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "name": name = xml.Val; break;
                case "basedOn": basedOn = xml.Val; break;
                case "pPr": paragraph = Paragraph(xml); break;
                case "rPr": look = Run(xml, out _); break;
            }
        _written.TryAdd(id, new(type, name, basedOn, paragraph, look));
        if (type == "numbering" && paragraph.List is { } list) Lists.TryAdd(id, list);
    }

    public Style OfParagraph(string? id) => Whole(id is not null && _written.TryGetValue(id, out var style) && style.Type == "paragraph" ? id : _usual, "paragraph");

    /// <summary>How a run looks: what it says itself, over the style of its letters, over the style of the paragraph.</summary>
    /// <remarks>Bold and the like come only from the run and the style of its letters: in a paragraph that is bold as a whole nothing stands out.</remarks>
    public Look OfRun(in Look own, string? id, Style paragraph)
    {
        var letters = id is null ? default : Whole(id, "character").Look;
        var look = own.Over(letters);
        look.Colour ??= paragraph.Look.Colour ?? _defaults.Colour;
        look.Behind ??= paragraph.Look.Behind ?? _defaults.Behind;
        look.Size ??= paragraph.Look.Size ?? _defaults.Size;
        look.ComplexSize ??= paragraph.Look.ComplexSize ?? _defaults.ComplexSize;
        // Hiding twice shows again (17.7.3), but not when the text says it itself.
        look.Hidden = own.Hidden ?? (letters.Hidden == true ^ paragraph.Look.Hidden == true || _defaults.Hidden == true);
        return look;
    }

    private Style Whole(string? id, string type)
    {
        if (id is null) return Plain;
        if (_whole.TryGetValue((id, type), out var known)) return known;
        int? heading = null, level = null, behind = null;
        var ranked = false;
        string? list = null;
        var look = default(Look);
        var next = id;
        for (var i = 0; i < LongestChain && next is not null && _written.TryGetValue(next, out var style) && style.Type == type; i++, next = style.BasedOn)
        {
            // A style may be based on a heading and yet say that it is ordinary text, as the title of a table of contents does.
            if (!ranked && (Heading(style.Name) ?? style.Paragraph.Outline + 1) is { } rank) (heading, ranked) = (rank is >= 1 and <= 9 ? rank : null, true);
            list ??= style.Paragraph.List;
            level ??= style.Paragraph.Level;
            behind ??= style.Paragraph.Behind;
            look = look.Over(style.Look);
        }
        return _whole[(id, type)] = new(heading, list, level, behind, look);
    }

    // Word writes the names of its own styles in English in every language; the Polish ones come from other programs.
    private static int? Heading(string? name)
    {
        if (name is null) return null;
        if (name.Equals("title", StringComparison.OrdinalIgnoreCase) || name.Equals("tytuł", StringComparison.OrdinalIgnoreCase)) return 1;
        foreach (var word in (ReadOnlySpan<string>)["heading", "nagłówek"])
            if (name.StartsWith(word, StringComparison.OrdinalIgnoreCase) && name.AsSpan(word.Length).Trim() is [>= '1' and <= '9' and var digit]) return digit - '0';
        return null;
    }

    public static ParagraphLook Paragraph(XmlPart xml, Action? section = null)
    {
        var look = default(ParagraphLook);
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "pStyle": look.Style = xml.Val; break;
                case "outlineLvl": look.Outline = xml.Int("val"); break;
                case "shd": look.Behind = Shade(xml); break;
                case "pageBreakBefore": look.PageBreak = xml.On; break;
                case "sectPr": section?.Invoke(); break;
                case "numPr":
                    for (var inner = xml.Enter(); xml.Next(inner);)
                        if (xml.Name == "numId") look.List = xml.Val;
                        else if (xml.Name == "ilvl") look.Level = xml.Int("val");
                    break;
                case "rPr":
                    for (var inner = xml.Enter(); xml.Next(inner);) look.Deleted |= xml.Name is "del" or "moveFrom";
                    break;
            }
        return look;
    }

    /// <summary>Properties of a run, and the style of letters it names.</summary>
    public static Look Run(XmlPart xml, out string? style, Action<string>? language = null)
    {
        var look = default(Look);
        style = null;
        double? complex = null;
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "rStyle": style = xml.Val; break;
                case "b": look.Bold = xml.On; break;
                case "i": look.Italic = xml.On; break;
                case "strike" or "dstrike": look.Strike = look.Strike == true || xml.On; break;
                case "vanish": look.Hidden = xml.On; break;
                case "vertAlign": look.Raised = xml.Val switch { "superscript" => TextStyle.Superscript, "subscript" => TextStyle.Subscript, _ => TextStyle.None }; break;
                case "color": look.Colour = Look.Rgb(xml.Val) ?? Look.Unknown; break;
                case "shd": look.Behind ??= Shade(xml); break;
                case "highlight": look.Behind = Highlight(xml.Val) ?? look.Behind; break;
                case "sz": look.Size = xml.Int("val") / 2.0; break;
                case "szCs": complex = xml.Int("val") / 2.0; break;
                case "lang" when language is not null && xml.Val is { } name: language(name); break;
            }
        look.ComplexSize = complex;
        return look;
    }

    /// <summary>The colour behind; null when there is none.</summary>
    public static int? Shade(XmlPart xml) => xml.Val switch
    {
        "solid" => Look.Rgb(xml["color"]) ?? Look.Unknown,
        "clear" or "nil" or null => xml["fill"] is null or "auto" ? null : Look.Rgb(xml["fill"]) ?? Look.Unknown,
        _ => Look.Unknown,
    };

    private static int? Highlight(string? name) => name switch
    {
        null or "none" => null,
        "black" => 0x000000, "white" => 0xFFFFFF, "red" => 0xFF0000, "blue" => 0x0000FF, "yellow" => 0xFFFF00, "green" => 0x00FF00, "cyan" => 0x00FFFF, "magenta" => 0xFF00FF,
        "darkBlue" => 0x000080, "darkRed" => 0x800000, "darkGreen" => 0x008000, "darkCyan" => 0x008080, "darkMagenta" => 0x800080, "darkYellow" => 0x808000,
        "darkGray" => 0x808080, "lightGray" => 0xC0C0C0,
        _ => Look.Unknown,
    };
}
