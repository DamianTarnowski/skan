using System.Buffers.Binary;
using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// The records of an old Excel file ([MS-XLS], 2.1.4), one after another: a number for the kind, a length, and at most 8224 bytes. What is longer goes on in CONTINUE records, and a text cut
/// this way says anew at the start of each whether its letters take one byte or two. Every length may be a lie, so reading past the end gives zero and sets <see cref="Ended"/>.
/// </summary>
internal sealed class XlsRecords(byte[] data, ReadContext context)
{
    private const int Continue = 0x3C;

    private int _next, _at, _end;

    /// <summary>What kind of record this is.</summary>
    public int Type { get; private set; }

    /// <summary>Whether something was asked for that the record does not have.</summary>
    public bool Ended { get; private set; }

    /// <summary>The letters of files older than Excel 97, which keep one byte for each; null for the newer ones.</summary>
    public Encoding? Old { get; set; }

    /// <summary>What is left of the record, without the records it goes on in.</summary>
    public ReadOnlySpan<byte> Rest => data.AsSpan(_at, _end - _at);

    public int Length => _end - _at;

    /// <summary>Where the next record starts.</summary>
    public int After => _next;

    /// <summary>Goes to a place where a record starts.</summary>
    public void Go(int place) => (_next, _at, _end) = (place, 0, 0);

    /// <summary>Goes to the next record, over what is left of this one; false at the end.</summary>
    public bool Next()
    {
        context.Work(2);
        Ended = false;
        if (_next < 0 || _next > data.Length - 4) return false;
        Type = U16At(data, _next);
        Open();
        return true;
    }

    private void Open()
    {
        var length = U16At(data, _next + 2);
        _at = _next + 4;
        if (length > data.Length - _at)
        {
            context.Warn(WarningKind.Damaged, "The file breaks off in the middle of a record.");
            length = data.Length - _at;
        }
        _next = _end = _at + length;
    }

    /// <summary>Goes on in the next record, when it continues this one.</summary>
    private bool More()
    {
        while (_next <= data.Length - 4 && U16At(data, _next) == Continue)
        {
            context.Work(2);
            Open();
            if (_end > _at) return true;
        }
        Ended = true;
        return false;
    }

    public int U8() => _at < _end || More() ? data[_at++] : 0;
    public int U16() => U8() | U8() << 8;
    public uint U32() => (uint)U16() | (uint)U16() << 16;

    public double F64()
    {
        if (_end - _at < 8) { Ended = true; return 0; }
        _at += 8;
        return BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(_at - 8));
    }

    public void Skip(long count)
    {
        while (count > 0 && (_at < _end || More()))
        {
            var step = (int)Math.Min(count, _end - _at);
            _at += step;
            count -= step;
        }
    }

    /// <summary>Goes over the rest of this record, to where the first that continues it starts.</summary>
    public void SkipRest() => _at = _end;

    /// <summary>A text with its length in front, in one byte or in two.</summary>
    public string Text(bool isShort = false)
    {
        var count = isShort ? U8() : U16();
        if (count == 0) return "";
        var text = new StringBuilder();
        Letters(count, Old is null && (U8() & 1) != 0, text);
        return text.ToString();
    }

    /// <summary>Appends letters of one byte or of two. Those that would break what comes after are made harmless.</summary>
    public void Letters(int count, bool wide, StringBuilder to)
    {
        var from = to.Length;
        while (count > 0)
        {
            if (_at >= _end)
            {
                if (!More()) break;
                if (Old is null) wide = (U8() & 1) != 0;
                continue;
            }
            var take = Math.Min(count, (_end - _at) / (wide ? 2 : 1));
            if (take == 0) { _at = _end; continue; } // half a letter
            var bytes = data.AsSpan(_at, wide ? take * 2 : take);
            to.Append((Old ?? (wide ? Encoding.Unicode : Encoding.Latin1)).GetString(bytes));
            _at += bytes.Length;
            count -= take;
        }
        for (var i = from; i < to.Length; i++)
            if (to[i] is var c && c < ' ' && c is not ('\t' or '\n')) to[i] = ' ';
            else if (char.IsHighSurrogate(c) && i + 1 < to.Length && char.IsLowSurrogate(to[i + 1])) i++;
            else if (char.IsSurrogate(c)) to[i] = '\uFFFD';
        context.Work((to.Length - from) / 16);
    }

    /// <summary>All bytes of the record and of those that continue it.</summary>
    public byte[] Whole()
    {
        var bytes = new List<byte>();
        do
        {
            context.Unpacked(_end - _at);
            bytes.AddRange(Rest);
            _at = _end;
        }
        while (More());
        Ended = false;
        return [.. bytes];
    }

    public static int U16At(ReadOnlySpan<byte> bytes, int at) => at >= 0 && at <= bytes.Length - 2 ? BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]) : 0;
    public static uint U32At(ReadOnlySpan<byte> bytes, int at) => at >= 0 && at <= bytes.Length - 4 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]) : 0;
}
