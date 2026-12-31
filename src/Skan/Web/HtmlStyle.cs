using System.Globalization;
using Skan.Reading;

namespace Skan.Web;

/// <summary>What of the look of an element passes to the elements inside it, as far as it decides whether a person sees the text.</summary>
internal struct HtmlLook
{
    public const int Unknown = -1, White = 0xFFFFFF;

    /// <summary>Letters that let everything through.</summary>
    public const int Clear = -2;

    public TextStyle Text;
    /// <summary>Colour of the letters and of what is behind them, or <see cref="Unknown"/>.</summary>
    public int Colour, Behind;
    /// <summary>Size of the letters in pixels.</summary>
    public float Size;
    public bool Invisible, KeepsSpaces, KeepsLines, NoMarks;
    /// <summary>Whether what is behind is painted only where the letters are, as on headings of many colours; then the letters themselves are clear and still seen.</summary>
    public bool Painted;

    public static HtmlLook Start(bool plainPage) => new() { Behind = plainPage ? White : Unknown, Size = 16 };

    /// <summary>Why letters that look like this cannot be seen; null when they can.</summary>
    public readonly HiddenReason? Hidden =>
        Invisible ? HiddenReason.Marked
        : Size < 3 ? HiddenReason.TooSmall
        : Colour == Clear && !Painted ? HiddenReason.Invisible
        : Colour >= 0 && Behind >= 0 && Near(Colour, Behind) ? HiddenReason.SameColour
        : null;

    private static bool Near(int a, int b) => Math.Abs((a >> 16) - (b >> 16)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a & 255) - (b & 255)) <= 24;
}

/// <summary>What the style of an element says about its own box. Unlike <see cref="HtmlLook"/> it hides everything inside.</summary>
internal struct HtmlBox
{
    // Each property has a place of its own, or a later one that says nothing about hiding would bring the box back.
    private float _left, _top, _right, _bottom, _indent, _width, _height, _mostWidth, _mostHeight, _marginLeft, _marginTop;
    private bool _placed, _moved, _clips, _none, _skipped, _transparent, _faded, _shrunk, _clipped, _cut, _shifted, _ownColour;

    public bool Block;
    public string? Marks;

    /// <summary>Colour of the letters around the element.</summary>
    public int Around;

    public static HtmlBox Start => new() { _width = float.NaN, _height = float.NaN, _mostWidth = float.NaN, _mostHeight = float.NaN };

    /// <summary>Why nothing in the box can be seen; null when it can.</summary>
    public readonly HiddenReason? Hidden =>
        _none || _skipped ? HiddenReason.Marked
        : _transparent || _faded || _shrunk || _cut || _placed && _clipped ? HiddenReason.Invisible
        : (_placed || _moved) && (Far(_left) || Far(_top) || Far(_right) || Far(_bottom)) || _indent <= -500 || _marginLeft <= -500 || _marginTop <= -500 || _shifted ? HiddenReason.OutsidePage
        : _clips && (_width <= 1 || _height <= 1 || _mostWidth <= 1 || _mostHeight <= 1) ? HiddenReason.TooSmall
        : null;

    private static bool Far(float place) => place is <= -500 or >= 5_000;

    /// <summary>Reads declarations such as <c>display:none; color:#fff</c>. The later one wins.</summary>
    /// <param name="css">The declarations.</param>
    /// <param name="look">Takes what passes to the elements inside.</param>
    /// <param name="parentSize">Size of the letters around the element.</param>
    /// <param name="important">Whether only those are read that are said to be important, or only the others.</param>
    public void Read(ReadOnlySpan<char> css, ref HtmlLook look, float parentSize, bool important)
    {
        Span<char> name = stackalloc char[24], small = stackalloc char[96];
        while (!css.IsEmpty)
        {
            var end = End(css);
            var declaration = css[..end];
            css = css[Math.Min(css.Length, end + 1)..];
            var colon = declaration.IndexOf(':');
            if (colon <= 0) continue;
            var value = declaration[(colon + 1)..];
            var mark = value.IndexOf('!');
            if (mark >= 0 != important) continue;
            if (mark >= 0) value = value[..mark];
            var length = declaration[..colon].Trim().ToLowerInvariant(name);
            if (length <= 0) continue;
            value = value.Trim();
            var cut = value[..Math.Min(value.Length, small.Length)];
            Apply(name[..length], small[..cut.ToLowerInvariant(small)], ref look, parentSize);
        }
        if (_ownColour) look.Behind = look.Colour;
    }

    // The end of a declaration: a semicolon outside quotes and brackets, because addresses of pictures may hold one.
    private static int End(ReadOnlySpan<char> css)
    {
        var depth = 0;
        var quote = '\0';
        for (var i = 0; i < css.Length; i++)
        {
            var c = css[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'') quote = c;
            else if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ';' && depth <= 0) return i;
        }
        return css.Length;
    }

    private void Apply(ReadOnlySpan<char> name, ReadOnlySpan<char> value, ref HtmlLook look, float parentSize)
    {
        switch (name)
        {
            case "display":
                _none = value is "none";
                Block = value is "block" or "flex" or "grid" or "table" or "list-item";
                break;
            case "content-visibility": _skipped = value is "hidden"; break;
            case "visibility": look.Invisible = value is "hidden" or "collapse" || value is "inherit" && look.Invisible; break;
            case "opacity": _transparent = Number(value, out var opacity, out _) && opacity < 0.05f; break;
            case "font-size": look.Size = Size(value, parentSize); break;
            case "font":
                foreach (var part in value.Split(' '))
                    if (value[part] is { Length: > 0 } word && (word is "0" || word.Length > 1 && (char.IsAsciiDigit(word[0]) || word[0] == '.') && !(word.Length == 3 && word.EndsWith("00"))))
                    {
                        look.Size = Size(word.IndexOf('/') is > 0 and var slash ? word[..slash] : word, parentSize);
                        break;
                    }
                if (value.Contains("bold", StringComparison.Ordinal)) look.Text |= TextStyle.Bold;
                break;
            case "color" or "-webkit-text-fill-color": look.Colour = HtmlColours.Read(value, Around, HtmlLook.Clear); break;
            case "background-clip" or "-webkit-background-clip": look.Painted = value is "text"; break;
            case "background-color":
                _ownColour = value is "currentcolor";
                look.Behind = HtmlColours.Read(value, look.Behind, look.Behind);
                break;
            case "background":
                look.Painted = value.EndsWith(" text");
                _ownColour = FirstWord(value) is "currentcolor";
                look.Behind = value.Contains("url(", StringComparison.Ordinal) || value.Contains("gradient", StringComparison.Ordinal) ? HtmlLook.Unknown : HtmlColours.Read(FirstWord(value), look.Behind, look.Behind);
                break;
            case "background-image": if (value is not "none") look.Behind = HtmlLook.Unknown; break;
            case "position": (_placed, _moved) = (value is "absolute" or "fixed", value is "relative"); break;
            case "left": _left = Pixels(value, look.Size); break;
            case "top": _top = Pixels(value, look.Size); break;
            case "right": _right = Pixels(value, look.Size); break;
            case "bottom": _bottom = Pixels(value, look.Size); break;
            case "margin-left": _marginLeft = Pixels(value, look.Size); break;
            case "margin-top": _marginTop = Pixels(value, look.Size); break;
            case "margin":
                // Up, right, down, left; what is not said is as on the other side.
                var side = 0;
                foreach (var part in value.Split(' '))
                {
                    if (value[part].IsEmpty) continue;
                    var wide = Pixels(value[part], look.Size);
                    if (side == 0) _marginTop = wide;
                    if (side is 0 or 1 or 3) _marginLeft = wide;
                    side++;
                }
                break;
            case "text-indent": _indent = Pixels(value, look.Size); break;
            case "width": _width = Pixels(value, look.Size); break;
            case "height": _height = Pixels(value, look.Size); break;
            case "max-width": _mostWidth = Pixels(value, look.Size); break;
            case "max-height": _mostHeight = Pixels(value, look.Size); break;
            case "overflow" or "overflow-x" or "overflow-y": _clips = value.StartsWith("hidden") || value is "clip"; break;
            case "clip": _clipped = value.StartsWith("rect(") && !value.ContainsAny("23456789"); break;
            case "clip-path": _cut = value is "inset(100%)" or "inset(50%)" or "circle(0)" or "circle(0px)" or "circle(0%)"; break;
            case "transform":
                _shrunk = value is "scale(0)" or "scale(0,0)" or "scale(0, 0)" or "scalex(0)" or "scaley(0)";
                _shifted = false;
                if (!value.StartsWith("translate")) break;
                foreach (var part in value.SplitAny("(), "))
                    if (!value[part].EndsWith("%") && Far(Pixels(value[part], look.Size))) _shifted = true; // a part of its own size may only bring it to its place
                break;
            case "filter": _faded = value.StartsWith("opacity(") && Number(value[8..], out var left, out _) && left < 0.05f; break;
            case "font-weight": look.Text = value is "bold" or "bolder" || Number(value, out var weight, out _) && weight >= 600 ? look.Text | TextStyle.Bold : look.Text & ~TextStyle.Bold; break;
            case "font-style": look.Text = value is "italic" or "oblique" ? look.Text | TextStyle.Italic : look.Text & ~TextStyle.Italic; break;
            case "text-decoration" or "text-decoration-line": if (value.Contains("line-through", StringComparison.Ordinal)) look.Text |= TextStyle.Strikethrough; break;
            case "vertical-align":
                if (value is "super") look.Text |= TextStyle.Superscript; else if (value is "sub") look.Text |= TextStyle.Subscript;
                break;
            case "white-space":
                look.KeepsSpaces = value.StartsWith("pre") && value is not "pre-line" || value is "break-spaces";
                look.KeepsLines = look.KeepsSpaces || value is "pre-line";
                break;
            case "list-style" or "list-style-type": (Marks, look.NoMarks) = (value.ToString(), value.Contains("none", StringComparison.Ordinal)); break;
        }
    }

    private static ReadOnlySpan<char> FirstWord(ReadOnlySpan<char> value) => value.IndexOf('(') < 0 && value.IndexOf(' ') is > 0 and var space ? value[..space] : value;

    private static float Size(ReadOnlySpan<char> value, float parent)
    {
        if (!Number(value, out var number, out var unit)) return value is "smaller" ? parent * 0.8f : value is "larger" ? parent * 1.2f : value is "inherit" ? parent : 16;
        var size = unit switch { "" or "px" => number, "em" => number * parent, "rem" => number * 16, "%" => number * parent / 100, _ => Absolute(number, unit) };
        return float.IsNaN(size) ? parent : Math.Max(0, size); // a part of the window, for one
    }

    private static float Pixels(ReadOnlySpan<char> value, float size)
    {
        if (!Number(value, out var number, out var unit)) return float.NaN;
        return unit switch { "" or "px" => number, "em" or "ex" => number * size, "rem" => number * 16, "%" or "vw" or "vh" => number == 0 ? 0 : number <= -100 ? -10_000 : float.NaN, _ => Absolute(number, unit) };
    }

    private static float Absolute(float number, ReadOnlySpan<char> unit) => unit switch { "pt" => number * 4 / 3, "pc" => number * 16, "in" => number * 96, "cm" => number * 37.8f, "mm" => number * 3.78f, _ => number == 0 ? 0 : float.NaN };

    private static bool Number(ReadOnlySpan<char> value, out float number, out ReadOnlySpan<char> unit)
    {
        var end = 0;
        while (end < value.Length && (char.IsAsciiDigit(value[end]) || value[end] is '.' or '-' or '+')) end++;
        unit = value[end..].Trim();
        return float.TryParse(value[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }
}

internal static class HtmlColours
{
    /// <summary>A colour as 0xRRGGBB. What cannot be read is unknown, so nothing is called hidden because of it.</summary>
    public static int Read(ReadOnlySpan<char> value, int inherited, int behind)
    {
        value = value.Trim();
        if (value is "inherit" or "currentcolor") return inherited;
        if (value is "transparent" or "none") return behind;
        if (value.StartsWith("rgb"))
        {
            var open = value.IndexOf('(');
            var parts = open < 0 ? default : value[(open + 1)..].TrimEnd(')');
            Span<float> numbers = stackalloc float[4];
            var count = 0;
            foreach (var range in parts.SplitAny(", /"))
            {
                var part = parts[range].Trim();
                if (part.IsEmpty) continue;
                var percent = part[^1] == '%';
                if (count == 4 || !float.TryParse(percent ? part[..^1] : part, NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[count])) return HtmlLook.Unknown;
                if (percent) numbers[count] *= count == 3 ? 0.01f : 2.55f;
                count++;
            }
            if (count < 3) return HtmlLook.Unknown;
            return count == 4 && numbers[3] < 0.05f ? behind : Clamp(numbers[0]) << 16 | Clamp(numbers[1]) << 8 | Clamp(numbers[2]);
        }
        if (value.StartsWith("hsl")) return OfHue(value, behind);
        var digits = value.StartsWith('#') ? value[1..] : value;
        if (digits.Length is 3 or 4 or 6 or 8 && int.TryParse(digits[..(digits.Length < 6 ? 3 : 6)], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var colour) && (value[0] == '#' || digits.Length == 6))
        {
            if (digits.Length == 8 && digits[6] == '0' && digits[7] is not ('d' or 'e' or 'f') || digits.Length == 4 && digits[3] == '0') return behind;
            return digits.Length >= 6 ? colour : (colour >> 8) * 0x110000 | (colour >> 4 & 15) * 0x1100 | (colour & 15) * 0x11;
        }
        return value switch
        {
            "white" => 0xFFFFFF, "black" => 0, "red" => 0xFF0000, "green" => 0x008000, "blue" => 0x0000FF, "yellow" => 0xFFFF00, "gray" or "grey" => 0x808080, "silver" => 0xC0C0C0, "navy" => 0x000080,
            "maroon" => 0x800000, "olive" => 0x808000, "purple" => 0x800080, "teal" => 0x008080, "aqua" or "cyan" => 0x00FFFF, "lime" => 0x00FF00, "fuchsia" or "magenta" => 0xFF00FF, "orange" => 0xFFA500,
            "snow" => 0xFFFAFA, "ivory" => 0xFFFFF0, "ghostwhite" => 0xF8F8FF, "floralwhite" => 0xFFFAF0, "whitesmoke" => 0xF5F5F5, "mintcream" => 0xF5FFFA, "azure" => 0xF0FFFF, "windowtext" => 0, "window" => 0xFFFFFF,
            _ => HtmlLook.Unknown,
        };
    }

    /// <summary>A colour as its hue, how full and how light it is.</summary>
    private static int OfHue(ReadOnlySpan<char> value, int behind)
    {
        Span<float> numbers = stackalloc float[4];
        var count = 0;
        var parts = value.IndexOf('(') is >= 0 and var open ? value[(open + 1)..].TrimEnd(')') : default;
        foreach (var range in parts.SplitAny(", /"))
        {
            var part = parts[range];
            if (part.IsEmpty) continue;
            var percent = part[^1] == '%';
            part = percent ? part[..^1] : part.EndsWith("deg") ? part[..^3] : part;
            if (count == 4 || !float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[count]) || !float.IsFinite(numbers[count])) return HtmlLook.Unknown;
            if (percent && count == 3) numbers[3] *= 0.01f;
            count++;
        }
        if (count < 3) return HtmlLook.Unknown;
        if (count == 4 && numbers[3] < 0.05f) return behind;
        float hue = (numbers[0] % 360 + 360) % 360 / 30, full = Math.Clamp(numbers[1], 0, 100) / 100, light = Math.Clamp(numbers[2], 0, 100) / 100, reach = full * Math.Min(light, 1 - light);
        return Part(0) << 16 | Part(8) << 8 | Part(4);

        int Part(int from)
        {
            var place = (from + hue) % 12;
            return Clamp(MathF.Round(255 * (light - reach * Math.Max(-1, Math.Min(Math.Min(place - 3, 9 - place), 1)))));
        }
    }

    private static int Clamp(float part) => (int)Math.Clamp(part, 0, 255);
}

/// <summary>
/// The rules of the style sheets in a page that bear on whether text is seen, for plain selectors: an element, a class, an id, or an element with one of them.
/// </summary>
internal sealed class HtmlStyleSheet
{
    private static readonly string[] Telling = ["display", "visib", "opacity", "font", "color", "background", "indent", "position", "overflow", "clip", "white-space", "decoration", "vertical-align", "list-style", "transform", "margin", "filter"];

    private const int MostRules = 1_000_000;

    private readonly Dictionary<string, List<string>> _rules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>>.AlternateLookup<ReadOnlySpan<char>> _find;

    public HtmlStyleSheet() => _find = _rules.GetAlternateLookup<ReadOnlySpan<char>>();

    public bool IsEmpty => _rules.Count == 0;

    /// <summary>How many selectors have a rule that is kept.</summary>
    public int Count { get; private set; }

    /// <summary>Whether rules that were not understood, or are elsewhere, may colour what is behind the text.</summary>
    public bool Incomplete { get; set; }

    /// <summary>Whether a rule says that something is important.</summary>
    public bool Insists { get; private set; }

    public void Read(ReadOnlySpan<char> css, ReadContext context)
    {
        context.Work(css.Length / 8);
        if (css.ContainsAny("/\"'")) css = Clean(css); // a bracket in a comment or in quotes begins and ends nothing
        while (!css.IsEmpty)
        {
            context.Work();
            css = Skip(css);
            if (css.IsEmpty) return;
            if (css[0] == '}') { css = css[1..]; continue; } // the end of a block for all screens
            var open = css.IndexOfAny('{', ';');
            if (open < 0) return;
            var head = css[..open].Trim();
            if (css[open] == ';')
            {
                if (head.StartsWith("@import", StringComparison.OrdinalIgnoreCase)) Incomplete = true;
                css = css[(open + 1)..];
                continue;
            }
            css = css[(open + 1)..];
            if (head.StartsWith('@'))
            {
                // What holds only for small screens or for paper is not how the document looks.
                if (head.StartsWith("@media", StringComparison.OrdinalIgnoreCase) && head[6..].Trim() is var media && (media.IsEmpty || media.Equals("all", StringComparison.OrdinalIgnoreCase) || media.Equals("screen", StringComparison.OrdinalIgnoreCase))) continue;
                css = css[Close(css)..];
                continue;
            }
            var end = css.IndexOf('}');
            if (end < 0) end = css.Length;
            Rule(head, css[..end], context);
            css = css[Math.Min(css.Length, end + 1)..];
        }
    }

    /// <summary>Applies the rules for one selector.</summary>
    public void Apply(ReadOnlySpan<char> selector, ref HtmlBox box, ref HtmlLook look, float parentSize, bool important, ReadContext context)
    {
        if (!_find.TryGetValue(selector, out var rules)) return;
        foreach (var rule in rules)
        {
            context.Work(8 + rule.Length / 2); // a declaration takes longer to understand than its letters to read
            box.Read(rule, ref look, parentSize, important);
        }
    }

    private void Rule(ReadOnlySpan<char> selectors, ReadOnlySpan<char> body, ReadContext context)
    {
        if (body.Contains('\\')) body = Letters(body.ToString());
        if (selectors.Contains('\\')) selectors = Letters(selectors.ToString());
        string? kept = null;
        foreach (var word in Telling)
            if (body.Contains(word, StringComparison.OrdinalIgnoreCase)) { kept = body.ToString(); break; }
        if (kept is null) return;
        Insists |= kept.Contains('!');
        var paints = body.Contains("background", StringComparison.OrdinalIgnoreCase);
        foreach (var range in selectors.Split(','))
        {
            context.Work();
            var selector = selectors[range].Trim();
            if (selector.IsEmpty || selector.Length > 200) continue;
            if (selector.IndexOf(':') is >= 0 and var state && selector[state..] is ":hover" or ":active" or ":focus" or ":visited" or ":link") continue; // not how it looks at rest
            var mark = selector.IndexOfAny('.', '#');
            var element = mark < 0 ? selector : selector[..mark];
            var rest = mark < 0 ? default : selector[(mark + 1)..];
            if (element.ContainsAny(" >+~:[*") || rest.ContainsAny(" >+~:[.#*")) { Incomplete |= paints; continue; }
            var key = string.Concat(element.ToString().ToLowerInvariant(), selector[element.Length..]);
            if (!_rules.TryGetValue(key, out var rules)) _rules.Add(key, rules = []);
            rules.Add(kept);
            // A selector of two letters takes a hundred times as much memory as in the file.
            context.Work(16);
            if (++Count > MostRules) throw new ReadStopped(ReadRejection.TooLarge, $"The styles of a page have more than {MostRules} rules.");
        }
    }

    /// <summary>Declarations without comments, which may stand anywhere and part a word, and with letters that were written as their numbers.</summary>
    public static string Plain(string css) => Letters(css.Contains("/*", StringComparison.Ordinal) ? Clean(css) : css);

    private static string Letters(string css)
    {
        if (!css.Contains('\\')) return css;
        var to = new System.Text.StringBuilder(css.Length);
        for (var at = 0; at < css.Length; at++)
        {
            var end = at + 1;
            while (css[at] == '\\' && end < css.Length && end < at + 7 && char.IsAsciiHexDigit(css[end])) end++;
            // Only letters are put back: a quote or a bracket written so is not one.
            if (end == at + 1 && css[at] == '\\' && end < css.Length && char.IsAsciiLetter(css[end])) to.Append(css[++at]);
            else if (end > at + 1 && int.Parse(css.AsSpan(at + 1, end - at - 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) is var number && number < 128 && (char.IsAsciiLetterOrDigit((char)number) || number == '-'))
            {
                to.Append((char)number);
                at = end < css.Length && css[end] is ' ' or '\t' or '\n' ? end : end - 1; // one space ends the number
            }
            else to.Append(css[at]);
        }
        return to.ToString();
    }

    /// <summary>The sheet without comments, and with nothing in its quotes and addresses: what stands there is no rule, whatever it looks like.</summary>
    private static string Clean(ReadOnlySpan<char> css)
    {
        var to = new System.Text.StringBuilder(css.Length);
        while (!css.IsEmpty)
        {
            var next = css.IndexOfAny("/\"'\\(");
            if (next < 0) next = css.Length;
            to.Append(css[..next]);
            css = css[next..];
            if (css.IsEmpty) break;
            if (css.StartsWith("/*"))
            {
                var close = css[2..].IndexOf("*/");
                css = close < 0 ? default : css[(close + 4)..];
                continue;
            }
            var sign = css[0];
            to.Append(sign);
            css = css[1..];
            if (sign == '\\' && !css.IsEmpty) { to.Append(css[0]); css = css[1..]; }
            else if (sign is '"' or '\'')
            {
                while (!css.IsEmpty && css[0] != sign && css[0] != '\n') css = css[(css[0] == '\\' ? Math.Min(2, css.Length) : 1)..];
                to.Append(sign);
                if (!css.IsEmpty && css[0] == sign) css = css[1..];
            }
            else if (sign == '(' && css.TrimStart() is { IsEmpty: false } address && address[0] is not ('"' or '\'') && EndsWithUrl(to)) css = css[(css.IndexOf(')') is >= 0 and var end ? end : css.Length)..];
        }
        return to.ToString();

        static bool EndsWithUrl(System.Text.StringBuilder to) => to.Length > 3 && to[^2] is 'l' or 'L' && to[^3] is 'r' or 'R' && to[^4] is 'u' or 'U';
    }

    private static ReadOnlySpan<char> Skip(ReadOnlySpan<char> css)
    {
        while (true)
        {
            css = css.TrimStart();
            if (css.StartsWith("<!--")) css = css[4..];
            else if (css.StartsWith("<![CDATA[")) css = css[9..]; // in a page that is XML
            else if (css.StartsWith("]]>")) css = css[3..];
            else if (css.StartsWith("-->")) css = css[3..];
            else if (css.StartsWith("/*")) css = css[2..].IndexOf("*/") is >= 0 and var end ? css[(end + 4)..] : default;
            else return css;
        }
    }

    /// <summary>The place after the bracket that closes an open block.</summary>
    private static int Close(ReadOnlySpan<char> css)
    {
        var at = 0;
        for (var depth = 1; ;)
        {
            var next = css[at..].IndexOfAny('{', '}');
            if (next < 0) return css.Length;
            at += next + 1;
            depth += css[at - 1] == '{' ? 1 : -1;
            if (depth == 0) return at;
        }
    }
}
