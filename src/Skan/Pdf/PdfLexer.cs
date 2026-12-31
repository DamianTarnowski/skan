using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Reads objects one after another. Damage never stops it: what makes no sense is skipped, and every call moves forward or says the end was reached.</summary>
/// <param name="data">The bytes.</param>
/// <param name="position">Where to begin.</param>
/// <param name="end">Where to stop.</param>
/// <param name="isFile">Whether these are the objects of the file, which are kept and may refer to each other, and not what a page draws or a map says.</param>
/// <param name="context">What is left to spend.</param>
internal sealed class PdfLexer(byte[] data, int position, int end, bool isFile, ReadContext context)
{
    public static readonly object End = new();
    private static readonly object CloseArray = new(), CloseDict = new(), True = true, False = false;
    private static readonly object[] Small = [.. Enumerable.Range(0, 1024).Select(n => (object)(double)n)];
    private const int MaxDepth = 100, MaxName = 512;

    private readonly int _end = Math.Min(end, data.Length);

    public int Position { get; set; } = position;

    public static bool IsSpace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    /// <summary>Whether a byte may stand inside a name, a number or a word.</summary>
    public static bool IsRegular(byte b) => b > 32 && b is not ((byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%');

    public static int Hex(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1,
    };

    public static object Number(double value) => value is >= 0 and < 1024 && value == (int)value ? Small[(int)value] : value;

    /// <summary>The next object, <see cref="End"/>, or a <see cref="Keyword"/>.</summary>
    public object? Next()
    {
        while (true)
        {
            var next = Token(0);
            if (next != CloseArray && next != CloseDict) return next; // nothing was open
        }
    }

    private void Skip()
    {
        var from = Position;
        while (Position < _end)
        {
            var b = data[Position];
            if (IsSpace(b)) Position++;
            else if (b == '%') while (Position < _end && data[Position] is not (10 or 13)) Position++;
            else break;
        }
        context.Work(1 + (Position - from) / 64);
    }

    private object? Token(int depth)
    {
        Skip();
        if (Position >= _end) return End;
        if (isFile) context.Held(40);
        var b = data[Position];
        switch (b)
        {
            case (byte)'/':
                return new Name(ReadName());
            case (byte)'(':
                return ReadString();
            case (byte)'<' when Position + 1 < _end && data[Position + 1] == '<':
                Position += 2;
                if (depth >= MaxDepth) throw TooDeep();
                return ReadDict(depth + 1);
            case (byte)'<':
                return ReadHex();
            case (byte)'>':
                var closes = Position + 1 < _end && data[Position + 1] == '>';
                Position += closes ? 2 : 1;
                return closes ? CloseDict : new Keyword(">");
            case (byte)'[':
                Position++;
                if (depth >= MaxDepth) throw TooDeep();
                return ReadArray(depth + 1);
            case (byte)']':
                Position++;
                return CloseArray;
            case (byte)'{' or (byte)'}' or (byte)')':
                Position++;
                return new Keyword(((char)b).ToString());
            case >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'-' or (byte)'.':
                return ReadNumber();
        }
        var start = Position++;
        while (Position < _end && IsRegular(data[Position])) Position++;
        var word = data.AsSpan(start, Position - start);
        if (word.SequenceEqual("true"u8)) return True;
        if (word.SequenceEqual("false"u8)) return False;
        if (word.SequenceEqual("null"u8)) return null;
        return new Keyword(word.Length > 32 ? "?" : Encoding.Latin1.GetString(word));
    }

    private static ReadStopped TooDeep() => ReadStopped.Damaged("Objects lie in each other too deep.");

    private object ReadNumber()
    {
        var start = Position;
        var at = start;
        var value = ParseNumber(data, ref at, _end);
        Position = at;
        if (!isFile || value is < 0 or > int.MaxValue || value != (int)value || !char.IsAsciiDigit((char)data[at - 1])) return Number(value);
        // "12 0 R" is a reference.
        int p = at, generation = 0, digits = 0;
        while (p < _end && IsSpace(data[p]) && p - at < 32) p++;
        if (p == at) return Number(value);
        for (; p < _end && data[p] is >= (byte)'0' and <= (byte)'9' && digits < 6; p++, digits++) generation = generation * 10 + data[p] - '0';
        if (digits == 0 || p >= _end || !IsSpace(data[p])) return Number(value);
        for (var spaces = 0; p < _end && IsSpace(data[p]) && spaces < 32; p++) spaces++;
        if (p >= _end || data[p] != 'R' || p + 1 < _end && IsRegular(data[p + 1])) return Number(value);
        Position = p + 1;
        return new Ref((int)value, generation);
    }

    /// <summary>Reads a number the way viewers do: "--5", "5-3" and "1.2.3" come from broken programs, and something is made of them.</summary>
    public static double ParseNumber(byte[] data, ref int at, int end)
    {
        var start = at;
        var negative = false;
        while (at < end && data[at] is (byte)'+' or (byte)'-') negative |= data[at++] == '-';
        long whole = 0;
        double value = 0, scale = 1;
        var digits = 0;
        bool point = false, big = false;
        for (; at < end; at++)
        {
            var b = data[at];
            if (b is >= (byte)'0' and <= (byte)'9')
            {
                if (digits < 17) { whole = whole * 10 + b - '0'; if (point) scale *= 10; if (whole > 0) digits++; }
                else if (!point) { if (!big) (value, big) = (whole, true); value *= 10; }
            }
            else if (b == '.' && !point) point = true;
            else if (b is (byte)'.' or (byte)'-') { while (at < end && IsRegular(data[at])) at++; break; }
            else break;
        }
        if (at == start) at++;
        if (!big) value = point ? whole / scale : whole;
        if (value > 1e15) value = 1e15; // no place on a page is that far
        return negative ? -value : value;
    }

    private string ReadName()
    {
        var start = ++Position;
        var escaped = false;
        for (; Position < _end && IsRegular(data[Position]); Position++) escaped |= data[Position] == '#';
        context.Work((Position - start) / 64);
        var raw = data.AsSpan(start, Math.Min(Position - start, MaxName));
        if (isFile) context.Held(2 * raw.Length);
        return escaped ? Unescape(raw) : Encoding.Latin1.GetString(raw);
    }

    /// <summary>Turns #20 in a name into the character it stands for.</summary>
    public static string Unescape(ReadOnlySpan<byte> raw)
    {
        var text = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '#' && i + 2 < raw.Length && Hex(raw[i + 1]) is >= 0 and var high && Hex(raw[i + 2]) is >= 0 and var low)
            {
                text.Append((char)(high * 16 + low));
                i += 2;
            }
            else text.Append((char)raw[i]);
        }
        return text.ToString();
    }

    private byte[] ReadHex()
    {
        var bytes = new List<byte>();
        var from = Position;
        Position = ReadHex(data, Position, _end, bytes);
        return Kept(bytes, from);
    }

    private byte[] ReadString()
    {
        var bytes = new List<byte>();
        var from = Position;
        Position = ReadString(data, Position, _end, bytes);
        return Kept(bytes, from);
    }

    private byte[] Kept(List<byte> bytes, int from)
    {
        context.Work((Position - from) / 16); // what was gone over, which may be more than what came out
        if (isFile) context.Held(bytes.Count);
        return [.. bytes];
    }

    /// <summary>Reads &lt;48656C6C6F&gt; from <paramref name="at"/> and gives the place after it.</summary>
    public static int ReadHex(byte[] data, int at, int end, List<byte> to)
    {
        var high = -1;
        for (at++; at < end && data[at] != '>'; at++)
        {
            var digit = Hex(data[at]);
            if (digit < 0) continue;
            if (high < 0) high = digit;
            else
            {
                to.Add((byte)(high * 16 + digit));
                high = -1;
            }
        }
        if (high >= 0) to.Add((byte)(high * 16));
        return Math.Min(at + 1, end);
    }

    /// <summary>Reads (Hello) from <paramref name="at"/> and gives the place after it.</summary>
    public static int ReadString(byte[] data, int at, int end, List<byte> to)
    {
        at++;
        for (var open = 1; at < end;)
        {
            var b = data[at++];
            if (b == '(') open++;
            else if (b == ')')
            {
                if (--open == 0) break;
            }
            else if (b == '\r')
            {
                if (at < end && data[at] == '\n') at++;
                b = (byte)'\n';
            }
            else if (b == '\\' && at < end)
            {
                b = data[at++];
                switch (b)
                {
                    case (byte)'n': b = 10; break;
                    case (byte)'r': b = 13; break;
                    case (byte)'t': b = 9; break;
                    case (byte)'b': b = 8; break;
                    case (byte)'f': b = 12; break;
                    case 13:
                        if (at < end && data[at] == 10) at++;
                        continue;
                    case 10:
                        continue;
                    case >= (byte)'0' and <= (byte)'7':
                        var code = b - '0';
                        for (var i = 0; i < 2 && at < end && data[at] is >= (byte)'0' and <= (byte)'7'; i++) code = code * 8 + data[at++] - '0';
                        b = (byte)code;
                        break;
                }
            }
            to.Add(b);
        }
        return at;
    }

    private List<object?> ReadArray(int depth)
    {
        var list = new List<object?>();
        while (true)
        {
            var before = Position;
            var item = Token(depth);
            if (item == End || item == CloseArray) return list;
            if (item is Keyword { Value: "endobj" or "endstream" }) { Position = before; return list; }
            if (item is Keyword || item == CloseDict) continue;
            if (isFile) context.Held(16); // the list is copied as it grows
            list.Add(item);
        }
    }

    private Dict ReadDict(int depth)
    {
        var dict = new Dict();
        while (true)
        {
            var before = Position;
            var key = Token(depth);
            if (key == End || key == CloseDict) return dict;
            if (key is Keyword { Value: "endobj" or "stream" or "endstream" }) { Position = before; return dict; }
            if (key is not Name name) continue;
            var value = Token(depth);
            if (value == End || value == CloseDict) return dict;
            if (value is Keyword || value == CloseArray) continue;
            if (isFile) context.Held(40);
            dict[name.Value] = value;
        }
    }
}
