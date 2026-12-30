namespace Skan.Pdf.Layout;

/// <summary>The marks at the front of the items of a list.</summary>
internal static class Lists
{
    private const string Bullets = "•◦▪●■○□–—·‣⁃∙➢✓❖❑➤►▶*-\u2212→☐☑☒✔✗✘";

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
        if (at == from)
        {
            while (at < text.Length && at - from < 5 && text[at] is 'i' or 'v' or 'x') at++; // ii)
            if (at == from && at < text.Length && char.IsAsciiLetter(text[at])) at++; // b)
            if (at == from || at >= text.Length || text[at] != ')') return 0;
        }
        if (at == from || at + 1 >= text.Length || text[at] is not (')' or '.') || from == 1 && text[at] != ')') return 0;
        return text[at + 1] == ' ' ? at + 1 : 0;
    }

    public static bool IsMark(List<LayoutWord> words) => words.Count == 1 && (words[0].Text.Length == 1 && Bullets.Contains(words[0].Text[0]) || words[0].Text.Length <= 5 && Mark(words[0].Text + " x", out _) > 0);
}
