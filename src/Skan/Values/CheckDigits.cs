using System.Collections.Frozen;
using System.Globalization;

namespace Skan.Values;

/// <summary>The arithmetic of check digits, for numbers without spaces.</summary>
internal static class CheckDigits
{
    /// <summary>How the account numbers of each country are built after the two check digits, as the IBAN registry says: n for digits, a for letters, c for both. Poland has 24 digits.</summary>
    private static readonly FrozenDictionary<string, string> Accounts = (
        "AD8n12c AE19n AL8n16c AT16n AZ4a20c BA16n BE12n BG4a6n8c BH4a14c BI23n BR23n1a1c BY4c4n16c CH5n12c CR18n CY8n16c CZ20n DE18n DJ23n DK14n DO4c20n EE16n EG25n ES20n FI14n FK2a12n FO14n FR10n11c2n GB4a14n GE2a16n GI4a15c GL14n "
        + "GR7n16c GT24c HN4a20n HR17n HU24n IE4a14n IL19n IQ4a15n IS22n IT1a10n12c JO4a4n18c KW4a22c KZ3n13c LB4n20c LC4a24c LI5n12c LT16n LU3n13c LV4a13c LY21n MC10n11c2n MD20c ME18n MK3n10c2n MN16n MR23n MT4a5n18c MU4a19n3a NI4a20n "
        + "NL4a10n NO11n OM3n16c PK4a16c PL24n PS4a21c PT21n QA4a21c RO4a16c RS18n RU14n15c SA2n18c SC4a20n3a SD14n SE20n SI15n SK20n SM1a10n12c SO19n ST21n SV4a20n TL19n TN20n TR6n16c UA6n19c VA18n VG4a16n XK16n YE4a4n18c")
        .Split(' ').ToFrozenDictionary(a => a[..2], a => Spread(a.AsSpan(2)), StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> ByCountry = Accounts.GetAlternateLookup<ReadOnlySpan<char>>();

    private static string Spread(ReadOnlySpan<char> form)
    {
        var (all, count) = (new System.Text.StringBuilder(), 0);
        foreach (var c in form) if (char.IsAsciiDigit(c)) count = count * 10 + c - '0'; else { all.Append(c, count); count = 0; }
        return all.ToString();
    }

    /// <summary>How long the account numbers of a country are; 0 when it has none.</summary>
    public static int LengthOfIban(ReadOnlySpan<char> country) => ByCountry.TryGetValue(country, out var form) ? form.Length + 4 : 0;

    /// <summary>Whether an account number of the right length is right; <paramref name="isLikely"/> tells of a wrong one whether it has enough digits to be one at all, and is not a sentence in capitals.</summary>
    public static bool Iban(ReadOnlySpan<char> text, out bool isLikely)
    {
        var form = ByCountry[text[..2]];
        var (digits, found, all, isRight) = (0, 0, 0, true);
        for (var i = 0; i < form.Length; i++)
        {
            var isDigit = char.IsAsciiDigit(text[i + 4]);
            if (isDigit) all++;
            if (form[i] == 'n') { digits++; if (isDigit) found++; else isRight = false; } else isRight &= form[i] == 'c' || !isDigit;
        }
        isLikely = found * 4 >= digits * 3 && all * 2 >= form.Length;
        return isRight && Is97(text, 4);
    }

    /// <summary>Whether the check digits are those that the rule gives. It gives 02 to 98; 00, 01 and 99 would leave the same rest as some of these.</summary>
    private static bool Is97(ReadOnlySpan<char> text, int front) => Mod97(text, front) == 1 && (front > 0 ? Two(text, 2) : Two(text, text.Length - 2)) is >= 2 and <= 98;

    public static bool Lei(ReadOnlySpan<char> text) => Is97(text, 0);

    /// <summary>ISO 7064 mod 97-10 over letters and digits. What an IBAN has at its front counts last.</summary>
    public static int Mod97(ReadOnlySpan<char> text, int front = 0)
    {
        var rest = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[(i + front) % text.Length];
            rest = char.IsAsciiDigit(c) ? (rest * 10 + c - '0') % 97 : (rest * 100 + c - 'A' + 10) % 97;
        }
        return rest;
    }

    private static int Sum(ReadOnlySpan<char> digits, ReadOnlySpan<byte> weights)
    {
        var sum = 0;
        for (var i = 0; i < weights.Length; i++) sum += (digits[i] - '0') * weights[i];
        return sum;
    }

    public static bool Nip(ReadOnlySpan<char> d) => Sum(d, [6, 5, 7, 2, 3, 4, 5, 6, 7]) % 11 == d[9] - '0' && d.ContainsAnyExcept('0');

    public static bool Regon(ReadOnlySpan<char> d) => Sum(d, [8, 9, 2, 3, 4, 5, 6, 7]) % 11 % 10 == d[8] - '0' && (d.Length == 9 || Sum(d, [2, 4, 8, 5, 0, 9, 7, 3, 6, 1, 2, 4, 8]) % 11 % 10 == d[13] - '0') && d.ContainsAnyExcept('0');

    public static bool Pesel(ReadOnlySpan<char> d) => (Sum(d, [1, 3, 7, 9, 1, 3, 7, 9, 1, 3]) + d[10] - '0') % 10 == 0 && IsBirthday(d);

    private static bool IsBirthday(ReadOnlySpan<char> d)
    {
        int year = Two(d, 0), month = Two(d, 2), day = Two(d, 4);
        // The century is told by what is added to the month.
        year += (month / 20) switch { 0 => 1900, 1 => 2000, 2 => 2100, 3 => 2200, _ => 1800 };
        month %= 20;
        return month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month);
    }

    private static int Two(ReadOnlySpan<char> d, int at) => (d[at] - '0') * 10 + d[at + 1] - '0';

    /// <summary>Of a land register, WA4M000123456 without its slashes.</summary>
    public static bool LandRegister(ReadOnlySpan<char> text)
    {
        const string values = "0123456789XABCDEFGHIJKLMNOPRSTUWYZ";
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            var value = values.IndexOf(text[i]);
            if (value < 0) return false;
            sum += value * (i % 3) switch { 0 => 1, 1 => 3, _ => 7 };
        }
        return sum % 10 == text[12] - '0';
    }

    /// <summary>CRC-8 (polynomial 7) of the first 32 characters, in two hexadecimal digits at the end.</summary>
    public static bool Ksef(ReadOnlySpan<char> text)
    {
        var crc = 0;
        foreach (var c in text[..32])
        {
            crc ^= c;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 0x80) != 0 ? crc << 1 & 0xFF ^ 7 : crc << 1;
        }
        return int.TryParse(text[33..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var told) && told == crc;
    }

    public static bool Luhn(ReadOnlySpan<char> digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var digit = digits[^(i + 1)] - '0';
            sum += i % 2 == 0 ? digit : digit < 5 ? digit * 2 : digit * 2 - 9;
        }
        return sum % 10 == 0;
    }

    /// <summary>Whether two letters are a country, by ISO 3166, or one of those that only securities have, such as XS and EU.</summary>
    public static bool IsCountry(ReadOnlySpan<char> letters) => Countries.IndexOf(letters, StringComparison.Ordinal) is >= 0 and var at && at % 3 == 0;

    private const string Countries =
        "AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET EU FI FJ "
        + "FK FM FO FR GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK "
        + "ML MM MN MO MP MQ MR MS MT MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF "
        + "TG TH TJ TK TL TM TN TO TR TT TV TW TZ UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS XA XB XC XD XF XK XS YE YT ZA ZM ZW ";

    public static bool Isin(ReadOnlySpan<char> text)
    {
        Span<char> digits = stackalloc char[24];
        var count = 0;
        foreach (var c in text)
        {
            var value = char.IsAsciiDigit(c) ? c - '0' : c - 'A' + 10;
            if (value >= 10) digits[count++] = (char)('0' + value / 10);
            digits[count++] = (char)('0' + value % 10);
        }
        return Luhn(digits[..count]);
    }

    /// <summary>ISO 7064 mod 11, 10, of German and Croatian numbers.</summary>
    private static bool Mod11And10(ReadOnlySpan<char> digits)
    {
        var product = 10;
        foreach (var c in digits[..^1])
        {
            var sum = (c - '0' + product) % 10;
            product = (sum == 0 ? 10 : sum) * 2 % 11;
        }
        return (11 - product) % 10 == digits[^1] - '0';
    }

    /// <summary>
    /// Whether the letters of a country and what follows have the form of a VAT number, and whether its check digits are right; <paramref name="isValid"/> is null for countries whose rule is not here.
    /// </summary>
    public static bool IsVat(ReadOnlySpan<char> text, out bool? isValid)
    {
        isValid = null;
        if (text.Length < 4) return false;
        var d = text[2..];
        var isDigits = !d.ContainsAnyExceptInRange('0', '9');
        switch (text[..2])
        {
            case "AT": if (d.Length != 9 || d[0] != 'U' || d[1..].ContainsAnyExceptInRange('0', '9')) return false; isValid = Austrian(d[1..]); return true;
            case "BE": if (!isDigits || d.Length != 10 || d[0] > '1') return false; isValid = 97 - int.Parse(d[..8], NumberStyles.None, CultureInfo.InvariantCulture) % 97 == Two(d, 8); return true;
            case "DE": if (!isDigits || d.Length != 9 || d[0] == '0') return false; isValid = Mod11And10(d); return true;
            case "DK": if (!isDigits || d.Length != 8 || d[0] == '0') return false; isValid = Sum(d, [2, 7, 6, 5, 4, 3, 2, 1]) % 11 == 0; return true;
            case "EE": if (!isDigits || d.Length != 9) return false; isValid = Sum(d, [3, 7, 1, 3, 7, 1, 3, 7, 1]) % 10 == 0; return true;
            case "EL" or "GR": if (!isDigits || d.Length != 9) return false; isValid = Greek(d); return true;
            case "FI": if (!isDigits || d.Length != 8) return false; isValid = Sum(d, [7, 9, 10, 5, 8, 4, 2, 1]) % 11 == 0; return true;
            case "FR": if (d.Length != 11 || d[2..].ContainsAnyExceptInRange('0', '9')) return false; isValid = French(d); return true;
            case "HR": if (!isDigits || d.Length != 11) return false; isValid = Mod11And10(d); return true;
            case "HU": if (!isDigits || d.Length != 8) return false; isValid = Sum(d, [9, 7, 3, 1, 9, 7, 3, 1]) % 10 == 0; return true;
            case "IT": if (!isDigits || d.Length != 11) return false; isValid = Luhn(d) && d[..7].ContainsAnyExcept('0'); return true;
            case "LU": if (!isDigits || d.Length != 8) return false; isValid = int.Parse(d[..6], NumberStyles.None, CultureInfo.InvariantCulture) % 89 == Two(d, 6); return true;
            case "MT": if (!isDigits || d.Length != 8 || d[0] == '0') return false; isValid = 37 - Sum(d, [3, 4, 6, 7, 8, 9]) % 37 == Two(d, 6); return true;
            case "NL": if (d.Length != 12 || d[9] != 'B' || d[..9].ContainsAnyExceptInRange('0', '9') || d[10..].ContainsAnyExceptInRange('0', '9') || d[10..] is "00") return false; isValid = Dutch(d) || Mod97(text) == 1; return true;
            case "PT": if (!isDigits || d.Length != 9 || d[0] == '0') return false; isValid = (11 - Sum(d, [9, 8, 7, 6, 5, 4, 3, 2]) % 11) % 11 % 10 == d[8] - '0'; return true;
            case "SE": if (!isDigits || d.Length != 12 || d[10..] is not "01") return false; isValid = Luhn(d[..10]); return true;
            case "SI": if (!isDigits || d.Length != 8 || d[0] == '0') return false; isValid = 11 - Sum(d, [8, 7, 6, 5, 4, 3, 2]) % 11 is var check && (check == 10 ? 0 : check) == d[7] - '0'; return true;
            case "SK": if (!isDigits || d.Length != 10) return false; isValid = Slovak(d); return true;
            case "RO": if (!isDigits || d.Length is < 2 or > 10 || d[0] == '0') return false; isValid = Romanian(d); return true;
            case "BG": return isDigits && d.Length is 9 or 10;
            case "CY": return d.Length == 9 && !d[..8].ContainsAnyExceptInRange('0', '9') && char.IsAsciiLetterUpper(d[8]);
            case "CZ": return isDigits && d.Length is >= 8 and <= 10;
            case "ES": return d.Length == 9 && !d[1..8].ContainsAnyExceptInRange('0', '9') && !(char.IsAsciiDigit(d[0]) && char.IsAsciiDigit(d[8]));
            case "IE": return d.Length is 8 or 9 && char.IsAsciiDigit(d[0]) && !d[2..7].ContainsAnyExceptInRange('0', '9') && char.IsAsciiLetterUpper(d[7]) && (d.Length == 8 || char.IsAsciiLetterUpper(d[8]));
            case "LT": return isDigits && d.Length is 9 or 12;
            case "LV": return isDigits && d.Length == 11;
            default: return false;
        }

        // The weights belong to the places from the right.
        static bool Romanian(ReadOnlySpan<char> d)
        {
            ReadOnlySpan<byte> weights = [7, 5, 3, 2, 1, 7, 5, 3, 2];
            return Sum(d, weights[(10 - d.Length)..]) * 10 % 11 % 10 == d[^1] - '0';
        }

        static bool Austrian(ReadOnlySpan<char> d)
        {
            var sum = 4;
            for (var i = 0; i < 7; i++)
            {
                var digit = (d[i] - '0') * (i % 2 + 1);
                sum += digit / 10 + digit % 10;
            }
            return (10 - sum % 10) % 10 == d[7] - '0';
        }

        static bool Greek(ReadOnlySpan<char> d)
        {
            var sum = 0;
            for (var i = 0; i < 8; i++) sum = sum * 2 + d[i] - '0';
            return sum * 2 % 11 % 10 == d[8] - '0';
        }

        static bool Dutch(ReadOnlySpan<char> d) => d[..9].ContainsAnyExcept('0') && (Sum(d, [9, 8, 7, 6, 5, 4, 3, 2]) + 10 * (d[8] - '0')) % 11 == 0;

        // Some people have their number of birth instead, whose last digit is 0 where the rule would ask for 10.
        static bool? Slovak(ReadOnlySpan<char> d) =>
            long.Parse(d, NumberStyles.None, CultureInfo.InvariantCulture) % 11 == 0 ? true
            : d[9] == '0' && int.Parse(d[..9], NumberStyles.None, CultureInfo.InvariantCulture) % 11 == 10 ? null : false;

        static bool? French(ReadOnlySpan<char> d)
        {
            var siren = d[2..];
            if (!Luhn(siren) && !siren.StartsWith("000", StringComparison.Ordinal)) return false; // Monaco has numbers of its own
            return d[..2].ContainsAnyExceptInRange('0', '9') ? null : (long.Parse(siren, NumberStyles.None, CultureInfo.InvariantCulture) * 100 + 12) % 97 == Two(d, 0);
        }
    }
}
