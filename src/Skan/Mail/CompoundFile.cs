using System.Buffers.Binary;
using System.Text;
using Skan.Reading;

namespace Skan.Mail;

/// <summary>A folder or a file inside a compound file.</summary>
internal sealed record CompoundEntry(int Id, string Name, byte Type, uint Left, uint Right, uint Child, uint Start, long Size)
{
    public bool IsStorage => Type is 1 or 5;
    public bool IsStream => Type == 2;

    /// <summary>Whether it has this name. The size of the letters does not count in a compound file ([MS-CFB] 2.6.4), and some programs write them all large or all small.</summary>
    public bool Is(string name) => Name.Equals(name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The container of old Office files and of Outlook mails ([MS-CFB]): a file system in a file, with sectors chained by a table. Chains may run in circles and many files may point at the same
/// sectors, so every chain is watched and every byte handed out is counted.
/// </summary>
internal sealed class CompoundFile
{
    private const uint LastSector = 0xFFFFFFFA;
    private const int HeaderSize = 512, EntrySize = 128, SmallSector = 64, SmallFile = 4_096, MostEntries = 1_000_000;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly ReadContext _context;
    private readonly int _sector;
    private readonly uint[] _next;
    private readonly uint[] _nextSmall;
    private readonly byte[] _small;
    private readonly List<CompoundEntry> _entries = [];

    /// <exception cref="ReadStopped">The file is damaged beyond reading.</exception>
    public CompoundFile(ReadOnlyMemory<byte> data, ReadContext context)
    {
        (_data, _context) = (data, context);
        var d = data.Span;
        if (d.Length < HeaderSize || !d.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1])) throw ReadStopped.Damaged("The file ends before its header does.");
        var shift = BinaryPrimitives.ReadUInt16LittleEndian(d[0x1E..]);
        if (shift is not (9 or 12)) throw ReadStopped.Damaged("The file names a size of sectors that does not exist.");
        _sector = 1 << shift;
        _next = Table(d);
        var directory = Chain(U32(d, 0x30), long.MaxValue, "The list of files in the mail");
        for (var at = 0; at + EntrySize <= directory.Length && _entries.Count < MostEntries; at += EntrySize)
        {
            context.Work();
            _entries.Add(Entry(directory.AsSpan(at, EntrySize), _entries.Count, shift == 9));
        }
        if (_entries.Count == 0 || _entries[0].Type != 5) throw ReadStopped.Damaged("The file has no list of what is in it.");
        _small = Root.Size > 0 ? Chain(Root.Start, Math.Min(Root.Size, data.Length), "The part for small files") : [];
        var table = Chain(U32(d, 0x3C), Math.Min(data.Length, (long)U32(d, 0x40) * _sector), "The table of small files");
        _nextSmall = new uint[table.Length / 4];
        for (var i = 0; i < _nextSmall.Length; i++) _nextSmall[i] = U32(table, i * 4);
    }

    public CompoundEntry Root => _entries[0];

    /// <summary>What lies directly in a folder. The names form a tree, which is walked without trusting it to be one.</summary>
    public List<CompoundEntry> Children(CompoundEntry storage)
    {
        var children = new List<CompoundEntry>();
        var seen = new HashSet<uint>();
        var open = new Stack<uint>();
        open.Push(storage.Child);
        while (open.TryPop(out var id))
        {
            _context.Work();
            if (id == 0 || id >= (uint)_entries.Count || !seen.Add(id)) continue;
            var entry = _entries[(int)id];
            if (entry.Type is 1 or 2) children.Add(entry);
            open.Push(entry.Left);
            open.Push(entry.Right);
        }
        return children;
    }

    /// <summary>The bytes of a file; those that could be read, with a warning, when its chain is broken.</summary>
    public byte[] Read(CompoundEntry stream)
    {
        if (!stream.IsStream || stream.Size <= 0) return [];
        if (stream.Size > _data.Length)
        {
            _context.Warn(WarningKind.Damaged, "A part of the file says it is larger than the file.");
            return [];
        }
        return stream.Size < SmallFile ? Small(stream.Start, (int)stream.Size) : Chain(stream.Start, stream.Size, "A part of the file");
    }

    private static CompoundEntry Entry(ReadOnlySpan<byte> entry, int id, bool old)
    {
        var length = Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(entry[64..]) - 2, 0, 62) & ~1;
        var size = old ? U32(entry, 120) : (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(entry[120..]), long.MaxValue);
        return new(id, Encoding.Unicode.GetString(entry[..length]), entry[66], U32(entry, 68), U32(entry, 72), U32(entry, 76), U32(entry, 116), size);
    }

    /// <summary>For every sector the one after it. Where this table itself lies is written in the header and, for large files, in a chain of its own.</summary>
    private uint[] Table(ReadOnlySpan<byte> d)
    {
        var count = Math.Min(U32(d, 0x2C), (uint)(d.Length / _sector));
        var places = new List<uint>();
        for (var i = 0; i < 109 && places.Count < count; i++) places.Add(U32(d, 0x4C + i * 4));
        var more = U32(d, 0x44);
        for (var steps = 0; places.Count < count && more <= LastSector && Offset(more) is { } offset && steps <= d.Length / _sector; steps++)
        {
            _context.Work();
            if (offset + _sector > d.Length) break;
            for (var i = 0; i < _sector / 4 - 1 && places.Count < count; i++) places.Add(U32(d, offset + i * 4));
            more = U32(d, offset + _sector - 4);
        }
        _context.Unpacked((long)places.Count * _sector);
        var next = new uint[places.Count * (_sector / 4)];
        Array.Fill(next, uint.MaxValue);
        for (var i = 0; i < places.Count; i++)
        {
            if (places[i] > LastSector || Offset(places[i]) is not { } offset) continue;
            var sector = d.Slice(offset, Math.Min(_sector, d.Length - offset));
            for (var j = 0; j + 4 <= sector.Length; j += 4) next[i * (_sector / 4) + j / 4] = U32(sector, j);
        }
        return next;
    }

    private int? Offset(uint sector) => (sector + 1L) * _sector is var offset && offset < _data.Length ? (int)offset : null;

    private byte[] Chain(uint start, long size, string what)
    {
        // Watching for a circle takes no memory: one marker waits, and moves on after twice as many steps each time.
        uint sector = start, waiting = start;
        long length = 0, steps = 0, limit = 2;
        var pieces = new List<int>();
        var circle = false;
        while (length < size && sector <= LastSector)
        {
            _context.Work();
            if (Offset(sector) is not { } offset || sector >= (uint)_next.Length) break;
            pieces.Add(offset);
            length += _sector;
            sector = _next[sector];
            if (circle = sector == waiting) break;
            if (++steps < limit) continue;
            (steps, limit, waiting) = (0, limit * 2, sector);
        }
        if (circle || size != long.MaxValue ? length < size : sector < LastSector) _context.Warn(WarningKind.Damaged, what + " is broken off or runs in a circle.");
        length = Math.Min(length, size);
        _context.Unpacked(length);
        var bytes = new byte[length];
        var written = 0;
        foreach (var offset in pieces)
        {
            var piece = _data.Span.Slice(offset, (int)Math.Min(Math.Min(_sector, _data.Length - offset), length - written));
            piece.CopyTo(bytes.AsSpan(written));
            written += piece.Length;
        }
        return bytes;
    }

    private byte[] Small(uint sector, int size)
    {
        _context.Unpacked(size);
        var bytes = new byte[size];
        Span<uint> seen = stackalloc uint[SmallFile / SmallSector];
        for (var written = 0; written < size; written += SmallSector, sector = _nextSmall[sector])
        {
            _context.Work();
            var offset = (long)sector * SmallSector;
            var count = written / SmallSector;
            if (sector >= (uint)_nextSmall.Length || offset + Math.Min(SmallSector, size - written) > _small.Length || seen[..count].Contains(sector))
            {
                _context.Warn(WarningKind.Damaged, "A part of the file is broken off or runs in a circle.");
                return bytes[..written];
            }
            seen[count] = sector;
            _small.AsSpan((int)offset, Math.Min(SmallSector, size - written)).CopyTo(bytes.AsSpan(written));
        }
        return bytes;
    }

    private static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
