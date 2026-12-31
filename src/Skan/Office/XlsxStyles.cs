using Skan.Reading;

namespace Skan.Office;

/// <summary>How the cells of a workbook show what is in them.</summary>
internal sealed class XlsxStyles
{
    /// <summary>A style of cells: its number format, its letters, and the colour of the cell.</summary>
    public sealed record Style(NumberFormat Format, Look Look);

    public static readonly Style Plain = new(NumberFormat.Plain, default);

    private readonly List<Style> _styles = [];

    public Style this[int index] => index >= 0 && index < _styles.Count ? _styles[index] : Plain;

    public static XlsxStyles Read(XmlPart? xml, ReadContext context)
    {
        var styles = new XlsxStyles();
        if (xml is null || !xml.Root()) return styles;
        var codes = new Dictionary<int, string>();
        var fonts = new List<Look>();
        var fills = new List<int?>();
        var formats = new Dictionary<int, NumberFormat>(); // by number: a code may be megabytes long and used by every style
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "numFmts":
                    for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Int("numFmtId") is { } id && xml["formatCode"] is { } code)                     {
                        context.Held(100 + code.Length * 2L);
                        codes[id] = code;
                    }
                    break;
                case "fonts":
                    for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "font")
                    {
                        context.Held(250);
                        fonts.Add(Font(xml));
                    }
                    break;
                case "fills":
                    for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "fill")
                    {
                        context.Held(16);
                        fills.Add(Fill(xml));
                    }
                    break;
                case "cellXfs":
                    for (var inner = xml.Enter(); xml.Next(inner);)
                    {
                        if (xml.Name != "xf") continue;
                        context.Work(8);
                        context.Held(250);
                        var number = xml.Int("numFmtId") ?? 0;
                        if (!formats.TryGetValue(number, out var known))
                        {
                            formats[number] = known = new(codes.GetValueOrDefault(number) ?? NumberFormat.OfNumber(number));
                            context.Work(known.Length * 4L);
                            context.Held(200 + known.Length * 40L); // every sign of a format becomes something of its own
                        }
                        var look = At(fonts, xml.Int("fontId"));
                        styles._styles.Add(new(known, look with { Behind = At(fills, xml.Int("fillId")) }));
                    }
                    break;
            }
        return styles;
    }

    private static T? At<T>(List<T> list, int? index) => index is { } i and >= 0 && i < list.Count ? list[i] : default;

    /// <summary>Letters of a cell, or of a part of its text.</summary>
    public static Look Font(XmlPart xml)
    {
        var look = default(Look);
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "b": look.Bold = xml.On; break;
                case "i": look.Italic = xml.On; break;
                case "strike": look.Strike = xml.On; break;
                case "vertAlign": look.Raised = xml.Val switch { "superscript" => TextStyle.Superscript, "subscript" => TextStyle.Subscript, _ => null }; break;
                case "sz": look.Size = double.TryParse(xml.Val, System.Globalization.CultureInfo.InvariantCulture, out var size) ? size : null; break;
                case "color": look.Colour = Colour(xml); break;
            }
        return look;
    }

    private static int? Fill(XmlPart xml)
    {
        int? colour = null;
        for (var at = xml.Enter(); xml.Next(at);)
        {
            if (xml.Name != "patternFill") { colour = Look.Unknown; continue; }
            var pattern = xml["patternType"];
            if (pattern is null or "none") continue;
            colour = Look.Unknown;
            for (var inner = xml.Enter(); xml.Next(inner);) if (pattern == "solid" && xml.Name == "fgColor") colour = Colour(xml);
        }
        return colour;
    }

    // The first two colours of the theme are white paper and black ink in every workbook but a few, and so are these places of the palette.
    private static int Colour(XmlPart xml)
    {
        var colour = Plain();
        if (xml["tint"] is not { } text || XlsxReader.IsZero(text)) return colour;
        // A tint makes a colour lighter or darker (18.8.19). For greys that is easily said: white that is made lighter stays white. Others change in ways that depend on their hue.
        var grey = colour & 255;
        if (colour == Look.Unknown || colour != grey * 0x010101 || !double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var tint) || !(Math.Abs(tint) <= 1)) return Look.Unknown;
        return (int)Math.Round(tint > 0 ? grey + (255 - grey) * tint : grey * (1 + tint)) * 0x010101;

        int Plain() => Look.Rgb(xml["rgb"]) ?? (xml["theme"], xml["indexed"]) switch { ("0", _) or (_, "1" or "9") => 0xFFFFFF, ("1", _) or (_, "0" or "8") => 0x000000, _ => Look.Unknown };
    }
}
