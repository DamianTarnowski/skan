using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>Pictures of a Word 97–2003 file ([MS-ODRAW]): those that stand in the text like a letter, and those that float over it.</summary>
internal sealed class DocDrawings
{
    private const int Deepest = 32, Longest = 100_000;
    private const int Drawing = 0xF002, Shapes = 0xF003, Shape = 0xF004, Entry = 0xF007, Named = 0xF00A, Settings = 0xF00B, MoreSettings = 0xF122, FirstPicture = 0xF01A, LastPicture = 0xF02A;

    internal sealed class Found
    {
        public int Id { get; set; }
        public string? Description { get; set; }
        public int Picture { get; set; }
    }

    private readonly DocFile _file;
    private readonly ReadContext _context;
    private readonly Dictionary<int, Found> _floating = [];
    private readonly List<(int At, int Length)> _store = []; // where the bytes of the pictures that float lie

    public DocDrawings(DocFile file, ReadContext context)
    {
        (_file, _context) = (file, context);
        var part = file.Part(DocFile.Drawings);
        if (part.IsEmpty) return;
        Walk(part, 0, null, true);
    }

    /// <summary>The picture of a shape that floats; null when the shape is none.</summary>
    public Picture? Floating(int shape, BlockRole role)
    {
        if (!_floating.TryGetValue(shape, out var found) || found is { Picture: 0, Description: null }) return null;
        var bytes = _context.Options.PictureData && found.Picture > 0 && found.Picture <= _store.Count && _store[found.Picture - 1] is (var at and >= 0, var length and > 0) && at < _file.Word.Length
            ? Bytes(_file.Word.Slice(at, Math.Min(length, _file.Word.Length - at)), _context) : null;
        return Made(found.Description, bytes, role, _context);
    }

    /// <summary>The picture that is written at a place among the data; null when there is none.</summary>
    public Picture? Inline(int place, BlockRole role)
    {
        var data = _file.Data;
        if (place < 0 || place > data.Length - 68) return null;
        data = data[place..];
        int length = DocFile.I32(data, 0), start = DocFile.U16(data, 4);
        if (length < start || length > data.Length) return null;
        if (DocFile.U16(data, 6) == 0x66 && start < length) start += 1 + data[start]; // the name of the file it came from
        if (start > length) return null;
        var found = new Found();
        var bytes = Walk(data[start..length], 0, found, false);
        return Made(found.Description, _context.Options.PictureData && bytes is var (at, size) && size > 0 ? Bytes(data.Slice(start + at, size), _context) : null, role, _context);
    }

    internal static Picture Made(string? description, byte[]? bytes, BlockRole role, ReadContext context)
    {
        if (description is not null) context.Characters(description.Length);
        var picture = new Picture { Description = description, Role = role };
        if (bytes is null) return picture;
        var (type, width, height) = Embedded.Kind(bytes);
        return picture with { Data = bytes, ContentType = type, PixelWidth = width, PixelHeight = height };
    }

    /// <summary>Goes through records in records. Gives the place of the first picture among them.</summary>
    private (int At, int Length) Walk(ReadOnlySpan<byte> data, int depth, Found? shape, bool floating)
    {
        var picture = (0, 0);
        for (var at = 0; at + 8 <= data.Length;)
        {
            _context.Work(2);
            int head = DocFile.U16(data, at), type = DocFile.U16(data, at + 2), length = (int)Math.Min(DocFile.U32(data, at + 4), (uint)(data.Length - at - 8));
            var body = data.Slice(at + 8, length);
            if (type is Settings or MoreSettings) { if (shape is not null) Set(body, head >> 4, shape, _context); }
            else if (type == Named) { if (shape is not null) shape.Id = DocFile.I32(body, 0); }
            else if (type == Entry && floating) _store.Add((DocFile.I32(body, 28), DocFile.I32(body, 20)));
            else if (type is >= FirstPicture and <= LastPicture || type == Entry)
            {
                if (picture.Item2 == 0) picture = (at, 8 + length);
            }
            else if (type == Shape && floating)
            {
                var found = new Found();
                if (depth < Deepest) Walk(body, depth + 1, found, floating);
                _floating.TryAdd(found.Id, found);
            }
            else if ((head & 15) == 15 && depth < Deepest)
            {
                var (inner, size) = Walk(body, depth + 1, shape, floating);
                if (picture.Item2 == 0 && size > 0) picture = (at + 8 + inner, size);
            }
            at += 8 + length;
            // Between the drawings of the text and of the headers stands one byte that is no record.
            if (depth == 0 && floating && at + 9 <= data.Length && DocFile.U16(data, at + 2) != Drawing && DocFile.U16(data, at + 3) == Drawing) at++;
        }
        return picture;
    }

    /// <summary>Reads the description and the number of the picture. The long values come after the table, in its order.</summary>
    internal static void Set(ReadOnlySpan<byte> data, int count, Found shape, ReadContext context)
    {
        var after = (long)count * 6;
        context.Work(count);
        for (var i = 0; i < count && (i + 1) * 6 <= data.Length; i++)
        {
            int name = DocFile.U16(data, i * 6);
            var value = DocFile.U32(data, i * 6 + 2);
            if (name == 0x4104) shape.Picture = (int)Math.Min(value, int.MaxValue);
            if ((name & 0x8000) == 0) continue;
            if ((name & 0x3FFF) == 0x0381 && after + value <= data.Length && value <= Longest)
                shape.Description = Encoding.Unicode.GetString(data.Slice((int)after, (int)value)).Trim('\0', ' ', '\r', '\n') is { Length: > 0 } text ? text : null;
            after += value;
        }
    }

    /// <summary>The bytes of a picture without the record around them; null for drawings of Windows, which are packed and no program here could show them.</summary>
    internal static byte[]? Bytes(ReadOnlySpan<byte> record, ReadContext context)
    {
        for (var depth = 0; depth < 2 && record.Length > 8; depth++)
        {
            int head = DocFile.U16(record, 0), type = DocFile.U16(record, 2), length = (int)Math.Min(DocFile.U32(record, 4), (uint)(record.Length - 8));
            var body = record.Slice(8, length);
            if (type == Entry)
            {
                if (body.Length <= 36 || body.Length <= 36 + body[33]) return null;
                record = body[(36 + body[33])..];
                continue;
            }
            if (type is not (0xF01D or 0xF01E or 0xF029 or 0xF02A)) return null;
            // One checksum or two, then a byte with no meaning.
            var skip = ((head >> 4) & 1) != 0 ? 33 : 17;
            if (body.Length <= skip) return null;
            context.Unpacked(body.Length);
            return body[skip..].ToArray();
        }
        return null;
    }
}
