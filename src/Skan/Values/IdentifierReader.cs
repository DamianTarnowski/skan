using System.Collections.Frozen;

namespace Skan.Values;

/// <summary>A number that stands for somebody or something, at characters <paramref name="Start"/> to <paramref name="End"/> of a text.</summary>
internal readonly record struct PrintedIdentifier(int Start, int End, IdentifierKind Kind, string Value, bool? IsValid, bool IsNamed);

/// <summary>
/// Finds account, tax, register and other numbers. The text is gone through once; at each word no more than a few dozen characters are looked at. A number whose check digits are wrong is given only
/// where a word before it says what it is meant to be, and one without such a word only where its form and its check digits leave little doubt.
/// </summary>
internal sealed class IdentifierReader
{
    /// <summary>How far after a word such as "NIP" its number may begin.</summary>
    private const int Near = 48, Never = -1;
    /// <summary>The longest is an account of 33 characters in groups of four.</summary>
    private const int Most = 36, LongestLabel = 16;

    private enum Label : byte
    {
        Account, Tax, Nip, Regon, Pesel, Krs, LandRegister, Lei, Isin,
        /// <summary>What follows is a number of something else, such as a telephone.</summary>
        Other,
    }

    private static readonly FrozenDictionary<string, Label> Labels = new Dictionary<string, Label>(StringComparer.OrdinalIgnoreCase)
    {
        ["IBAN"] = Label.Account, ["NRB"] = Label.Account, ["konto"] = Label.Account, ["konta"] = Label.Account, ["rachunek"] = Label.Account, ["rachunku"] = Label.Account, ["account"] = Label.Account, ["Bankverbindung"] = Label.Account,
        ["VAT"] = Label.Tax, ["UID"] = Label.Tax, ["USt"] = Label.Tax, ["UStID"] = Label.Tax, ["UStIdNr"] = Label.Tax, ["IdNr"] = Label.Tax, ["TVA"] = Label.Tax, ["IVA"] = Label.Tax, ["BTW"] = Label.Tax, ["DIČ"] = Label.Tax, ["DIC"] = Label.Tax,
        ["NIP"] = Label.Nip, ["REGON"] = Label.Regon, ["PESEL"] = Label.Pesel, ["KRS"] = Label.Krs, ["KW"] = Label.LandRegister, ["LEI"] = Label.Lei, ["ISIN"] = Label.Isin,
        ["tel"] = Label.Other, ["telefon"] = Label.Other, ["phone"] = Label.Other, ["fax"] = Label.Other, ["faks"] = Label.Other, ["mobile"] = Label.Other, ["kom"] = Label.Other, ["BDO"] = Label.Other, ["EORI"] = Label.Other,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Label>.AlternateLookup<ReadOnlySpan<char>> Known = Labels.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Until which character each word still names what follows.</summary>
    private readonly int[] _until = [.. Enumerable.Repeat(Never, (int)Label.Other)];
    private readonly char[] _compact = new char[Most];
    private readonly int[] _ends = new int[Most];
    /// <summary>The characters after which a space or a hyphen stood, one bit each.</summary>
    private long _gaps, _hyphens;
    private int _count;

    /// <summary>Takes the words of a neighbouring cell or of the line before. They count until the next text is read.</summary>
    public void Heading(ReadOnlySpan<char> text)
    {
        if (text.Length > 200) text = text[^200..];
        // What stands before a number belongs to that one.
        text = text[(text.LastIndexOfAnyInRange('0', '9') + 1)..];
        for (var at = 0; at < text.Length;)
        {
            if (!char.IsLetter(text[at])) { at++; continue; }
            var end = at;
            while (end < text.Length && char.IsLetter(text[end])) end++;
            if (end - at <= LongestLabel && Known.TryGetValue(text[at..end], out var label)) Name(label, Near);
            at = end;
        }
    }

    private void Name(Label label, int until)
    {
        if (label == Label.Other) Array.Fill(_until, Never); else _until[(int)label] = until;
    }

    /// <summary>Reads a text. What <see cref="Heading"/> was given since the last one counts for its beginning.</summary>
    public void Read(ReadOnlySpan<char> text, List<PrintedIdentifier> to)
    {
        for (var at = 0; at < text.Length;)
        {
            if (!char.IsLetterOrDigit(text[at])) { at++; continue; }
            var end = at;
            while (end < text.Length && char.IsLetterOrDigit(text[end])) end++;
            if (end - at <= LongestLabel && Known.TryGetValue(text[at..end], out var label))
            {
                Name(label, end + Near);
                at = end;
                continue;
            }
            if (end - at <= Most && (char.IsAsciiDigit(text[at]) || char.IsAsciiLetterUpper(text[at])) && Find(text, at, end) is { } found)
            {
                to.Add(found);
                // "NIP/REGON: 123-456-32-18 / 012345678": the words still hold for the next one.
                for (var i = 0; i < _until.Length; i++) _until[i] = _until[i] >= at && i != (int)LabelOf(found.Kind) ? _until[i] + found.End - at : Never;
                at = found.End;
                continue;
            }
            at = end;
        }
        Array.Fill(_until, Never);
    }

    private static Label LabelOf(IdentifierKind kind) => kind switch
    {
        IdentifierKind.Nip => Label.Nip, IdentifierKind.Regon => Label.Regon, IdentifierKind.Pesel => Label.Pesel, IdentifierKind.Krs => Label.Krs, IdentifierKind.Lei => Label.Lei, IdentifierKind.Isin => Label.Isin, IdentifierKind.Iban => Label.Account,
        IdentifierKind.LandRegister => Label.LandRegister, IdentifierKind.VatNumber => Label.Tax, _ => Label.Other,
    };

    private PrintedIdentifier? Find(ReadOnlySpan<char> text, int at, int end)
    {
        if (end - at == 1 && char.IsAsciiDigit(text[at]) && !Array.Exists(_until, u => u >= at)) return null; // none begins with one digit alone
        bool Named(Label label) => label != Label.Other && _until[(int)label] >= at;
        if (Ksef(text, at) is { } invoice) return invoice;
        if (LandRegister(text, at, end, Named(Label.LandRegister)) is { } register) return register;

        Gather(text, at);
        var whole = end - at;
        var compact = _compact.AsSpan(0, _count);
        if (char.IsAsciiLetterUpper(text[at]))
        {
            if (_count < 4 || !char.IsAsciiLetterUpper(compact[1])) return whole == 20 ? Lei(at, whole, Named(Label.Lei)) : null;
            var length = CheckDigits.LengthOfIban(compact[0], compact[1]);
            if (length > 0 && _count >= length && IsEnd(text, length) && !compact[2..4].ContainsAnyExceptInRange('0', '9'))
            {
                var isValid = CheckDigits.Iban(compact[..length]);
                if (isValid || Named(Label.Account) || IsInFours(length)) return Made(at, length, IdentifierKind.Iban, isValid, Named(Label.Account));
            }
            if (whole == 20 && Lei(at, whole, Named(Label.Lei)) is { } entity) return entity;
            if (whole == 12 && _count >= 12 && char.IsAsciiDigit(compact[11]) && (Named(Label.Isin) || compact[2..12].ContainsAnyInRange('0', '9')))
            {
                var isValid = CheckDigits.Isin(compact[..12]);
                if (Named(Label.Isin) || isValid && !Named(Label.Tax) && CheckDigits.IsCountry(compact[..2]) && Digits(compact[..12]) >= 5) return Made(at, 12, IdentifierKind.Isin, isValid, Named(Label.Isin));
            }
            return Vat(text, at, whole, Named(Label.Tax) || Named(Label.Nip));
        }
        if (whole == 20 && Lei(at, whole, Named(Label.Lei)) is { } other) return other;
        var digits = 0;
        while (digits < _count && char.IsAsciiDigit(compact[digits])) digits++;

        // 26 digits are an account in Poland: 2 and six times 4.
        if (digits >= 26 && IsEnd(text, 26) && (Named(Label.Account) || (_gaps & 0x1FFFFFF) is 0 or 0b0001000100010001000100010))
        {
            Span<char> full = ['P', 'L', .. compact[..26]];
            var isValid = CheckDigits.Iban(full);
            if (isValid || Named(Label.Account)) return new(at, _ends[25], IdentifierKind.Iban, full.ToString(), isValid, Named(Label.Account));
        }
        if (digits >= 11 && whole == 11 && IsEnd(text, 11))
        {
            var isValid = CheckDigits.Pesel(compact[..11]);
            if (isValid || Named(Label.Pesel)) return Made(at, 11, IdentifierKind.Pesel, isValid, Named(Label.Pesel));
        }
        if (digits >= 10 && IsEnd(text, 10))
        {
            bool isNip = Named(Label.Nip), isKrs = Named(Label.Krs);
            if (isNip && isKrs) (isNip, isKrs) = compact.StartsWith("000", StringComparison.Ordinal) || _until[(int)Label.Krs] > _until[(int)Label.Nip] && !CheckDigits.Nip(compact[..10]) ? (false, true) : (true, false);
            if (isKrs && whole == 10) return Made(at, 10, IdentifierKind.Krs, null, true);
            // 123-456-32-18 and 123-45-63-218. In other groups it may be an amount.
            var hasForm = (_gaps & 0x1FF) is 0b010100100 or 0b001010100;
            if (isNip || hasForm && (_gaps & 0x1FF) == (_hyphens & 0x1FF))
            {
                var isValid = CheckDigits.Nip(compact[..10]);
                if (isValid || isNip && (hasForm || whole == 10)) return Made(at, 10, IdentifierKind.Nip, isValid, isNip);
            }
        }
        if (Named(Label.Regon))
        {
            if (digits >= 14 && IsEnd(text, 14)) return Made(at, 14, IdentifierKind.Regon, CheckDigits.Regon(compact[..14]), true);
            if (digits >= 9 && IsEnd(text, 9)) return Made(at, 9, IdentifierKind.Regon, CheckDigits.Regon(compact[..9]), true);
        }
        return null;
    }

    private static int Digits(ReadOnlySpan<char> text)
    {
        var count = 0;
        foreach (var c in text) if (char.IsAsciiDigit(c)) count++;
        return count;
    }

    private PrintedIdentifier Made(int at, int length, IdentifierKind kind, bool? isValid, bool isNamed) => new(at, _ends[length - 1], kind, new(_compact.AsSpan(0, length)), isValid, isNamed);

    /// <summary>Letters and digits from here on, with no more than one space, hyphen or dot between two of them.</summary>
    private void Gather(ReadOnlySpan<char> text, int at)
    {
        (_count, _gaps, _hyphens) = (0, 0, 0);
        while (at < text.Length && _count < Most)
        {
            if (char.IsAsciiDigit(text[at]) || char.IsAsciiLetterUpper(text[at]))
            {
                (_compact[_count], _ends[_count]) = (text[at], at + 1);
                _count++;
                at++;
                continue;
            }
            if (!(text[at] is '-' or '.' or '\u2011' or '\u2010' or '\u2013' || char.IsWhiteSpace(text[at])) || at + 1 == text.Length || !(char.IsAsciiDigit(text[at + 1]) || char.IsAsciiLetterUpper(text[at + 1]))) return;
            _gaps |= 1L << (_count - 1);
            if (text[at] is not '.' && !char.IsWhiteSpace(text[at])) _hyphens |= 1L << (_count - 1);
            at++;
        }
    }

    /// <summary>Whether a word ends after so many characters.</summary>
    private bool IsEnd(ReadOnlySpan<char> text, int length) => _ends[length - 1] is var end && (end == text.Length || !char.IsLetterOrDigit(text[end]));

    /// <summary>PL61 1090 1014 0000 0712 1981 2874</summary>
    private bool IsInFours(int length)
    {
        for (var i = 1; i < length; i++) if ((_gaps >> (i - 1) & 1) != (i % 4 == 0 ? 1 : 0)) return false;
        return true;
    }

    private PrintedIdentifier? Lei(int at, int whole, bool isNamed)
    {
        var text = _compact.AsSpan(0, Math.Min(_count, 20));
        if (text.Length < 20 || (_gaps & 0x7FFFF) != 0 || !char.IsAsciiDigit(text[18]) || !char.IsAsciiDigit(text[19])) return null;
        var isValid = CheckDigits.Mod97(text) == 1;
        return isNamed || isValid && Digits(text) is >= 6 and < 20 ? Made(at, whole, IdentifierKind.Lei, isValid, isNamed) : null;
    }

    private PrintedIdentifier? Vat(ReadOnlySpan<char> text, int at, int whole, bool isNamed)
    {
        // Without a word that says so only one without spaces is taken, since "DE 123456789" may be anything.
        if (whole is >= 8 and <= 14 && Of(whole) is { } together) return together;
        if (!isNamed) return null;
        for (var length = 14; length >= 8; length--) if (length != whole && length <= _count && IsEnd(text, length) && Of(length) is { } apart) return apart;
        return null;

        PrintedIdentifier? Of(int length)
        {
            if (length > _count) return null;
            var compact = _compact.AsSpan(0, length);
            if (compact is ['P', 'L', ..])
            {
                if (length != 12 || compact[2..].ContainsAnyExceptInRange('0', '9')) return null;
                var isNip = CheckDigits.Nip(compact[2..]);
                return isNip || isNamed ? new(at, _ends[11], IdentifierKind.Nip, compact[2..].ToString(), isNip, isNamed) : null;
            }
            return CheckDigits.IsVat(compact, out var isValid) && (isNamed || isValid == true) ? Made(at, length, IdentifierKind.VatNumber, isValid, isNamed) : null;
        }
    }

    /// <summary>WA4M/00012345/6, also with fewer noughts and with spaces at the slashes.</summary>
    private static PrintedIdentifier? LandRegister(ReadOnlySpan<char> text, int at, int end, bool isNamed)
    {
        if (end - at != 4 || !char.IsAsciiLetterUpper(text[at]) || !char.IsAsciiLetterUpper(text[at + 1]) || !char.IsAsciiDigit(text[at + 2]) || !char.IsAsciiLetterUpper(text[at + 3])) return null;
        if (!Slash(text, ref end)) return null;
        var digits = end;
        while (end < text.Length && end - digits <= 8 && char.IsAsciiDigit(text[end])) end++;
        var count = end - digits;
        if (count is 0 or > 8 || !Slash(text, ref end) || !char.IsAsciiDigit(text[end]) || end + 1 < text.Length && char.IsLetterOrDigit(text[end + 1])) return null;
        Span<char> compact = ['0', '0', '0', '0', '0', '0', '0', '0', '0', '0', '0', '0', text[end]];
        text.Slice(at, 4).CopyTo(compact);
        text.Slice(digits, count).CopyTo(compact[(12 - count)..]);
        var isValid = CheckDigits.LandRegister(compact);
        if (!isValid && !isNamed && count < 8) return null;
        return new(at, end + 1, IdentifierKind.LandRegister, $"{compact[..4]}/{compact[4..12]}/{compact[12]}", isValid, isNamed);

        static bool Slash(ReadOnlySpan<char> text, ref int at)
        {
            if (at < text.Length && text[at] == ' ') at++;
            if (at >= text.Length || text[at] != '/') return false;
            at++;
            if (at < text.Length && text[at] == ' ') at++;
            return at < text.Length;
        }
    }

    /// <summary>5265877635-20250826-0100001AF629-AF</summary>
    private static PrintedIdentifier? Ksef(ReadOnlySpan<char> text, int at)
    {
        const int length = 35;
        if (text.Length - at < length || text[at + 10] != '-' || text[at + 19] != '-' || text[at + 32] != '-' || at + length < text.Length && char.IsLetterOrDigit(text[at + length])) return null;
        var number = text.Slice(at, length);
        for (var i = 0; i < length; i++) if (i is not (10 or 19 or 32) && !(i < 19 ? char.IsAsciiDigit(number[i]) : char.IsAsciiHexDigitUpper(number[i]))) return null;
        return new(at, at + length, IdentifierKind.KsefInvoice, number.ToString(), CheckDigits.Ksef(number), true);
    }
}
