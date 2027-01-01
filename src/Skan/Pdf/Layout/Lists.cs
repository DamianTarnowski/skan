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

    /// <summary>Whether "10.The seller" goes on after "9. The buyer": a number that stuck to its text is one only right after the one before.</summary>
    public static bool GoesOn(string before, string text)
    {
        var (was, at) = (Value(before, out _), Value(text, out var end));
        return was > 0 && at == was + 1 && end + 2 < text.Length && text[end] == before[end - (at is 10 or 100 ? 1 : 0)] && char.IsUpper(text[end + 1]) && char.IsLower(text[end + 2]);

        static int Value(string text, out int at)
        {
            var value = 0;
            for (at = 0; at < 3 && at < text.Length && char.IsAsciiDigit(text[at]); at++) value = value * 10 + text[at] - '0';
            return at > 0 && at < text.Length && text[at] is '.' or ')' ? value : 0;
        }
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

    /// <summary>"§ 12", "Art. 5", "ARTICLE IV" that a line starts with, when nothing but a title follows; null for others, such as "§ 12 ust. 2", which is a part of a sentence.</summary>
    /// <param name="text">The line.</param>
    /// <param name="isAlone">Whether the line holds nothing else.</param>
    public static string? SectionOf(string text, out bool isAlone)
    {
        isAlone = false;
        if (text.Length < 2 || text[0] != '\u00A7' && !char.IsUpper(text[0])) return null;
        var at = text[0] == '\u00A7' ? 1 : 0;
        while (at < 10 && at < text.Length && text[0] != '\u00A7' && char.IsLetter(text[at])) at++;
        if (at < text.Length && text[at] == '.') at++;
        var word = text.AsSpan(0, at);
        if (text[0] != '\u00A7' && !IsSectionWord(word)) return null;
        while (at < text.Length && text[at] == ' ') at++;
        var from = at;
        while (at < text.Length && at - from < 8 && (char.IsAsciiDigit(text[at]) || "IVXLC".Contains(text[at]))) at++;
        if (at == from) return null;
        // "Section 1.2"
        while (at + 1 < text.Length && at - from < 12 && text[at] == '.' && char.IsAsciiDigit(text[at + 1]))
            for (at++; at < text.Length && at - from < 14 && char.IsAsciiDigit(text[at]);) at++;
        if (at < text.Length && char.IsAsciiLetterLower(text[at]) && char.IsAsciiDigit(text[at - 1])) at++;
        var number = text[from..at];
        if (at < text.Length && text[at] is '.' or ':') at++;
        isAlone = at == text.Length;
        return isAlone || text[at] == ' ' && at + 1 < text.Length && (char.IsUpper(text[at + 1]) || text[at + 1] == '[') ? $"{char.ToUpperInvariant(text[0])} {number}" : null;
    }

    private static bool IsSectionWord(ReadOnlySpan<char> word)
    {
        foreach (var known in (ReadOnlySpan<string>)["Art.", "Artykuł", "Article", "Artikel", "Section", "Clause"])
            if (word.Equals(known, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Whether words are the number of a clause or of an item and nothing else: "1.1", "(a)", "iv.", "[12]", "Section 2.1".</summary>
    /// <param name="words">The words.</param>
    /// <param name="isPlain">Whether it is digits alone, which may count something else.</param>
    public static bool IsNumber(List<LayoutWord> words, out bool isPlain)
    {
        isPlain = false;
        if (words.Count is 0 or > 2) return false;
        if (words.Count == 2 && words[0].Text is not ("Section" or "SECTION" or "Article" or "ARTICLE" or "Clause" or "CLAUSE" or "Art." or "ART." or "§")) return false;
        ReadOnlySpan<char> text = words[^1].Text;
        if (text.Length is 0 or > 12) return false;
        if (text.Length == 1 && Bullets.Contains(text[0])) return words.Count == 1;
        var open = text[0] is '(' or '[';
        if (open)
        {
            if (text[^1] != (text[0] == '(' ? ')' : ']')) return false;
            text = text[1..^1];
        }
        var isClosed = open || text is [.., ')' or '.' or ':'];
        if (!open && isClosed) text = text[..^1];
        if (text.IsEmpty) return false;
        if (!text.ContainsAnyExceptInRange('0', '9'))
        {
            isPlain = !isClosed && words.Count == 1;
            return text.Length <= 3;
        }
        if (!text.ContainsAnyExcept("0123456789."))
        {
            // 1.2.3, but not 12.50.000 or 1..2
            var (parts, digits) = (1, 0);
            foreach (var c in text)
            {
                if (c != '.') { if (++digits > 3) return false; continue; }
                if (digits == 0) return false;
                (parts, digits) = (parts + 1, 0);
            }
            return digits > 0 && parts <= 6;
        }
        return isClosed && (text.Length == 1 && char.IsAsciiLetter(text[0]) || text.Length <= 5 && (!text.ContainsAnyExcept("ivxl") || !text.ContainsAnyExcept("IVXL")));
    }

    /// <summary>Whether a line starts as a clause or a section does: "4.5 Survival.", "14.9. Each of". Not "2.5 Million", "15.5 MJ/kg" and "640.000 Euro".</summary>
    public static bool IsClause(List<LayoutWord> words)
    {
        if (words.Count < 2 || !char.IsAsciiDigit(words[0].Text[0]) || !words[0].Text.AsSpan(1).TrimEnd('.').Contains('.') || !IsNumber([words[0]], out _)) return false;
        foreach (var part in words[0].Text.AsSpan().TrimEnd('.').Split('.')) if (part.End.Value - part.Start.Value > 2) return false;
        ReadOnlySpan<char> next = words[1].Text;
        if (next[0] is '\u201C' or '\u201E' or '"') return true;
        if (!char.IsUpper(next[0]) || next.Contains('/') || next is "Million" or "Billion" or "Mio." or "Mrd." or "Euro" or "Hz") return false;
        // MW, GHz and USD are what is counted, and "4.1 THE PARTIES" is a title.
        return next.Length is 1 or > 3 || !next[1..].ContainsAnyInRange('A', 'Z') || next is "THE" or "ALL" or "ANY" or "NO" or "IF" or "IN" or "AS" or "TO";
    }

    /// <summary>Whether most of the numbers go on as those of clauses do: 1.2 after 1.1, 1.1.1 after 1.1, 2 or 2.1 after 1.4, with up to two missing. Letters are not looked at.</summary>
    public static bool CountOn(List<string> numbers)
    {
        var (all, right) = (0, 0);
        int[]? before = null;
        foreach (var text in numbers)
        {
            var digits = text.AsSpan().Trim("()[].:");
            if (digits.IsEmpty || digits.ContainsAnyExcept("0123456789.")) continue;
            var number = new int[digits.Count('.') + 1];
            var at = 0;
            foreach (var part in digits.Split('.')) if (!int.TryParse(digits[part], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number[at++])) number[at - 1] = -1;
            if (before is not null)
            {
                all++;
                if (GoesOn(before, number)) right++;
            }
            before = number;
        }
        return right * 3 >= all * 2;

        static bool GoesOn(int[] before, int[] number)
        {
            var same = 0;
            while (same < before.Length && same < number.Length && before[same] == number[same]) same++;
            if (same == number.Length) return false;
            if (number[same] - (same < before.Length ? before[same] : 0) is < 1 or > 3) return false;
            for (var i = same + 1; i < number.Length; i++) if (number[i] is < 0 or > 1) return false;
            return true;
        }
    }

    public static bool IsMark(List<LayoutWord> words) => words.Count == 1 && (words[0].Text.Length == 1 && Bullets.Contains(words[0].Text[0]) || words[0].Text.Length <= 5 && Mark(words[0].Text + " x", out _) > 0);
}
