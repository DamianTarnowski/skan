using System.Text;
using Skan.Crypt;
using Skan.Mail;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// The streams of a PowerPoint 97–2003 file ([MS-PPT], 2.1), and the records in them. PowerPoint adds what changed to the end of the file, so the same slide may stand in it several times;
/// a directory, which is written anew with every change, tells which one counts.
/// </summary>
internal sealed class PptFile
{
    /// <summary>A record: what it is, and where in the stream its contents lie.</summary>
    /// <param name="Head">Its version in the lowest four bits, and above them its instance, which means something else in every kind.</param>
    /// <param name="Type">Its kind.</param>
    /// <param name="At">Where its contents begin.</param>
    /// <param name="Length">How long they are.</param>
    public readonly record struct Record(int Head, int Type, int At, int Length)
    {
        public int Instance => Head >> 4;
    }

    private const int UserEdit = 0x0FF5, Directory = 0x1772, CryptSession = 0x2F14, MostEdits = 100_000;

    private readonly ReadContext _context;
    private readonly byte[] _data;
    private readonly byte[] _pictures;
    private readonly Dictionary<uint, int> _places = [];
    private readonly OfficeCrypt.Old? _key;
    private readonly uint _document = 1;

    public PptFile(ReadOnlyMemory<byte> data, ReadContext context)
    {
        _context = context;
        var file = new CompoundFile(data, context);
        var streams = file.Children(file.Root);
        // A file for both PowerPoint 95 and 97 has the newer one in a folder.
        if (streams.Find(e => e.IsStorage && e.Is("PP97_DUALSTORAGE")) is { } newer) streams = file.Children(newer);
        _data = file.Read(Stream("PowerPoint Document") ?? throw ReadStopped.Damaged("The part with the slides is missing."));
        _pictures = context.Options.PictureData && Stream("Pictures") is { } pictures ? file.Read(pictures) : [];
        var user = Stream("Current User") is { } current ? file.Read(current) : [];
        var edit = (int)Math.Min(DocFile.U32(user, 16), int.MaxValue);
        if (!Is(edit, UserEdit)) edit = LastEdit();
        if (edit < 0) throw user.Length > 0 && DocFile.U16(user, 2) != 0x0FF6 ? ReadStopped.Unsupported("The file is from PowerPoint 95 or older, which is not read; save it as .pptx.") : ReadStopped.Damaged("The file does not say where its slides are.");
        uint session = 0;
        var read = new HashSet<uint>();
        for (var (at, count) = (edit, 0); Is(at, UserEdit) && count < MostEdits; count++)
        {
            var body = Bytes(At(at));
            if (at == edit)
            {
                _document = DocFile.U32(body, 16);
                if (body.Length >= 32) session = DocFile.U32(body, 28);
            }
            // Many edits may name one directory, which says the same each time.
            context.Work(8);
            if (read.Add(DocFile.U32(body, 12))) Places(DocFile.U32(body, 12));
            var before = DocFile.U32(body, 8);
            if (before == 0 || before >= at) break; // the one before lies before it, so this comes to an end
            at = (int)before;
        }
        if (session != 0 && _places.TryGetValue(session, out var lock_) && Is(lock_, CryptSession))
        {
            _key = OfficeCrypt.Old.Open(Bytes(At(lock_)), 1, context);
            context.WasEncrypted = true;
            Decrypt(session);
        }
        else if (DocFile.U32(user, 12) == 0xF3D1C4DF) throw ReadStopped.Damaged("The part that says how the file is encrypted is missing.");
        if (Stream("\u0005SummaryInformation") is { } summary) Info = PropertySet.Info(file.Read(summary), context);

        CompoundEntry? Stream(string name) => streams.Find(e => e.IsStream && e.Is(name));
    }

    public DocumentInfo Info { get; } = new();

    /// <summary>The record with the list of slides.</summary>
    public Record? Document => Object(_document);

    /// <summary>One of the things that the directory names: a slide, a master, notes.</summary>
    public Record? Object(uint id) => _places.TryGetValue(id, out var at) && at >= 0 && at <= _data.Length - 8 ? At(at) : null;

    public ReadOnlySpan<byte> Bytes(in Record record) => _data.AsSpan(record.At, record.Length);

    /// <summary>The records inside of one, or those after a number of its bytes.</summary>
    public Walk In(in Record record, int from = 0) => new(this, record.At + Math.Min(from, record.Length), record.At + record.Length);

    public Record? Find(in Record record, int type, int? instance = null)
    {
        foreach (var inner in In(record)) if (inner.Type == type && (instance is null || inner.Instance == instance)) return inner;
        return null;
    }

    /// <summary>A text of two bytes a letter, or of one when all of them are Western.</summary>
    public string Text(in Record record, bool isNarrow = false)
    {
        _context.Characters(isNarrow ? record.Length : record.Length / 2);
        return XlsbRecords.Clean((isNarrow ? Encoding.Latin1 : Encoding.Unicode).GetString(Bytes(record)[..(isNarrow ? record.Length : record.Length & ~1)]), breaks: true);
    }

    /// <summary>A text that is no part of a box, such as a footer or a remark, with its lines as everywhere else.</summary>
    public string Said(in Record record) => Text(record).ReplaceLineEndings("\n").Replace('\v', '\n').Trim('\0', ' ', '\n');

    /// <summary>The picture that stands at a place in the stream of pictures, without the record around it. How long it is stands in that record, and not always in the list of pictures too.</summary>
    public byte[]? Picture(uint at)
    {
        if (at >= _pictures.Length || _pictures.Length - at < 8) return null;
        var bytes = _pictures.AsSpan((int)at);
        if (_key is null) return DocDrawings.Bytes(bytes, _context);
        // Each field is encrypted for itself, always from the start of the same key. The head of the record is one field.
        var head = bytes[..8].ToArray();
        _key.Apply(head, 0);
        var open = bytes[..(int)Math.Min(8L + DocFile.U32(head, 4), bytes.Length)].ToArray();
        _context.Unpacked(open.Length);
        head.CopyTo(open, 0);
        var from = 8;
        Open(16);
        if ((DocFile.U16(open, 0) >> 4 & 1) != 0) Open(16);
        Open(1);
        Open(open.Length);
        return DocDrawings.Bytes(open, _context);

        void Open(int size)
        {
            size = Math.Min(size, open.Length - from);
            _context.Work(8 + size / 32);
            _key.Apply(open.AsSpan(from, size), 0);
            from += size;
        }
    }

    private bool Is(int at, int type) => at >= 0 && at <= _data.Length - 8 && DocFile.U16(_data, at + 2) == type;

    private Record At(int at) => new(DocFile.U16(_data, at), DocFile.U16(_data, at + 2), at + 8, (int)Math.Min(DocFile.U32(_data, at + 4), (uint)(_data.Length - at - 8)));

    /// <summary>The last list of changes, for a file that does not say where it is.</summary>
    private int LastEdit()
    {
        var last = -1;
        for (var at = 0; at <= _data.Length - 8;)
        {
            _context.Work(2);
            var record = At(at);
            if (record.Type == UserEdit) last = at;
            at = record.At + record.Length;
        }
        return last;
    }

    private void Places(uint at)
    {
        if (at > int.MaxValue || !Is((int)at, Directory)) { _context.Warn(WarningKind.Damaged, "A part of the list of slides is missing."); return; }
        var body = Bytes(At((int)at));
        for (var from = 0; from + 4 <= body.Length;)
        {
            var head = DocFile.U32(body, from);
            uint first = head & 0xFFFFF, count = head >> 20;
            from += 4;
            _context.Work(1 + count);
            for (uint i = 0; i < count && from + 4 <= body.Length; i++, from += 4)
            {
                _context.Held(40);
                _places.TryAdd(first + i, (int)Math.Min(DocFile.U32(body, from), int.MaxValue)); // the newest was read first
            }
        }
    }

    /// <summary>Opens everything that the directory names. Each thing has a key of its own.</summary>
    private void Decrypt(uint session)
    {
        var from = new HashSet<int>();
        foreach (var (id, at) in _places.OrderBy(p => p.Value))
        {
            if (id == session || at < 0 || at > _data.Length - 8 || !from.Add(at)) continue;
            // How long it is stands in its first bytes, which are encrypted too.
            var head = _data.AsSpan(at, 8).ToArray();
            _key!.Apply(head, (int)id);
            var length = (int)Math.Min(DocFile.U32(head, 4) + 8L, _data.Length - at);
            _context.Work(8 + length / 32);
            _context.Unpacked(length);
            _key.Apply(_data.AsSpan(at, length), (int)id);
        }
    }

    /// <summary>Goes through records that stand one after another.</summary>
    public struct Walk(PptFile file, int at, int end)
    {
        private int _next = at;

        public Record Current { get; private set; }

        public readonly Walk GetEnumerator() => this;

        public bool MoveNext()
        {
            if (_next > end - 8) return false;
            file._context.Work(2);
            var record = file.At(_next);
            Current = record with { Length = Math.Min(record.Length, end - record.At) };
            if (DocFile.U32(file._data, _next + 4) > (uint)Current.Length) file._context.Warn(WarningKind.Damaged, "A part of the file is longer than what it stands in, so something after it may be missing.");
            _next = Current.At + Current.Length;
            return true;
        }
    }
}
