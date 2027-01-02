using System.Buffers.Binary;
using System.Text;
using Skan.Crypt;
using Skan.Mail;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// The parts of a Word 97–2003 file ([MS-DOC]) behind its text: where the pieces of the text lie, how its letters and paragraphs look, styles and lists. Every number in the file may be a lie,
/// so reading outside of a stream gives zero, and what does not fit is left out.
/// </summary>
internal sealed class DocFile
{
    private const int PageSize = 512, MostBased = 32;

    // The indexes of the parts that the header of the file points to.
    public const int Styles = 1, FootnoteMarks = 2, FootnoteTexts = 3, CommentMarks = 4, CommentTexts = 5, HeaderTexts = 11, Letters = 12, Paragraphs = 13, Text = 33, CommentAuthors = 36, CommentRanges = 37, Shapes = 40, CommentStarts = 42, CommentEnds = 43, EndnoteMarks = 46, EndnoteTexts = 47,
        Drawings = 50, ChangeAuthors = 51, BoxTexts = 56, ListDefinitions = 73, Lists = 74, CommentDates = 112;

    /// <summary>A stretch of text that lies in one place, in letters of one or two bytes. Changes point to properties that hold for all of it.</summary>
    public readonly record struct Piece(int Start, int End, int Offset, int Width, int Changes, int ChangesLength);

    /// <summary>Where in the stream of the text some properties hold, and where they are written.</summary>
    private readonly record struct Run(uint From, uint To, int At, int Length, int Style);

    /// <summary>How a paragraph is set.</summary>
    public struct Setting
    {
        public int Style;
        public bool InTable, RowEnd, CellEnd, Header;
        public int Depth;
        public int? Outline, List, Level, Behind;
        /// <summary>For the end of a row: the edges of its cells, and for each cell how it is merged.</summary>
        public int[]? Edges;
        public int[]? Merged;
    }

    /// <summary>How letters look, and what else is said about them.</summary>
    public struct Letter
    {
        public Look Look;
        public bool Deleted, Inserted, Special, IsData;
        /// <summary>Who put it in and took it out, by the number of the author, and when, packed.</summary>
        public int PutBy, PutAt, GoneBy, GoneAt;
        public int Symbol;
        public int? Picture;
    }

    private sealed record Style(int Heading, Setting Setting, Look Look, bool OfLetters);

    private readonly byte[] _word, _table, _data;
    private readonly List<(uint At, uint Length)> _parts = [];
    private readonly List<Piece> _pieces = [];
    private readonly List<Run> _paragraphs, _letters;
    private readonly List<(int At, int Length)> _written = [];
    private readonly Dictionary<int, Style> _styles = [];
    private readonly int[] _lengths = new int[8];
    private readonly ReadContext _context;
    private (int Run, int Style, int Changes, Letter Letter) _last = (-1, -1, -1, default);

    public DocFile(ReadOnlyMemory<byte> data, ReadContext context)
    {
        _context = context;
        var file = new CompoundFile(data, context);
        var streams = file.Children(file.Root).Where(e => e.IsStream).ToList();
        _word = Stream("WordDocument") ?? throw ReadStopped.Unsupported("The file holds no Word document.");
        var kind = U16(_word, 0);
        if (kind is not (0xA5EC or 0xA5DC)) throw ReadStopped.Damaged("The file does not begin as a Word document does.");
        if (kind == 0xA5DC || U16(_word, 2) < 0xC1) throw ReadStopped.Unsupported("Files of Word 95 and older are not read; save it as .docx.");
        var flags = U16(_word, 10);
        _table = Stream((flags & 0x200) != 0 ? "1Table" : "0Table") ?? throw ReadStopped.Damaged("The part that says where the text lies is missing.");
        _data = Stream("Data") ?? [];
        if ((flags & 0x100) != 0) Decrypt(flags);
        Info = Stream("\u0005SummaryInformation") is { } summary ? PropertySet.Info(summary, context) : new();

        var at = 34 + U16(_word, 32) * 2;
        var numbers = U16(_word, at);
        // Lengths of the text, footnotes, headers, macros, comments, endnotes, text boxes, and text boxes in headers.
        for (var i = 0; i < _lengths.Length && i + 3 < numbers; i++) _lengths[i] = Math.Max(0, I32(_word, at + 2 + (i + 3) * 4));
        at += 2 + numbers * 4;
        for (int i = 0, count = U16(_word, at); i < count; i++) _parts.Add((U32(_word, at + 2 + i * 8), U32(_word, at + 6 + i * 8)));

        ReadPieces();
        _paragraphs = Runs(Paragraphs, 13);
        _letters = Runs(Letters, 1);
        ReadStyles();
        Numbering = ReadLists();

        byte[]? Stream(string name) => streams.Find(e => e.Is(name)) is { } entry ? file.Read(entry) : null;
    }

    /// <summary>Opens the three streams in their place ([MS-DOC] 2.2.6). What says how lies in front of the table stream, and only that and the start of the document can be read without the key.</summary>
    private void Decrypt(int flags)
    {
        if ((flags & 0x8000) != 0) throw ReadStopped.Unsupported("The file is protected in the way of Word 95, which is not read; save it as .docx.");
        var length = (int)Math.Min(U32(_word, 14), (uint)_table.Length);
        var key = OfficeCrypt.Old.Open(_table.AsSpan(0, length), 512, _context);
        new OfficeCrypt.Old.Walk(key, _context).Open(_word, Math.Min(Clear, _word.Length), Math.Max(0, _word.Length - Clear));
        new OfficeCrypt.Old.Walk(key, _context).Open(_table, length, _table.Length - length);
        new OfficeCrypt.Old.Walk(key, _context).Open(_data, 0, _data.Length);
        _context.WasEncrypted = true;
    }

    /// <summary>How many bytes of the document are never encrypted.</summary>
    private const int Clear = 68;

    public DocumentInfo Info { get; }
    public DocxNumbering Numbering { get; }
    public ReadOnlySpan<byte> Word => _word;
    public ReadOnlySpan<byte> Data => _data;

    /// <summary>The place of one of the eight kinds of text, which follow each other: 0 is the text itself.</summary>
    public (int From, int To) Range(int kind)
    {
        long from = 0;
        for (var i = 0; i < kind; i++) from += _lengths[i];
        var end = _pieces.Count > 0 ? _pieces[^1].End : 0;
        return ((int)Math.Min(from, end), (int)Math.Min(from + _lengths[kind], end));
    }

    public ReadOnlySpan<byte> Part(int index) => index < _parts.Count && _parts[index] is var (at, length) && at <= _table.Length && length <= _table.Length - at ? _table.AsSpan((int)at, (int)length) : default;

    /// <summary>A list of places in the text, each but the last with a record of so many bytes.</summary>
    public (int[] Places, byte[] Records) Places(int index, int size)
    {
        var part = Part(index);
        if (part.Length < 4) return ([], []);
        var count = (part.Length - 4) / (4 + size);
        _context.Work(count);
        _context.Held(part.Length);
        var places = new int[count + 1];
        for (var i = 0; i <= count; i++) places[i] = I32(part, i * 4);
        return (places, part[(places.Length * 4)..].ToArray());
    }

    /// <summary>The piece in which a place of the text lies, or the first one after it.</summary>
    public Piece? PieceAt(int place)
    {
        int low = 0, high = _pieces.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_pieces[middle].End <= place) low = middle + 1; else high = middle;
        }
        return low < _pieces.Count ? _pieces[low] : null;
    }

    private void ReadPieces()
    {
        var part = Part(Text);
        var at = 0;
        while (at < part.Length && part[at] == 1)
        {
            _context.Work();
            var length = U16(part, at + 1);
            _written.Add((at + 3, length));
            at += 3 + length;
        }
        if (at + 5 > part.Length || part[at] != 2) throw ReadStopped.Damaged("The list of the pieces of the text is damaged.");
        at += 5;
        var count = Math.Min((part.Length - at - 4) / 12, (int)Math.Min(U32(part, at - 4), int.MaxValue) / 12);
        var last = 0;
        for (var i = 0; i < count; i++)
        {
            _context.Work(2);
            int start = I32(part, at + i * 4), end = I32(part, at + i * 4 + 4), record = at + (count + 1) * 4 + i * 8;
            var offset = U32(part, record + 2);
            var narrow = (offset & 0x40000000) != 0;
            offset &= 0x3FFFFFFF;
            if (start < last || end <= start) continue;
            last = end;
            var change = U16(part, record + 6);
            var (changes, length) = (change & 1) != 0 && change >> 1 < _written.Count ? _written[change >> 1] : (0, 0);
            _pieces.Add(new(start, end, (int)(narrow ? offset / 2 : offset), narrow ? 1 : 2, changes, length));
        }
    }

    /// <summary>Reads the pages of 512 bytes that say which properties hold for which bytes of the text.</summary>
    private List<Run> Runs(int index, int size)
    {
        var runs = new List<Run>();
        var part = Part(index);
        var count = (part.Length - 4) / 8;
        var seen = new HashSet<uint>();
        var sorted = true;
        for (var i = 0; i < count; i++)
        {
            _context.Work(4);
            var number = U32(part, (count + 1 + i) * 4) & 0x3FFFFF;
            var start = (long)number * PageSize;
            if (start + PageSize > _word.Length || !seen.Add(number)) continue;
            var page = _word.AsSpan((int)start, PageSize);
            int many = page[^1];
            if ((many + 1) * 4 + many * size >= PageSize) continue;
            _context.Work(many * 8);
            for (var j = 0; j < many; j++)
            {
                uint from = U32(page, j * 4), to = U32(page, j * 4 + 4);
                if (to <= from) continue;
                if (runs.Count > 0 && runs[^1].From > from) sorted = false;
                var at = page[(many + 1) * 4 + j * size] * 2;
                int length = at == 0 ? 0 : page[at], style = 0;
                if (at > 0) at++;
                if (size > 1 && at > 0)
                {
                    // The length of the properties of a paragraph is written in words, and a zero says that it follows.
                    length = length > 0 ? length * 2 - 1 : at < PageSize ? page[at++] * 2 : 0;
                    style = U16(page, at);
                    (at, length) = (at + 2, Math.Max(0, length - 2));
                }
                runs.Add(at + length < PageSize ? new(from, to, (int)start + at, length, style) : new(from, to, 0, 0, style));
            }
        }
        if (!sorted) runs.Sort((a, b) => a.From.CompareTo(b.From));
        return runs;
    }

    /// <summary>The index of the run that holds a byte; when none does, the complement of the next one.</summary>
    private static int Find(List<Run> runs, uint at)
    {
        int low = 0, high = runs.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (runs[middle].From <= at) low = middle + 1; else high = middle;
        }
        return low > 0 && at < runs[low - 1].To ? low - 1 : ~low;
    }

    public Setting SettingAt(uint at, in Piece piece)
    {
        var index = Find(_paragraphs, at);
        var run = index < 0 ? default : _paragraphs[index];
        var setting = _styles.TryGetValue(run.Style, out var style) ? style.Setting : default;
        setting.Style = run.Style;
        Set(_word.AsSpan(run.At, run.Length), ref setting, false);
        if (piece.ChangesLength > 0) Set(Changes(piece), ref setting, true);
        _context.Work(1 + (run.Length + piece.ChangesLength) / 4); // the changes of a piece are gone through anew for every paragraph in it
        return setting;
    }

    /// <summary>How the letters at a byte look, in a paragraph of this style, and up to which byte they do.</summary>
    public Letter LetterAt(uint at, int style, in Piece piece, out uint to)
    {
        var index = Find(_letters, at);
        to = index >= 0 ? _letters[index].To : ~index < _letters.Count ? _letters[~index].From : uint.MaxValue;
        if (index >= 0 && _last.Run == index && _last.Style == style && _last.Changes == piece.Changes) return _last.Letter;
        var run = index < 0 ? default : _letters[index];
        var below = _styles.TryGetValue(style, out var known) ? known.Look : default;
        var letter = new Letter { Look = below };
        Dress(_word.AsSpan(run.At, run.Length), ref letter, below);
        if (piece.ChangesLength > 0) Dress(Changes(piece), ref letter, below);
        _context.Work(1 + (run.Length + piece.ChangesLength) / 4);
        _last = (index, style, piece.Changes, letter);
        return letter;
    }

    /// <summary>Who changed a letter while changes were tracked.</summary>
    public Revision Revised(in Letter letter, bool gone)
    {
        var now = gone ? (gone, letter.GoneBy, letter.GoneAt) : (gone, letter.PutBy, letter.PutAt);
        if (_revision is not null && now == _revised) return _revision;
        _authors ??= Names(Part(ChangeAuthors));
        _revised = now;
        // The first name in the list stands for an author who is not known.
        return _revision = new(gone ? ChangeKind.Deleted : ChangeKind.Inserted, now.Item2 > 0 && now.Item2 < _authors.Count ? _authors[now.Item2] : null, Revision.When(now.Item3));
    }

    private List<string?>? _authors;
    private Revision? _revision;
    private (bool, int, int) _revised;

    /// <summary>A list of texts, each with its length in front; behind a head that says how many there are, unless they are written bare.</summary>
    public List<string?> Names(ReadOnlySpan<byte> part, bool bare = false)
    {
        var names = new List<string?>();
        var more = bare ? 0 : U16(part, 4); // bytes after each
        if (!bare && U16(part, 0) != 0xFFFF) return names;
        for (var at = bare ? 0 : 6; at + 2 <= part.Length;)
        {
            var length = U16(part, at) * 2;
            _context.Work(1 + length / 16);
            _context.Held(50 + length);
            if (length > part.Length - at - 2) break;
            names.Add(Revision.Who(Encoding.Unicode.GetString(part.Slice(at + 2, length))));
            at += 2 + length + more;
        }
        return names;
    }

    private ReadOnlySpan<byte> Changes(in Piece piece)
    {
        var part = Part(Text);
        return piece.Changes + piece.ChangesLength <= part.Length ? part.Slice(piece.Changes, piece.ChangesLength) : default;
    }

    public int? HeadingOf(in Setting setting)
    {
        if (setting.Outline is { } outline) return outline < 9 ? outline + 1 : null;
        return _styles.TryGetValue(setting.Style, out var style) && style.Heading > 0 ? style.Heading : null;
    }

    /// <summary>Takes the next property from a list of them; false at its end or where it is damaged.</summary>
    private static bool Next(ReadOnlySpan<byte> list, ref int at, out int property, out ReadOnlySpan<byte> value)
    {
        property = 0;
        value = default;
        if (at + 2 > list.Length) return false;
        property = U16(list, at);
        at += 2;
        var size = (property >> 13) switch
        {
            0 or 1 => 1,
            2 or 4 or 5 => 2,
            3 => 4,
            7 => 3,
            // Two kinds count their length in a way of their own.
            _ when property == 0xD608 => U16(list, at) + 1,
            _ when property == 0xC615 && at < list.Length && list[at] == 255 => at + 1 < list.Length && at + 2 + 4 * list[at + 1] is var added && added < list.Length ? added - at + 1 + 3 * list[added] : int.MaxValue,
            _ => at < list.Length ? list[at] + 1 : int.MaxValue,
        };
        if (size > list.Length - at) return false;
        value = list.Slice(at, size);
        at += size;
        return true;
    }

    private void Set(ReadOnlySpan<byte> list, ref Setting setting, bool nested)
    {
        for (var at = 0; Next(list, ref at, out var property, out var value);)
            switch (property)
            {
                case 0x4600: setting.Style = U16(value, 0); break;
                case 0x2416: setting.InTable = value[0] != 0; break;
                case 0x2417 or 0x244C: setting.RowEnd = value[0] != 0; break;
                case 0x244B: setting.CellEnd = value[0] != 0; break;
                case 0x6649: setting.Depth = Math.Clamp(I32(value, 0), 0, 1_000); break;
                case 0x2640: setting.Outline = value[0]; break;
                case 0x460B: setting.List = U16(value, 0); break;
                case 0x260A: setting.Level = value[0]; break;
                case 0x3404: setting.Header = value[0] != 0; break;
                case 0x442D: setting.Behind = Shade(U16(value, 0)); break;
                case 0xC64D: setting.Behind = Shade(value); break;
                case 0xD608 when value.Length > 2 && value[2] is > 0 and <= 64 and var cells && value.Length >= 3 + (cells + 1) * 2:
                    var edges = new int[cells + 1];
                    for (var i = 0; i <= cells; i++) edges[i] = BinaryPrimitives.ReadInt16LittleEndian(value[(3 + i * 2)..]);
                    var merged = new int[cells];
                    for (var i = 0; i < cells; i++) merged[i] = U16(value, 3 + (cells + 1) * 2 + i * 20);
                    (setting.Edges, setting.Merged) = (edges, merged);
                    break;
                case 0xD62B when value.Length > 2 && setting.Merged is { } cellsMerged && value[1] < cellsMerged.Length: // up and down, bits 5 and 6
                    _context.Work(4);
                    setting.Merged = [.. cellsMerged];
                    setting.Merged[value[1]] = cellsMerged[value[1]] & ~0x60 | (value[2] & 3) << 5;
                    break;
                case 0x6645 or 0x6646 when !nested: // too long for its page, so it lies among the data
                    var place = U32(value, 0);
                    if (place + 2L > _data.Length || U16(_data, (int)place) is var length && length > _data.Length - (int)place - 2) break;
                    _context.Work(length / 16);
                    Set(_data.AsSpan((int)place + 2, length), ref setting, true);
                    break;
            }
    }

    private void Dress(ReadOnlySpan<byte> list, ref Letter letter, in Look below)
    {
        for (var at = 0; Next(list, ref at, out var property, out var value);)
            switch (property)
            {
                case 0x4A30 when _styles.TryGetValue(U16(value, 0), out var style) && style.OfLetters: letter.Look = style.Look.Over(letter.Look); break;
                case 0x2A33: letter.Look = below; break;
                case 0x0800: letter.Deleted = value[0] is 1 or 0x81; break;
                case 0x0801: letter.Inserted = value[0] is 1 or 0x81; break;
                case 0x4804: letter.PutBy = U16(value, 0); break;
                case 0x6805: letter.PutAt = I32(value, 0); break;
                case 0x4863: letter.GoneBy = U16(value, 0); break;
                case 0x6864: letter.GoneAt = I32(value, 0); break;
                case 0x0855: letter.Special = value[0] is 1 or 0x81; break;
                case 0x0806: letter.IsData = value[0] != 0; break;
                case 0x6A03: (letter.Picture, letter.Special) = (I32(value, 0), true); break;
                case 0x6A09: (letter.Symbol, letter.Special) = (U16(value, 2), true); break;
                case 0x0835: letter.Look.Bold = Switch(value[0], below.Bold); break;
                case 0x0836: letter.Look.Italic = Switch(value[0], below.Italic); break;
                case 0x0837 or 0x2A53: letter.Look.Strike = Switch(value[0], below.Strike); break;
                case 0x083C: letter.Look.Hidden = Switch(value[0], below.Hidden); break;
                case 0x2A48: letter.Look.Raised = value[0] switch { 1 => TextStyle.Superscript, 2 => TextStyle.Subscript, _ => TextStyle.None }; break;
                case 0x4A43: letter.Look.Size = U16(value, 0) / 2.0; break;
                case 0x2A42: letter.Look.Colour = Named(value[0]); break;
                case 0x6870: letter.Look.Colour = Colour(value); break;
                case 0x2A0C when value[0] > 0: letter.Look.Behind = Named(value[0]); break;
                case 0x4866: letter.Look.Behind = Shade(U16(value, 0)); break;
                case 0xCA71: letter.Look.Behind = Shade(value); break;
            }
    }

    // Values over 128 mean "as the style" and "not as the style".
    private static bool Switch(byte value, bool? below) => value switch { 0x80 => below == true, 0x81 => below != true, _ => value != 0 };

    private static int Colour(ReadOnlySpan<byte> value) => value[3] != 0 ? Look.Unknown : value[0] << 16 | value[1] << 8 | value[2];

    private static int Named(int number) => number switch
    {
        1 => 0x000000, 2 => 0x0000FF, 3 => 0x00FFFF, 4 => 0x00FF00, 5 => 0xFF00FF, 6 => 0xFF0000, 7 => 0xFFFF00, 8 => 0xFFFFFF, 9 => 0x000080, 10 => 0x008080, 11 => 0x008000,
        12 => 0x800080, 13 => 0x800000, 14 => 0x808000, 15 => 0x808080, 16 => 0xC0C0C0, _ => Look.Unknown,
    };

    private static int? Shade(int old) => old >> 10 == 0 ? (old >> 5 & 31) is > 0 and var back ? Named(back) : null : Look.Unknown;

    private static int? Shade(ReadOnlySpan<byte> value) => value.Length < 11 ? Look.Unknown : U16(value, 9) != 0 ? Look.Unknown : value[8] != 0 ? null : Colour(value[5..]);

    private void ReadStyles()
    {
        var part = Part(Styles);
        var places = new List<(int At, int Length)>();
        int count = U16(part, 2), size = U16(part, 4);
        for (int i = 0, at = 2 + U16(part, 0); i < count && at + 2 <= part.Length; i++)
        {
            _context.Work(4);
            var length = U16(part, at);
            places.Add((at + 2, at + 2 + length <= part.Length ? length : 0));
            at += 2 + length + (length & 1);
        }
        for (var i = 0; i < places.Count; i++) Style(i, 0);

        Style? Style(int index, int depth)
        {
            if (index >= places.Count || places[index] is not (var at, >= 10 and var length)) return null;
            if (_styles.TryGetValue(index, out var known)) return known;
            var style = Part(Styles).Slice(at, length);
            int kind = U16(style, 2) & 15, based = U16(style, 2) >> 4;
            var below = based != index && depth < MostBased ? Style(based, depth + 1) : null;
            var setting = below?.Setting ?? default;
            var letter = new Letter { Look = below?.Look ?? default };
            // After the fixed part and the name come the properties, first those of the paragraph, if it is a style of paragraphs.
            var from = size + 2 + U16(style, size) * 2 + 2;
            for (var i = 0; i < (kind == 1 ? 2 : kind == 2 ? 1 : 0) && from + 2 <= style.Length; i++)
            {
                from += from & 1;
                int many = U16(style, from), start = from + 2;
                if (start + many > style.Length) break;
                var list = style.Slice(start, many);
                if (kind == 1 && i == 0) Set(many >= 2 ? list[2..] : list, ref setting, false);
                else Dress(list, ref letter, below?.Look ?? default);
                from = start + many;
            }
            _context.Work(1 + length / 16);
            var heading = (U16(style, 0) & 0xFFF) is >= 1 and <= 9 and var level ? level : 0;
            return _styles[index] = new(heading, setting, letter.Look, kind == 2);
        }
    }

    private DocxNumbering ReadLists()
    {
        var numbering = new DocxNumbering();
        if (ListDefinitions >= _parts.Count || Part(ListDefinitions).IsEmpty) return numbering;
        // The levels of all lists come right after the part that names them, and its length does not count them.
        var all = _table.AsSpan((int)_parts[ListDefinitions].At);
        int count = U16(all, 0), at = 2 + count * 28;
        for (var i = 0; i < count && at < all.Length; i++)
        {
            var id = I32(all, 2 + i * 28).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var simple = (all[2 + i * 28 + 26] & 1) != 0;
            for (var level = 0; level < (simple ? 1 : 9) && at + 28 <= all.Length; level++) at = Level(all, at, id, level);
        }
        var lists = Part(Lists);
        count = Math.Min(Math.Max(0, I32(lists, 0)), Math.Max(0, lists.Length - 4) / 16);
        at = 4 + count * 16;
        for (var i = 0; i < count; i++)
        {
            _context.Work(4);
            var name = ListNumbers.Plain(i + 1);
            numbering.Add(name, I32(lists, 4 + i * 16).ToString(System.Globalization.CultureInfo.InvariantCulture));
            at += 4;
            for (int j = 0, own = lists[4 + i * 16 + 12]; j < own && at + 8 <= lists.Length; j++)
            {
                _context.Work(4);
                int start = I32(lists, at), flags = lists[at + 4];
                at += 8;
                if ((flags & 0x10) != 0) numbering.Start(name, flags & 15, start);
                if ((flags & 0x20) != 0) at = Level(lists, at, null, 0);
            }
        }
        return numbering;

        int Level(ReadOnlySpan<byte> from, int at, string? id, int level)
        {
            _context.Work(8);
            if (at + 28 > from.Length) return from.Length;
            int start = I32(from, at), kind = from[at + 4], flags = from[at + 5];
            int? restart = (flags & 8) != 0 ? from[at + 26] : null;
            var text = at + 28 + from[at + 24] + from[at + 25];
            int length = Math.Min(U16(from, text), 255);
            var written = new StringBuilder();
            for (var i = 0; i < length; i++)
            {
                var sign = U16(from, text + 2 + i * 2);
                if (sign < 9) written.Append('%').Append((char)('1' + sign)); else written.Append((char)sign);
            }
            if (id is not null) numbering.Define(id, level, start, NumberFormat(kind), written.ToString(), restart, (flags & 4) != 0);
            return text + 2 + U16(from, text) * 2;
        }
    }

    /// <summary>The name of a kind of numbers in newer files.</summary>
    public static string NumberFormat(int kind) => kind switch { 0 => "decimal", 1 => "upperRoman", 2 => "lowerRoman", 3 => "upperLetter", 4 => "lowerLetter", 5 => "ordinal", 22 => "decimalZero", 23 => "bullet", 255 => "none", _ => "decimal" };

    public static int U16(ReadOnlySpan<byte> data, int at) => at >= 0 && at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) : 0;

    public static uint U32(ReadOnlySpan<byte> data, int at) => at >= 0 && at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) : 0;

    public static int I32(ReadOnlySpan<byte> data, int at) => (int)U32(data, at);
}
