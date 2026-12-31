using System.Globalization;
using System.Text;

namespace Skan.Mail;

/// <summary>Names, addresses and dates in the headers of a mail.</summary>
internal static class MailEnvelope
{
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>A list of addresses for people: <c>Anna Nowak &lt;anna@example.com&gt;, jan@example.com</c>. Quotation marks stay only around a name with a comma in it.</summary>
    public static string? Addresses(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var to = new StringBuilder();
        var start = 0;
        var quoted = false;
        int round = 0, angle = 0;
        for (var i = 0; i <= raw.Length; i++)
        {
            var c = i < raw.Length ? raw[i] : ',';
            if (i < raw.Length)
            {
                if (c == '\\' && quoted) { i++; continue; }
                if (c == '"') quoted = !quoted;
                if (quoted) continue;
                if (c == '(') round++; else if (c == ')' && round > 0) round--; else if (c == '<') angle++; else if (c == '>') angle = 0;
                if (round > 0 || angle > 0) continue;
            }
            if (c is not (',' or ';')) continue;
            var one = Address(raw.AsSpan(start, Math.Min(i, raw.Length) - start));
            start = i + 1;
            if (one.Length == 0) continue;
            if (to.Length > 0) to.Append(", ");
            to.Append(one);
        }
        return to.Length == 0 ? null : to.ToString();
    }

    private static string Address(ReadOnlySpan<char> raw)
    {
        raw = raw.Trim();
        var open = raw.LastIndexOf('<');
        if (open < 0) return MimeHeaders.Fold(MimeText.Words(raw.ToString()));
        var address = raw[(open + 1)..].TrimEnd("> ").Trim().ToString();
        return Address(MimeHeaders.Fold(MimeText.Words(raw[..open].Trim().Trim('"').ToString().Replace("\\\"", "\"").Replace("\\\\", "\\"))), address) ?? ""; // "<>" is how a mail that must not be answered names its sender
    }

    /// <summary>A name with its address, or the one there is.</summary>
    public static string? Address(string? name, string? address)
    {
        name = name?.Trim().Trim('\'', '"').Trim();
        address = address?.Trim();
        if (string.IsNullOrEmpty(address)) return string.IsNullOrEmpty(name) ? null : name;
        if (string.IsNullOrEmpty(name) || name.Equals(address, StringComparison.OrdinalIgnoreCase)) return address;
        return name.AsSpan().ContainsAny(',', ';') ? $"\"{name}\" <{address}>" : $"{name} <{address}>";
    }

    /// <summary>A date such as <c>Wed, 30 Dec 2026 14:05:00 +0100 (CET)</c>, with the liberties old programs take; null when it makes no sense.</summary>
    public static DateTimeOffset? Date(string? raw)
    {
        if (raw is null || raw.Length > 200) return null;
        if (DateTimeOffset.TryParseExact(raw.Trim(), ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd HH:mm:ss zzz", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var plain)) return plain;
        int day = 0, month = 0, year = -1, hour = 0, minute = 0, second = 0, zone = 0;
        var timed = false;
        foreach (var word in Words(raw))
        {
            if (word[0] == '(') break;
            if (word.Contains(':'))
            {
                var parts = word.Split(':', '.');
                if (timed || !Number(parts[0], out hour) || !Number(parts[1], out minute) || parts.Length > 2 && !Number(parts[2], out second)) return null;
                timed = true;
            }
            else if (word[0] is '+' or '-' && word.Length == 5 && Number(word[1..], out var offset)) zone = (word[0] == '-' ? -1 : 1) * (offset / 100 * 60 + offset % 100);
            else if (Number(word, out var number))
            {
                if (day == 0 && number is > 0 and < 32) day = number; else if (year < 0) year = number;
            }
            else if (month == 0 && word.Length >= 3 && Array.IndexOf(Months, word[..3].ToLowerInvariant()) is >= 0 and var name) month = name + 1;
            else if (timed) zone = word.ToUpperInvariant() switch { "EST" or "CDT" => -300, "EDT" => -240, "CST" or "MDT" => -360, "MST" or "PDT" => -420, "PST" => -480, "CET" or "BST" => 60, "CEST" or "EET" => 120, _ => zone };
        }
        if (year is >= 0 and < 50) year += 2000; else if (year is >= 50 and < 1000) year += 1900;
        if (year is < 1900 or > 9000 || month == 0 || day == 0 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 60 || Math.Abs(zone) > 14 * 60) return null;
        return new DateTimeOffset(year, month, day, hour, minute, Math.Min(second, 59), TimeSpan.FromMinutes(zone));
    }

    // Words of a date. A minus parts them ("30-Dec-2026"), except in front of a zone.
    private static List<string> Words(string raw)
    {
        var words = new List<string>();
        foreach (var word in raw.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries))
            if (word[0] is '-' or '(' || !word.Contains('-')) words.Add(word); else words.AddRange(word.Split('-', StringSplitOptions.RemoveEmptyEntries));
        return words;
    }

    private static bool Number(string text, out int number) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && text.Length <= 4;
}
