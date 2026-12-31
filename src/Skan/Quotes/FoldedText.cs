using System.Globalization;
using System.Text;

namespace Skan.Quotes;

/// <summary>What stood before a character of a <see cref="FoldedText"/> and is not in its key.</summary>
[Flags]
internal enum Before : byte
{
    None = 0,
    /// <summary>A dash between two letters, as in "well-known".</summary>
    Dash = 1,
    /// <summary>A hyphen with a space or the end of a line after it: either a divided word or a part of a compound. Agrees with a dash and with none.</summary>
    Break = 2,
    /// <summary>A minus: a dash that touches this digit and nothing before it.</summary>
    Minus = 4,
    /// <summary>A space between groups of digits that is not to be broken, so the number goes on.</summary>
    Group = 8,
    /// <summary>The character itself is raised.</summary>
    Raised = 16,
}

/// <summary>
/// A text reduced to what a quotation must agree in. Two texts that say the same get the same key: spaces are kept only where they part words, a dash between letters becomes
/// a mark beside the key, quotation marks and dashes have one shape. Every character of the key knows where it came from.
/// </summary>
internal sealed class FoldedText(string key, Before[] before, int[] origins)
{
    public string Key => key;
    public Before[] Before => before;
    public int[] Origins => origins;

    public static FoldedText Of(string text)
    {
        var folder = new Folder(text.Length);
        folder.Add(text, 0);
        return folder.Done();
    }

    /// <summary>Whether it is a part of a word or a number. Scripts written without spaces have no words that could be told, so their letters are not.</summary>
    public static bool InWord(char c) => char.IsLetterOrDigit(c) && !WithoutSpaces(c);

    public static bool WithoutSpaces(char c) =>
        c >= '\u0E00' && c is <= '\u0EFF' or >= '\u1000' and <= '\u109F' or >= '\u1780' and <= '\u17FF' or >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';
}

/// <summary>Makes a <see cref="FoldedText"/> out of pieces.</summary>
internal sealed class Folder(int capacity)
{
    private readonly StringBuilder _key = new(capacity);
    private readonly List<Before> _before = new(capacity);
    private readonly List<int> _origins = new(capacity);
    private bool _space, _breakable, _dash, _spaceBeforeDash, _hyphen, _soft;
    private int _spaceAt, _dashAt;
    private char _last, _lastButOne;

    /// <summary>The next piece of the text; its first character comes from <paramref name="origin"/>.</summary>
    public void Add(string text, int origin)
    {
        Span<char> folded = stackalloc char[64];
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c > ' ' && c < '\x7F' && c != '`' && next < '\u0300')
            {
                Take(c, origin + i, Skan.Quotes.Before.None);
                i++;
                continue;
            }
            var used = Fold(text.AsSpan(i), folded, out var length);
            var raised = c is '²' or '³' or '¹' or >= '⁰' and <= '⁹' ? Skan.Quotes.Before.Raised : Skan.Quotes.Before.None;
            for (var k = 0; k < length; k++) Take(folded[k], origin + i, raised);
            i += used;
        }
    }

    /// <summary>The end of a block or a cell: parts words as a space does.</summary>
    public void Gap(int origin) => Take('\n', origin, Skan.Quotes.Before.None);

    public FoldedText Done()
    {
        if (_dash) Put('-', _dashAt, Skan.Quotes.Before.None);
        _dash = false;
        return new(_key.ToString(), [.. _before], [.. _origins]);
    }

    private void Take(char c, int origin, Before mark)
    {
        if (c == '\u00AD') { _soft = true; return; }
        if (char.IsWhiteSpace(c))
        {
            if (!_space) (_space, _breakable, _spaceAt) = (true, false, origin);
            if (c is not ('\u00A0' or '\u202F' or '\u2009' or '\u2007')) _breakable = true;
            return;
        }
        if (IsDash(c))
        {
            if (!_dash) (_dash, _spaceBeforeDash, _hyphen, _dashAt) = (true, _space, c is '-' or '\u2010' or '\u2011', origin);
            _space = false;
            return;
        }
        if (_dash)
        {
            if (char.IsLetter(_last) && char.IsLetter(c)) mark |= _hyphen && _space && !_spaceBeforeDash ? Skan.Quotes.Before.Break : Skan.Quotes.Before.Dash;
            else
            {
                if (char.IsAsciiDigit(c) && !_space && (_spaceBeforeDash || _last is '\0' or '(' or '[' or '{' or '=' or ':' or ',' or ';' or '<' or '>' or '/' or '*')) mark |= Skan.Quotes.Before.Minus;
                Put('-', _dashAt, Skan.Quotes.Before.None);
            }
        }
        else if (_space && !_soft && !FoldedText.WithoutSpaces(_last) && !FoldedText.WithoutSpaces(c))
        {
            // Next to a punctuation mark a space means nothing, but "1, 2" is not "1,2".
            if (FoldedText.InWord(_last) && FoldedText.InWord(c) || _last is ',' or '.' && char.IsAsciiDigit(_lastButOne) && char.IsAsciiDigit(c))
            {
                if (!_breakable && char.IsAsciiDigit(_last) && char.IsAsciiDigit(c)) mark |= Skan.Quotes.Before.Group;
                Put(' ', _spaceAt, Skan.Quotes.Before.None);
            }
        }
        _space = _dash = _soft = false;
        Put(c, origin, mark);
    }

    private void Put(char c, int origin, Before mark)
    {
        _key.Append(c);
        _before.Add(mark);
        _origins.Add(origin);
        (_lastButOne, _last) = (_last, c);
    }

    // After folding only one dash is left; the hyphens are let through as they are, so that a divided word can be told from a sentence cut by a dash.
    private static bool IsDash(char c) => c is '-' or '\u2010' or '\u2011' or '\u2013';

    /// <summary>Folds the character at the start, together with the accents that follow it. Gives how much of the text was used.</summary>
    private static int Fold(ReadOnlySpan<char> text, Span<char> to, out int length)
    {
        var c = text[0];
        length = 1;
        var used = 1;
        if (char.IsHighSurrogate(c) && text.Length > 1 && char.IsLowSurrogate(text[1])) used = 2;
        // The bound keeps a million accents over one letter from being sorted by the system in one go.
        while (used < text.Length && used < 16 && text[used] >= '\u0300' && char.GetUnicodeCategory(text[used]) == UnicodeCategory.NonSpacingMark && !IsNothing(text[used])) used++;
        if (used == 1 && Simple(c) is var simple and not '\0')
        {
            if (simple == '\uFFFF') length = 0; else to[0] = simple;
            return 1;
        }
        var part = text[..used];
        if (CanBeNormalized(part) && part.TryNormalize(to, out var written, NormalizationForm.FormKC))
        {
            length = 0;
            for (var i = 0; i < written; i++)
                if (Simple(to[i]) is var plain and not '\uFFFF') to[length++] = plain == '\0' ? to[i] : plain;
            return used;
        }
        part.CopyTo(to);
        length = used;
        return used;
    }

    private static bool IsNothing(char c) => c is >= '\u200B' and <= '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2060' and <= '\u206F' or '\uFEFF' or >= '\uFE00' and <= '\uFE0F' or '\u034F';

    /// <summary>The character that stands for this one; U+FFFF when nothing does, and 0 when only the system knows.</summary>
    private static char Simple(char c)
    {
        if (c < '\x7F') return c == '`' ? '\'' : c < ' ' && !char.IsWhiteSpace(c) ? '\uFFFF' : c;
        if (IsNothing(c)) return '\uFFFF';
        if (char.IsWhiteSpace(c) || c == '\u00AD') return c;
        switch (c)
        {
            case '\u201C' or '\u201D' or '\u201E' or '\u201F' or '\u00AB' or '\u00BB' or '\u2033' or '\u301D' or '\u301E' or '\u301F' or '\uFF02': return '"';
            case '\u2018' or '\u2019' or '\u201A' or '\u201B' or '\u2039' or '\u203A' or '\u2032' or '\u00B4' or '\u02BC' or '\uFF07': return '\'';
            case '\u2010' or '\u2011': return c;
            case '\u2012' or '\u2013' or '\u2014' or '\u2015' or '\u2212' or '\uFE58' or '\uFE63' or '\uFF0D': return '\u2013';
            case '\u2044' or '\u2215': return '/';
            case '\u2022' or '\u00B7' or '\u2219' or '\u22C5': return '\u00B7';
            // A fraction stays one character: "1½" taken apart would read 11/2.
            case >= '\u00BC' and <= '\u00BE' or >= '\u2150' and <= '\u215F' or '\u2189': return c;
        }
        // Letters that are their own simplest form, so that the system is asked only about the rare ones.
        var own = c is >= '\u00C0' and <= '\u0131' or >= '\u0134' and <= '\u013E' or >= '\u0141' and <= '\u0148' or >= '\u014A' and <= '\u017E' or >= '\u0386' and <= '\u03CE'
            or >= '\u0400' and <= '\u052F' or >= '\u05D0' and <= '\u05EA' or >= '\u0621' and <= '\u064A' or >= '\u3041' and <= '\u3096' or >= '\u30A1' and <= '\u30FA'
            or >= '\u4E00' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7A3';
        return own && c is not ('\u0387' or '\u00A8') ? c : '\0';
    }

    /// <summary>The system throws on half of a surrogate pair and on code points that are no characters.</summary>
    private static bool CanBeNormalized(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (Rune.DecodeFromUtf16(text[i..], out var rune, out var used) != System.Buffers.OperationStatus.Done) return false;
            if ((rune.Value & 0xFFFE) == 0xFFFE || rune.Value is >= 0xFDD0 and <= 0xFDEF) return false;
            i += used - 1;
        }
        return true;
    }
}
