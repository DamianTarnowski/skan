using System.Globalization;
using System.Text;

namespace Skan.Office;

/// <summary>Numbers as lists write them.</summary>
internal static class ListNumbers
{
    /// <summary>a, b, …, z, aa, bb, …, as Office counts.</summary>
    public static string Letters(int value) => value < 1 ? Plain(value) : new string((char)('a' + (value - 1) % 26), Math.Min((value - 1) / 26 + 1, 64));

    public static string Roman(int value)
    {
        if (value is < 1 or > 3999) return Plain(value);
        ReadOnlySpan<int> numbers = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        ReadOnlySpan<string> signs = ["m", "cm", "d", "cd", "c", "xc", "l", "xl", "x", "ix", "v", "iv", "i"];
        var text = new StringBuilder();
        for (var i = 0; i < numbers.Length; i++)
            for (; value >= numbers[i]; value -= numbers[i]) text.Append(signs[i]);
        return text.ToString();
    }

    public static string Plain(int value) => value.ToString(CultureInfo.InvariantCulture);
}
