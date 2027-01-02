using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Skan.Crypt;
using Skan.Reading;

namespace Skan.Office;

/// <summary>What one part of a package says about another.</summary>
/// <param name="Type">The last word of the type; what stands before it differs between the two dialects of the format.</param>
/// <param name="Target">Path of a part, or an address outside of the package.</param>
/// <param name="External">Whether it is outside; such a thing is never fetched.</param>
internal readonly record struct Relation(string Type, string Target, bool External);

/// <summary>
/// The ZIP file that holds an Office document. It is taken apart here and not by ZipArchive, which trusts the size an entry declares and cuts off what is over it without a word.
/// </summary>
internal sealed class Package
{
    private const int MostParts = 20_000;

    private readonly record struct Entry(long Offset, long Packed, long Size, int Method, bool Encrypted);

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ReadOnlyMemory<byte> _data;
    private readonly ReadContext _context;

    /// <summary>What an OpenDocument file says about the parts that are encrypted.</summary>
    public OdfCrypt? Locks { private get; set; }

    private Package(ReadOnlyMemory<byte> data, ReadContext context) => (_data, _context) = (data, context);

    public static Package Open(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var package = new Package(data, context);
        package.ReadDirectory(data.Span);
        return package;
    }

    private void ReadDirectory(ReadOnlySpan<byte> d)
    {
        var end = d[Math.Max(0, d.Length - 65_557)..].LastIndexOf("PK\x05\x06"u8);
        if (end >= 0) end += Math.Max(0, d.Length - 65_557);
        if (end < 0 || end + 22 > d.Length) throw ReadStopped.Damaged("The end of the file is missing.");
        long size = U32(d, end + 12), start = U32(d, end + 16), last = end;
        if (start == uint.MaxValue && end >= 20 && d[(end - 20)..].StartsWith("PK\x06\x07"u8))
        {
            // ZIP64, which some programs write for small files too.
            var record = BinaryPrimitives.ReadInt64LittleEndian(d[(end - 12)..]);
            if (record < 0 || record > d.Length - 56 || !d[(int)record..].StartsWith("PK\x06\x06"u8)) throw ReadStopped.Damaged("The list of the parts is damaged.");
            size = BinaryPrimitives.ReadInt64LittleEndian(d[((int)record + 40)..]);
            start = BinaryPrimitives.ReadInt64LittleEndian(d[((int)record + 48)..]);
            last = record;
        }
        // Something may stand in front of the archive; then every offset is off by its length.
        var shift = last - size - start;
        if (size < 0 || start < 0 || shift < 0 || !IsDirectory(d, start + shift)) shift = 0;
        if (!IsDirectory(d, start + shift)) throw ReadStopped.Damaged("The list of the parts is damaged.");
        for (var at = (int)(start + shift); at + 46 <= d.Length && d[at..].StartsWith("PK\x01\x02"u8);)
        {
            _context.Work(1 + U16(d, at + 28) / 8);
            if (_entries.Count >= MostParts) throw new ReadStopped(ReadRejection.TooLarge, $"The document has more than {MostParts} parts.");
            int name = U16(d, at + 28), extra = U16(d, at + 30), comment = U16(d, at + 32);
            if (at + 46 + name + extra > d.Length) break;
            long packed = U32(d, at + 20), unpacked = U32(d, at + 24), offset = U32(d, at + 42);
            if (packed == uint.MaxValue || unpacked == uint.MaxValue || offset == uint.MaxValue) Large(d.Slice(at + 46 + name, extra), ref unpacked, ref packed, ref offset);
            var path = Encoding.UTF8.GetString(d.Slice(at + 46, name)).Replace('\\', '/').TrimStart('/');
            _entries.TryAdd(path, new(offset + shift, packed, unpacked, U16(d, at + 10), (U16(d, at + 8) & 1) != 0));
            at += 46 + name + extra + comment;
        }
    }

    private static bool IsDirectory(ReadOnlySpan<byte> d, long at) => at >= 0 && at <= d.Length - 4 && d[(int)at..].StartsWith("PK\x01\x02"u8);

    private static void Large(ReadOnlySpan<byte> extra, ref long unpacked, ref long packed, ref long offset)
    {
        while (extra.Length >= 4)
        {
            int id = U16(extra, 0), size = Math.Min(U16(extra, 2), extra.Length - 4);
            var field = extra.Slice(4, size);
            extra = extra[(4 + size)..];
            if (id != 1) continue;
            Take(ref unpacked, ref field);
            Take(ref packed, ref field);
            Take(ref offset, ref field);
        }

        static void Take(ref long value, ref ReadOnlySpan<byte> field)
        {
            if (value != uint.MaxValue || field.Length < 8) return;
            value = BinaryPrimitives.ReadInt64LittleEndian(field);
            field = field[8..];
        }
    }

    public bool Has(string path) => _entries.ContainsKey(path);

    public IEnumerable<string> Paths => _entries.Keys;

    /// <summary>A part to be read as XML, or null when there is none.</summary>
    public XmlPart? Xml(string? path) => path is not null && Open(path) is { } stream ? new XmlPart(stream, _context) : null;

    /// <summary>A part as it is, or null when there is none.</summary>
    public byte[]? Bytes(string path)
    {
        if (Open(path) is not { } stream) return null;
        using (stream)
        {
            if (stream.Length > _context.LargestPart) throw new ReadStopped(ReadRejection.TooLarge, $"A part of the document takes more than {_context.LargestPart} bytes when unpacked.");
            // The size is only what the file says, so the memory grows with what really comes out.
            var bytes = new byte[Math.Min(stream.Length, 1 << 16)];
            var read = 0;
            try
            {
                for (int n; (n = stream.Read(bytes, read, bytes.Length - read)) > 0;)
                    if ((read += n) == bytes.Length && read < stream.Length) Array.Resize(ref bytes, (int)Math.Min(stream.Length, read * 2L));
                stream.ReadByte(); // notices a part that is longer than it says
                return bytes;
            }
            catch (InvalidDataException)
            {
                _context.Warn(WarningKind.Damaged, "A part of the file is damaged and could not be read to its end.");
                return null;
            }
        }
    }

    /// <summary>The first bytes of a part, for those that only say what the file is; null when there is no such part or it cannot be unpacked.</summary>
    public byte[]? Start(string path)
    {
        if (Open(path) is not { } stream) return null;
        using (stream)
        {
            var bytes = new byte[100];
            try { return bytes[..stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)]; }
            catch (InvalidDataException) { return null; }
        }
    }

    private PartStream? Open(string path)
    {
        if (!_entries.TryGetValue(path, out var entry)) return null;
        if (entry.Encrypted) throw new ReadStopped(ReadRejection.Password, "The file is encrypted with a password; save it without one.");
        var d = _data.Span;
        if (entry.Offset < 0 || entry.Offset > d.Length - 30 || !d[(int)entry.Offset..].StartsWith("PK\x03\x04"u8)) throw ReadStopped.Damaged("A part is not where the list of the parts says.");
        var start = entry.Offset + 30 + U16(d, (int)entry.Offset + 26) + U16(d, (int)entry.Offset + 28);
        if (entry.Packed < 0 || entry.Size < 0 || entry.Packed > d.Length - start) throw ReadStopped.Damaged("A part goes over the end of the file.");
        if (Locks?.Part(path, _data.Span.Slice((int)start, (int)entry.Packed)) is var (plain, size))
        {
            if (size > _context.UnpackedLeft) _context.Unpacked(size);
            return new PartStream(new DeflateStream(Stream(plain), CompressionMode.Decompress), size, _context);
        }
        // A part that says itself that it is too large need not be unpacked up to the limit first. One that lies about its size is caught on the way.
        if (entry.Size > _context.UnpackedLeft) _context.Unpacked(entry.Size);
        var packed = Stream(_data.Slice((int)start, (int)entry.Packed));
        return new PartStream(entry.Method switch
        {
            0 => packed,
            8 => new DeflateStream(packed, CompressionMode.Decompress),
            _ => throw ReadStopped.Unsupported("A part is packed in a way Office does not use."),
        }, entry.Size, _context);
    }

    private static MemoryStream Stream(ReadOnlyMemory<byte> data) =>
        MemoryMarshal.TryGetArray(data, out var array) ? new MemoryStream(array.Array!, array.Offset, array.Count, false) : new MemoryStream(data.ToArray(), false);

    /// <summary>What a part refers to, by the identifiers used in it. An empty path stands for the package itself.</summary>
    public Dictionary<string, Relation> Relations(string path)
    {
        var name = path.LastIndexOf('/') + 1;
        var folder = path[..name];
        var relations = new Dictionary<string, Relation>(StringComparer.Ordinal);
        using var xml = Xml(folder + "_rels/" + path[name..] + ".rels");
        if (xml is null || !xml.Root()) return relations;
        for (var at = xml.Enter(); xml.Next(at);)
        {
            if (xml.Name != "Relationship" || xml["Id"] is not { } id || xml["Target"] is not { Length: > 0 } target) continue;
            var type = xml["Type"] ?? "";
            var external = xml["TargetMode"] == "External";
            // The folder of the part, which is written once, stands before every target.
            if (!external) _context.Held(2L * (folder.Length + target.Length) + 100);
            relations.TryAdd(id, new(type[(type.LastIndexOf('/') + 1)..], external ? target : Resolve(folder, target), external));
        }
        return relations;
    }

    /// <summary>The part with the document itself.</summary>
    public string MainPart(string usual) => Relations("").Values.FirstOrDefault(r => r is { Type: "officeDocument", External: false }).Target is { } main && Has(main) ? main : usual;

    public static string Resolve(string folder, string target)
    {
        target = target.Replace('\\', '/');
        var path = new List<string>();
        foreach (var step in (target.StartsWith('/') ? target : folder + target).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (step == "..") { if (path.Count > 0) path.RemoveAt(path.Count - 1); }
            else if (step != ".") path.Add(step);
        }
        var plain = string.Join('/', path);
        return plain.Contains('%') ? Uri.UnescapeDataString(plain) : plain;
    }

    /// <summary>What the file says about itself, from the parts Office keeps it in.</summary>
    public DocumentInfo Info()
    {
        var info = new DocumentInfo();
        var relations = Relations("");
        using (var core = Xml(relations.Values.FirstOrDefault(r => r.Type == "core-properties").Target ?? "docProps/core.xml"))
            if (core is not null && core.Root()) info = Properties(core, info);
        using (var app = Xml(relations.Values.FirstOrDefault(r => r.Type == "extended-properties").Target ?? "docProps/app.xml"))
            if (app is not null && app.Root())
                for (var at = app.Enter(); app.Next(at);)
                    if (app.Name == "Application") info = info with { Producer = app.Value() };
        return info;
    }

    /// <summary>Reads the elements of Dublin Core and their relatives, which Office and OpenDocument share.</summary>
    public static DocumentInfo Properties(XmlPart xml, DocumentInfo info)
    {
        for (var at = xml.Enter(); xml.Next(at);)
            info = xml.Name switch
            {
                "title" => info with { Title = xml.Value() },
                "creator" => info with { Author = xml.Value() ?? info.Author },
                "initial-creator" => info with { Author = info.Author ?? xml.Value() },
                "subject" => info with { Subject = xml.Value() ?? info.Subject },
                "description" => info with { Subject = info.Subject ?? xml.Value() },
                "keywords" or "keyword" => info with { Keywords = xml.Value() is not { } word ? info.Keywords : info.Keywords is { Length: < 10_000 } others ? others + ", " + word : info.Keywords ?? word },
                "language" => info with { Language = xml.Value() },
                "generator" => info with { Producer = xml.Value() },
                "created" or "creation-date" => info with { Created = Date(xml.Value()) },
                "modified" => info with { Modified = Date(xml.Value()) },
                "date" => info with { Modified = info.Modified ?? Date(xml.Value()) },
                _ => info,
            };
        return info;
    }

    // Only a whole date: one with parts missing would be filled up from today.
    public static DateTimeOffset? Date(string? text) =>
        text is { Length: >= 10 } && text[4] == '-' && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var date) ? date : null;

    private static int U16(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d[at..]);
    private static long U32(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d[at..]);

    /// <summary>Unpacks a part, counts what comes out and turns the file away when that is not as much as the file says.</summary>
    private sealed class PartStream(Stream inner, long size, ReadContext context) : Stream
    {
        private long _left = size;

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            // One byte over the limit is enough to know that it was passed.
            var left = Math.Min(_left, context.UnpackedLeft);
            var most = left < buffer.Length ? (int)left + 1 : buffer.Length;
            var read = inner.Read(buffer[..most]);
            context.Unpacked(read);
            _left -= read;
            if (_left < 0 || read == 0 && _left > 0) throw ReadStopped.Damaged("A part has another size than the file says.");
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length { get; } = size;
        public override long Position { get => Length - _left; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
