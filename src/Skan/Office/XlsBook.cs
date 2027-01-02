using System.Text;
using Skan.Crypt;
using Skan.Mail;
using Skan.Reading;

namespace Skan.Office;

/// <summary>What the sheets of an old Excel file share, which stands before them: their names and places, texts, fonts, formats and colours, and the names formulas use.</summary>
internal sealed class XlsBook
{
    // Kinds of records ([MS-XLS], 2.3.1).
    private const int Eof = 0x0A, ExternName = 0x23, ExternSheet = 0x17, Name = 0x18, Date1904 = 0x22, FilePass = 0x2F, Font = 0x31, CodePage = 0x42, BoundSheet = 0x85, Palette = 0x92, Xf = 0xE0,
        DrawingGroup = 0xEB, Texts = 0xFC, SupBook = 0x1AE, Format = 0x41E;

    public const int Begin = 0x809, End = Eof;

    /// <summary>A sheet of the workbook.</summary>
    /// <param name="Name">Its name.</param>
    /// <param name="Place">Where its records start.</param>
    /// <param name="Hidden">Whether Excel does not show it.</param>
    /// <param name="Kind">0 for cells, 1 for old macros, 2 for a chart, 6 for a module of Visual Basic.</param>
    public sealed record Sheet(string Name, uint Place, bool Hidden, int Kind);

    /// <summary>What formulas reach outside of their sheet: the workbook itself, functions of add-ins, or another file.</summary>
    /// <param name="IsOwn">Whether it is this workbook.</param>
    /// <param name="IsAddIn">Whether it stands for functions of add-ins.</param>
    /// <param name="Names">The names used from it.</param>
    public sealed record Source(bool IsOwn, bool IsAddIn, List<string> Names);

    private readonly record struct Written(int Font, int Format, int Pattern, int Fore);

    // The colours of a workbook that brings none of its own (ECMA-376, 18.8.27), from number 8 on.
    private static readonly int[] Usual =
    [
        0x000000, 0xFFFFFF, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0xFF00FF, 0x00FFFF, 0x800000, 0x008000, 0x000080, 0x808000, 0x800080, 0x008080, 0xC0C0C0, 0x808080,
        0x9999FF, 0x993366, 0xFFFFCC, 0xCCFFFF, 0x660066, 0xFF8080, 0x0066CC, 0xCCCCFF, 0x000080, 0xFF00FF, 0xFFFF00, 0x00FFFF, 0x800080, 0x800000, 0x008080, 0x0000FF,
        0x00CCFF, 0xCCFFFF, 0xCCFFCC, 0xFFFF99, 0x99CCFF, 0xFF99CC, 0xCC99FF, 0xFFCC99, 0x3366FF, 0x33CCCC, 0x99CC00, 0xFFCC00, 0xFF9900, 0xFF6600, 0x666699, 0x969696,
        0x003366, 0x339966, 0x003300, 0x333300, 0x993300, 0x993366, 0x333399, 0x333333,
    ];

    private static readonly string[] BuiltIn =
    [
        "Consolidate_Area", "Auto_Open", "Auto_Close", "Extract", "Database", "Criteria", "Print_Area", "Print_Titles", "Recorder", "Data_Form", "Auto_Activate", "Auto_Deactivate", "Sheet_Title", "_FilterDatabase",
    ];

    private readonly ReadContext _context;
    private readonly byte[] _book;
    private readonly List<Look> _fonts = [];
    private readonly List<int> _fontColours = [];
    private readonly List<Written> _written = [];
    private readonly Dictionary<int, string> _codes = [];
    private readonly Dictionary<int, NumberFormat> _formats = []; // by number: a code may be long and used by every style
    private readonly int[] _colours = [.. Usual];
    private readonly List<(string Text, IReadOnlyList<TextSpan> Spans, List<TextPart>? Parts)> _texts = [];
    private XlsxStyles.Style?[] _styles = [];

    public XlsBook(ReadOnlyMemory<byte> data, ReadContext context)
    {
        _context = context;
        byte[]? book;
        if (data.Span.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF]))
        {
            var file = new CompoundFile(data, context);
            var streams = file.Children(file.Root).Where(e => e.IsStream).ToList();
            // A file for both Excel 95 and 97 has a workbook for each.
            var entry = streams.Find(e => e.Name.Equals("Workbook", StringComparison.OrdinalIgnoreCase)) ?? streams.Find(e => e.Name.Equals("Book", StringComparison.OrdinalIgnoreCase))
                ?? throw ReadStopped.Unsupported("The file holds no Excel workbook.");
            book = file.Read(entry);
            if (streams.Find(e => e.Name == "\u0005SummaryInformation") is { } summary) Info = PropertySet.Info(file.Read(summary), context);
        }
        else
        {
            context.Unpacked(data.Length);
            book = data.ToArray(); // some programs write the records without a container around them
        }
        _book = book;
        Records = new(book, context);
        Read();
    }

    public XlsRecords Records { get; }
    public DocumentInfo Info { get; } = new();
    public List<Sheet> Sheets { get; } = [];
    public bool Since1904 { get; private set; }

    /// <summary>Whether the file comes from before Excel 97. Its formulas are written in another way.</summary>
    public bool IsOld => Records.Old is not null;

    /// <summary>The names of the workbook, as formulas count them, each with the number of the sheet it belongs to, or 0.</summary>
    public List<(string Text, int Sheet)> Names { get; } = [];

    public List<Source> Sources { get; } = [];

    /// <summary>For each number that formulas use for sheets: the source, and the first and the last sheet in it.</summary>
    public List<(int Source, int First, int Last)> Reaches { get; } = [];

    /// <summary>The records with the pictures of the workbook, when they were asked for.</summary>
    public List<byte[]> Drawings { get; } = [];

    /// <summary>
    /// Opens everything that comes after the record with the encryption ([MS-XLS] 2.2.10). The kind and the length of each record stay readable, and so does the content of a few, but the cipher
    /// runs on over them.
    /// </summary>
    private void Decrypt(XlsRecords records)
    {
        if (_context.WasEncrypted) throw ReadStopped.Damaged("The file says twice how it is encrypted.");
        if (IsOld || XlsRecords.U16At(records.Rest, 0) != 1) throw ReadStopped.Unsupported("The file is protected in the way of Excel 95, which is not read; save it as .xlsx.");
        var key = OfficeCrypt.Old.Open(records.Rest[2..], 1_024, _context);
        var walk = new OfficeCrypt.Old.Walk(key, _context);
        for (var at = records.After; at <= _book.Length - 4;)
        {
            _context.Work();
            int type = XlsRecords.U16At(_book, at), length = Math.Min(XlsRecords.U16At(_book, at + 2), _book.Length - at - 4);
            // BOF, FilePass, UsrExcl, FileLock, InterfaceHdr, RRDInfo and RRDHead stay as they are, and of a sheet its place in the stream.
            var clear = type is Begin or FilePass or 0x194 or 0x195 or 0xE1 or 0x196 or 0x138 ? length : type == BoundSheet ? Math.Min(4, length) : 0;
            if (length > clear) walk.Open(_book, at + 4 + clear, length - clear);
            at += 4 + length;
        }
        _context.WasEncrypted = true;
    }

    private void Read()
    {
        var records = Records;
        if (!records.Next() || records.Type is not (Begin or 0x9 or 0x209 or 0x409)) throw ReadStopped.Damaged("The file does not begin as a workbook does.");
        if (records.Type != Begin) throw ReadStopped.Unsupported("Files of Excel 4 and older are not read; save it as .xlsx.");
        int version = records.U16(), kind = records.U16();
        if (version < 0x600) records.Old = Encoding.Latin1;
        if (kind != 5)
        {
            // A sheet without a workbook around it.
            Sheets.Add(new("", 0, false, kind == 0x20 ? 2 : 0));
            return;
        }
        while (records.Next() && records.Type != Eof)
            switch (records.Type)
            {
                case FilePass: Decrypt(records); break;
                case CodePage: if (IsOld) records.Old = Letters(records.U16()); break;
                case Date1904: Since1904 = records.U16() == 1; break;
                case BoundSheet:
                    var place = records.U32();
                    int state = records.U8(), type = records.U8();
                    Sheets.Add(new(records.Text(true).Trim(), place, (state & 3) != 0, type));
                    _context.Characters(Sheets[^1].Name.Length);
                    break;
                case Font: ReadFont(); break;
                case Format:
                    var id = records.U16();
                    _codes[id] = records.Text(IsOld);
                    break;
                case Xf:
                    var body = records.Rest;
                    _context.Work(4);
                    int fill = XlsRecords.U16At(body, IsOld ? 8 : 18), pattern = IsOld ? XlsRecords.U16At(body, 10) & 0x3F : (int)(XlsRecords.U32At(body, 14) >> 26);
                    _written.Add(new(XlsRecords.U16At(body, 0), XlsRecords.U16At(body, 2), pattern, fill & 0x7F));
                    break;
                case Palette:
                    var count = Math.Min(records.U16(), _colours.Length);
                    for (var i = 0; i < count && !records.Ended; i++)
                    {
                        int red = records.U8(), green = records.U8(), blue = records.U8();
                        records.U8();
                        if (!records.Ended) _colours[i] = red << 16 | green << 8 | blue;
                    }
                    break;
                case Texts: ReadTexts(); break;
                case Name when !IsOld: ReadName(); break;
                case SupBook when !IsOld:
                    records.U16();
                    var mark = records.U16();
                    Sources.Add(new(mark == 0x401, mark == 0x3A01, []));
                    break;
                case ExternName when !IsOld && Sources.Count > 0:
                    records.Skip(6);
                    Sources[^1].Names.Add(records.Text(true));
                    break;
                case ExternSheet when !IsOld:
                    for (int i = 0, many = records.U16(); i < many && !records.Ended; i++) Reaches.Add((records.U16(), records.U16(), records.U16()));
                    break;
                case DrawingGroup when _context.Options.PictureData: Drawings.Add(records.Whole()); break;
            }
        _styles = new XlsxStyles.Style?[_written.Count];
        if (Sheets.Count == 0) throw ReadStopped.Damaged("The file has no list of its sheets.");
    }

    private static Encoding Letters(int page) => page switch
    {
        0 or 1200 => Encoding.Latin1, // 0 would be whatever this computer uses
        0x8000 => CodePagesEncodingProvider.Instance.GetEncoding(10000),
        0x8001 => CodePagesEncodingProvider.Instance.GetEncoding(1252),
        _ => CodePagesEncodingProvider.Instance.GetEncoding(page),
    } ?? Encoding.Latin1;

    private void ReadFont()
    {
        var body = Records.Rest;
        _context.Work(8);
        int flags = XlsRecords.U16At(body, 2), colour = XlsRecords.U16At(body, 4);
        _fonts.Add(new()
        {
            Size = XlsRecords.U16At(body, 0) / 20.0, Italic = (flags & 2) != 0, Strike = (flags & 8) != 0, Bold = XlsRecords.U16At(body, 6) >= 600,
            Raised = XlsRecords.U16At(body, 8) switch { 1 => TextStyle.Superscript, 2 => TextStyle.Subscript, _ => null },
        });
        _fontColours.Add(colour);
    }

    private void ReadName()
    {
        var records = Records;
        var flags = records.U16();
        records.U8();
        var length = records.U8();
        records.Skip(4);
        var sheet = records.U16();
        records.Skip(4);
        var isWide = (records.U8() & 1) != 0;
        if ((flags & 0x20) != 0 && length == 1)
        {
            // The names Excel gives itself are written as a number.
            var number = records.U8();
            Names.Add((number < BuiltIn.Length ? BuiltIn[number] : "", sheet));
            return;
        }
        var text = new StringBuilder();
        records.Letters(length, isWide, text);
        Names.Add((text.ToString(), sheet));
    }

    /// <summary>The texts that cells point to (2.4.265), each with the fonts used in it and how it is read aloud in Japanese.</summary>
    private void ReadTexts()
    {
        var records = Records;
        records.U32();
        var count = records.U32();
        var letters = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            _context.Work(6);
            int length = records.U16(), flags = records.U8();
            var runs = (flags & 8) != 0 ? records.U16() : 0;
            var more = (flags & 4) != 0 ? records.U32() : 0;
            if (records.Ended)
            {
                // An empty list that says it has texts does no harm: a cell that needs one says so.
                if (i > 0) _context.Warn(WarningKind.Damaged, "The list of texts is broken off.");
                return;
            }
            letters.Clear();
            records.Letters(length, (flags & 1) != 0, letters);
            _texts.Add(runs == 0 ? (letters.ToString().Trim(), [], null) : Rich(letters, runs, false));
            records.Skip(more);
        }
    }

    /// <summary>A text whose fonts change at the places that are written after it. Its parts are only given when one of them says a colour or is too small to read.</summary>
    public (string Text, IReadOnlyList<TextSpan> Spans, List<TextPart>? Parts) Rich(StringBuilder letters, int runs, bool isShort)
    {
        var text = new TextBuilder();
        var from = 0;
        var look = default(Look); // up to the first change the letters are those of the cell
        List<TextPart>? parts = null;
        var judged = false;
        for (var i = 0; i < runs && !Records.Ended; i++)
        {
            _context.Work();
            int place = isShort ? Records.U8() : Records.U16(), font = isShort ? Records.U8() : Records.U16();
            if (Records.Ended) break;
            Upto(place);
            look = FontAt(font);
            if (FontIndex(font) is var at && at < _fonts.Count) look.Colour = _fontColours[at] == 0x7FFF ? Look.Unknown : Colour(_fontColours[at]);
        }
        Upto(letters.Length);
        var (all, spans) = text.Take(out var begin);
        if (!judged || all.Length == 0) return (all, spans, null);
        return (all, spans, TextPart.Moved(parts!, begin, all.Length));

        void Upto(int place)
        {
            place = Math.Min(place, letters.Length);
            if (place <= from) return;
            var start = text.Length;
            text.Text.Append(letters, from, place - from);
            text.Mark(start, look.Style);
            _context.Held(TextPart.SizeWhileRead); // a change of the font has four bytes
            (parts ??= []).Add(new(start, text.Length - start, look));
            judged |= look.Colour is not null || look.Size is <= 2;
            from = place;
        }
    }

    public (string Text, IReadOnlyList<TextSpan> Spans, List<TextPart>? Parts)? Text(uint index) => index < (uint)_texts.Count ? _texts[(int)index] : null;

    // There is no font with the number 4, and nobody remembers why.
    private int FontIndex(int number) => number < 4 ? number : number - 1;

    private Look FontAt(int number) => FontIndex(number) is var index && index < _fonts.Count ? _fonts[index] : default;

    private int Colour(int number) => number < 8 ? Usual[number] : number < 8 + _colours.Length ? _colours[number - 8] : Look.Unknown;

    /// <summary>How the cells with this number look.</summary>
    public XlsxStyles.Style Style(int index)
    {
        if (index >= _styles.Length) return XlsxStyles.Plain;
        if (_styles[index] is { } known) return known;
        var (font, number, pattern, fore) = _written[index];
        // The day and month of format 14 change places with the country, whatever is written for it.
        if (!_formats.TryGetValue(number, out var format)) _formats[number] = format = new(number != 14 && _codes.TryGetValue(number, out var own) ? own : NumberFormat.OfNumber(number));
        var look = FontAt(font);
        if (FontIndex(font) is var at && at < _fonts.Count) look.Colour = _fontColours[at] == 0x7FFF ? null : Colour(_fontColours[at]);
        look.Behind = pattern == 0 ? null : pattern == 1 ? Colour(fore) : Look.Unknown;
        return _styles[index] = new(format, look);
    }
}
