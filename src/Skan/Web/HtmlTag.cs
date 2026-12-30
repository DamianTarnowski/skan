namespace Skan.Web;

/// <summary>Elements whose name changes what is read. All others are <see cref="Other"/>.</summary>
internal enum HtmlTag : byte
{
    Other, A, Audio, B, Base, Blockquote, Body, Br, Button, Canvas, Caption, Center, Code, Col, Colgroup, Datalist, Dd, Del, Dialog, Div, Dl, Dt, Em, Font, Form, H1, H2, H3, H4, H5, H6, Head, Hr,
    Html, I, Iframe, Img, Input, Li, Link, Math, Meta, Metadata, Nav, Noframes, Noscript, Object, Ol, Option, P, Param, Plaintext, Pre, Q, Rp, Script, Section, Select, Small, Source, Span, Strong, Style,
    Sub, Sup, Svg, Table, Tbody, Td, Template, Textarea, Tfoot, Th, Thead, Title, Tr, Track, Ul, Video, Wbr, Xmp,
}

[Flags]
internal enum HtmlTraits : byte
{
    None = 0,
    /// <summary>Has no content and no end.</summary>
    Void = 1,
    /// <summary>Starts on a line of its own.</summary>
    Block = 2,
    /// <summary>Ends an open paragraph.</summary>
    EndsParagraph = 4,
    /// <summary>Its content is characters, not elements.</summary>
    Raw = 8,
    /// <summary>Its text is never shown.</summary>
    Unseen = 16,
    /// <summary>Only changes the look, so its end closes nothing but itself.</summary>
    Formatting = 32,
    /// <summary>A part of a table.</summary>
    Tabular = 64,
}

internal static class HtmlTags
{
    private const HtmlTraits Division = HtmlTraits.Block | HtmlTraits.EndsParagraph;
    private static readonly HtmlTraits[] Known = Make();

    public static HtmlTraits Traits(HtmlTag tag) => Known[(int)tag];

    /// <summary>The element of a name in small letters.</summary>
    public static HtmlTag Find(ReadOnlySpan<char> name) => name switch
    {
        "a" => HtmlTag.A, "b" => HtmlTag.B, "i" => HtmlTag.I, "p" => HtmlTag.P, "q" => HtmlTag.Q, "s" or "strike" or "del" => HtmlTag.Del,
        "br" => HtmlTag.Br, "dd" => HtmlTag.Dd, "dl" => HtmlTag.Dl, "dt" => HtmlTag.Dt, "em" or "cite" or "var" or "dfn" => HtmlTag.Em, "h1" => HtmlTag.H1, "h2" => HtmlTag.H2, "h3" => HtmlTag.H3,
        "h4" => HtmlTag.H4, "h5" => HtmlTag.H5, "h6" => HtmlTag.H6, "hr" => HtmlTag.Hr, "li" => HtmlTag.Li, "ol" => HtmlTag.Ol, "rp" => HtmlTag.Rp, "td" => HtmlTag.Td, "th" => HtmlTag.Th,
        "tr" => HtmlTag.Tr, "ul" or "menu" or "dir" => HtmlTag.Ul, "code" or "tt" or "kbd" or "samp" => HtmlTag.Code,
        "col" => HtmlTag.Col, "div" => HtmlTag.Div, "img" or "image" => HtmlTag.Img, "nav" => HtmlTag.Nav, "pre" or "listing" => HtmlTag.Pre, "sub" => HtmlTag.Sub, "sup" => HtmlTag.Sup, "svg" => HtmlTag.Svg,
        "wbr" => HtmlTag.Wbr, "xmp" => HtmlTag.Xmp, "base" => HtmlTag.Base, "body" => HtmlTag.Body, "font" => HtmlTag.Font, "form" => HtmlTag.Form, "head" => HtmlTag.Head, "html" => HtmlTag.Html,
        "link" => HtmlTag.Link, "math" => HtmlTag.Math, "meta" => HtmlTag.Meta, "span" => HtmlTag.Span, "audio" => HtmlTag.Audio, "embed" or "area" or "frame" or "bgsound" or "keygen" => HtmlTag.Param,
        "input" => HtmlTag.Input, "param" => HtmlTag.Param, "small" => HtmlTag.Small, "style" => HtmlTag.Style, "table" => HtmlTag.Table, "tbody" => HtmlTag.Tbody, "tfoot" => HtmlTag.Tfoot,
        "thead" => HtmlTag.Thead, "title" => HtmlTag.Title, "track" => HtmlTag.Track, "video" => HtmlTag.Video, "button" => HtmlTag.Button, "canvas" => HtmlTag.Canvas, "center" => HtmlTag.Center,
        "dialog" => HtmlTag.Dialog, "iframe" => HtmlTag.Iframe, "object" or "applet" => HtmlTag.Object, "option" => HtmlTag.Option, "script" => HtmlTag.Script, "select" => HtmlTag.Select,
        "source" => HtmlTag.Source, "strong" => HtmlTag.Strong, "caption" => HtmlTag.Caption, "colgroup" => HtmlTag.Colgroup, "datalist" => HtmlTag.Datalist, "metadata" or "desc" => HtmlTag.Metadata,
        "noframes" or "noembed" => HtmlTag.Noframes, "noscript" => HtmlTag.Noscript, "template" => HtmlTag.Template, "textarea" => HtmlTag.Textarea, "plaintext" => HtmlTag.Plaintext,
        "blockquote" => HtmlTag.Blockquote,
        "address" or "article" or "aside" or "details" or "fieldset" or "figcaption" or "figure" or "footer" or "header" or "hgroup" or "legend" or "main" or "search" or "section" or "summary" or "optgroup" => HtmlTag.Section,
        _ => HtmlTag.Other,
    };

    private static HtmlTraits[] Make()
    {
        var traits = new HtmlTraits[(int)HtmlTag.Xmp + 1];
        void Set(HtmlTraits value, params ReadOnlySpan<HtmlTag> tags) { foreach (var tag in tags) traits[(int)tag] |= value; }
        Set(HtmlTraits.Void, HtmlTag.Base, HtmlTag.Br, HtmlTag.Col, HtmlTag.Hr, HtmlTag.Img, HtmlTag.Input, HtmlTag.Link, HtmlTag.Meta, HtmlTag.Param, HtmlTag.Source, HtmlTag.Track, HtmlTag.Wbr);
        Set(Division, HtmlTag.Blockquote, HtmlTag.Center, HtmlTag.Div, HtmlTag.Dl, HtmlTag.Form, HtmlTag.H1, HtmlTag.H2, HtmlTag.H3, HtmlTag.H4, HtmlTag.H5, HtmlTag.H6, HtmlTag.Hr, HtmlTag.Nav,
            HtmlTag.Ol, HtmlTag.P, HtmlTag.Plaintext, HtmlTag.Pre, HtmlTag.Section, HtmlTag.Table, HtmlTag.Ul, HtmlTag.Xmp);
        Set(HtmlTraits.Block, HtmlTag.Body, HtmlTag.Html, HtmlTag.Dialog, HtmlTag.Textarea);
        Set(HtmlTraits.EndsParagraph, HtmlTag.Li, HtmlTag.Dd, HtmlTag.Dt);
        Set(HtmlTraits.Block, HtmlTag.Li, HtmlTag.Dd, HtmlTag.Dt);
        Set(HtmlTraits.Raw, HtmlTag.Script, HtmlTag.Style, HtmlTag.Textarea, HtmlTag.Title, HtmlTag.Xmp, HtmlTag.Iframe, HtmlTag.Noframes, HtmlTag.Plaintext);
        Set(HtmlTraits.Unseen, HtmlTag.Audio, HtmlTag.Canvas, HtmlTag.Datalist, HtmlTag.Metadata, HtmlTag.Rp, HtmlTag.Template, HtmlTag.Video);
        Set(HtmlTraits.Formatting, HtmlTag.A, HtmlTag.B, HtmlTag.Code, HtmlTag.Del, HtmlTag.Em, HtmlTag.Font, HtmlTag.I, HtmlTag.Small, HtmlTag.Strong, HtmlTag.Sub, HtmlTag.Sup, HtmlTag.Span, HtmlTag.Other);
        Set(HtmlTraits.Tabular, HtmlTag.Caption, HtmlTag.Col, HtmlTag.Colgroup, HtmlTag.Tbody, HtmlTag.Td, HtmlTag.Tfoot, HtmlTag.Th, HtmlTag.Thead, HtmlTag.Tr);
        return traits;
    }
}
