using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Envelopes;

/// <summary>The few things a certificate (RFC 5280) says about its owner that people ask for. The number of a person that many of them hold as well is left alone.</summary>
internal sealed record Certificate(string? Name, string? Organization, string? Issuer, byte[] Subject, byte[] IssuedBy, byte[] Number, byte[]? Key)
{
    private const int Largest = 1 << 16, LongestName = 300, MostEntries = 200;

    public static Certificate? Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var ber = new Ber(data, context);
        return Read(ber, ber.At(0, data.Length));
    }

    public static Certificate? Read(Ber ber, BerItem? item)
    {
        if (item is not { Tag: BerItem.Sequence } whole || whole.End - whole.Start > Largest) return null;
        // Version, number, algorithm, issuer, time, owner, key; only the version may be missing.
        var fields = ber.Inside(ber.Child(whole, BerItem.Sequence)).SkipWhile(f => f.Tag == BerItem.First).Take(12).ToArray();
        if (fields.Length < 6 || fields[0].Tag != BerItem.Integer || fields[2].Tag != BerItem.Sequence || fields[4].Tag != BerItem.Sequence) return null;
        var (name, organization) = Owner(ber, fields[4]);
        var (issuer, office) = Owner(ber, fields[2]);
        byte[]? key = null;
        foreach (var extension in ber.Inside(ber.Child(fields.FirstOrDefault(f => f.Tag == BerItem.Fourth), BerItem.Sequence)).Take(MostEntries))
        {
            if (!ber.Is(ber.Child(extension, BerItem.Identifier), [0x55, 0x1D, 0x0E]) || ber.Child(extension, BerItem.Octets) is not { HoldsOthers: false } packed) continue;
            if (ber.At(packed.From, packed.To) is { Tag: BerItem.Octets } identifier) key = ber.Contents(identifier).ToArray();
        }
        return new(name ?? organization, organization, issuer ?? office, ber.Whole(fields[4]).ToArray(), ber.Whole(fields[2]).ToArray(), ber.Contents(fields[0]).ToArray(), key);
    }

    /// <summary>The name and the organisation in a distinguished name (X.501), in which the narrowest comes last.</summary>
    public static (string? Name, string? Organization) Owner(Ber ber, BerItem distinguished)
    {
        string? name = null, organization = null, given = null, family = null, other = null;
        foreach (var set in ber.Inside(distinguished).Take(MostEntries))
            foreach (var pair in ber.Inside(set).Take(MostEntries))
            {
                var parts = ber.Inside(pair).Take(2).ToArray();
                if (parts is not [{ Tag: BerItem.Identifier } kind, var value] || ber.Contents(kind) is not [0x55, 0x04, var number]) continue;
                switch (number)
                {
                    case 3: name = Text(ber, value) ?? name; break;
                    case 4: family = Text(ber, value); break;
                    case 10: organization = Text(ber, value) ?? organization; break;
                    case 42: given = Text(ber, value); break;
                    case 65: other = Text(ber, value); break;
                }
            }
        return (name ?? (family is null ? other : given is null ? family : $"{given} {family}"), organization);
    }

    private static string? Text(Ber ber, BerItem item)
    {
        var bytes = ber.Contents(item);
        bytes = bytes[..Math.Min(bytes.Length, 4 * LongestName)];
        return Tidy(item.Tag switch
        {
            12 or 18 or 19 or 22 or 26 => Encoding.UTF8.GetString(bytes),
            20 => Encoding.Latin1.GetString(bytes),
            28 => new UTF32Encoding(true, false).GetString(bytes),
            30 => Encoding.BigEndianUnicode.GetString(bytes),
            _ => null,
        });
    }

    /// <summary>A name in one line, not too long, and without signs that nobody sees or that turn the direction of writing; null when nothing is left.</summary>
    public static string? Tidy(string? text)
    {
        if (text is null) return null;
        var to = new StringBuilder(Math.Min(text.Length, LongestName));
        foreach (var rune in text.EnumerateRunes())
        {
            if (to.Length >= LongestName) break;
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune)) { if (to.Length > 0 && to[^1] != ' ') to.Append(' '); }
            else if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format) to.Append(rune.ToString());
        }
        return to.ToString().Trim() is { Length: > 0 } tidy ? tidy : null;
    }

    /// <summary>A moment, written as UTCTime or GeneralizedTime. Without a zone, which is not allowed, it counts as UTC and not as the time of this machine.</summary>
    public static DateTimeOffset? Time(Ber ber, BerItem? item)
    {
        if (item is not { Tag: 23 or 24, HoldsOthers: false } time || time.To - time.From > 40) return null;
        var text = Encoding.ASCII.GetString(ber.Contents(time));
        if (time.Tag == 23 && text.Length > 2) text = (string.CompareOrdinal(text, "50") < 0 ? "20" : "19") + text;
        var digits = text.AsSpan().IndexOfAnyExceptInRange('0', '9') is >= 0 and var stop ? stop : text.Length;
        if (digits is not (10 or 12 or 14)) return null;
        var rest = text.AsSpan(digits);
        if (rest is ['.' or ',', ..]) rest = rest[1..].TrimStart("0123456789");
        var offset = TimeSpan.Zero;
        if (rest is ['+' or '-', _, _, _, _] && int.TryParse(rest[1..3], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) && int.TryParse(rest[3..], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && hours * 60 + minutes <= 14 * 60)
            offset = TimeSpan.FromMinutes((rest[0] == '-' ? -1 : 1) * (hours * 60 + minutes));
        return DateTime.TryParseExact(text[..digits].PadRight(14, '0'), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year is > 1900 and < 9999 ? new(date, offset) : null;
    }
}
