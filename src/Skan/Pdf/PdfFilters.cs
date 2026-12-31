using System.IO.Compression;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Unpacks streams (7.4). What comes out before damage is kept, because half a page is better than none.</summary>
internal static class PdfFilters
{
    private const int MostFilters = 8;

    /// <summary>
    /// The most that Deflate can make out of one byte, and what any stream may take besides. Packing twice is allowed and rare, and gains next to nothing; a thousand times a thousand is a trap,
    /// and it should not cost a hundred megabytes to find out.
    /// </summary>
    private const int BestRatio = 1032, Freely = 16 << 20;

    /// <summary>
    /// Runs the filters up to the first that packs a picture (DCTDecode and the like), whose name comes back in <paramref name="picture"/> with its parameters.
    /// </summary>
    public static ReadOnlyMemory<byte> Decode(ReadOnlyMemory<byte> data, List<(string Filter, Dict? Parameters)> chain, ReadContext context, out (string Filter, Dict? Parameters)? picture)
    {
        picture = null;
        if (chain.Count > MostFilters) throw ReadStopped.Damaged("A stream goes through too many filters.");
        var most = (int)Math.Min(context.LargestPart, Math.Max(Freely, (long)data.Length * BestRatio));
        foreach (var (filter, parameters) in chain)
        {
            switch (filter)
            {
                case "FlateDecode" or "Fl":
                    data = Predictor(Inflate(data, most, context), parameters, context);
                    break;
                case "LZWDecode" or "LZW":
                    data = Predictor(Lzw(data.Span, parameters?["EarlyChange"] is not 0.0, most, context), parameters, context);
                    break;
                case "ASCII85Decode" or "A85":
                    data = Ascii85(data.Span, context);
                    break;
                case "ASCIIHexDecode" or "AHx":
                    var hex = new List<byte>(data.Length / 2);
                    PdfLexer.ReadHex([(byte)'<', .. data.Span], 0, data.Length + 1, hex);
                    context.Unpacked(hex.Count);
                    data = hex.ToArray();
                    break;
                case "RunLengthDecode" or "RL":
                    data = RunLength(data.Span, most, context);
                    break;
                case "Crypt":
                    break;
                default:
                    picture = (filter, parameters);
                    return data;
            }
        }
        return data;
    }

    private static ReadOnlyMemory<byte> Inflate(ReadOnlyMemory<byte> data, int most, ReadContext context)
    {
        // Two bytes of header, but some files leave them out, and some have a stray line break in front.
        var result = Inflate(data, 2, most, context, out var isBroken);
        if (!result.IsEmpty || data.Length <= 4)
        {
            if (isBroken || IsCut(data, result.Span, context)) context.Warn(WarningKind.Damaged, "Something packed in the file is damaged, and what comes after the damage could not be read.");
            return result;
        }
        result = Inflate(data, 0, most, context, out _);
        if (result.IsEmpty && data.Span[0] is 10 or 13) result = Inflate(data, data.Span[1] is 10 ? 4 : 3, most, context, out _);
        if (result.IsEmpty && isBroken) context.Warn(WarningKind.Damaged, "Something packed in the file is damaged and could not be read.");
        return result;
    }

    /// <summary>
    /// Whether the packed bytes end before their contents do, about which .NET says nothing. The checksum at the end settles it for nearly all. Where it is missing, more bytes are put behind:
    /// they change nothing after a proper end.
    /// </summary>
    private static bool IsCut(ReadOnlyMemory<byte> data, ReadOnlySpan<byte> unpacked, ReadContext context)
    {
        if (data.Length <= 2) return false; // nothing was packed
        const int Modulus = 65521, Safe = 5552; // so many bytes can be added up before the sums have to be cut
        uint a = 1, b = 0;
        for (var rest = unpacked; !rest.IsEmpty; rest = rest[Math.Min(Safe, rest.Length)..])
        {
            foreach (var one in rest[..Math.Min(Safe, rest.Length)]) b += a += one;
            (a, b) = (a % Modulus, b % Modulus);
        }
        if (data.Span[Math.Max(2, data.Length - 16)..].IndexOf([(byte)(b >> 8), (byte)b, (byte)(a >> 8), (byte)a]) >= 0) return false;
        context.Unpacked(unpacked.Length);
        var more = new byte[data.Length + 1022];
        data.Span[2..].CopyTo(more);
        more.AsSpan(data.Length - 2).Fill(0x55);
        using var deflate = new DeflateStream(new MemoryStream(more), CompressionMode.Decompress);
        try
        {
            var passed = new byte[Math.Min(1 << 16, unpacked.Length + 1)];
            long length = 0;
            while (length <= unpacked.Length && deflate.Read(passed) is > 0 and var read) length += read;
            return length > unpacked.Length;
        }
        catch (InvalidDataException) { return true; }
    }

    private static ReadOnlyMemory<byte> Inflate(ReadOnlyMemory<byte> data, int skip, int most, ReadContext context, out bool isBroken)
    {
        isBroken = false;
        if (data.Length <= skip) return default;
        var output = new Growing(Math.Max(1024, (int)Math.Min(data.Length * 4L, 1 << 20)), context, most);
        using (var deflate = new DeflateStream(new ReadOnlyMemoryStream(data[skip..]), CompressionMode.Decompress))
        {
            try
            {
                while (deflate.Read(output.Free()) is > 0 and var read) output.Advance(read);
                return output.Result;
            }
            catch (InvalidDataException) { isBroken = true; }
        }
        // The part before the damage stays. What the last call had unpacked before it failed is lost, so that part is gone over again in small steps.
        using var again = new DeflateStream(new ReadOnlyMemoryStream(data[skip..]), CompressionMode.Decompress);
        try
        {
            var passed = new byte[4096];
            for (var left = output.Length; left > 0;) if (again.Read(passed, 0, Math.Min(left, passed.Length)) is > 0 and var read) left -= read; else return output.Result;
            while (again.Read(output.Free(16)) is > 0 and var read) output.Advance(read);
        }
        catch (InvalidDataException) { }
        return output.Result;
    }

    private static ReadOnlyMemory<byte> Lzw(ReadOnlySpan<byte> data, bool early, int most, ReadContext context)
    {
        const int Clear = 256, Stop = 257, Most = 4096;
        var output = new Growing((int)Math.Min(data.Length * 3L, most), context, most);
        // Each code is an earlier piece of the output and one byte more, so it is enough to remember where the piece starts.
        int[] starts = new int[Most], lengths = new int[Most];
        int next = 258, bits = 9, have = 0, previousStart = -1, previousLength = 0;
        uint buffer = 0;
        foreach (var b in data)
        {
            buffer = buffer << 8 | b;
            have += 8;
            if (have < bits) continue;
            have -= bits;
            var code = (int)(buffer >> have & (1u << bits) - 1);
            if (code == Stop) break;
            if (code == Clear)
            {
                (next, bits, previousStart) = (258, 9, -1);
                continue;
            }
            var at = output.Length;
            int length;
            if (code < 256)
            {
                output.Add((byte)code);
                length = 1;
            }
            else if (code < next)
            {
                length = lengths[code];
                output.Repeat(starts[code], length);
            }
            else if (code == next && previousStart >= 0)
            {
                length = previousLength + 1;
                output.Repeat(previousStart, length);
            }
            else break;
            if (previousStart >= 0 && next < Most)
            {
                (starts[next], lengths[next]) = (previousStart, previousLength + 1); // the byte after the previous piece is the first of this one
                next++;
            }
            (previousStart, previousLength) = (at, length);
            var full = next + (early ? 1 : 0);
            bits = full >= 2048 ? 12 : full >= 1024 ? 11 : full >= 512 ? 10 : 9;
        }
        return output.Result;
    }

    private static ReadOnlyMemory<byte> Ascii85(ReadOnlySpan<byte> data, ReadContext context)
    {
        var output = new Growing(data.Length * 4 / 5 + 8, context);
        uint value = 0;
        var count = 0;
        foreach (var b in data)
        {
            if (b == '~') break;
            if (b == 'z' && count == 0)
            {
                for (var i = 0; i < 4; i++) output.Add(0);
                continue;
            }
            if (b is < (byte)'!' or > (byte)'u') continue;
            value = value * 85 + b - '!';
            if (++count < 5) continue;
            for (var shift = 24; shift >= 0; shift -= 8) output.Add((byte)(value >> shift));
            (value, count) = (0, 0);
        }
        if (count > 1)
        {
            for (var i = count; i < 5; i++) value = value * 85 + 84;
            for (var i = 0; i < count - 1; i++) output.Add((byte)(value >> (24 - 8 * i)));
        }
        return output.Result;
    }

    private static ReadOnlyMemory<byte> RunLength(ReadOnlySpan<byte> data, int most, ReadContext context)
    {
        var output = new Growing((int)Math.Min(data.Length * 2L, most), context, most);
        for (var i = 0; i < data.Length;)
        {
            int count = data[i++];
            if (count == 128) break;
            if (count < 128)
            {
                count = Math.Min(count + 1, data.Length - i);
                output.Add(data.Slice(i, count));
                i += count;
            }
            else if (i < data.Length)
            {
                for (count = 257 - count; count > 0; count--) output.Add(data[i]);
                i++;
            }
        }
        return output.Result;
    }

    /// <summary>Undoes the differences between neighbours that were stored instead of the bytes themselves.</summary>
    private static ReadOnlyMemory<byte> Predictor(ReadOnlyMemory<byte> memory, Dict? parameters, ReadContext context)
    {
        int Get(string key, int otherwise, int most) => parameters?[key] is double v and >= 1 ? (int)Math.Min(v, most) : otherwise;
        var kind = Get("Predictor", 1, 15);
        if (kind < 2 || memory.IsEmpty) return memory;
        int colours = Get("Colors", 1, 32), bits = Get("BitsPerComponent", 8, 16), columns = Get("Columns", 1, 1 << 24);
        var pixel = Math.Max(1, colours * bits / 8);
        var row = (int)Math.Min(int.MaxValue / 2, ((long)colours * bits * columns + 7) / 8);
        context.Work(memory.Length / 16);
        var data = memory.Span;
        if (kind == 2)
        {
            if (bits != 8) return memory; // only pictures of an unusual kind
            var sums = memory.ToArray();
            for (var start = 0; start < sums.Length; start += row)
                for (var i = start + pixel; i < sums.Length && i < start + row; i++) sums[i] += sums[i - pixel];
            return sums;
        }
        var rows = (data.Length + row) / (row + 1);
        var output = new byte[data.Length - rows];
        ReadOnlySpan<byte> above = default;
        for (int r = 0, at = 0; r < rows; r++)
        {
            var from = r * (row + 1);
            var filter = data[from++];
            var count = Math.Min(row, data.Length - from);
            var line = output.AsSpan(at, count);
            data.Slice(from, count).CopyTo(line);
            switch (filter)
            {
                case 1:
                    for (var i = pixel; i < count; i++) line[i] += line[i - pixel];
                    break;
                case 2:
                    for (var i = 0; i < count && i < above.Length; i++) line[i] += above[i];
                    break;
                case 3:
                    for (var i = 0; i < count; i++) line[i] += (byte)(((i >= pixel ? line[i - pixel] : 0) + (i < above.Length ? above[i] : 0)) / 2);
                    break;
                case 4:
                    for (var i = 0; i < count; i++)
                    {
                        var hasLeft = i >= pixel;
                        line[i] += Paeth(hasLeft ? line[i - pixel] : 0, i < above.Length ? above[i] : 0, hasLeft && i < above.Length ? above[i - pixel] : 0);
                    }
                    break;
            }
            above = line;
            at += count;
        }
        return output;
    }

    private static byte Paeth(int left, int up, int corner)
    {
        var guess = left + up - corner;
        int a = Math.Abs(guess - left), b = Math.Abs(guess - up), c = Math.Abs(guess - corner);
        return (byte)(a <= b && a <= c ? left : b <= c ? up : corner);
    }
}

/// <summary>Bytes whose number is not known beforehand, counted against the limits as they come.</summary>
internal sealed class Growing(int expected, ReadContext context, int most = int.MaxValue)
{
    private readonly int _most = Math.Min(most, context.LargestPart);
    private byte[] _bytes = new byte[Math.Clamp(expected, 256, Math.Max(256, Math.Min(most, context.LargestPart)))];

    public int Length { get; private set; }

    public ReadOnlyMemory<byte> Result => _bytes.AsMemory(0, Length);

    /// <summary>Room to write into, at least one byte.</summary>
    public Span<byte> Free()
    {
        if (Length == _bytes.Length) Reserve(1);
        return _bytes.AsSpan(Length);
    }

    /// <summary>Room for so many bytes, which may hold anything.</summary>
    public Span<byte> Free(int count)
    {
        Reserve(count);
        return _bytes.AsSpan(Length, count);
    }

    public void Advance(int count)
    {
        context.Unpacked(count);
        Length += count;
    }

    public void Add(byte value)
    {
        Reserve(1);
        _bytes[Length] = value;
        Length++;
        if ((Length & 0xFFF) == 0) context.Unpacked(0x1000);
    }

    public void Add(ReadOnlySpan<byte> values)
    {
        Reserve(values.Length);
        values.CopyTo(_bytes.AsSpan(Length));
        Advance(values.Length);
    }

    /// <summary>Writes again what was written from <paramref name="start"/>; the two may overlap, as in LZW.</summary>
    public void Repeat(int start, int count)
    {
        Reserve(count);
        for (var i = 0; i < count; i++) _bytes[Length + i] = _bytes[start + i];
        Advance(count);
    }

    private void Reserve(int count)
    {
        if (Length + (long)count <= _bytes.Length) return;
        if (Length + (long)count > _most) throw new ReadStopped(ReadRejection.TooLarge, $"A part of the document takes more than {_most} bytes when unpacked.");
        Array.Resize(ref _bytes, (int)Math.Min(_most, Math.Max(_bytes.Length * 2L, Length + (long)count)));
    }
}

/// <summary>Reads memory as a stream without copying it first.</summary>
internal sealed class ReadOnlyMemoryStream(ReadOnlyMemory<byte> data) : Stream
{
    private int _at;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => data.Length;
    public override long Position { get => _at; set => throw new NotSupportedException(); }

    public override int Read(Span<byte> buffer)
    {
        var count = Math.Min(buffer.Length, data.Length - _at);
        data.Span.Slice(_at, count).CopyTo(buffer);
        _at += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
