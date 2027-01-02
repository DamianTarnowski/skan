using System.Buffers.Binary;
using System.Text;
using Skan.Tests.Mail;

namespace Skan.Tests.Office;

/// <summary>Builds small presentations of PowerPoint 97–2003 for the tests, record by record as [MS-PPT] and [MS-ODRAW] describe them.</summary>
internal sealed class Deck
{
    private readonly List<(byte[] Slide, byte[] Texts, byte[]? Notes)> _slides = [];

    /// <summary>Records in the document itself: links, numbers, what is printed on every slide.</summary>
    public byte[] Document { get; init; } = [];

    /// <summary>Shapes and styles of the master.</summary>
    public byte[] Master { get; init; } = [];
    public byte[] MasterShapes { get; init; } = [];
    public byte[] Pictures { get; init; } = [];
    public string? Password { get; init; }

    /// <summary>Adds a slide with its shapes, the records beside them, the texts that stand in the list of slides, and the shapes on its notes.</summary>
    public Deck Slide(byte[] shapes, byte[]? more = null, byte[]? texts = null, byte[]? notes = null, int flags = 7)
    {
        var number = _slides.Count;
        byte[] about = Record(0x03EF, 2, U32(0), new byte[8], U32(0x80000000), U32(notes is null ? 0 : 0x1000u + (uint)number), U16(flags), U16(0));
        _slides.Add((Group(0x03EE, 0, about, Drawing(shapes), Scheme(0xFFFFFF, 0), more ?? []), texts ?? [], notes is null ? null : Group(0x03F0, 0, Drawing(notes), Scheme(0xFFFFFF, 0))));
        return this;
    }

    /// <summary>The stream with the slides, and where the last list of changes is in it.</summary>
    public (byte[] Stream, int Edit) Stream(byte[]? before = null, uint edit = 0)
    {
        var stream = new List<byte>(before ?? []);
        var places = new List<uint>();
        var things = new List<byte[]>();
        var master = Group(0x03F8, 0, Record(0x03EF, 2, new byte[24]), Master, Drawing(MasterShapes), Scheme(0xFFFFFF, 0));
        uint Place(int index) => (uint)(3 + index * 2);
        byte[] Listed(int kind, IEnumerable<(uint Place, uint Id, byte[] Texts)> all) => Group(0x0FF0, kind, [.. all.SelectMany(a => (byte[])[.. Record(0x03F3, 0, U32(a.Place), U32(0), U32(0), U32(a.Id), U32(0)), .. a.Texts])]);
        things.Add(Group(0x03E8, 0, Record(0x03E9, 1, U32(5760), U32(4320), new byte[24], U16(1), U16(0), new byte[4]), Document,
            Listed(1, [(2u, 0x80000000u, [])]), Listed(0, _slides.Select((s, i) => (Place(i), 256u + (uint)i, s.Texts))), Listed(2, _slides.Select((_, i) => (Place(i) + 1, 0x1000u + (uint)i, (byte[])[])))));
        things.Add(master);
        foreach (var (slide, _, notes) in _slides)
        {
            things.Add(slide);
            things.Add(notes ?? Group(0x03F0, 0));
        }
        uint session = 0;
        if (Password is not null)
        {
            var (info, block) = Locked.Rc4(Password, 128);
            for (var i = 0; i < things.Count; i++) things[i] = block(i + 1, things[i]);
            things.Add(Group(0x2F14, 0, info));
            session = (uint)things.Count;
        }
        foreach (var thing in things)
        {
            places.Add((uint)stream.Count);
            stream.AddRange(thing);
        }
        var directory = (uint)stream.Count;
        stream.AddRange(Record(0x1772, 0, U32((uint)places.Count << 20 | 1), [.. places.SelectMany(U32)]));
        var at = stream.Count;
        stream.AddRange(Record(0x0FF5, 0, U32(0), U32(0x03000000), U32(edit), U32(directory), U32(1), U32((uint)places.Count + 1), U32(0), session == 0 ? [] : U32(session)));
        return ([.. stream], at);
    }

    public byte[] Build()
    {
        var (stream, edit) = Stream();
        return Wrap(stream, edit, Pictures, Password is not null);
    }

    public static byte[] Wrap(byte[] stream, int edit, byte[]? pictures = null, bool isLocked = false)
    {
        var root = new MsgFile.Folder();
        root.Items["Current User"] = Record(0x0FF6, 0, U32(20), U32(isLocked ? 0xF3D1C4DF : 0xE391C05F), U32((uint)edit), U16(0), U16(0x03F4), [3, 0], U16(0));
        root.Items["PowerPoint Document"] = stream;
        if (pictures is { Length: > 0 }) root.Items["Pictures"] = pictures;
        return MsgFile.Build(root);
    }

    public static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];

    public static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    public static byte[] Record(int type, int head, params byte[][] parts)
    {
        var length = parts.Sum(p => p.Length);
        return [.. U16(head), .. U16(type), .. U32((uint)length), .. parts.SelectMany(p => p)];
    }

    /// <summary>A record that holds others.</summary>
    public static byte[] Group(int type, int instance, params byte[][] parts) => Record(type, instance << 4 | 15, parts);

    public static byte[] String(string text, int instance = 0) => Record(0x0FBA, instance << 4, Encoding.Unicode.GetBytes(text));

    private static byte[] Scheme(int paper, int ink) => Record(0x07F0, 1 << 4, Colour(paper), Colour(ink), new byte[24]);

    private static byte[] Colour(int rgb) => [(byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 0];

    private static byte[] Drawing(byte[] shapes)
    {
        byte[] first = Group(0xF004, 0, Record(0xF009, 1, new byte[16]), Record(0xF00A, 2, U32(1), U32(5)));
        return Group(0x040C, 0, Group(0xF002, 0, Record(0xF008, 0, new byte[8]), Group(0xF003, 0, first, shapes),
            // The background, in the first colour of the scheme.
            Group(0xF004, 0, Record(0xF00A, 2, U32(1), U32(0xC00)), Set((0x0181, 0x08000000), (0x01BF, 0x100010)))));
    }

    /// <summary>A shape with a place in points.</summary>
    public static byte[] Shape(byte[]? text = null, int place = 0, int left = 50, int top = 50, int right = 300, int bottom = 100, int kind = 202, int flags = 0xA00, byte[]? set = null, byte[]? data = null, bool isChild = false) =>
        Group(0xF004, 0, Record(0xF00A, kind << 4 | 2, U32(2), U32((uint)flags)), set ?? Set((0x01BF, 0x100000)),
            isChild ? Record(0xF00F, 0, U32((uint)left * 8), U32((uint)top * 8), U32((uint)right * 8), U32((uint)bottom * 8)) : Record(0xF010, 0, U16(top * 8), U16(left * 8), U16(right * 8), U16(bottom * 8)),
            Group(0xF011, 0, place == 0 ? [] : Record(0x0BC3, 0, U32(0), [(byte)place, 0, 0, 0]), data ?? []), text is null ? [] : Group(0xF00D, 0, text));

    /// <summary>Properties of a shape.</summary>
    public static byte[] Set(params (int Name, uint Value)[] all) => Record(0xF00B, all.Length << 4 | 3, [.. all.SelectMany(a => (byte[])[.. U16(a.Name), .. U32(a.Value)])]);

    public static byte[] Set(int name, byte[] value) => Record(0xF00B, 1 << 4 | 3, U16(name | 0x8000), U32((uint)value.Length), value);

    /// <summary>A text: 0 title, 1 body, 2 notes, 4 any other.</summary>
    public static byte[] Text(string text, int type = 4, byte[]? styles = null, params byte[][] more) =>
        [.. Record(0x0F9F, 0, U32((uint)type)), .. text.Any(c => c > 255) ? Record(0x0FA0, 0, Encoding.Unicode.GetBytes(text)) : Record(0x0FA8, 0, Encoding.Latin1.GetBytes(text)), .. styles ?? [], .. more.SelectMany(m => m)];

    public static byte[] Styles(byte[][] paragraphs, params byte[][] runs) => Record(0x0FA1, 0, [.. paragraphs.SelectMany(p => p), .. runs.SelectMany(r => r)]);

    public static byte[] Paragraph(int length, int level = 0, bool? bullet = null) => [.. U32((uint)length), .. U16(level), .. bullet is null ? U32(0) : (byte[])[.. U32(1), .. U16(bullet.Value ? 1 : 0)]];

    /// <summary>Letters: 1 bold, 2 italic, and above them the group for numbering.</summary>
    public static byte[] Run(int length, int style = 0, int? size = null, int? colour = null, int raised = 0, int more = 0)
    {
        var masks = (style != 0 || more != 0 ? 0x3C03u : 0) | (size is null ? 0 : 1u << 17) | (colour is null ? 0 : 1u << 18) | (raised == 0 ? 0 : 1u << 19);
        return [.. U32((uint)length), .. U32(masks), .. (masks & 3) != 0 ? U16(style | more << 10) : [], .. size is { } s ? U16(s) : [], .. colour is { } c ? (byte[])[.. Colour(c)[..3], 0xFE] : [], .. raised != 0 ? U16(raised) : []];
    }

    /// <summary>What the levels of a kind of text are like: whether they have bullets.</summary>
    public static byte[] Levels(int type, params bool?[] bullets) =>
        Record(0x0FA3, type << 4, U16(bullets.Length), [.. bullets.SelectMany((b, i) => (byte[])[.. type >= 5 ? U16(i) : [], .. b is null ? U32(0) : [.. U32(1), .. U16(b.Value ? 1 : 0)], .. U32(0)])]);

    /// <summary>Data that newer versions put beside a slide, a shape or the document.</summary>
    public static byte[] Tag(string version, params byte[][] data) => Group(0x1388, 0, Group(0x138A, 0, String("___PPT" + version), Record(0x138B, 0, data)));

    /// <summary>How a paragraph is numbered, or that it is not.</summary>
    public static byte[] Numbered(int? scheme, int first = 1) => [.. scheme is { } s ? (byte[])[.. U32(3 << 24), .. U16(1), .. U16(s), .. U16(first)] : U32(0), .. U32(0), .. U32(0)];
}
