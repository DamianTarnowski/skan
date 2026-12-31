using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Mail;

/// <summary>The properties of one object in an Outlook file ([MS-OXMSG]): of the mail, of a recipient or of an attachment.</summary>
internal sealed class MsgProperties
{
    private const string Prefix = "__substg1.0_";
    private const int Text = 0x001F, OldText = 0x001E, Bytes = 0x0102, Number = 0x0003, Flag = 0x000B, Moment = 0x0040;

    private readonly CompoundFile _file;
    private readonly Dictionary<string, CompoundEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, (int Type, long Value)> _fixed = [];

    /// <param name="file">The file.</param>
    /// <param name="folder">The folder of the object.</param>
    /// <param name="header">Bytes in front of the first property: 32 for a mail, 24 for a mail inside another, 8 for the rest.</param>
    /// <param name="context">Limits.</param>
    public MsgProperties(CompoundFile file, CompoundEntry folder, int header, ReadContext context)
    {
        _file = file;
        foreach (var child in file.Children(folder)) _entries.TryAdd(child.Name, child);
        if (Entry("__properties_version1.0") is not { IsStream: true } list) return;
        var data = file.Read(list).AsSpan();
        for (var at = header; at + 16 <= data.Length; at += 16)
        {
            context.Work();
            var tag = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
            _fixed.TryAdd((int)(tag >> 16), ((int)(tag & 0xFFFF), BinaryPrimitives.ReadInt64LittleEndian(data[(at + 8)..])));
        }
    }

    /// <summary>Encoding of old texts, which are not Unicode.</summary>
    public Encoding Old { get; set; } = Charsets.Page(1252)!;

    public CompoundEntry? Entry(string name) => _entries.GetValueOrDefault(name);

    public IEnumerable<CompoundEntry> Folders(string prefix) =>
        _entries.Values.Where(e => e.IsStorage && e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>A text; null when it is missing or empty, since Outlook writes empty ones as well.</summary>
    public string? String(int id)
    {
        var text = Stream(id, Text) is { } wide ? Encoding.Unicode.GetString(wide.AsSpan(0, wide.Length & ~1)) : Stream(id, OldText) is { } old ? Old.GetString(old) : null;
        text = text?.TrimEnd('\0');
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>The bytes of a text that is not Unicode; a page has an encoding of its own.</summary>
    public byte[]? OldBytes(int id) => Stream(id, OldText);

    public byte[]? Binary(int id) => Stream(id, Bytes);
    public int? Int(int id) => _fixed.TryGetValue(id, out var found) && found.Type == Number ? (int)found.Value : null;
    public bool Is(int id) => _fixed.TryGetValue(id, out var found) && found.Type == Flag && (found.Value & 0xFFFF) != 0;

    public DateTimeOffset? Time(int id) =>
        _fixed.TryGetValue(id, out var found) && found.Type == Moment && found.Value > 0 && found.Value < new DateTime(9000, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc() ? new DateTimeOffset(DateTime.FromFileTimeUtc(found.Value)) : null;

    private byte[]? Stream(int id, int type) => Entry(string.Create(CultureInfo.InvariantCulture, $"{Prefix}{id:X4}{type:X4}")) is { IsStream: true } stream ? _file.Read(stream) : null;
}

/// <summary>Numbers of the properties that programs name themselves; each file gives them out anew.</summary>
internal sealed class MsgNames
{
    private readonly Dictionary<(Guid Set, uint Name), int> _numbers = [];

    public MsgNames(CompoundFile file, CompoundEntry folder, ReadContext context)
    {
        byte[] sets = [], entries = [];
        foreach (var child in file.Children(folder))
            if (child.Name.Equals("__substg1.0_00020102", StringComparison.OrdinalIgnoreCase)) sets = file.Read(child);
            else if (child.Name.Equals("__substg1.0_00030102", StringComparison.OrdinalIgnoreCase)) entries = file.Read(child);
        for (var at = 0; at + 8 <= entries.Length; at += 8)
        {
            context.Work();
            var kind = BinaryPrimitives.ReadUInt16LittleEndian(entries.AsSpan(at + 4));
            var set = (kind >> 1) - 3;
            if ((kind & 1) == 1 || set < 0 || (set + 1) * 16 > sets.Length) continue; // named by a word, or of a set nothing is needed from
            _numbers.TryAdd((new Guid(sets.AsSpan(set * 16, 16)), BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(at))), 0x8000 + BinaryPrimitives.ReadUInt16LittleEndian(entries.AsSpan(at + 6)));
        }
    }

    /// <summary>The number of a property of a set in this file; 0, which no property has, when it is not there.</summary>
    public int this[Guid set, uint name] => _numbers.GetValueOrDefault((set, name));
}
