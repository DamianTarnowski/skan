namespace Skan.Web;

/// <summary>What a page of a book takes from the files around it.</summary>
/// <param name="Page">Number of the page in the book.</param>
/// <param name="Picture">Adds what is known about a picture, by the address the page gives.</param>
/// <param name="Styles">Finds a style sheet by the address the page gives; null when it is not in the book.</param>
internal sealed record HtmlBook(int Page, Func<Picture, string, Picture> Picture, Func<string, string?> Styles);

internal sealed partial class HtmlPage
{
    private bool _stylesKnown;

    private void ReadLinkedStyles(string html)
    {
        _stylesKnown = true;
        var tokens = new HtmlTokens(html, _context, xml: true);
        for (var token = tokens.Next(); token != HtmlToken.End; token = tokens.Next())
        {
            if (token != HtmlToken.Open) continue;
            if (tokens.Tag == HtmlTag.Body) return;
            if (HtmlTags.Traits(tokens.Tag).HasFlag(HtmlTraits.Raw) && !tokens.SelfClosing) tokens.RawText();
            if (tokens.Tag != HtmlTag.Link || !tokens.Raw(HtmlAttribute.Rel).Contains("stylesheet", StringComparison.OrdinalIgnoreCase) || tokens.Raw(HtmlAttribute.Rel).Contains("alternate", StringComparison.OrdinalIgnoreCase)) continue;
            if (tokens[HtmlAttribute.Href] is { } address && Book!.Styles(address) is { } css)
            {
                // Hundreds of pages may share one sheet, so each time counts.
                _context.Work(1 + css.Length / 16);
                _sheet.Read(css, _context);
            }
            else _stylesKnown = false;
        }
    }

    /// <summary>Whether one of the meanings given to an element in a book is this one.</summary>
    private static bool Says(HtmlTokens token, string meaning)
    {
        var words = token.Raw(HtmlAttribute.EpubType);
        foreach (var range in words.SplitAny(" \t\r\n")) if (words[range].SequenceEqual(meaning)) return true;
        return false;
    }

    private static bool IsNote(HtmlTokens token) =>
        token.Raw(HtmlAttribute.Role).Trim() is "doc-footnote" or "doc-endnote" || token.Has(HtmlAttribute.EpubType) && (Says(token, "footnote") || Says(token, "endnote") || Says(token, "rearnote"));

    /// <summary>The lists by which a reading program finds its way in the book. They only repeat its headings, which are the names of its pages.</summary>
    private static bool IsContents(HtmlTokens token) =>
        token.Tag == HtmlTag.Nav && (token.Raw(HtmlAttribute.Role).Trim() is "doc-toc" || Says(token, "toc") || Says(token, "landmarks") || Says(token, "page-list"));

    private static void LeaveOut(HtmlTokens tokens)
    {
        for (var depth = 1; depth > 0;)
            switch (tokens.Next())
            {
                case HtmlToken.End: return;
                case HtmlToken.Open when tokens.Tag == HtmlTag.Nav && !tokens.SelfClosing: depth++; break;
                case HtmlToken.Open when HtmlTags.Traits(tokens.Tag).HasFlag(HtmlTraits.Raw) && !tokens.SelfClosing: tokens.RawText(); break;
                case HtmlToken.Close when tokens.Tag == HtmlTag.Nav: depth--; break;
            }
    }
}
