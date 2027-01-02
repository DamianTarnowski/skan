using System.IO.Compression;
using System.Text;

namespace Skan.Tests.Office;

/// <summary>Builds small binary workbooks for the tests ([MS-XLSB]).</summary>
internal sealed class XlsbFile
{
    private readonly List<(string Name, int State, byte[] Records, string[] Relations)> _sheets = [];

    /// <summary>Records of the workbook that come before and after the list of sheets.</summary>
    public byte[] Before { get; set; } = [];
    public byte[] After { get; set; } = [];
    public byte[] Styles { get; set; } = [];
    public byte[] Strings { get; set; } = [];
    public List<(string Name, byte[] Bytes)> More { get; } = [];

    /// <param name="name">Name of the sheet.</param>
    /// <param name="records">Its records.</param>
    public XlsbFile Sheet(string name, params byte[][] records) => Sheet(name, 0, [], records);

    public XlsbFile Sheet(string name, int state, string[] relations, params byte[][] records)
    {
        _sheets.Add((name, state, [.. records.SelectMany(r => r)], relations));
        return this;
    }

    /// <summary>A record: its kind and its length in groups of seven bits, and what is in it.</summary>
    public static byte[] Part(int type, params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).ToArray();
        return [.. type < 128 ? (byte[])[(byte)type] : [(byte)(type & 127 | 128), (byte)(type >> 7)], .. Length(body.Length), .. body];
    }

    private static IEnumerable<byte> Length(int length)
    {
        for (; length > 127; length >>= 7) yield return (byte)(length & 127 | 128);
        yield return (byte)length;
    }

    public static byte[] U16(int value) => XlsFile.U16(value);
    public static byte[] U32(uint value) => XlsFile.U32(value);
    public static byte[] F64(double value) => XlsFile.F64(value);

    public static byte[] Wide(string text) => [.. U32((uint)text.Length), .. Encoding.Unicode.GetBytes(text)];

    public static byte[] Row(int row, int height = 300, bool hidden = false, bool own = false) => Part(0, U32((uint)row), U32(0), U16(height), [0, (byte)((hidden ? 0x10 : 0) | (own ? 0x20 : 0)), 0], U32(0));

    public static byte[] Cell(int type, int column, byte[] value, int style = 0) => Part(type, U32((uint)column), U32((uint)style), value);

    public static byte[] Real(int column, double value, int style = 0) => Cell(5, column, F64(value), style);

    public static byte[] Formula(int column, double value, byte[] steps, byte[]? after = null) => Cell(9, column, [.. F64(value), 0, 0, .. U32((uint)steps.Length), .. steps, .. U32((uint)(after?.Length ?? 0)), .. after ?? []]);

    public static byte[] Area(int top, int bottom, int left, int right) => [.. U32((uint)top), .. U32((uint)bottom), .. U32((uint)left), .. U32((uint)right)];

    public static byte[] Text(string text) => Part(19, [0], Wide(text));

    public static byte[] Rich(string text, params (int Place, int Font)[] runs) => [1, .. Wide(text), .. U32((uint)runs.Length), .. runs.SelectMany(r => (byte[])[.. U16(r.Place), .. U16(r.Font)])];

    public static byte[] Font(int weight = 400, int flags = 0, int height = 220, byte[]? colour = null) => Part(43, U16(height), U16(flags), U16(weight), U16(0), new byte[4], colour ?? [6, 1, 0, 0, 0, 0, 0, 255], [0], Wide("F"));

    public static byte[] Style(int format = 0, int font = 0, int fill = 0) => Part(47, U16(0), U16(format), U16(font), U16(fill), new byte[8]);

    public byte[] Build()
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Add(string name, byte[] bytes)
            {
                using var part = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                part.Write(bytes);
            }
            void Xml(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text));
            Xml("_rels/.rels", OfficeFiles.Relations("r1 officeDocument xl/workbook.bin"));
            Xml("xl/_rels/workbook.bin.rels", OfficeFiles.Relations([.. _sheets.Select((_, i) => $"s{i + 1} worksheet worksheets/sheet{i + 1}.bin"), "st styles styles.bin", "ss sharedStrings sharedStrings.bin"]));
            Add("xl/workbook.bin", [.. Part(131), .. Before, .. _sheets.SelectMany((s, i) => Part(156, U32((uint)s.State), U32((uint)i + 1), Wide($"s{i + 1}"), Wide(s.Name))), .. After, .. Part(132)]);
            if (Styles.Length > 0) Add("xl/styles.bin", Styles);
            if (Strings.Length > 0) Add("xl/sharedStrings.bin", Strings);
            for (var i = 0; i < _sheets.Count; i++)
            {
                Add($"xl/worksheets/sheet{i + 1}.bin", [.. Part(129), .. _sheets[i].Records, .. Part(130)]);
                if (_sheets[i].Relations.Length > 0) Xml($"xl/worksheets/_rels/sheet{i + 1}.bin.rels", OfficeFiles.Relations(_sheets[i].Relations));
            }
            foreach (var (name, bytes) in More) Add(name, bytes);
        }
        return stream.ToArray();
    }
}
