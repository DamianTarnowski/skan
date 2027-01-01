using System.Buffers.Binary;
using System.Numerics;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Unpacks pictures packed with JBIG2Decode (ISO 32000-1, 7.4.7; ITU-T T.88).</summary>
internal static class Jbig2
{
    /// <summary>
    /// The rows of the picture, 8 pixels a byte, the first in the highest bit. In JBIG2 a black pixel is 1; the filter of PDF gives back what DeviceGray expects,
    /// so everything is turned over at the end and black is 0. What cannot be read is left out; null when nothing could be.
    /// <paramref name="globals"/> is the stream JBIG2Globals from the parameters of the filter, which holds what pictures share; it may be empty.
    /// </summary>
    public static byte[]? Decode(ReadOnlySpan<byte> data, ReadOnlySpan<byte> globals, int width, int height, ReadContext context)
    {
        if (width is < 1 or > Jbig2Reader.LongestSide || height is < 1 or > Jbig2Reader.LongestSide || (width + 7) / 8 * (long)height > context.LargestPart) return null;
        var reader = new Jbig2Reader(width, height, context);
        reader.Read(globals);
        reader.Read(data);
        if (!reader.HasPicture) return null;
        if (reader.IsDamaged) context.Warn(WarningKind.Damaged, "A picture is damaged. What could be read of it is given.");
        CcittFax.Invert(reader.Page.Bytes);
        return reader.Page.Bytes;
    }
}

/// <summary>Reads the segments one after another and draws them on the page. A damaged segment is left out together with those that need it.</summary>
internal sealed partial class Jbig2Reader
{
    /// <summary>More than any scanner gives, and enough for a dictionary that keeps all its symbols side by side; products of two sides and a few more are far from overflowing.</summary>
    public const int LongestSide = 1 << 24;

    private readonly ReadContext _context;

    /// <summary>What segments leave for others: symbols, patterns, tables of codes, pictures not drawn yet.</summary>
    private readonly Dictionary<uint, object> _made = [];

    /// <summary>How many pixels may still be decoded. An honest file writes the page about once, a hostile one says a large region again and again in a few bytes.</summary>
    private long _pixels;
    private bool _pageSeen, _drawn, _damaged;

    /// <summary>
    /// The page is as large as the PDF says the picture is. What the file says about its size can only differ by rows and columns that are not shown,
    /// and a height that is not known at first (7.4.8.2) needs no care.
    /// </summary>
    public Jbig2Picture Page { get; }

    public bool IsDamaged => _damaged;

    public bool HasPicture => _drawn || _pageSeen && !_damaged;

    public Jbig2Reader(int width, int height, ReadContext context)
    {
        _context = context;
        Page = new(width, height);
        context.Unpacked(Page.Bytes.Length);
        _pixels = 16L * width * height + (1 << 25);
    }

    /// <summary>A header of a segment (7.2) and where its data are.</summary>
    private readonly record struct Segment(uint Number, int Type, uint[] Needs, long Length);

    public void Read(ReadOnlySpan<byte> data)
    {
        // Only the segments belong into a PDF, but some programs put a whole file there, with a header of its own (annex D).
        var headersFirst = false;
        if (data.StartsWith((ReadOnlySpan<byte>)[0x97, (byte)'J', (byte)'B', (byte)'2', 13, 10, 26, 10]) && data.Length > 13)
        {
            headersFirst = (data[8] & 1) == 0;
            data = data[((data[8] & 2) == 0 ? 13 : 9)..];
        }
        var segments = new Queue<Segment>();
        while (Header(ref data) is { } segment)
        {
            if (headersFirst)
            {
                segments.Enqueue(segment);
                if (segment.Type != EndOfFile) continue;
                break;
            }
            if (segment.Type is EndOfPage or EndOfFile) return;
            Take(segment, ref data);
        }
        while (segments.TryDequeue(out var segment) && segment.Type is not (EndOfPage or EndOfFile)) Take(segment, ref data);
    }

    private const int EndOfPage = 49, EndOfFile = 51;

    /// <summary>The next header, null at the end of the data.</summary>
    private Segment? Header(ref ReadOnlySpan<byte> data)
    {
        _context.Work(16);
        if (data.Length < 11) return null;
        var number = BinaryPrimitives.ReadUInt32BigEndian(data);
        var flags = data[4];
        var at = 5;
        long needs = data[at] >> 5;
        if (needs < 5) at++;
        else
        {
            needs = BinaryPrimitives.ReadUInt32BigEndian(data[at..]) & 0x1FFF_FFFF;
            at += 4 + (int)(needs + 8 >> 3);
        }
        var size = number <= 256 ? 1 : number <= 65536 ? 2 : 4;
        var page = (flags & 0x40) != 0 ? 4 : 1;
        if (at + needs * size + page + 4 > data.Length)
        {
            _damaged = true;
            return null;
        }
        _context.Work(needs);
        _context.Unpacked(needs * 4 + 64);
        var list = new uint[needs];
        for (var i = 0; i < list.Length; i++, at += size)
            list[i] = size == 1 ? data[at] : size == 2 ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
        at += page;
        var length = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
        data = data[(at + 4)..];
        return new(number, flags & 63, list, length);
    }

    /// <summary>Cuts the data of a segment off and reads them.</summary>
    private void Take(Segment segment, ref ReadOnlySpan<byte> data)
    {
        var length = segment.Length;
        var open = length == uint.MaxValue && segment.Type is 36 or 38 or 39;
        if (open) length = FindEnd(data);
        if (length > data.Length)
        {
            _damaged = true;
            length = data.Length;
        }
        var own = data[..(int)length];
        data = data[(int)length..];
        if (!Read(segment, own, open)) _damaged = true;
    }

    /// <summary>The length of a segment whose writer did not know it beforehand (7.2.7): it ends with a mark and the number of rows.</summary>
    private long FindEnd(ReadOnlySpan<byte> data)
    {
        const int Before = 18;
        if (data.Length < Before) return data.Length;
        _context.Work(data.Length / 32);
        var mark = data[Before..].IndexOf((data[Before - 1] & 1) != 0 ? [0, 0] : (ReadOnlySpan<byte>)[0xFF, 0xAC]);
        return mark < 0 ? data.Length : Before + mark + 6L;
    }

    /// <summary>Reads one segment (7.3). False when it is damaged.</summary>
    private bool Read(Segment segment, ReadOnlySpan<byte> data, bool open)
    {
        switch (segment.Type)
        {
            case 0:
                return Keep(segment, ReadSymbols(segment, data));
            case 4 or 6 or 7:
                return Region(segment, data, 4, ReadText);
            case 16:
                return Keep(segment, ReadPatterns(data));
            case 20 or 22 or 23:
                return Region(segment, data, 20, ReadHalftone);
            case 36 or 38 or 39:
                return Region(segment, data, 36, (Segment _, Place place, ReadOnlySpan<byte> rest, out Jbig2Picture? picture) => ReadDirect(place, rest, open, out picture));
            case 40 or 42 or 43:
                return Region(segment, data, 40, ReadRefinement);
            case 48:
                if (data.Length < 17) return false;
                if (_pageSeen) return true;
                _pageSeen = true;
                if ((data[16] & 4) != 0) Page.Blacken();
                return true;
            case 53:
                return Keep(segment, Jbig2Table.Parse(data, _context));
            default:
                return true; // ends of stripes, profiles and comments change nothing
        }
    }

    private bool Keep(Segment segment, object? made)
    {
        if (made is not null) _made[segment.Number] = made;
        return made is not null;
    }

    /// <summary>All that a segment needs of one kind, in the order in which it names them.</summary>
    private List<T> Needed<T>(Segment segment) where T : class
    {
        var list = new List<T>();
        foreach (var number in segment.Needs)
            if (_made.TryGetValue(number, out var made) && made is T wanted) list.Add(wanted);
        return list;
    }

    /// <summary>Where on the page a region belongs and how it is laid over it (7.4.1).</summary>
    private readonly record struct Place(uint Width, uint Height, uint X, uint Y, Jbig2Operator How);

    /// <summary>Reads what a region shows. False when it is damaged; then the picture has what came before that, or is null.</summary>
    private delegate bool RegionReader(Segment segment, Place place, ReadOnlySpan<byte> data, out Jbig2Picture? picture);

    /// <summary>Reads a region and draws it, or keeps it when it is of the type that waits for a refinement.</summary>
    private bool Region(Segment segment, ReadOnlySpan<byte> data, int waits, RegionReader read)
    {
        if (data.Length < 17) return false;
        var place = new Place(BinaryPrimitives.ReadUInt32BigEndian(data), BinaryPrimitives.ReadUInt32BigEndian(data[4..]), BinaryPrimitives.ReadUInt32BigEndian(data[8..]),
            BinaryPrimitives.ReadUInt32BigEndian(data[12..]), (Jbig2Operator)Math.Min(data[16] & 7, (int)Jbig2Operator.Replace));
        var good = read(segment, place, data[17..], out var picture);
        if (picture is null) return false;
        if (segment.Type == waits) _made[segment.Number] = picture;
        else
        {
            Draw(Page, picture, place.X, place.Y, place.How);
            _drawn = true;
        }
        return good;
    }

    /// <summary>A new picture, null when it is larger than anything honest would be.</summary>
    private Jbig2Picture? New(long width, long height)
    {
        if (width is < 0 or > LongestSide || height is < 0 or > LongestSide || (width + 7) / 8 * height > _context.LargestPart || !Spend(width * height)) return null;
        _context.Unpacked((width + 7) / 8 * height + 64);
        return new((int)width, (int)height);
    }

    /// <summary>Decodes a picture from its neighbours, see <see cref="Jbig2Pixels.Direct"/>. False when it would cost too much, where pixels that have to be fetched one by one count four times, or when the data end too soon.</summary>
    private bool Direct(ref Jbig2Arithmetic coder, byte[] states, Jbig2Picture picture, int template, bool typical, sbyte[] places, Jbig2Picture? skip = null)
    {
        if ((skip is not null || Jbig2Pixels.Moved(template, places) != 0) && !Spend(3L * picture.Width * picture.Height)) return false;
        return Jbig2Pixels.Direct(ref coder, states, picture, template, typical, places, skip, _context);
    }

    /// <summary>Makes a better version of a picture, see <see cref="Jbig2Pixels.Refine"/>. False when it would cost too much, or when the data end too soon.</summary>
    private bool Refine(ref Jbig2Arithmetic coder, byte[] states, Jbig2Picture picture, int template, bool typical, sbyte[] places, Jbig2Picture old, long dx = 0, long dy = 0)
    {
        if (!Spend(3L * picture.Width * picture.Height)) return false;
        return Jbig2Pixels.Refine(ref coder, states, picture, template, typical, places, old, dx, dy, _context);
    }

    private bool Spend(long pixels) => (_pixels -= pixels) >= 0;

    private void Draw(Jbig2Picture on, Jbig2Picture picture, long x, long y, Jbig2Operator how)
    {
        _context.Work(1 + (4L + Math.Min(on.Stride, picture.Stride)) * Math.Min(on.Height, picture.Height) / 16);
        on.Draw(picture, x, y, how);
    }

    /// <summary>States for the arithmetic coder, all at the beginning.</summary>
    private byte[] States(int count)
    {
        _context.Work(count / 256);
        return new byte[count];
    }

    /// <summary>Takes the numbers that say where the movable pixels of a template lie.</summary>
    private static bool Places(ref ReadOnlySpan<byte> data, int count, out sbyte[] places)
    {
        places = new sbyte[count];
        if (data.Length < count) return false;
        for (var i = 0; i < count; i++) places[i] = (sbyte)data[i];
        data = data[count..];
        return true;
    }

    /// <summary>How many bits it takes to tell so many things apart.</summary>
    private static int BitsFor(long count) => count <= 1 ? 0 : 64 - BitOperations.LeadingZeroCount((ulong)count - 1);

    /// <summary>A generic region (7.4.6).</summary>
    private bool ReadDirect(Place place, ReadOnlySpan<byte> data, bool open, out Jbig2Picture? picture)
    {
        picture = null;
        if (data.IsEmpty) return false;
        var flags = data[0];
        data = data[1..];
        long height = place.Height;
        if (open && data.Length >= 4)
        {
            height = Math.Min(height, BinaryPrimitives.ReadUInt32BigEndian(data[^4..]));
            data = data[..^4];
        }
        var fax = (flags & 1) != 0;
        var template = flags >> 1 & 3;
        sbyte[] places = [];
        if (!fax && ((flags & 16) != 0 || !Places(ref data, Jbig2Pixels.Places(template), out places))) return false; // bit 4 is a template of a later edition, for colours
        picture = New(place.Width, height);
        if (picture is null) return false;
        if (fax)
        {
            CcittFax.DecodeInto(data, picture.Bytes, picture.Width, picture.Height, _context, out _);
            return true;
        }
        var coder = new Jbig2Arithmetic(data);
        return Direct(ref coder, States(Jbig2Pixels.States(template)), picture, template, (flags & 8) != 0, places);
    }

    /// <summary>A refinement region (7.4.7): a better version of an earlier region, or of what the page shows there.</summary>
    private bool ReadRefinement(Segment segment, Place place, ReadOnlySpan<byte> data, out Jbig2Picture? picture)
    {
        picture = null;
        if (data.IsEmpty) return false;
        var flags = data[0];
        data = data[1..];
        var template = flags & 1;
        if (!Places(ref data, template == 0 ? 4 : 0, out var places)) return false;
        var earlier = Needed<Jbig2Picture>(segment);
        if (earlier.Count == 0 && segment.Needs.Length > 0 || New(place.Width, place.Height) is not { } better) return false;
        var old = earlier.Count > 0 ? earlier[0] : New(place.Width, place.Height);
        if (old is null) return false;
        if (earlier.Count == 0) Draw(old, Page, -(long)place.X, -(long)place.Y, Jbig2Operator.Replace);
        var coder = new Jbig2Arithmetic(data);
        picture = better;
        return Refine(ref coder, States(Jbig2Pixels.RefinementStates), better, template, (flags & 2) != 0, places, old);
    }

    /// <summary>Small pictures of the same size, from which greys are made.</summary>
    private sealed record Patterns(Jbig2Picture[] Items);

    /// <summary>A pattern dictionary (7.4.4, 6.7): all patterns side by side in one picture.</summary>
    private Patterns? ReadPatterns(ReadOnlySpan<byte> data)
    {
        if (data.Length < 7) return null;
        int flags = data[0], width = data[1], height = data[2], template = flags >> 1 & 3;
        var count = BinaryPrimitives.ReadUInt32BigEndian(data[3..]) + 1L;
        data = data[7..];
        if (width == 0 || height == 0 || New(count * width, height) is not { } all) return null;
        if ((flags & 1) != 0) CcittFax.DecodeInto(data, all.Bytes, all.Width, all.Height, _context, out _);
        else
        {
            var places = (sbyte[])Jbig2Pixels.UsualPlaces(template).Clone();
            (places[0], places[1]) = ((sbyte)-width, 0);
            var coder = new Jbig2Arithmetic(data);
            if (!Direct(ref coder, States(Jbig2Pixels.States(template)), all, template, false, places)) return null;
        }
        var items = new Jbig2Picture[count];
        for (var i = 0; i < items.Length; i++)
        {
            if (New(width, height) is not { } item) return null;
            Draw(item, all, -(long)i * width, 0, Jbig2Operator.Replace);
            items[i] = item;
        }
        return new(items);
    }

    /// <summary>A halftone region (7.4.5, 6.6): a small grey picture, each value of which stands for a pattern on a grid that may be turned.</summary>
    private bool ReadHalftone(Segment segment, Place place, ReadOnlySpan<byte> data, out Jbig2Picture? picture)
    {
        picture = null;
        if (data.Length < 21 || Needed<Patterns>(segment) is not [var patterns, ..]) return false;
        var flags = data[0];
        long columns = BinaryPrimitives.ReadUInt32BigEndian(data[1..]), rows = BinaryPrimitives.ReadUInt32BigEndian(data[5..]);
        long left = BinaryPrimitives.ReadInt32BigEndian(data[9..]), top = BinaryPrimitives.ReadInt32BigEndian(data[13..]);
        long stepX = BinaryPrimitives.ReadUInt16BigEndian(data[17..]), stepY = BinaryPrimitives.ReadUInt16BigEndian(data[19..]);
        data = data[21..];
        var template = flags >> 1 & 3;
        var how = (Jbig2Operator)Math.Min(flags >> 4 & 7, (int)Jbig2Operator.Replace);
        if (columns > LongestSide || rows > LongestSide || !Spend(columns * rows * 4) || New(place.Width, place.Height) is not { } drawn) return false;
        if ((flags & 0x80) != 0) drawn.Blacken();
        picture = drawn;
        var items = patterns.Items;
        long X(int column, int row) => left + row * stepY + column * stepX >> 8;
        long Y(int column, int row) => top + row * stepX - column * stepY >> 8;

        Jbig2Picture? skip = null;
        if ((flags & 8) != 0)
        {
            skip = New(columns, rows);
            if (skip is null) return false;
            for (var row = 0; row < rows; row++)
            {
                _context.Work(1 + columns / 8);
                for (var column = 0; column < columns; column++)
                {
                    long x = X(column, row), y = Y(column, row);
                    if (x + items[0].Width <= 0 || x >= drawn.Width || y + items[0].Height <= 0 || y >= drawn.Height)
                        skip.Bytes[row * skip.Stride + (column >> 3)] |= (byte)(0x80 >> (column & 7));
                }
            }
        }

        // The grey values bit by bit, the highest first; each bit is written as the difference from the one above it (annex C).
        _context.Unpacked(columns * rows * sizeof(int));
        var values = new int[columns * rows];
        var coder = new Jbig2Arithmetic(data);
        var states = States(Jbig2Pixels.States(template));
        Jbig2Picture? before = null;
        for (var bit = BitsFor(items.Length); bit > 0; bit--)
        {
            if (New(columns, rows) is not { } plane) return false;
            if ((flags & 1) != 0)
            {
                CcittFax.DecodeInto(data, plane.Bytes, plane.Width, plane.Height, _context, out var used);
                data = data[used..];
            }
            else if (!Direct(ref coder, states, plane, template, false, Jbig2Pixels.UsualPlaces(template), skip)) return false;
            if (before is not null) Draw(plane, before, 0, 0, Jbig2Operator.Xor);
            before = plane;
            _context.Work(values.Length / 16);
            for (int row = 0, at = 0; row < plane.Height; row++)
            {
                var line = plane.Row(row);
                for (var column = 0; column < plane.Width; column++, at++) values[at] = values[at] << 1 | line[column >> 3] >> (7 - (column & 7)) & 1;
            }
        }

        for (int row = 0, at = 0; row < rows; row++)
            for (var column = 0; column < columns; column++, at++)
                Draw(drawn, items[Math.Min(values[at], items.Length - 1)], X(column, row), Y(column, row), how);
        return true;
    }
}
