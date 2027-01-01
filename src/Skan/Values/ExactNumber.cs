using System.Globalization;

namespace Skan.Values;

/// <summary>
/// The numbers of sheets as decimals. A file keeps them as decimal text or as a double, and 0.1 must come out as 0.1. The shortest decimal that gives the double back is what was
/// typed in, so nothing more has to be kept, except for the rare number with more digits than a double can hold.
/// </summary>
internal static class ExactNumber
{
    private const int DigitsOfDouble = 17, MostDigits = 28;

    /// <summary>The decimal that a double stands for; null when it is too large or too small for one.</summary>
    public static decimal? Of(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) >= 7.9e28) return null;
        if (value == Math.Truncate(value) && Math.Abs(value) < 1e15) return (long)value;
        Span<char> text = stackalloc char[40];
        if (!value.TryFormat(text, out var length, "R", CultureInfo.InvariantCulture) || !decimal.TryParse(text[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out var exact)) return null;
        return exact; // rounded to the 28 places that a decimal has
    }

    /// <summary>What the file says, when it says more than the double keeps; null nearly always. Boxed, so that a cell pays for it with one reference.</summary>
    public static object? Beyond(ReadOnlySpan<char> written, double value)
    {
        if (written.IndexOf('.') is > 0 and var dot && !written[(dot + 1)..].ContainsAnyExcept('0')) written = written[..dot]; // "9007199254740993.0" is a whole number
        if (written.Length < DigitsOfDouble - 1 || written.Length > 60) return null;
        int digits = 0, places = 0;
        bool leading = true, point = false;
        foreach (var c in written)
        {
            if (c is 'e' or 'E') return null; // programs write doubles this way
            if (c == '.') point = true;
            if (!char.IsAsciiDigit(c)) continue;
            if (point) places++;
            leading &= c == '0';
            if (!leading) digits++;
        }
        // A whole number of sixteen digits may already lie between two doubles. Of a fraction with so few, the last digits are noise of the program that wrote it.
        if (digits < DigitsOfDouble - 1 || digits <= DigitsOfDouble && places > 0 || digits > MostDigits || places > MostDigits || !decimal.TryParse(written, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) || Of(value) == exact) return null;
        // 0.1 printed with twenty places is 0.10000000000000000555. Those digits come from the program and not from anybody's number.
        return value.ToString("F" + places, CultureInfo.InvariantCulture).AsSpan().TrimStart('-').SequenceEqual(written.Trim().TrimStart('-')) ? null : exact;
    }

    /// <summary>The number of a cell, as exact as the file has it.</summary>
    public static decimal? Of(TableCell cell) => cell.Number is not { } number ? null : Beyond(cell) ?? Of(number);

    /// <summary>The number of a cell with more digits than a double, unless somebody has given the cell another number since.</summary>
    public static decimal? Beyond(TableCell cell) =>
        // .NET 10 and 11 turn such a decimal into neighbouring doubles, so they are compared with a little room.
        cell is { Number: { } number, Exact: decimal exact } && Math.Abs((double)exact - number) <= 1e-15 * Math.Abs(number) ? exact : null;
}
