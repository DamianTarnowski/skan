using System.Buffers.Binary;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>What a PDF says about a picture packed with CCITTFaxDecode (ISO 32000-1, table 11).</summary>
internal readonly record struct CcittOptions()
{
    /// <summary>Below 0 every row leans on the one above (Group 4), 0 none does (Group 3), above 0 a bit before each row tells.</summary>
    public int K { get; init; }
    public int Columns { get; init; } = 1728;

    /// <summary>How many rows there are, 0 when only the end of the data tells. Counts only without <see cref="EndOfBlock"/>, which goes before it.</summary>
    public int Rows { get; init; }

    /// <summary>Marks between the rows are expected. They are understood without this too; it matters only where they cannot be told from padding.</summary>
    public bool EndOfLine { get; init; }
    public bool EncodedByteAlign { get; init; }
    public bool EndOfBlock { get; init; } = true;
    public bool BlackIs1 { get; init; }

    /// <summary>Not a limit here: after damage the reading goes on wherever the next row can be found, however often that happens.</summary>
    public int DamagedRowsBeforeError { get; init; }
}

/// <summary>Unpacks black and white pictures as fax machines send them: ITU-T T.4 (Group 3) and T.6 (Group 4).</summary>
internal static class CcittFax
{
    /// <summary>No scanner is this wide, so a wider row is damage.</summary>
    private const int MostColumns = 1 << 20;
    private const int Broken = -1;

    // The ways a row can follow the one above (T.4, table 4). Vertical ones are kept as 3 (how far) + Vertical.
    private const int Pass = 1, Horizontal = 2, Vertical = 10;

    /// <summary>
    /// The rows of the picture, 8 pixels a byte, the first in the highest bit, black as 0 unless <see cref="CcittOptions.BlackIs1"/>.
    /// Rows before damage are kept, so there may be fewer than expected. Null when there is not one.
    /// </summary>
    public static byte[]? Decode(ReadOnlySpan<byte> data, CcittOptions o, ReadContext context)
    {
        if (o.Columns is < 1 or > MostColumns) return null;
        var stride = (o.Columns + 7) / 8;
        var rowsKnown = !o.EndOfBlock && o.Rows > 0;
        var guess = Math.Max(1 << 20, data.Length * 16L);
        if (o.Rows > 0) guess = Math.Min(guess, (long)stride * o.Rows);
        var output = new Growing((int)Math.Min(guess, 1 << 24), context);
        var bits = new FaxBits(data);
        var rows = new FaxRows(o.Columns, context);
        for (var row = 0; !rowsKnown || row < o.Rows; row++)
        {
            var marks = Marks(ref bits, o);
            if (bits.AtEnd || o.K < 0 && marks > 0 || marks > 1 && o.EndOfBlock) break; // the end of the picture is one mark and more
            var alone = o.K >= 0 && (o.K == 0 || bits.Take(1) == 1);
            var good = alone ? rows.ReadAlone(ref bits) : rows.ReadAfterAbove(ref bits);
            context.Work(1 + stride / 32 + rows.Count / 8);
            if (!good)
            {
                if (o.K < 0 || !FindMark(ref bits, o.K, context)) break;
                rows.EndWhite();
            }
            var line = output.Free(stride);
            line.Clear();
            rows.Paint(line);
            output.Advance(stride);
            rows.Next();
        }
        if (output.Length == 0) return null;
        var result = output.Result.ToArray();
        if (!o.BlackIs1) Invert(result);
        return result;
    }

    /// <summary>
    /// The form inside JBIG2 (T.88, 6.2.6): Group 4, black as 1, bits after the last pixel of a row always 0. Missing rows stay white.
    /// <paramref name="used"/> is the number of whole bytes read, with the mark for the end if there is one.
    /// </summary>
    public static void DecodeInto(ReadOnlySpan<byte> data, Span<byte> picture, int columns, int height, ReadContext context, out int used)
    {
        var stride = (columns + 7) / 8;
        var bits = new FaxBits(data);
        var rows = new FaxRows(columns, context);
        for (var row = 0; row < height && !bits.AtEnd; row++)
        {
            if (!rows.ReadAfterAbove(ref bits)) break;
            context.Work(1 + stride / 32 + rows.Count / 8);
            rows.Paint(picture.Slice(row * stride, stride));
            rows.Next();
        }
        if (bits.Peek(24) == 0x001001) bits.Skip(24);
        bits.Align();
        used = (int)Math.Min(data.Length, bits.Position / 8);
    }

    public static void Invert(Span<byte> bytes)
    {
        var longs = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(bytes);
        for (var i = 0; i < longs.Length; i++) longs[i] = ~longs[i];
        for (var i = longs.Length * 8; i < bytes.Length; i++) bytes[i] = (byte)~bytes[i];
    }

    /// <summary>Steps over the padding and the marks before a row and says how many marks there were.</summary>
    private static int Marks(ref FaxBits bits, CcittOptions o)
    {
        // Padding and a mark both begin with zeros. A long white run does too, so padding is only taken for a part of a mark where marks are promised.
        if (o.EncodedByteAlign && !(o.EndOfLine && bits.Peek(11) == 0)) bits.Align();
        var marks = 0;
        while (bits.Peek(11) == 0 && bits.SkipZeros())
        {
            marks++;
            if (o.K <= 0 || bits.Peek(12) != 0x800) continue; // between marks in a row there is a bit that says how the next is written
            bits.Skip(1);
        }
        return marks;
    }

    /// <summary>After damage goes to the next mark from which rows can be read again, that is one followed by a row that does not lean on the one above.</summary>
    private static bool FindMark(ref FaxBits bits, int k, ReadContext context)
    {
        while (!bits.AtEnd)
        {
            if ((bits.Position & 15) == 0) context.Work();
            if (bits.Peek(11) != 0)
            {
                bits.Skip(1);
                continue;
            }
            var before = bits.Position;
            if (!bits.SkipZeros()) return false;
            if (k > 0 && bits.Peek(1) == 0) continue;
            bits.Position = before;
            return true;
        }
        return false;
    }

    /// <summary>The places where the colour changes in the row being read and in the one above it.</summary>
    private struct FaxRows
    {
        // Every other place begins black, from the first on; after the last come some equal to the width. There are never two alike,
        // because two changes in one place are none.
        private readonly int _width;
        private int[] _row, _above;

        public FaxRows(int width, ReadContext context)
        {
            context.Unpacked((width + 8L) * 2 * sizeof(int));
            _width = width;
            _row = new int[width + 8];
            _above = new int[width + 8];
            _above.AsSpan(0, 4).Fill(width);
        }

        /// <summary>How many changes there are.</summary>
        public int Count { get; private set; }

        private void Change(int at)
        {
            if (Count > 0 && _row[Count - 1] == at) Count--;
            else if (at < _width) _row[Count++] = at;
        }

        /// <summary>Leaves out the last change when nobody knows how far its black goes.</summary>
        public void EndWhite() => Count &= ~1;

        /// <summary>Makes the row that was read the one above.</summary>
        public void Next()
        {
            _row.AsSpan(Count, 4).Fill(_width);
            (_row, _above) = (_above, _row);
        }

        /// <summary>T.4, 4.1: runs of white and black in turn.</summary>
        public bool ReadAlone(ref FaxBits bits)
        {
            Count = 0;
            var at = 0;
            for (var black = false; at < _width; black = !black)
            {
                var run = Run(ref bits, black);
                if (run < 0 || run > _width - at) return false;
                at += run;
                Change(at);
            }
            return !bits.Overrun;
        }

        /// <summary>T.6, 2.2: each change is told by how it lies to those above.</summary>
        public bool ReadAfterAbove(ref FaxBits bits)
        {
            Count = 0;
            int at = 0, b = 0; // b is the change above, to the right of here and to the other colour, called b1 in the recommendation
            var black = false;
            var above = _above;
            while (at < _width)
            {
                var mode = Modes[bits.Peek(7)];
                bits.Skip(mode & 15);
                mode >>= 4;
                switch (mode)
                {
                    case 0:
                        return false;
                    case Pass:
                        at = above[b + 1];
                        break;
                    case Horizontal:
                        for (var i = 0; i < 2; i++)
                        {
                            var run = Run(ref bits, black ^ i == 1);
                            if (run < 0 || run > _width - at) return false;
                            at += run;
                            Change(at);
                        }
                        break;
                    default:
                        var to = above[b] + mode - Vertical;
                        if (to < at || to > _width) return false;
                        at = to;
                        Change(at);
                        black = !black;
                        b += b > 0 ? -1 : 1;
                        break;
                }
                while (above[b] <= at && above[b] < _width) b += 2;
            }
            return !bits.Overrun;
        }

        /// <summary>Sets the bits of the black pixels.</summary>
        public readonly void Paint(Span<byte> line)
        {
            for (var i = 0; i < Count; i += 2)
            {
                int from = _row[i], to = i + 1 < Count ? _row[i + 1] : _width;
                int first = from >> 3, last = to >> 3;
                int head = 0xFF >> (from & 7), tail = 0xFF00 >> (to & 7) & 0xFF;
                if (first == last)
                {
                    line[first] |= (byte)(head & tail);
                    continue;
                }
                line[first] |= (byte)head;
                line[(first + 1)..last].Fill(0xFF);
                if (tail != 0) line[last] |= (byte)tail;
            }
        }

        private static int Run(ref FaxBits bits, bool black)
        {
            var codes = black ? Blacks : Whites;
            for (var run = 0; ;)
            {
                var code = codes[bits.Peek(13)];
                if (code == 0) return Broken;
                bits.Skip(code & 15);
                run += code >> 4;
                if (code >> 4 < 64) return run;
                if (run > 1 << 24) return Broken;
            }
        }
    }

    /// <summary>Reads bits, the highest of each byte first. After the end come zeros, which mean nothing in any code.</summary>
    private ref struct FaxBits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        public long Position;

        public readonly bool AtEnd => Position >= _data.Length * 8L;
        public readonly bool Overrun => Position > _data.Length * 8L;

        /// <summary>The next bits, up to 25.</summary>
        public readonly int Peek(int count)
        {
            var at = Position >> 3;
            uint next;
            if (at + 4 <= _data.Length) next = BinaryPrimitives.ReadUInt32BigEndian(_data[(int)at..]);
            else
            {
                next = 0;
                for (var i = 0; i < 4; i++) next = next << 8 | (at + i < _data.Length ? _data[(int)at + i] : 0u);
            }
            return (int)(next << (int)(Position & 7) >> (32 - count));
        }

        public void Skip(int count) => Position += count;

        public int Take(int count)
        {
            var bits = Peek(count);
            Position += count;
            return bits;
        }

        public void Align() => Position = Position + 7 & ~7L;

        /// <summary>Goes past zeros and the 1 after them. False when there is none, which is the end.</summary>
        public bool SkipZeros()
        {
            while (!AtEnd)
            {
                var next = Peek(24);
                if (next == 0)
                {
                    Position += 24;
                    continue;
                }
                Position += System.Numerics.BitOperations.LeadingZeroCount((uint)next) - 8 + 1;
                return !Overrun;
            }
            return false;
        }
    }

    // The tables are looked up with the next bits, whatever comes after the code: an entry is (what it means << 4 | how many bits it takes), 0 is no code.

    /// <summary>T.4, table 4, by 7 bits.</summary>
    private static readonly ushort[] Modes = Table(7,
    [
        (Pass, "0001"), (Horizontal, "001"), (Vertical, "1"), (Vertical + 1, "011"), (Vertical + 2, "000011"), (Vertical + 3, "0000011"),
        (Vertical - 1, "010"), (Vertical - 2, "000010"), (Vertical - 3, "0000010"),
    ]);

    /// <summary>T.4, table 3b: the longest runs are written alike in both colours. Lengths go up by 64 from 1792.</summary>
    private const string LongRuns = "00000001000 00000001100 00000001101 000000010010 000000010011 000000010100 000000010101 000000010110 000000010111 000000011100 000000011101 000000011110 000000011111";

    /// <summary>T.4, tables 2 and 3a: runs of 0 to 63, then of 64, 128 and so on up to 1728.</summary>
    internal const string WhiteCodes =
        "00110101 000111 0111 1000 1011 1100 1110 1111 10011 10100 00111 01000 001000 000011 110100 110101 101010 101011 0100111 0001100 0001000 0010111 " +
        "0000011 0000100 0101000 0101011 0010011 0100100 0011000 00000010 00000011 00011010 00011011 00010010 00010011 00010100 00010101 00010110 00010111 " +
        "00101000 00101001 00101010 00101011 00101100 00101101 00000100 00000101 00001010 00001011 01010010 01010011 01010100 01010101 00100100 00100101 " +
        "01011000 01011001 01011010 01011011 01001010 01001011 00110010 00110011 00110100 " +
        "11011 10010 010111 0110111 00110110 00110111 01100100 01100101 01101000 01100111 011001100 011001101 011010010 011010011 011010100 011010101 " +
        "011010110 011010111 011011000 011011001 011011010 011011011 010011000 010011001 010011010 011000 010011011 " + LongRuns;

    internal const string BlackCodes =
        "0000110111 010 11 10 011 0011 0010 00011 000101 000100 0000100 0000101 0000111 00000100 00000111 000011000 0000010111 0000011000 0000001000 " +
        "00001100111 00001101000 00001101100 00000110111 00000101000 00000010111 00000011000 000011001010 000011001011 000011001100 000011001101 " +
        "000001101000 000001101001 000001101010 000001101011 000011010010 000011010011 000011010100 000011010101 000011010110 000011010111 000001101100 " +
        "000001101101 000011011010 000011011011 000001010100 000001010101 000001010110 000001010111 000001100100 000001100101 000001010010 000001010011 " +
        "000000100100 000000110111 000000111000 000000100111 000000101000 000001011000 000001011001 000000101011 000000101100 000001011010 000001100110 " +
        "000001100111 " +
        "0000001111 000011001000 000011001001 000001011011 000000110011 000000110100 000000110101 0000001101100 0000001101101 0000001001010 0000001001011 " +
        "0000001001100 0000001001101 0000001110010 0000001110011 0000001110100 0000001110101 0000001110110 0000001110111 0000001010010 0000001010011 " +
        "0000001010100 0000001010101 0000001011010 0000001011011 0000001100100 0000001100101 " + LongRuns;

    private static readonly ushort[] Whites = Runs(WhiteCodes), Blacks = Runs(BlackCodes);

    private static ushort[] Runs(string codes) => Table(13, codes.Split(' ').Select((code, i) => (i < 64 ? i : (i - 63) * 64, code)));

    private static ushort[] Table(int width, IEnumerable<(int Meaning, string Code)> codes)
    {
        var table = new ushort[1 << width];
        foreach (var (meaning, code) in codes)
        {
            var free = width - code.Length;
            table.AsSpan(Convert.ToInt32(code, 2) << free, 1 << free).Fill((ushort)(meaning << 4 | code.Length));
        }
        return table;
    }
}
