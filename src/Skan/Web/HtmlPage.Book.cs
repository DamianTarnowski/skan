namespace Skan.Web;

/// <summary>What a page of a book takes from the files around it.</summary>
/// <param name="Page">Number of the page in the book.</param>
/// <param name="Picture">Adds what is known about a picture, by the address the page gives.</param>
/// <param name="Styles">The rules of the style sheets at some addresses; the second value says that the page adds rules of its own, so they may not be shared.</param>
internal sealed record HtmlBook(int Page, Func<Picture, string, Picture> Picture, Func<IReadOnlyList<string>, bool, HtmlStyleSheet> Styles);

internal sealed partial class HtmlPage
{
    private bool _stylesKnown;

    private void ReadLinkedStyles(string html)
    {
        var addresses = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tokens = new HtmlTokens(html, _context, xml: true);
        for (var token = tokens.Next(); token != HtmlToken.End; token = tokens.Next())
        {
            if (token != HtmlToken.Open) continue;
            if (tokens.Tag == HtmlTag.Body) break;
            if (HtmlTags.Traits(tokens.Tag).HasFlag(HtmlTraits.Raw) && !tokens.SelfClosing) tokens.RawText();
            if (tokens.Tag == HtmlTag.Link && tokens.Raw(HtmlAttribute.Rel).Contains("stylesheet", StringComparison.OrdinalIgnoreCase) && !tokens.Raw(HtmlAttribute.Rel).Contains("alternate", StringComparison.OrdinalIgnoreCase)
                && !IsElsewhere(tokens) && tokens[HtmlAttribute.Href] is { } address && seen.Add(address)) addresses.Add(address);
        }
        if (addresses.Count > 0) _sheet = Book!.Styles(addresses, html.Contains("<style", StringComparison.OrdinalIgnoreCase));
        _stylesKnown = !_sheet.Incomplete;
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
