using System.Buffers.Binary;
using System.Text;
using Skan.Tests.Mail;

namespace Skan.Tests.Office;

/// <summary>Builds small Excel 97 workbooks for the tests, record by record as [MS-XLS] describes them.</summary>
internal sealed class XlsFile
{
    // Here a mistake in a reader must show, and not turn into a refusal.
    static XlsFile() => Skan.Reading.Readers.Strict = true;

    private readonly List<(string Name, byte[] Records, int State, int Kind)> _sheets = [];

    /// <summary>Records of the workbook itself: styles, texts, names.</summary>
    public byte[] Globals { get; init; } = [];

    /// <summary>0x600 for Excel 97 and later, 0x500 for Excel 5 and 95.</summary>
    public int Version { get; init; } = 0x600;

    public XlsFile Sheet(string name, params byte[][] records) => Sheet(name, 0, 0, records);

    public XlsFile Sheet(string name, int state, int kind, params byte[][] records)
    {
        _sheets.Add((name, [.. records.SelectMany(r => r)], state, kind));
        return this;
    }

    /// <summary>The records alone, as they stand in the stream.</summary>
    public byte[] Stream()
    {
        byte[] Begin(int kind) => Record(0x809, U16(Version), U16(kind), new byte[Version == 0x600 ? 12 : 4]);
        var end = Record(0x0A);
        byte[] List(Func<int, uint> place) => [.. Begin(5), .. Globals, .. _sheets.SelectMany((s, i) => Record(0x85, U32(place(i)), [(byte)s.State, (byte)s.Kind, (byte)s.Name.Length], Version == 0x600 ? [0] : [], Encoding.Latin1.GetBytes(s.Name))), .. end];
        var places = new uint[_sheets.Count];
        var at = (uint)List(_ => 0).Length;
        var bodies = new List<byte>();
        for (var i = 0; i < _sheets.Count; i++)
        {
            places[i] = at + (uint)bodies.Count;
            bodies.AddRange([.. Begin(_sheets[i].Kind == 2 ? 0x20 : 0x10), .. _sheets[i].Records, .. end]);
        }
        return [.. List(i => places[i]), .. bodies];
    }

    public byte[] Build() => Wrap(Stream(), Version == 0x600 ? "Workbook" : "Book");

    public static byte[] Wrap(byte[] stream, string name = "Workbook")
    {
        var root = new MsgFile.Folder();
        root.Items[name] = stream;
        return MsgFile.Build(root);
    }

    public static byte[] Record(int type, params byte[][] parts)
    {
        byte[] body = [.. parts.SelectMany(p => p)];
        return [.. U16(type), .. U16(body.Length), .. body];
    }

    public static byte[] U16(int value) => [(byte)value, (byte)(value >> 8)];

    public static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    public static byte[] F64(double value) => BitConverter.GetBytes(value);

    /// <summary>A text with its length in two bytes, one byte for each letter if they all fit.</summary>
    public static byte[] Text(string text) => text.Any(c => c > 255) ? [.. U16(text.Length), 1, .. Encoding.Unicode.GetBytes(text)] : [.. U16(text.Length), 0, .. Encoding.Latin1.GetBytes(text)];

    public static byte[] Place(int row, int column, int style = 0) => [.. U16(row), .. U16(column), .. U16(style)];

    public static byte[] Number(int row, int column, double value, int style = 0) => Record(0x203, Place(row, column, style), F64(value));

    public static byte[] Label(int row, int column, string text, int style = 0) => Record(0x204, Place(row, column, style), Text(text));

    public static byte[] Shared(int row, int column, uint text, int style = 0) => Record(0xFD, Place(row, column, style), U32(text));

    public static byte[] Formula(int row, int column, double value, byte[] steps, byte[]? after = null) => Record(6, Place(row, column), F64(value), new byte[6], U16(steps.Length), steps, after ?? []);

    /// <summary>A formula whose result is a text (0), a truth (1) or an error (2).</summary>
    public static byte[] Formula(int row, int column, int kind, int value, byte[] steps) => Record(6, Place(row, column), [(byte)kind, 0, (byte)value, 0, 0, 0, 0xFF, 0xFF], new byte[6], U16(steps.Length), steps);

    /// <summary>The list of texts in one record.</summary>
    public static byte[] Texts(params string[] texts) => Record(0xFC, U32((uint)texts.Length), U32((uint)texts.Length), [.. texts.SelectMany(Text)]);

    public static byte[] Format(int id, string code) => Record(0x41E, U16(id), Text(code));

    public static byte[] Font(int flags = 0, int weight = 400, int colour = 0x7FFF) => Record(0x31, U16(200), U16(flags), U16(colour), U16(weight), new byte[6], [1, 0, (byte)'F']);

    public static byte[] Style(int font = 0, int format = 0) => Record(0xE0, U16(font), U16(format), new byte[16]);

    public static byte[] Merged(params (int Top, int Bottom, int Left, int Right)[] areas) => Record(0xE5, U16(areas.Length), [.. areas.SelectMany(a => (byte[])[.. U16(a.Top), .. U16(a.Bottom), .. U16(a.Left), .. U16(a.Right)])]);
}
