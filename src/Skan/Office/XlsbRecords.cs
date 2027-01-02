using System.Buffers.Binary;
using System.Text;

namespace Skan.Office;

/// <summary>
/// The records of a part of a binary workbook ([MS-XLSB], 2.1.4), one after another: a number for the kind and a length, both written in groups of seven bits. Every length may be a lie, so reading
/// past the end gives zero and sets <see cref="Ended"/>.
/// </summary>
internal sealed class XlsbRecords(byte[] data, Reading.ReadContext context)
{
    private int _next, _at, _end;

    /// <summary>What kind of record this is.</summary>
    public int Type { get; private set; }

    /// <summary>Whether something was asked for that the record does not have.</summary>
    public bool Ended { get; private set; }

    /// <summary>What is left of the record.</summary>
    public ReadOnlySpan<byte> Rest => data.AsSpan(_at, _end - _at);

    /// <summary>Goes to the next record, over what is left of this one; false at the end.</summary>
    public bool Next()
    {
        context.Work(2);
        Ended = false;
        (_at, _end) = (_next, data.Length);
        if (_at >= data.Length) return false;
        Type = Grouped(2);
        var length = Grouped(4);
        if (Ended || length > data.Length - _at)
        {
            context.Warn(WarningKind.Damaged, "The file breaks off in the middle of a record.");
            length = data.Length - _at;
        }
        _next = _end = _at + length;
        Ended = false;
        return true;
    }

    private int Grouped(int most)
    {
        var value = 0;
        for (var i = 0; i < most; i++)
        {
            var part = U8();
            value |= (part & 0x7F) << 7 * i;
            if (part < 0x80) break;
        }
        return value;
    }

    private bool Has(int count)
    {
        if (_end - _at >= count) return true;
        (_at, Ended) = (_end, true);
        return false;
    }

    public int U8() => Has(1) ? data[_at++] : 0;
    public int U16() => Has(2) ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((_at += 2) - 2)) : 0;
    public uint U32() => Has(4) ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((_at += 4) - 4)) : 0;
    public double F64() => Has(8) ? BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan((_at += 8) - 8)) : 0;
    public void Skip(int count) { if (Has(count)) _at += count; }

    /// <summary>A number of bytes with its length in front of them.</summary>
    public ReadOnlySpan<byte> Counted()
    {
        var length = U32();
        if (length > int.MaxValue || !Has((int)length)) { Ended = true; return default; }
        _at += (int)length;
        return data.AsSpan(_at - (int)length, (int)length);
    }

    /// <summary>A text with its length in front; empty when the file says that there is none.</summary>
    public string Text()
    {
        var length = U32();
        if (length == uint.MaxValue) return "";
        if (length > int.MaxValue / 2 || !Has((int)length * 2)) { Ended = true; return ""; }
        _at += (int)length * 2;
        context.Work(length / 16);
        return Clean(Encoding.Unicode.GetString(data.AsSpan(_at - (int)length * 2, (int)length * 2)));
    }

    /// <summary>A text without the signs that would break what comes after it. Breaks says to keep those that end a line or a paragraph in PowerPoint.</summary>
    public static string Clean(string text, bool breaks = false)
    {
        char[]? changed = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (c < ' ' && c is not ('\t' or '\n') && !(breaks && c is '\r' or '\v') || char.IsSurrogate(c)) (changed ??= text.ToCharArray())[i] = c < ' ' ? ' ' : '\uFFFD';
        }
        return changed is null ? text : new(changed);
    }

    /// <summary>An area of cells, with its numbers from 1.</summary>
    public SheetTables.Area Area()
    {
        uint top = U32(), bottom = U32(), left = U32(), right = U32();
        return new(Place(top), Place(left), Place(bottom), Place(right));

        static int Place(uint number) => (int)Math.Min(number, 1 << 24) + 1;
    }
}
