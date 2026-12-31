using Skan.Reading;

namespace Skan.Office;

internal enum RtfToken : byte
{
    End,
    /// <summary>{ and }.</summary>
    Open, Close,
    /// <summary>Bytes of text, in <see cref="RtfTokens.Bytes"/>.</summary>
    Text,
    /// <summary>One byte of text written as \'hh, also in <see cref="RtfTokens.Bytes"/>.</summary>
    Byte,
    /// <summary>A control word: <see cref="RtfTokens.Name"/> and perhaps a <see cref="RtfTokens.Number"/>.</summary>
    Word,
    /// <summary>A backslash with one character that is no letter, in <see cref="RtfTokens.Sign"/>.</summary>
    Sign,
}

/// <summary>Takes RTF (1.9.1) apart into brackets, control words and text. Every token is at least one byte long, so the tokens end when the file does.</summary>
internal sealed class RtfTokens(ReadOnlyMemory<byte> rtf, ReadContext context)
{
    private const int LongestName = 32;

    private readonly char[] _name = new char[LongestName];
    private readonly byte[] _byte = new byte[1];
    private int _length, _from, _to, _at;
    private RtfToken _kind;

    public ReadOnlySpan<char> Name => _name.AsSpan(0, _length);
    public int? Number { get; private set; }
    public char Sign { get; private set; }

    /// <summary>The text, or after \bin the bytes that follow it.</summary>
    public ReadOnlySpan<byte> Bytes => _kind == RtfToken.Byte ? _byte : rtf.Span[_from.._to];

    /// <summary>What has not been read yet.</summary>
    public ReadOnlySpan<byte> Rest => rtf.Span[_at..];

    public RtfToken Next()
    {
        context.Work();
        return _kind = Read(rtf.Span);
    }

    private RtfToken Read(ReadOnlySpan<byte> d)
    {
        while (_at < d.Length && d[_at] is (byte)'\r' or (byte)'\n' or 0) _at++; // line ends mean nothing: writers break lines anywhere
        if (_at >= d.Length) return RtfToken.End;
        switch (d[_at])
        {
            case (byte)'{': _at++; return RtfToken.Open;
            case (byte)'}': _at++; return RtfToken.Close;
            case (byte)'\\' when _at + 1 < d.Length: return Control(d);
        }
        _from = _at++;
        var length = d[_at..].IndexOfAny("{}\\\r\n\0"u8);
        _at = length < 0 ? d.Length : _at + length;
        _to = _at;
        context.Work((_to - _from) / 64);
        return RtfToken.Text;
    }

    private RtfToken Control(ReadOnlySpan<byte> d)
    {
        var at = _at + 1;
        if (!char.IsAsciiLetter((char)d[at]))
        {
            Sign = (char)d[at++];
            if (Sign == '\'' && at + 1 < d.Length && Digit(d[at]) is >= 0 and var high && Digit(d[at + 1]) is >= 0 and var low)
            {
                _byte[0] = (byte)(high << 4 | low);
                _at = at + 2;
                return RtfToken.Byte;
            }
            if (Sign == '\r' && at < d.Length && d[at] == '\n') at++;
            _at = at;
            return RtfToken.Sign;
        }
        _length = 0;
        for (; at < d.Length && char.IsAsciiLetter((char)d[at]); at++) if (_length < LongestName) _name[_length++] = (char)d[at];
        Number = null;
        var sign = at < d.Length && d[at] == '-';
        if (at + (sign ? 1 : 0) < d.Length && char.IsAsciiDigit((char)d[at + (sign ? 1 : 0)]))
        {
            if (sign) at++;
            var value = 0;
            for (; at < d.Length && char.IsAsciiDigit((char)d[at]); at++) value = value > 100_000_000 ? value : value * 10 + d[at] - '0';
            Number = sign ? -value : value;
        }
        if (at < d.Length && d[at] == ' ') at++;
        _from = _to = at;
        if (Number is > 0 and var count && Name is "bin")
        {
            if (count > d.Length - at)
            {
                context.Warn(WarningKind.Damaged, "The bytes of a picture or an object go over the end of the file.");
                count = d.Length - at;
            }
            at = _to = at + count;
        }
        _at = at;
        return RtfToken.Word;
    }

    /// <summary>Goes over the rest of the group, so that the next token is the bracket that closes it.</summary>
    public void Skip()
    {
        var d = rtf.Span;
        var from = _at;
        var depth = 0;
        while (true)
        {
            var next = d[_at..].IndexOfAny("{}\\"u8);
            if (next < 0) { _at = d.Length; break; }
            _at += next;
            context.Work();
            if (d[_at] == '{') { depth++; _at++; }
            else if (d[_at] == '}') { if (depth-- == 0) break; _at++; }
            else if (d[_at..].StartsWith("\\bin"u8)) Read(d); // bytes that may look like brackets
            else _at = Math.Min(d.Length, _at + 2);
        }
        context.Work((_at - from) / 64);
    }

    /// <summary>
    /// Text that stands there twice, for old programs and with all its letters (\upr): goes over the first, when there is a second.
    /// </summary>
    public void SkipOld()
    {
        var d = rtf.Span;
        var start = _at;
        while (_at < d.Length && d[_at] is (byte)' ' or (byte)'\r' or (byte)'\n') _at++;
        if (_at < d.Length && d[_at] == '{')
        {
            _at++;
            Skip();
            if (_at < d.Length && d[(_at + 1)..].TrimStart(" \r\n"u8).StartsWith("{\\*\\ud"u8)) { _at++; return; }
        }
        _at = start;
    }

    public static int Digit(byte b) => b switch { >= (byte)'0' and <= (byte)'9' => b - '0', >= (byte)'a' and <= (byte)'f' => b - 'a' + 10, >= (byte)'A' and <= (byte)'F' => b - 'A' + 10, _ => -1 };
}
