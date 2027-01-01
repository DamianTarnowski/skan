namespace Skan.Pdf.Layout;

/// <summary>The marks at the front of the items of a list.</summary>
internal static class Lists
{
    private const string Bullets = "•◦▪●■○□–—·‣⁃∙➢✓❖❑➤►▶*-\u2212→☐☑☒✔✗✘";

    /// <summary>Signs that do not only begin an item but say something about it: whether its box is ticked. They stay in the text.</summary>
    public static bool IsAnswer(char sign) => sign is '☐' or '☑' or '☒' or '□' or '✓' or '✔' or '✗' or '✘';

    /// <summary>The length of the mark a text starts with, without the space after it; 0 when it is no item of a list.</summary>
    public static int Mark(string text, out bool isBullet)
    {
        isBullet = false;
        if (text.Length < 2) return 0;
        if (Bullets.Contains(text[0]))
        {
            isBullet = true;
            return text[1] == ' ' ? 1 : text[0] is '•' or '●' or '▪' or '■' or '◦' or '➢' ? 1 : 0;
        }
        var at = text[0] == '(' ? 1 : 0;
        var from = at;
        while (at < text.Length && at - from < 3 && char.IsAsciiDigit(text[at])) at++;
        if (at > from && at + 1 < text.Length && char.IsAsciiLetterLower(text[at])) at += char.IsAsciiLetterLower(text[at + 1]) && at + 2 < text.Length && text[at + 2] == ')' ? 2 : 1; // 5a) and 5aa), put in later between 5) and 6)
        if (at == from)
        {
            while (at < text.Length && at - from < 5 && text[at] is 'i' or 'v' or 'x') at++; // ii)
            if (at == from && at < text.Length && char.IsAsciiLetter(text[at])) at++; // b)
            if (at == from || at >= text.Length || text[at] != ')') return 0;
        }
        if (at == from || at + 1 >= text.Length || text[at] is not (')' or '.') || from == 1 && text[at] != ')') return 0;
        return text[at + 1] == ' ' ? at + 1 : 0;
    }

    /// <summary>"Art. 12. ", "§ 3a. ", "Art. 126[2]. ": an article of an act or a contract starts here. A number put in later may be raised and have many digits: 300¹¹.</summary>
    public static bool IsArticle(string text)
    {
        var at = text.StartsWith("Art. ", StringComparison.Ordinal) ? 5 : text.StartsWith("§ ", StringComparison.Ordinal) ? 2 : 0;
        if (at == 0) return false;
        var from = at;
        while (at < text.Length && at - from < 8 && char.IsAsciiDigit(text[at])) at++;
        if (at == from) return false;
        while (at < text.Length && at - from < 14 && (char.IsAsciiLetterLower(text[at]) || char.IsAsciiDigit(text[at]) || text[at] is '[' or ']')) at++;
        if (at >= text.Length || text[at++] != '.') return false;
        // The number of a note may stand right behind the full stop: "Art. 210.⁸⁵⁾ ".
        for (from = at; at < text.Length && at - from < 4 && char.IsAsciiDigit(text[at]);) at++;
        if (at > from && (at >= text.Length || text[at++] != ')')) return false;
        return at < text.Length && text[at] == ' ';
    }

    /// <summary>"Chapter 3", "Rozdział IV Przepisy końcowe": the name of a part of a book or an act, then its number, then nothing or a title.</summary>
    public static bool IsPart(string text)
    {
        var space = text.IndexOf(' ');
        if (space is < 3 or > 9 || text.Length > 160) return false;
        if (char.IsAsciiDigit(text[^1]) && text.LastIndexOf(' ') > space) return false; // the number of a page: a line of the contents, or the head of the page
        if (text.AsSpan(0, space).ToString().ToLowerInvariant() is not ("chapter" or "part" or "title" or "book" or "rozdział" or "dział" or "oddział" or "część" or "tytuł" or "księga" or "kapitel" or "abschnitt" or "teil" or "chapitre" or "titre" or "partie" or "capítulo" or "título" or "parte" or "capitolo" or "titolo")) return false;
        var end = space + 1;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || "IVXLC".Contains(text[end]))) end++;
        if (end == space + 1 || end - space > 8) return false;
        if (end < text.Length && char.IsAsciiLetterLower(text[end])) end++; // Rozdział 2a
        if (end < text.Length && text[end] is '.' or ':') end++;
        return end == text.Length || text[end] == ' ' && end + 1 < text.Length && (char.IsUpper(text[end + 1]) || text[end + 1] is '\u2013' or '\u2014' or '-' or '"' or '\u201E' or '\u201C');
    }

    public static bool IsMark(List<LayoutWord> words) => words.Count == 1 && (words[0].Text.Length == 1 && Bullets.Contains(words[0].Text[0]) || words[0].Text.Length <= 5 && Mark(words[0].Text + " x", out _) > 0);
}
