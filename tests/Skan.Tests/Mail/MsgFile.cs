using System.Buffers.Binary;
using System.Text;

namespace Skan.Tests.Mail;

/// <summary>Builds Outlook files for the tests: a compound file with one sector for everything small and chains for the rest.</summary>
internal sealed class MsgFile
{
    private const uint Free = 0xFFFFFFFF, End = 0xFFFFFFFE, Table = 0xFFFFFFFD;

    public sealed class Folder
    {
        public Dictionary<string, object> Items { get; } = [];
        private readonly List<byte[]> _fixed = [];

        public Folder Text(int id, string text) => Set($"{id:X4}001F", Encoding.Unicode.GetBytes(text));
        public Folder Old(int id, byte[] text) => Set($"{id:X4}001E", text);
        public Folder Bytes(int id, byte[] data) => Set($"{id:X4}0102", data);
        public Folder Number(int id, int value) => Fixed(id, 3, value);
        public Folder Time(int id, DateTimeOffset value) => Fixed(id, 0x40, value.ToFileTime());
        public Folder Add(string name, Folder folder) { Items[name] = folder; return this; }
        public Folder Set(string tag, byte[] data) { Items["__substg1.0_" + tag] = data; return this; }

        private Folder Fixed(int id, int type, long value)
        {
            var entry = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)(id << 16 | type));
            BinaryPrimitives.WriteInt64LittleEndian(entry.AsSpan(8), value);
            _fixed.Add(entry);
            return this;
        }

        public Folder Close(int header)
        {
            Items["__properties_version1.0"] = (byte[])[.. new byte[header], .. _fixed.SelectMany(e => e)];
            return this;
        }
    }

    public static byte[] Build(Folder root)
    {
        var entries = new List<(string Name, byte Type, uint Right, uint Child, uint Start, int Size)>();
        var small = new List<byte>();
        var smallNext = new List<uint>();
        var sectors = new List<byte[]>();
        var next = new List<uint>();
        Add("Root Entry", root);

        uint Add(string name, Folder folder)
        {
            var id = entries.Count;
            entries.Add((name, (byte)(id == 0 ? 5 : 1), Free, Free, 0, 0));
            uint first = Free, before = Free;
            foreach (var (key, value) in folder.Items)
            {
                uint child;
                if (value is Folder inner) child = Add(key, inner);
                else
                {
                    var data = (byte[])value;
                    child = (uint)entries.Count;
                    entries.Add((key, 2, Free, Free, data.Length == 0 ? End : data.Length < 4096 ? Small(data) : Chain(data), data.Length));
                }
                if (before == Free) first = child; else entries[(int)before] = entries[(int)before] with { Right = child };
                before = child;
            }
            entries[id] = entries[id] with { Child = first };
            return (uint)id;
        }

        uint Small(byte[] data)
        {
            var start = (uint)smallNext.Count;
            for (var at = 0; at < data.Length; at += 64)
            {
                var part = data[at..Math.Min(data.Length, at + 64)];
                small.AddRange(part);
                small.AddRange(new byte[64 - part.Length]);
                smallNext.Add(at + 64 < data.Length ? (uint)smallNext.Count + 1 : End);
            }
            return start;
        }

        uint Chain(byte[] data)
        {
            var start = (uint)sectors.Count;
            for (var at = 0; at < data.Length; at += 512)
            {
                var sector = new byte[512];
                data.AsSpan(at, Math.Min(512, data.Length - at)).CopyTo(sector);
                sectors.Add(sector);
                next.Add(at + 512 < data.Length ? (uint)sectors.Count : End);
            }
            return start;
        }

        var smallStart = small.Count > 0 ? Chain([.. small]) : End;
        entries[0] = entries[0] with { Start = smallStart, Size = small.Count };
        var smallTable = smallNext.SelectMany(BitConverter.GetBytes).ToArray();
        var smallTableStart = smallTable.Length > 0 ? Chain([.. smallTable, .. Enumerable.Repeat((byte)0xFF, (512 - smallTable.Length % 512) % 512)]) : End;
        var directory = new byte[(entries.Count + 3) / 4 * 512];
        for (var i = 0; i < entries.Count; i++)
        {
            var e = directory.AsSpan(i * 128, 128);
            var name = Encoding.Unicode.GetBytes(entries[i].Name);
            name.CopyTo(e);
            BinaryPrimitives.WriteUInt16LittleEndian(e[64..], (ushort)(name.Length + 2));
            e[66] = entries[i].Type;
            BinaryPrimitives.WriteUInt32LittleEndian(e[68..], Free);
            BinaryPrimitives.WriteUInt32LittleEndian(e[72..], entries[i].Right);
            BinaryPrimitives.WriteUInt32LittleEndian(e[76..], entries[i].Child);
            BinaryPrimitives.WriteUInt32LittleEndian(e[116..], entries[i].Start);
            BinaryPrimitives.WriteInt32LittleEndian(e[120..], entries[i].Size);
        }
        var directoryStart = Chain(directory);
        var tables = 1;
        while (tables * 128 < sectors.Count + tables) tables++;
        var header = new byte[512];
        ((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]).CopyTo(header);
        header[0x1A] = 3; header[0x1C] = 0xFE; header[0x1D] = 0xFF; header[0x1E] = 9; header[0x20] = 6; header[0x39] = 0x10;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x2C), tables);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x30), directoryStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x3C), smallTableStart);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x40), (smallTable.Length + 511) / 512);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x44), End);
        for (var i = 0; i < 109; i++) BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x4C + i * 4), i < tables ? (uint)(sectors.Count + i) : Free);
        next.AddRange(Enumerable.Repeat(Table, tables));
        while (next.Count % 128 != 0) next.Add(Free);
        return [.. header, .. sectors.SelectMany(s => s), .. next.SelectMany(BitConverter.GetBytes)];
    }
}
