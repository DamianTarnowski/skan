using System.Runtime.InteropServices;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>
/// The objects of a file: where they are (7.5), and a way to find them again when the file lies about it, which files that were cut, joined or mended do all the time.
/// </summary>
internal sealed class PdfFile
{
    private const int MostObjects = 1 << 23, MostSections = 4096, MostLoading = 100;

    private enum Kind : byte { Free, InFile, InStream }

    private readonly byte[] _data;
    private readonly int _length, _shift; // some files have something in front of "%PDF-", and all places are counted from there
    private readonly ReadContext _context;
    private readonly Dictionary<int, (Kind Kind, int At, int Extra)> _places = []; // Extra: the generation, or the index in the object stream
    private readonly Dictionary<int, object?> _known = [];
    private readonly HashSet<int> _loading = [];
    private readonly Dictionary<int, Pack?> _packs = [];
    private (int From, int To) _endOfStream = (0, -1), _endOfObject = (0, -1);
    private PdfCrypt? _crypt;

    /// <summary>Whether only the files attached to the document need a password.</summary>
    public bool AreFilesLocked => _crypt is { AreFilesLocked: true };
    private bool _rebuilt;

    /// <summary>An object stream: many small objects packed together.</summary>
    private sealed record Pack(byte[] Data, int Length, int[] Numbers, int[] Offsets, int First);

    /// <summary>The whole file as it is.</summary>
    public ReadOnlySpan<byte> Bytes => _data.AsSpan(0, _length);

    public Dict Trailer { get; } = new();

    /// <summary>Whether the places of the objects had to be found by looking at the whole file.</summary>
    public bool IsRepaired => _rebuilt;

    public Dict? Root => Get(Trailer["Root"]) as Dict;

    public PdfFile(ReadOnlyMemory<byte> file, ReadContext context)
    {
        _context = context;
        (_data, _length) = MemoryMarshal.TryGetArray(file, out var segment) && segment is { Array: not null, Offset: 0 } ? (segment.Array, segment.Count) : (file.ToArray(), file.Length);
        var d = _data.AsSpan(0, _length);
        _shift = Math.Max(0, d[..Math.Min(d.Length, 1024)].IndexOf("%PDF-"u8));
        if (d.LastIndexOf("startxref"u8) is >= 0 and var tail && Lexer(tail + 9, false).Next() is double at) ReadSections(at);
        Unlock(); // before the catalogue is looked for, which may lie in an encrypted object stream
        if (Root is not { } root || Get(root["Pages"]) is not Dict) Rebuild();
    }

    private PdfLexer Lexer(int at, bool references = true) => new(_data, at, _length, references, _context);

    /// <summary>Whether it had to be decrypted, with a password or without one.</summary>
    public bool IsEncrypted { get; private set; }

    private void Unlock()
    {
        if (Trailer["Encrypt"] is not { } reference || Get(reference) is not Dict e) return;
        var id = Get(Trailer["ID"]) is List<object?> { Count: > 0 } ids && Get(ids[0]) is byte[] first ? first : [];
        _crypt = PdfCrypt.Open(e, id, _context.Options.Password, Get)
            ?? throw new ReadStopped(ReadRejection.Password, _context.Options.Password is null ? "The file is encrypted and needs a password." : "The password does not open the file.");
        _known.Clear();
        _packs.Clear();
        if (reference is Ref r) _known[r.Number] = e; // it is the one thing that is not encrypted
        IsEncrypted = true;
    }

    private void ReadSections(double start)
    {
        var seen = new HashSet<int>();
        var queue = new Queue<double>([start]);
        while (queue.TryDequeue(out var where) && seen.Count < MostSections)
        {
            if (where < 0 || where + _shift >= _length || !seen.Add((int)where)) continue;
            var lexer = Lexer((int)where + _shift);
            Dict? trailer = null;
            var first = lexer.Next();
            if (first is Keyword { Value: "xref" })
            {
                var free = new List<double>();
                trailer = ReadTable(lexer, free);
                // A file for old readers and new ones calls the objects free that only the new ones can find, in the stream named here (7.5.8.4).
                if (trailer?["XRefStm"] is double hybrid && hybrid >= 0 && hybrid + _shift < _length && seen.Add((int)hybrid)) ReadStreamAt((int)hybrid + _shift);
                foreach (var number in free) Place(number, Kind.Free, 0, 0);
            }
            else trailer = ReadStreamAt((int)where + _shift);
            if (trailer is null) continue;
            foreach (var (key, value) in trailer.Items) if (!Trailer.Has(key)) Trailer[key] = value; // the newest section comes first
            if (trailer["Prev"] is double previous) queue.Enqueue(previous);
        }

        Dict? ReadStreamAt(int at)
        {
            var lexer = Lexer(at);
            if (lexer.Next() is not double || lexer.Next() is not double || lexer.Next() is not Keyword { Value: "obj" } || ReadBody(lexer, -1, 0) is not PdfStream stream) return null;
            ReadPlaces(stream);
            return stream.Dict;
        }
    }

    private Dict? ReadTable(PdfLexer lexer, List<double> free)
    {
        while (true)
        {
            var from = lexer.Next();
            if (from is Keyword { Value: "trailer" }) return lexer.Next() as Dict;
            if (from is not double first || lexer.Next() is not double count) return null;
            for (var i = 0; i < count; i++)
            {
                if (lexer.Next() is not double offset || lexer.Next() is not double generation || lexer.Next() is not Keyword kind) return null;
                if (kind.Value == "n") Place(first + i, Kind.InFile, offset, generation); else free.Add(first + i);
            }
        }
    }

    private void Place(double number, Kind kind, double at, double extra)
    {
        if (number is >= 0 and < MostObjects) _places.TryAdd((int)number, (kind, (int)Math.Clamp(at, 0, int.MaxValue), (int)Math.Clamp(extra, 0, int.MaxValue)));
    }

    /// <summary>A cross-reference stream (7.5.8).</summary>
    private void ReadPlaces(PdfStream stream)
    {
        var data = Data(stream).Span;
        if (Get(stream.Dict["W"]) is not List<object?> { Count: >= 3 } w) return;
        Span<int> widths = stackalloc int[3];
        for (var i = 0; i < 3; i++) widths[i] = Get(w[i]) is double width and >= 0 and <= 8 ? (int)width : 0;
        var row = widths[0] + widths[1] + widths[2];
        if (row == 0) return;
        var index = Get(stream.Dict["Index"]) as List<object?> ?? [0.0, Get(stream.Dict["Size"])];
        for (int i = 0, at = 0; i + 1 < index.Count; i += 2)
        {
            if (index[i] is not double first || index[i + 1] is not double count) return;
            for (var k = 0; k < count && at + row <= data.Length; k++)
            {
                _context.Work();
                long Field(ReadOnlySpan<byte> bytes, long otherwise)
                {
                    if (bytes.IsEmpty) return otherwise;
                    long value = 0;
                    foreach (var b in bytes) value = value << 8 | b;
                    return value;
                }
                var kind = Field(data.Slice(at, widths[0]), 1);
                long a = Field(data.Slice(at + widths[0], widths[1]), 0), b = Field(data.Slice(at + widths[0] + widths[1], widths[2]), 0);
                at += row;
                if (kind is >= 0 and <= 2) Place(first + k, (Kind)kind, a, b);
            }
        }
    }

    /// <summary>Forgets the tables and finds every object by looking at the whole file once.</summary>
    private void Rebuild()
    {
        if (_rebuilt) return;
        _rebuilt = true;
        _known.Clear();
        _packs.Clear();
        _places.Clear();
        _context.Work(_length / 16);
        var file = _data.AsSpan(0, _length);
        for (var at = 0; file[at..].IndexOf("obj"u8) is >= 0 and var hit;)
        {
            at += hit + 3;
            // Backwards from "obj": the generation, then the number.
            var p = at - 4;
            if (!Number(ref p, file, 5, out _) || !Number(ref p, file, 9, out var number)) continue;
            if (number < MostObjects) _places[number] = (Kind.InFile, p + 1 - _shift, 0); // the last one with this number is the newest
        }
        for (var at = 0; file[at..].IndexOf("trailer"u8) is >= 0 and var hit;)
        {
            at += hit + 7;
            if (Lexer(at).Next() is Dict trailer) foreach (var (key, value) in trailer.Items) Trailer[key] = value;
        }
        var packs = new List<int>();
        foreach (var number in _places.Keys.ToArray())
        {
            var o = Get(new Ref(number, 0));
            if ((o as Dict ?? (o as PdfStream)?.Dict) is not { } dict) continue;
            switch ((dict["Type"] as Name)?.Value)
            {
                case "Catalog":
                    Trailer["Root"] = new Ref(number, 0);
                    break;
                case "ObjStm":
                    packs.Add(number);
                    break;
                case "XRef":
                    foreach (var key in (ReadOnlySpan<string>)["Root", "Encrypt", "ID", "Info"]) if (dict.Has(key)) Trailer[key] = dict[key];
                    break;
            }
        }
        if (_crypt is null) Unlock();
        // Files are changed by adding to their end, so of two objects with one number the later one counts.
        foreach (var (at, number) in packs.Select(p => (_places[p].At, p)).Order().ToList())
            if (Unpack(number) is { } pack)
                for (var i = 0; i < pack.Numbers.Length; i++)
                    if (pack.Numbers[i] is >= 0 and var inside && (!_places.TryGetValue(inside, out var other) || other.Kind != Kind.InFile || other.At < at)) _places[inside] = (Kind.InStream, number, i);
        _known.Clear();
        if (Root is not null) return;
        foreach (var (number, place) in _places.ToArray())
            if (place.Kind == Kind.InStream && Get(new Ref(number, 0)) is Dict dict && dict["Type"] is Name { Value: "Catalog" }) Trailer["Root"] = new Ref(number, 0);

        static bool Number(ref int p, ReadOnlySpan<byte> file, int most, out int value)
        {
            value = 0;
            while (p >= 0 && PdfLexer.IsSpace(file[p])) p--;
            var last = p;
            for (var scale = 1; p >= 0 && last - p < most && file[p] is >= (byte)'0' and <= (byte)'9'; p--, scale *= 10) value += (file[p] - '0') * scale;
            return p < last && (most != 5 || p >= 0 && PdfLexer.IsSpace(file[p]));
        }
    }

    /// <summary>The object itself, when this is a reference to it.</summary>
    public object? Get(object? o)
    {
        for (var hops = 0; o is Ref reference; hops++)
        {
            if (hops > 16) return null;
            o = Load(reference.Number);
        }
        return o;
    }

    public Dict? DictOf(object? o) => Get(o) switch { Dict dict => dict, PdfStream stream => stream.Dict, _ => null };
    public double NumberOf(object? o, double otherwise = 0) => Get(o) is double number ? number : otherwise;
    public int IntOf(object? o, int otherwise = 0) => Get(o) is double number ? (int)Math.Clamp(number, int.MinValue, int.MaxValue) : otherwise;
    public string? NameOf(object? o) => (Get(o) as Name)?.Value;
    public string? TextOf(object? o)
    {
        if (Get(o) is not byte[] bytes) return null;
        _context.Work(1 + bytes.Length / 16);
        return PdfText.Decode(bytes).Trim('\0', ' ', '\r', '\n', '\t') is { Length: > 0 } text ? text : null;
    }

    /// <summary>At least <paramref name="count"/> numbers, or null.</summary>
    public double[]? NumbersOf(object? o, int count)
    {
        if (Get(o) is not List<object?> list || list.Count < count) return null;
        var numbers = new double[count];
        for (var i = 0; i < count; i++) numbers[i] = NumberOf(list[i]);
        return numbers;
    }

    private object? Load(int number)
    {
        if (_known.TryGetValue(number, out var known)) return known;
        if (!_places.TryGetValue(number, out var place) || place.Kind == Kind.Free || _loading.Count > MostLoading || !_loading.Add(number)) return null;
        object? result = null;
        var isWrong = false;
        try
        {
            if (place.Kind == Kind.InFile)
            {
                var lexer = Lexer(Math.Min(place.At, _length) + _shift);
                if (lexer.Next() is double n && n == number && lexer.Next() is double generation && lexer.Next() is Keyword { Value: "obj" })
                    result = Decrypt(ReadBody(lexer, number, (int)generation), number, (int)generation, 0);
                else isWrong = true;
            }
            else if (Unpack(place.At) is { } pack)
            {
                var index = place.Extra < pack.Numbers.Length && pack.Numbers[place.Extra] == number ? place.Extra : Array.IndexOf(pack.Numbers, number);
                if (index >= 0) result = new PdfLexer(pack.Data, pack.First + pack.Offsets[index], pack.Length, true, _context).Next();
                if (result is Keyword || result == PdfLexer.End) result = null;
            }
        }
        finally
        {
            _loading.Remove(number);
        }
        if (isWrong && !_rebuilt)
        {
            Rebuild();
            return Load(number);
        }
        return _known[number] = result;
    }

    private object? Decrypt(object? o, int number, int generation, int depth)
    {
        if (_crypt is null) return o;
        switch (o)
        {
            case byte[] text:
                _context.Work(1 + text.Length / 64);
                return _crypt.String(text, number, generation);
            case List<object?> list:
                for (var i = 0; i < list.Count; i++) list[i] = Decrypt(list[i], number, generation, depth + 1);
                return list;
            case Dict dict:
                return DecryptDict(dict, number, generation, depth);
            case PdfStream stream:
                DecryptDict(stream.Dict, number, generation, depth);
                return stream;
            default:
                return o;
        }
    }

    private Dict DecryptDict(Dict dict, int number, int generation, int depth)
    {
        // An electronic signature is the one text that is not encrypted (7.6.2).
        var isSignature = dict.Has("ByteRange") && dict.Has("Filter");
        foreach (var (key, value) in dict.Items) if (value is byte[] or List<object?> or Dict && !(isSignature && key == "Contents")) dict[key] = Decrypt(value, number, generation, depth + 1);
        return dict;
    }

    private object? ReadBody(PdfLexer lexer, int number, int generation)
    {
        var body = lexer.Next();
        if (body == PdfLexer.End || body is Keyword) return null;
        if (body is not Dict dict) return body;
        if (lexer.Next() is not Keyword { Value: "stream" }) return body;
        var at = lexer.Position;
        if (at < _length && _data[at] == 13) at++;
        if (at < _length && _data[at] == 10) at++;
        var length = Get(dict["Length"]) is double given and >= 0 ? (long)given : -1;
        if (length < 0 || at + length > _length || !EndsAt(at + (int)length))
        {
            var end = NextAfter(at, "endstream"u8, ref _endOfStream);
            if (end == _length) end = NextAfter(at, "endobj"u8, ref _endOfObject);
            length = end - at;
        }
        return new PdfStream(dict, at, (int)length, number, generation);
    }

    /// <summary>Where the word comes next, or the end of the file. The last answer is remembered, or a file of streams without an end would be gone over again for each of them.</summary>
    private int NextAfter(int at, ReadOnlySpan<byte> word, ref (int From, int To) known)
    {
        if (at >= known.From && at <= known.To) return known.To;
        var hit = _data.AsSpan(at, _length - at).IndexOf(word);
        known = (at, hit < 0 ? _length : at + hit);
        _context.Work(1 + (known.To - at) / 64);
        return known.To;
    }

    private bool EndsAt(int at)
    {
        for (var i = 0; i < 4 && at < _length && PdfLexer.IsSpace(_data[at]); i++) at++;
        var rest = _data.AsSpan(at, _length - at);
        return rest.StartsWith("endstream"u8) || rest.StartsWith("endobj"u8);
    }

    private Pack? Unpack(int number)
    {
        if (_packs.TryGetValue(number, out var known)) return known;
        _packs[number] = null;
        if (_places.TryGetValue(number, out var place) && place.Kind != Kind.InFile) return null; // an object stream never lies in another
        if (Get(new Ref(number, 0)) is not PdfStream stream) return null;
        var data = Segment(Data(stream));
        var count = Math.Clamp(IntOf(stream.Dict["N"]), 0, data.Count / 2);
        _context.Held(data.Count + 8L * count);
        var first = Math.Clamp(IntOf(stream.Dict["First"]), 0, data.Count);
        var lexer = new PdfLexer(data.Array!, 0, first, false, _context);
        int[] numbers = new int[count], offsets = new int[count];
        for (var i = 0; i < count; i++)
        {
            numbers[i] = lexer.Next() is double n and >= 0 and < MostObjects ? (int)n : -1;
            offsets[i] = lexer.Next() is double offset && offset >= 0 && offset < data.Count - first ? (int)offset : data.Count - first;
        }
        return _packs[number] = new(data.Array!, data.Count, numbers, offsets, first);
    }

    /// <summary>The bytes as an array that starts at 0.</summary>
    public static ArraySegment<byte> Segment(ReadOnlyMemory<byte> data) =>
        MemoryMarshal.TryGetArray(data, out var segment) && segment is { Array: not null, Offset: 0 } ? segment : new(data.ToArray());

    /// <summary>The bytes of a stream, unpacked; empty for a picture that is packed as one.</summary>
    public ReadOnlyMemory<byte> Data(PdfStream stream)
    {
        var data = Data(stream, out var picture);
        return picture is null ? data : default;
    }

    /// <summary>The bytes of a stream, unpacked up to the filter that packs pictures.</summary>
    public ReadOnlyMemory<byte> Data(PdfStream stream, out (string Filter, Dict? Parameters)? picture)
    {
        var raw = Raw(stream);
        _context.Work(1 + raw.Length / 64);
        return PdfFilters.Decode(raw, Filters(stream.Dict), _context, out picture);
    }

    /// <summary>The bytes as they are in the file, but for the encryption.</summary>
    public ReadOnlyMemory<byte> Raw(PdfStream stream)
    {
        ReadOnlyMemory<byte> raw = _data.AsMemory(stream.Start, Math.Min(stream.Length, _length - stream.Start));
        if (_crypt is null || stream.Number < 0 || NameOf(stream.Dict["Type"]) == "XRef") return raw;
        _context.Unpacked(raw.Length);
        string? own = null;
        if (stream.Dict["Filter"] is { } filter)
        {
            var first = Get(filter) is List<object?> { Count: > 0 } list ? list[0] : filter;
            if (NameOf(first) == "Crypt")
            {
                var parameters = Get(stream.Dict["DecodeParms"]);
                own = NameOf(DictOf(parameters is List<object?> { Count: > 0 } each ? each[0] : parameters)?["Name"]) ?? "Identity";
            }
        }
        return _crypt.Stream(raw, stream.Number, stream.Generation, NameOf(stream.Dict["Type"]) == "EmbeddedFile", own);
    }

    /// <summary>The same for a picture written in the middle of a page.</summary>
    public ReadOnlyMemory<byte> Unpack(ReadOnlyMemory<byte> raw, Dict dict, out (string Filter, Dict? Parameters)? picture) => PdfFilters.Decode(raw, Filters(dict), _context, out picture);

    private List<(string, Dict?)> Filters(Dict dict)
    {
        var chain = new List<(string, Dict?)>();
        object? filter = Get(dict["Filter"] ?? dict["F"]), parameters = Get(dict["DecodeParms"] ?? dict["DP"]);
        if (filter is Name one) chain.Add((one.Value, Flat(parameters is List<object?> { Count: > 0 } list ? list[0] : parameters)));
        else if (filter is List<object?> many)
            for (var i = 0; i < many.Count && i < 32; i++)
                if (NameOf(many[i]) is { } name) chain.Add((name, Flat(parameters is List<object?> each ? i < each.Count ? each[i] : null : many.Count == 1 ? parameters : null)));
        return chain;

        Dict? Flat(object? o)
        {
            if (Get(o) is not Dict from) return null;
            var flat = new Dict();
            foreach (var (key, value) in from.Items) flat[key] = Get(value);
            return flat;
        }
    }

    /// <summary>Pages in order, each with what it inherits from the tree above it (7.7.3).</summary>
    public List<PdfPage> Pages()
    {
        var pages = Walk();
        if (pages.Count == 0 && !_rebuilt)
        {
            Rebuild();
            pages = Walk();
        }
        if (pages.Count == 0) // no tree at all: take every page there is
            foreach (var number in _places.Keys.Order().ToArray())
                if (Get(new Ref(number, 0)) is Dict dict && NameOf(dict["Type"]) == "Page") pages.Add(MakePage(dict, dict["Resources"], dict["MediaBox"], dict["CropBox"], dict["Rotate"], number));
        return pages;
    }

    private List<PdfPage> Walk()
    {
        var pages = new List<PdfPage>();
        if (Root is not { } root) return pages;
        var seen = new HashSet<Dict>(ReferenceEqualityComparer.Instance);
        // Of each list on the way down only the place is kept, not all that is still to come: a short file can say a long list again and again.
        var stack = new Stack<(List<object?> Kids, int Next, object? Resources, object? Media, object? Crop, object? Rotate)>([([root["Pages"]], 0, null, null, null, null)]);
        while (stack.TryPop(out var above))
        {
            _context.Work();
            if (above.Next >= above.Kids.Count) continue;
            stack.Push(above with { Next = above.Next + 1 });
            var kid = above.Kids[above.Next];
            if (Get(kid) is not Dict node)
            {
                if (kid is Ref) _context.Warn(WarningKind.Damaged, "A page that the document names is not in the file.");
                continue;
            }
            if (!seen.Add(node)) continue;
            object? resources = node["Resources"] ?? above.Resources, media = node["MediaBox"] ?? above.Media, crop = node["CropBox"] ?? above.Crop, rotate = node["Rotate"] ?? above.Rotate;
            if (Get(node["Kids"]) is List<object?> kids && NameOf(node["Type"]) != "Page") stack.Push((kids, 0, resources, media, crop, rotate));
            else pages.Add(MakePage(node, resources, media, crop, rotate, (kid as Ref)?.Number ?? -1));
        }
        return pages;
    }

    private PdfPage MakePage(Dict dict, object? resources, object? media, object? crop, object? rotate, int number)
    {
        var sheet = Box(media) ?? [0, 0, 612, 792];
        var box = Box(crop) is { } cut && Math.Min(cut[2], sheet[2]) - Math.Max(cut[0], sheet[0]) > 1 && Math.Min(cut[3], sheet[3]) - Math.Max(cut[1], sheet[1]) > 1
            ? [Math.Max(cut[0], sheet[0]), Math.Max(cut[1], sheet[1]), Math.Min(cut[2], sheet[2]), Math.Min(cut[3], sheet[3])] : sheet;
        // How many points a unit of the page has; for sheets over five metres, such as plans of roads.
        var unit = Get(dict["UserUnit"]) is { } size && NumberOf(size) is > 0.001 and < 100_000 and var points ? points : 1;
        return new(dict, DictOf(resources) ?? new Dict(), box, (IntOf(rotate) / 90 % 4 + 4) % 4, number) { Unit = unit };

        double[]? Box(object? o)
        {
            if (NumbersOf(o, 4) is not { } n) return null;
            double[] sorted = [Math.Min(n[0], n[2]), Math.Min(n[1], n[3]), Math.Max(n[0], n[2]), Math.Max(n[1], n[3])];
            return sorted[2] - sorted[0] >= 1 && sorted[3] - sorted[1] >= 1 ? sorted : null;
        }
    }

    /// <summary>What a page draws: one stream or several, which are read as if joined with a line break. <paramref name="isWhole"/> says whether all of them could be read.</summary>
    public ArraySegment<byte> Contents(PdfPage page, out bool isWhole)
    {
        var contents = Get(page.Dict["Contents"]);
        isWhole = contents is not null || page.Dict["Contents"] is null; // a page may be empty, but not point to nothing
        if (contents is PdfStream one) return Segment(Read(one, ref isWhole));
        if (contents is not List<object?> many) return new([]);
        var all = new MemoryStream();
        foreach (var part in many)
        {
            _context.Work();
            if (Get(part) is not PdfStream stream) { isWhole = false; continue; }
            all.Write(Read(stream, ref isWhole).Span);
            all.WriteByte(10);
            if (all.Length > _context.LargestPart) throw new ReadStopped(ReadRejection.TooLarge, $"A page takes more than {_context.LargestPart} bytes when unpacked.");
        }
        return new(all.GetBuffer(), 0, (int)all.Length);

        ReadOnlyMemory<byte> Read(PdfStream stream, ref bool isWhole)
        {
            var data = Data(stream, out var unknown);
            if (unknown is null) return data;
            isWhole = false;
            return default;
        }
    }
}

/// <summary>A page with everything it inherits. <paramref name="Box"/> is its visible part, <paramref name="Turns"/> how many quarters it is turned clockwise, <paramref name="Object"/> the number of its object.</summary>
internal sealed record PdfPage(Dict Dict, Dict Resources, double[] Box, int Turns, int Object)
{
    /// <summary>How many points a unit of <see cref="Box"/> and of what the page draws has: nearly always one.</summary>
    public double Unit { get; init; } = 1;
}
