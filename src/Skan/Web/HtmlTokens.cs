using Skan.Reading;

namespace Skan.Web;

internal enum HtmlAttribute : byte
{
    Other, Align, Alt, AriaLevel, Background, Bgcolor, Charset, Class, Color, Colspan, Content, Height, Hidden, Href, HttpEquiv, Id, Lang, Media, Name, Open, Property, Rel, Role, Rowspan, Size, Src, Srcdoc, Start, Style, Text,
    Type, Value, Width, Close, Separators, EpubType, XlinkHref,
}

internal enum HtmlToken : byte { End, Text, Open, Close }

/// <summary>
/// Cuts a page into tags and the text between them, by the rules of the HTML standard: whatever stands in the page, there is an answer, and every character is looked at a fixed number of times.
/// </summary>
/// <param name="html">The page.</param>
/// <param name="context">What the reading may cost.</param>
/// <param name="xml">Whether the page is XML, as in a book: a tag may end itself, and characters may stand in a section of their own.</param>
internal sealed class HtmlTokens(string html, ReadContext context, bool xml = false)
{
    private readonly (int Start, int Length)[] _values = new (int, int)[(int)HtmlAttribute.XlinkHref + 1];
    private ulong _set;
    private int _at, _start, _length;
    private bool _noMoreComments;

    public HtmlTag Tag { get; private set; }

    /// <summary>The text, or the name of the tag as it is written.</summary>
    public ReadOnlySpan<char> Span => html.AsSpan(_start, _length);

    /// <summary>The whole tag from its name on, as it is written; to be asked before anything after it is read.</summary>
    public ReadOnlySpan<char> Written => html.AsSpan(_start, _at - _start);

    /// <summary>Whether the tag ends with a slash, which means something only inside a drawing or in XML.</summary>
    public bool SelfClosing { get; private set; }

    /// <summary>Whether the text stands in a section of characters, where an ampersand is only an ampersand.</summary>
    public bool IsVerbatim { get; private set; }

    /// <summary>Whether the page breaks off inside a tag.</summary>
    public bool BrokenOff { get; private set; }

    public bool Has(HtmlAttribute attribute) => (_set & 1ul << (int)attribute) != 0;

    /// <summary>An attribute as it is written, or nothing.</summary>
    public ReadOnlySpan<char> Raw(HtmlAttribute attribute) => Has(attribute) ? html.AsSpan(_values[(int)attribute].Start, _values[(int)attribute].Length) : default;

    public string? this[HtmlAttribute attribute] => Has(attribute) ? HtmlEntities.Decode(Raw(attribute), attribute: true) : null;

    public int Number(HtmlAttribute attribute, int otherwise)
    {
        var text = Raw(attribute).Trim();
        var end = 0;
        while (end < text.Length && end < 9 && (char.IsAsciiDigit(text[end]) || end == 0 && text[0] == '-')) end++;
        return int.TryParse(text[..end], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : otherwise;
    }

    public HtmlToken Next()
    {
        while (_at < html.Length)
        {
            context.Work();
            IsVerbatim = false;
            var rest = html.AsSpan(_at);
            if (rest[0] != '<' || rest.Length == 1)
            {
                var end = rest.IndexOf('<');
                return Text(end <= 0 ? rest.Length : end);
            }
            var next = rest[1];
            if (char.IsAsciiLetter(next))
            {
                if (Open(1) is { } token) return token;
            }
            else if (next == '/')
            {
                if (rest.Length > 2 && char.IsAsciiLetter(rest[2]))
                {
                    if (Open(2) is { } token) return token;
                }
                else if (rest.Length == 2) return Text(2);
                else Skip(2, ">", 1);
            }
            else if (next == '!' && rest.StartsWith("<!--")) Comment();
            else if (xml && rest.StartsWith("<![CDATA["))
            {
                var end = rest.IndexOf("]]>");
                _at += 9;
                _ = Text((end < 0 ? rest.Length : end) - 9);
                if (end >= 0) _at += 3;
                IsVerbatim = true;
                return HtmlToken.Text;
            }
            else if (next is '!' or '?') Skip(2, ">", 1);
            else
            {
                var end = rest[1..].IndexOf('<');
                return Text(end < 0 ? rest.Length : end + 1);
            }
        }
        return HtmlToken.End;
    }

    /// <summary>The characters up to the end tag of the element that was just opened; nothing in them is a tag.</summary>
    public ReadOnlySpan<char> RawText()
    {
        var name = Span;
        var from = _at;
        while (true)
        {
            var end = html.AsSpan(_at).IndexOf("</");
            if (end < 0) { _at = html.Length; return html.AsSpan(from); }
            _at += end + 2;
            context.Work();
            var after = _at + name.Length;
            if (after > html.Length || !html.AsSpan(_at, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (after < html.Length && html[after] is not ('>' or '/' or ' ' or '\t' or '\n' or '\r' or '\f')) continue;
            var text = html.AsSpan(from, _at - 2 - from);
            _at = html.AsSpan(after).IndexOf('>') is >= 0 and var close ? after + close + 1 : html.Length;
            return text;
        }
    }

    private HtmlToken Text(int length)
    {
        (_start, _length) = (_at, length);
        _at += length;
        return HtmlToken.Text;
    }

    private void Skip(int from, string until, int length)
    {
        var body = html.AsSpan(_at + from);
        if (body.IndexOf(until) is >= 0 and var end) { _at += from + end + length; return; }
        _at = html.Length;
        BrokenOff = !body.IsWhiteSpace();
    }

    private void Comment()
    {
        var body = html.AsSpan(_at + 4);
        if (body.StartsWith(">")) { _at += 5; return; }
        if (body.StartsWith("->")) { _at += 6; return; }
        var end = _noMoreComments ? -1 : body.IndexOf("-->");
        _noMoreComments = end < 0; // the usual end is not looked for again
        var other = (end < 0 ? body : body[..end]).IndexOf("--!>");
        if (other >= 0 || end >= 0) { _at += 4 + (other >= 0 ? other + 4 : end + 3); return; }
        // A comment without an end hides the rest of the page.
        _at = html.Length;
        BrokenOff = !body.IsWhiteSpace();
    }

    private HtmlToken? Open(int skip)
    {
        var begin = _at;
        var at = _at + skip;
        _start = at;
        while (at < html.Length && html[at] is not (' ' or '\t' or '\n' or '\r' or '\f' or '/' or '>')) at++;
        _length = at - _start;
        if (Span.Contains('@') && Span.IndexOfAny('<', '"') < 0)
        {
            // An address somebody forgot to escape: <anna@example.com>. A browser loses it.
            if (at < html.Length && html[at] == '>') at++;
            _at = at;
            (_start, _length) = (begin, at - begin);
            return HtmlToken.Text;
        }
        Span<char> small = stackalloc char[12];
        Tag = _length <= small.Length ? HtmlTags.Find(small[..Span.ToLowerInvariant(small)]) : HtmlTag.Other;
        _set = 0;
        SelfClosing = false;
        at = Attributes(at);
        _at = at;
        if (at > html.Length || html[at - 1] != '>') { BrokenOff = true; _at = html.Length; return null; }
        return skip == 1 ? HtmlToken.Open : HtmlToken.Close;
    }

    /// <summary>Reads attributes up to the end of the tag and gives the place after it.</summary>
    private int Attributes(int at)
    {
        while (true)
        {
            while (at < html.Length && html[at] is ' ' or '\t' or '\n' or '\r' or '\f' or '/') at++;
            if (at >= html.Length) return html.Length + 1;
            if (html[at] == '>')
            {
                SelfClosing = html[at - 1] == '/';
                return at + 1;
            }
            context.Work();
            var name = at++; // an equals sign may begin a name
            while (at < html.Length && html[at] is not (' ' or '\t' or '\n' or '\r' or '\f' or '/' or '>' or '=')) at++;
            var attribute = Find(html.AsSpan(name, at - name));
            var after = at;
            while (after < html.Length && html[after] is ' ' or '\t' or '\n' or '\r' or '\f') after++;
            (int Start, int Length) value = (at, 0);
            if (after < html.Length && html[after] == '=')
            {
                at = after + 1;
                while (at < html.Length && html[at] is ' ' or '\t' or '\n' or '\r' or '\f') at++;
                if (at >= html.Length) return html.Length + 1;
                if (html[at] is '"' or '\'')
                {
                    var end = html.AsSpan(at + 1).IndexOf(html[at]);
                    if (end < 0) return html.Length + 1;
                    value = (at + 1, end);
                    at += end + 2;
                }
                else
                {
                    var from = at;
                    while (at < html.Length && html[at] is not (' ' or '\t' or '\n' or '\r' or '\f' or '>')) at++;
                    value = (from, at - from);
                }
            }
            if (attribute == HtmlAttribute.Other || Has(attribute)) continue; // the first one counts
            _set |= 1ul << (int)attribute;
            _values[(int)attribute] = value;
        }
    }

    private static HtmlAttribute Find(ReadOnlySpan<char> name)
    {
        Span<char> small = stackalloc char[12];
        if (name.Length > small.Length) return HtmlAttribute.Other;
        return small[..name.ToLowerInvariant(small)] switch
        {
            "id" => HtmlAttribute.Id, "alt" => HtmlAttribute.Alt, "src" => HtmlAttribute.Src, "rel" => HtmlAttribute.Rel, "href" => HtmlAttribute.Href, "lang" => HtmlAttribute.Lang, "name" => HtmlAttribute.Name,
            "open" => HtmlAttribute.Open, "role" => HtmlAttribute.Role, "size" => HtmlAttribute.Size, "text" => HtmlAttribute.Text, "type" => HtmlAttribute.Type, "align" => HtmlAttribute.Align, "media" => HtmlAttribute.Media,
            "class" => HtmlAttribute.Class, "color" => HtmlAttribute.Color, "start" => HtmlAttribute.Start, "style" => HtmlAttribute.Style, "value" => HtmlAttribute.Value, "width" => HtmlAttribute.Width, "close" => HtmlAttribute.Close, "separators" => HtmlAttribute.Separators,
            "height" => HtmlAttribute.Height, "hidden" => HtmlAttribute.Hidden, "srcdoc" => HtmlAttribute.Srcdoc, "bgcolor" => HtmlAttribute.Bgcolor, "charset" => HtmlAttribute.Charset,
            "colspan" => HtmlAttribute.Colspan, "content" => HtmlAttribute.Content, "rowspan" => HtmlAttribute.Rowspan, "property" => HtmlAttribute.Property, "aria-level" => HtmlAttribute.AriaLevel,
            "background" => HtmlAttribute.Background, "http-equiv" => HtmlAttribute.HttpEquiv, "epub:type" => HtmlAttribute.EpubType, "xlink:href" => HtmlAttribute.XlinkHref,
            _ => HtmlAttribute.Other,
        };
    }
}
