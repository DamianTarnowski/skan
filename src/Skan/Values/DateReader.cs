namespace Skan.Values;

/// <summary>A date as it is printed at characters <paramref name="Start"/> to <paramref name="End"/> of a text.</summary>
internal readonly record struct PrintedDate(int Start, int End, int Year, int Month, int Day)
{
    /// <summary>Whether the day and the month may be the other way round: 03/04/2026.</summary>
    public bool CanSwap { get; init; }
    /// <summary>Whether only the last two digits of the year are there.</summary>
    public bool ShortYear { get; init; }
    /// <summary>Whether it is written with digits alone.</summary>
    public bool IsDigits { get; init; }
    /// <summary>What the first number of a date with slashes or dashes must be, when it can only be one: 1 for the day, -1 for the month, otherwise 0.</summary>
    public int Order { get; init; }
}

/// <summary>Finds dates in a text. Each number is looked at once, and what follows it no further than a date can be long.</summary>
internal static class DateReader
{
    public static void Read(ReadOnlySpan<char> text, List<PrintedDate> to)
    {
        for (var i = 0; i < text.Length;)
        {
            var step = text[i..].IndexOfAnyInRange('0', '9');
            if (step < 0) return;
            i += step;
            var end = Digits(text, i);
            var length = end - i;
            PrintedDate? found = length is 1 or 2 or 4 && (i == 0 || !char.IsLetterOrDigit(text[i - 1])) ? InDigits(text, i, end) ?? (length <= 2 ? WithName(text, i, end) ?? NameFirst(text, i, end) : null) : null;
            if (found is { } date) to.Add(date);
            i = found?.End ?? end;
        }
    }

    private static int Digits(ReadOnlySpan<char> text, int at)
    {
        var rest = text[at..].IndexOfAnyExceptInRange('0', '9');
        return rest < 0 ? text.Length : at + rest;
    }

    private static int Value(ReadOnlySpan<char> digits)
    {
        var value = 0;
        foreach (var c in digits) value = value * 10 + c - '0';
        return value;
    }

    public static bool IsDash(char c) => c is '-' or '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2212';

    /// <summary>The dash between two dates, when they have a shorter one inside.</summary>
    private static bool IsLong(char c) => c is '\u2012' or '\u2013';

    private static char Kind(char c) => IsDash(c) ? '-' : c is '.' or '/' ? c : '\0';

    private static bool IsDate(int year, int month, int day) => year is >= 1000 and <= 2999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);

    /// <summary>31.12.2026, 31-12-2026, 12/31/26 and 2026-12-31; a space, or the end of a line, may follow the marks.</summary>
    private static PrintedDate? InDigits(ReadOnlySpan<char> text, int start, int end)
    {
        if (end >= text.Length || Kind(text[end]) is '\0') return null;
        var mark = Kind(text[end]);
        // A part of something longer: 1.31.12.2026, FV/1/12/2026.
        if (start > 1 && Kind(text[start - 1]) == mark && !(IsLong(text[start - 1]) && !IsLong(text[end])) && (char.IsAsciiDigit(text[start - 2]) || mark != '.' && char.IsLetter(text[start - 2]))) return null;
        if (!Next(text, end, mark, out var second, out var afterSecond) || afterSecond - second > 2 || afterSecond >= text.Length || Kind(text[afterSecond]) != mark) return null;
        if (!Next(text, afterSecond, mark, out var third, out var stop)) return null;
        // 2026-01-05–2026-01-10 are two dates, and the last one of 1. 05. 03. 2026 begins after the first number.
        if (stop + 1 < text.Length && Kind(text[stop]) == mark && !(IsLong(text[stop]) && !IsLong(text[end]))
            && (char.IsAsciiDigit(text[stop + 1]) || mark == '.' && stop - third < 4 && text[stop + 1] == ' ' && stop + 2 < text.Length && char.IsAsciiDigit(text[stop + 2]))) return null;
        int a = Value(text[start..end]), b = Value(text[second..afterSecond]), length = stop - third;
        if (end - start == 4) return length <= 2 && IsDate(a, b, Value(text[third..stop])) ? new(start, stop, a, b, Value(text[third..stop])) { IsDigits = true } : null;
        if (length is not (2 or 4) || length == 2 && stop < text.Length && char.IsLetter(text[stop]) && text[stop] != 'r') return null;
        var year = Value(text[third..stop]);
        var full = length == 2 ? 2000 + year : year; // of any century 29 February is there or not as in this one, nearly
        bool dayFirst = IsDate(full, b, a), monthFirst = IsDate(full, a, b) && a != b;
        // Nobody writes the month first with dots, unless it cannot be read otherwise.
        if (mark == '.' && dayFirst) monthFirst = false;
        if (!dayFirst && !monthFirst) return null;
        return new(start, stop, full, dayFirst ? b : a, dayFirst ? a : b) { IsDigits = true, ShortYear = length == 2, CanSwap = dayFirst && monthFirst, Order = mark == '.' || dayFirst == monthFirst || a == b ? 0 : dayFirst ? 1 : -1 };
    }

    private static bool Next(ReadOnlySpan<char> text, int at, char mark, out int start, out int end)
    {
        start = at + 1;
        if (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        end = start;
        // "5/ 6/ 2026" is seen nowhere, while "3/ 4" is in every table.
        if (start >= text.Length || mark == '/' && start > at + 1 && text[at + 1] == ' ' || !char.IsAsciiDigit(text[start])) return false;
        end = Digits(text, start);
        return end - start is 1 or 2 or 4;
    }

    /// <summary>31 grudnia 2026, 31. Dezember 2026, 31st of December, 2026, 31 de diciembre de 2026, 31-Dec-26, 31 XII 2026.</summary>
    private static PrintedDate? WithName(ReadOnlySpan<char> text, int start, int end)
    {
        var at = Glue(text, Suffix(text, end), out _);
        at = Joining(text, at);
        var word = Letters(text, at);
        if (MonthNames.Of(text[at..word]) is not (> 0 and var month)) return null;
        if (Year(text, word, start, Value(text[start..end]), month) is not { } date) return null;
        // 5 X 2000 EUR and 10 X 1200 are sizes and amounts, 5 X 2026 is a date.
        return MonthNames.IsRoman(text[at..word]) && (date.Year is < 1900 or >= 2100 || NumberReader.HasCurrencyAfter(text, date.End)) ? null : date;
    }

    /// <summary>December 31, 2026.</summary>
    private static PrintedDate? NameFirst(ReadOnlySpan<char> text, int start, int end)
    {
        var last = start;
        for (var steps = 0; last > 0 && steps < 3 && (char.IsWhiteSpace(text[last - 1]) || text[last - 1] is '.' or '-'); steps++) last--;
        var first = last;
        while (first > 0 && last - first <= 16 && IsLetter(text[first - 1])) first--;
        if (first == last || first > 0 && char.IsAsciiDigit(text[first - 1]) || MonthNames.Of(text[first..last]) is not (> 0 and var month) || MonthNames.IsRoman(text[first..last])) return null;
        return Year(text, Suffix(text, end), first, Value(text[start..end]), month);
    }

    private static PrintedDate? Year(ReadOnlySpan<char> text, int at, int start, int day, int month)
    {
        var from = Glue(text, at, out var isTight);
        from = Joining(text, from);
        if (from == at || from >= text.Length) return null;
        var isCut = text[from] is '\'' or '\u2019';
        if (isCut) from++;
        if (from >= text.Length || !char.IsAsciiDigit(text[from])) return null;
        var end = Digits(text, from);
        var year = Value(text[from..Math.Min(end, from + 4)]);
        if (end - from == 4) return IsDate(year, month, day) ? new(start, end, year, month, day) : null;
        // "5 maja 10 osób" has no year in it.
        if (end - from != 2 || !isTight && !isCut || end < text.Length && char.IsLetter(text[end])) return null;
        return IsDate(2000 + year, month, day) ? new(start, end, 2000 + year, month, day) { ShortYear = true } : null;
    }

    private static bool IsLetter(char c) => char.IsLetter(c) || c >= '\u0300' && char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark;

    private static int Letters(ReadOnlySpan<char> text, int at)
    {
        var end = at;
        while (end < text.Length && end - at <= 16 && IsLetter(text[end])) end++;
        return end;
    }

    /// <summary>Passes over what makes a number an ordinal one.</summary>
    private static int Suffix(ReadOnlySpan<char> text, int at)
    {
        var end = Letters(text, at);
        if (end > at) return IsOneOf(text[at..end], "st", "nd", "rd", "th", "er", "e", "º", "ª") ? end : at;
        return at < text.Length && text[at] == '°' ? at + 1 : at;
    }

    /// <summary>Passes over spaces and marks between the parts of a date.</summary>
    private static int Glue(ReadOnlySpan<char> text, int at, out bool isTight)
    {
        isTight = true;
        for (var steps = 0; at < text.Length && steps < 4 && (char.IsWhiteSpace(text[at]) || text[at] is '.' or ',' or '/' || IsDash(text[at])); at++, steps++) isTight &= !char.IsWhiteSpace(text[at]);
        return at;
    }

    private static bool IsOneOf(ReadOnlySpan<char> word, params ReadOnlySpan<string> words)
    {
        foreach (var one in words) if (word.Equals(one, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Passes over "of", "de", "del", "day of".</summary>
    private static int Joining(ReadOnlySpan<char> text, int at)
    {
        for (var words = 0; words < 2; words++)
        {
            var end = Letters(text, at);
            if (end == at || end >= text.Length || !char.IsWhiteSpace(text[end]) || !IsOneOf(text[at..end], "of", "de", "del", "day")) break;
            at = Glue(text, end, out _);
        }
        return at;
    }
}
