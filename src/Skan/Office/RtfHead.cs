using System.Text;
using Skan.Pdf;
using Skan.Reading;

namespace Skan.Office;

/// <summary>What stands in front of the text of an RTF file: fonts, colours, styles and lists, by the numbers the text calls them.</summary>
internal sealed class RtfHead
{
    /// <summary>A font: how its bytes are read, and its name when it draws signs instead of letters.</summary>
    public readonly record struct Font(Encoding? Encoding, string? Signs);

    /// <summary>A style of paragraphs: what it makes of them, and the look that is nothing special in them.</summary>
    public readonly record struct Style(int? Heading, TextStyle Look, int? Below);

    private readonly Dictionary<int, Font> _fonts = [];
    private readonly Dictionary<int, Style> _styles = [];
    private readonly List<int?> _colours = [];
    private readonly StringBuilder _fontName = new();
    private int _font, _definitions, _level;
    private int? _charset, _page, _red, _green, _blue;

    public DocxNumbering Numbering { get; } = new();

    /// <summary>The character set of the whole file.</summary>
    public Encoding Standard { get; set; } = Charsets.Page(1252)!;

    public Font FontOf(int number) => _fonts.GetValueOrDefault(number);

    public void StartFont(int number)
    {
        EndFont();
        (_font, _charset, _page) = (number, null, null);
    }

    public void Charset(int number) => _charset = number;

    public void Page(int number) => _page = number;

    public void FontName(ReadOnlySpan<char> text)
    {
        var end = text.IndexOf(';');
        if (_fontName.Length < 200) _fontName.Append(end < 0 ? text : text[..end]);
        if (end >= 0) EndFont();
    }

    public void EndFont()
    {
        var name = _fontName.ToString().Trim();
        _fontName.Clear();
        if (name.Length == 0 && _charset is null && _page is null) return;
        var signs = _charset == 2 || _charset is null && name is "Symbol" or "Wingdings" or "Webdings" or "Wingdings 2" or "Wingdings 3";
        // Fonts of the first Windows that knew more than one alphabet carry it in their names.
        var page = Charsets.Page(_page ?? 0) ?? (_charset is { } charset and not (0 or 1) ? OfCharset(charset) : null)
            ?? (name.EndsWith(" CE", StringComparison.Ordinal) ? Charsets.Page(1250) : name.EndsWith(" Cyr", StringComparison.Ordinal) ? Charsets.Page(1251) : name.EndsWith(" Greek", StringComparison.Ordinal) ? Charsets.Page(1253)
                : name.EndsWith(" Tur", StringComparison.Ordinal) ? Charsets.Page(1254) : name.EndsWith(" Baltic", StringComparison.Ordinal) ? Charsets.Page(1257) : null)
            ?? (_charset == 0 ? Charsets.Page(1252) : null);
        _fonts[_font] = new(page, signs ? name : null);
        (_charset, _page) = (null, null);
    }

    /// <summary>The code page of a character set by its number in Windows.</summary>
    private static Encoding? OfCharset(int charset) => Charsets.Page(charset switch
    {
        77 => 10000, 128 => 932, 129 => 949, 130 => 1361, 134 => 936, 136 => 950, 161 => 1253, 162 => 1254, 163 => 1258, 177 => 1255, 178 => 1256, 186 => 1257, 204 => 1251, 222 => 874, 238 => 1250,
        254 => 437, 255 => 850,
        _ => 0,
    });

    public void Colour(ReadOnlySpan<char> part, int value)
    {
        if (part is "red") _red = value & 255; else if (part is "green") _green = value & 255; else _blue = value & 255;
    }

    /// <summary>A colour without parts is the one of the program that shows the text.</summary>
    public void EndColour()
    {
        _colours.Add(_red is null && _green is null && _blue is null ? null : (_red ?? 0) << 16 | (_green ?? 0) << 8 | (_blue ?? 0));
        _red = _green = _blue = null;
    }

    public int? ColourOf(int number) => number >= 0 && number < _colours.Count ? _colours[number] : null;

    public void AddStyle(int number, string name, int? outline, TextStyle look, int? below) => _styles[number] = new(DocxStyles.Heading(name) ?? (outline is >= 0 and < 9 ? outline + 1 : null), look, below);

    /// <summary>The level of the headings a style makes, itself or by the styles it is based on.</summary>
    public int? HeadingOf(int style)
    {
        int? next = style;
        for (var i = 0; i < 16 && next is { } number && _styles.TryGetValue(number, out var found); i++, next = found.Below == next ? null : found.Below)
            if (found.Heading is { } level) return level;
        return null;
    }

    public TextStyle LookOf(int style) => _styles.GetValueOrDefault(style).Look;

    /// <summary>A definition of a list; its number comes only after its levels.</summary>
    public void StartList() => (_definitions, _level) = (_definitions + 1, 0);

    public void EndLevel(int kind, int start, string text, bool restarts, bool legal)
    {
        // The first character says how many follow; in them, those below 9 stand for the numbers of the levels.
        var written = new StringBuilder();
        for (var i = 1; i < text.Length && i <= text[0]; i++) if (text[i] < 9) written.Append('%').Append((char)('1' + text[i])); else written.Append(text[i]);
        Numbering.Define(Definition, _level++, start, DocFile.NumberFormat(kind), written.ToString(), restarts ? null : 0, legal);
    }

    private string Definition => ListNumbers.Plain(-_definitions);

    public void EndList(int id) => Numbering.Define(ListNumbers.Plain(id), Definition);
}
