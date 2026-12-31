using Skan.Reading;

namespace Skan.Pdf;

/// <summary>
/// Makes files out of the pictures on the pages: a JPEG stays as it was, and what PDF keeps as bare pixels becomes a PNG, so that a program or a vision model can open it.
/// </summary>
internal sealed class PictureMaker(PdfFile file, ReadContext context)
{
    private const int LargestSide = 1 << 16;
    private const double Smallest = 10; // points; anything smaller is a bullet or a line

    private sealed record Made(string? Type, byte[]? Data, int Width, int Height);

    private readonly Dictionary<PdfStream, Made> _made = new(ReferenceEqualityComparer.Instance); // a logo is on every page

    /// <summary>The pictures of a page that are worth a block. A scan that was cut into strips is one picture, unless the bytes are asked for, which come strip by strip.</summary>
    public List<Picture> Pictures(PageDrawing page, int number, Func<int, string?> description)
    {
        var output = new List<Picture>();
        var seen = new HashSet<(Bounds, object?)>();
        foreach (var drawn in page.Pictures)
        {
            context.Work();
            var b = drawn.Bounds;
            b = new(Math.Max(0, b.Left), Math.Max(0, b.Top), Math.Min(page.Width, b.Right), Math.Min(page.Height, b.Bottom));
            if (b.Width < 1 || b.Height < 1 || !seen.Add((b, drawn.Stream))) continue;
            int width = file.IntOf(drawn.Dict["Width"] ?? drawn.Dict["W"]), height = file.IntOf(drawn.Dict["Height"] ?? drawn.Dict["H"]);
            var isStrip = output.Count > 0 && output[^1].Bounds is { } above && Math.Abs(above.Left - b.Left) < 1 && Math.Abs(above.Right - b.Right) < 1 && (Math.Abs(above.Bottom - b.Top) < 1.5 || Math.Abs(above.Top - b.Bottom) < 1.5);
            if (isStrip && !context.Options.PictureData)
            {
                var whole = output[^1];
                output[^1] = whole with { Bounds = whole.Bounds!.Value.Union(b), PixelHeight = whole.PixelWidth == width ? whole.PixelHeight + height : whole.PixelHeight };
                continue;
            }
            if (width <= 2 || height <= 2) continue; // a coloured area
            var picture = new Picture { Page = number, Bounds = b, PixelWidth = width, PixelHeight = height, Description = drawn.Mark >= 0 ? description(drawn.Mark) : null };
            if (context.Options.PictureData)
            {
                var made = Make(drawn);
                if (made.Data is null) context.Warn(WarningKind.LeftOut, "A picture is kept in a way that Skan does not unpack. Its place is given, but not its bytes.", number);
                else picture = picture with { ContentType = made.Type, Data = made.Data };
            }
            output.Add(picture);
            if (context.Options.PictureData && Letters(drawn, width, height) is { } letters)
            {
                var made = Make(letters);
                if (made.Data is null) context.Warn(WarningKind.LeftOut, "The stencil of a picture is kept in a way that Skan does not unpack. The picture is given without it.", number);
                else output.Add(picture with { PixelWidth = made.Width, PixelHeight = made.Height, ContentType = made.Type, Data = made.Data });
            }
        }
        output.RemoveAll(p => p.Bounds is { } b && (b.Width < Smallest || b.Height < Smallest));
        return output;
    }

    /// <summary>
    /// The stencil through which a picture is painted (8.9.6.3), when it is much finer than the picture. Programs that pack scans in layers put the colours of the ink
    /// in a coarse picture and the letters in the stencil, so the picture alone would be a page without its text.
    /// </summary>
    private DrawnPicture? Letters(in DrawnPicture drawn, int width, int height)
    {
        if (file.Get(drawn.Dict["Mask"]) is not PdfStream stencil || file.Get(stencil.Dict["ImageMask"]) is not true) return null;
        long own = (long)width * height, finer = (long)file.IntOf(stencil.Dict["Width"]) * file.IntOf(stencil.Dict["Height"]);
        return finer / 4 >= own ? drawn with { Stream = stencil, Dict = stencil.Dict } : null;
    }

    private Made Make(in DrawnPicture drawn)
    {
        if (drawn.Stream is null) return File(drawn);
        if (!_made.TryGetValue(drawn.Stream, out var made)) _made[drawn.Stream] = made = File(drawn);
        return made;
    }

    private Made File(in DrawnPicture drawn)
    {
        var dict = drawn.Dict;
        int width = file.IntOf(dict["Width"] ?? dict["W"]), height = file.IntOf(dict["Height"] ?? dict["H"]);
        var none = new Made(null, null, width, height);
        if (width is < 1 or > LargestSide || height is < 1 or > LargestSide) return none;
        (string Filter, Dict? Parameters)? packed = null;
        var data = drawn.Stream is { } stream ? file.Data(stream, out packed) : file.Unpack(drawn.Inline, dict, out packed);
        var isScan = false; // black and white, one bit for each pixel whatever else the file says
        switch (packed?.Filter)
        {
            case null: break;
            case "DCTDecode" or "DCT": return new("image/jpeg", Counted(data), width, height);
            case "JPXDecode": return new("image/jp2", Counted(data), width, height);
            case "CCITTFaxDecode" or "CCF" when Fax(data.Span, packed?.Parameters, width, height) is { } fax: (data, isScan) = (fax, true); break;
            case "JBIG2Decode" when Jbig2.Decode(data.Span, file.Get(packed?.Parameters?["JBIG2Globals"]) is PdfStream shared ? file.Data(shared).Span : default, width, height, context) is { } scan: (data, isScan) = (scan, true); break;
            default: return none;
        }
        var isMask = file.Get(dict["ImageMask"] ?? dict["IM"]) is true;
        var bits = isMask || isScan ? 1 : file.IntOf(dict["BitsPerComponent"] ?? dict["BPC"], 8);
        if (bits is not (1 or 2 or 4 or 8 or 16)) return none;
        var space = isMask ? Colours.Grey : Colours.Of(file, dict["ColorSpace"] ?? dict["CS"], context);
        if (space is null) return none;
        var decode = file.Get(dict["Decode"] ?? dict["D"]) is List<object?> { Count: < 100 } list && list.Count >= 2 * space.Count ? file.NumbersOf(list, 2 * space.Count) : null;
        var stride = ((long)width * space.Count * bits + 7) / 8;
        if (stride * height > context.LargestPart) return none;
        var rows = data;
        if (rows.Length < stride * height) // cut off: what is missing stays black
        {
            if (rows.Length < stride) return none;
            context.Unpacked(stride * height);
            var whole = new byte[stride * height];
            rows.CopyTo(whole);
            rows = whole;
        }
        context.Work((long)width * height / 16 + 1);
        var alpha = Transparency(dict, width, height);
        var staysPacked = space.Count == 1 && bits <= 8 && alpha is null; // a plan of a building, one bit for a pixel, may be very large and still small in memory
        if (!staysPacked && (long)width * height * 4 > context.LargestPart) return none;
        if (space.Count == 1 && bits <= 8)
        {
            // One value for each pixel: the picture stays as it is, and only the meaning of the values is written down.
            var colours = 1 << bits;
            var palette = new byte[colours * 3];
            var isGrey = true;
            for (var i = 0; i < colours; i++)
            {
                double low = decode?[0] ?? 0, high = decode?[1] ?? (space.IsIndexed ? colours - 1 : 1);
                var rgb = space.At([low + i * (high - low) / (colours - 1)]);
                (palette[3 * i], palette[3 * i + 1], palette[3 * i + 2]) = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
                isGrey &= rgb == i * 255 / (colours - 1) * 0x010101;
            }
            if (alpha is null) return Png(PngWriter.Write(rows.Span, width, height, bits, isGrey ? (byte)0 : (byte)3, palette));
            var pixels = new byte[width * height * 4];
            context.Unpacked(pixels.Length);
            for (var y = 0; y < height; y++)
            {
                var row = rows.Span.Slice((int)(y * stride), (int)stride);
                for (var x = 0; x < width; x++)
                {
                    var value = row[x * bits / 8] >> 8 - bits - x * bits % 8 & colours - 1;
                    var to = (y * width + x) * 4;
                    palette.AsSpan(3 * value, 3).CopyTo(pixels.AsSpan(to));
                    pixels[to + 3] = alpha.Value.Span[y * width + x];
                }
            }
            return Png(PngWriter.Write(pixels, width, height, 8, 6));
        }
        return Png(Many(rows.Span, width, height, (int)stride, bits, space, decode, alpha));

        Made Png(byte[] bytes)
        {
            context.Unpacked(bytes.Length);
            return new("image/png", bytes, width, height);
        }

        byte[] Counted(ReadOnlyMemory<byte> bytes) // a copy, so that the whole PDF is not kept alive by it
        {
            context.Unpacked(bytes.Length);
            return bytes.ToArray();
        }
    }

    /// <summary>A page as a fax machine sends it. Rows that are missing stay white, the colour of the paper.</summary>
    private byte[]? Fax(ReadOnlySpan<byte> data, Dict? says, int width, int height)
    {
        bool Is(string name, bool otherwise = false) => file.Get(says?[name]) as bool? ?? otherwise;
        var options = new CcittOptions
        {
            K = file.IntOf(says?["K"]), Columns = file.IntOf(says?["Columns"], 1728), Rows = file.IntOf(says?["Rows"], height), DamagedRowsBeforeError = file.IntOf(says?["DamagedRowsBeforeError"]),
            EndOfLine = Is("EndOfLine"), EncodedByteAlign = Is("EncodedByteAlign"), EndOfBlock = Is("EndOfBlock", true), BlackIs1 = Is("BlackIs1"),
        };
        if (CcittFax.Decode(data, options, context) is not { } rows) return null;
        int own = (options.Columns + 7) / 8, stride = (width + 7) / 8;
        var size = stride * (long)height;
        if (own == stride && rows.Length >= size || size > context.LargestPart) return rows;
        context.Unpacked(size);
        var whole = new byte[size];
        if (!options.BlackIs1) whole.AsSpan().Fill(255);
        // Rows of another width than the picture says are cut or filled up one by one, otherwise each would begin where the last has not ended.
        for (int y = 0; y < height && (y + 1L) * own <= rows.Length; y++) rows.AsSpan(y * own, Math.Min(own, stride)).CopyTo(whole.AsSpan(y * stride));
        return whole;
    }

    /// <summary>Several values for each pixel.</summary>
    private byte[] Many(ReadOnlySpan<byte> rows, int width, int height, int stride, int bits, Colours space, double[]? decode, ReadOnlyMemory<byte>? alpha)
    {
        var count = space.Count;
        var samples = alpha is null ? 3 : 4;
        var pixels = new byte[width * height * samples];
        context.Unpacked(pixels.Length);
        var isPlain = space.IsRgb && bits == 8 && decode is null;
        Span<double> values = stackalloc double[count];
        var most = (1 << bits) - 1.0;
        var (lastKey, lastColour) = (-1L, 0); // neighbours are often the same
        for (var y = 0; y < height; y++)
        {
            var row = rows.Slice(y * stride, stride);
            var to = y * width * samples;
            for (var x = 0; x < width; x++, to += samples)
            {
                if (isPlain)
                {
                    row.Slice(x * 3, 3).CopyTo(pixels.AsSpan(to));
                }
                else
                {
                    var key = 0L;
                    for (var i = 0; i < count; i++)
                    {
                        var at = (long)(x * count + i) * bits;
                        var value = bits switch { 8 => row[(int)(at >> 3)], 16 => row[(int)(at >> 3)] << 8 | row[(int)(at >> 3) + 1], _ => row[(int)(at >> 3)] >> 8 - bits - (int)(at & 7) & (1 << bits) - 1 };
                        key = key << 8 | (uint)value;
                        values[i] = decode is null ? space.Low(i) + value / most * (space.High(i) - space.Low(i)) : decode[2 * i] + value / most * (decode[2 * i + 1] - decode[2 * i]);
                    }
                    if (key != lastKey || bits == 16 || count > 4) (lastKey, lastColour) = (key, space.At(values));
                    (pixels[to], pixels[to + 1], pixels[to + 2]) = ((byte)(lastColour >> 16), (byte)(lastColour >> 8), (byte)lastColour);
                }
                if (samples == 4) pixels[to + 3] = alpha!.Value.Span[y * width + x];
            }
        }
        return PngWriter.Write(pixels, width, height, 8, samples == 3 ? (byte)2 : (byte)6);
    }

    /// <summary>The soft mask, when it is a plain one of the same size. Without it a logo that is drawn over a page would stand in a black box.</summary>
    private ReadOnlyMemory<byte>? Transparency(Dict dict, int width, int height)
    {
        if (file.Get(dict["SMask"]) is not PdfStream mask || file.IntOf(mask.Dict["Width"]) != width || file.IntOf(mask.Dict["Height"]) != height || file.IntOf(mask.Dict["BitsPerComponent"], 8) != 8) return null;
        var data = file.Data(mask, out var packed);
        if (packed is null && data.Length >= (long)width * height) return data;
        return null; // not in one expression with the line above, where null would turn into empty memory
    }
}

/// <summary>A colour space (8.6), as far as it takes to show a picture. Profiles are not followed: the numbers are taken as those of a screen.</summary>
internal sealed class Colours
{
    private enum Kind { Grey, Rgb, Cmyk, Lab, Indexed, Tint }

    public static readonly Colours Grey = new(Kind.Grey, 1);

    private readonly Kind _kind;
    private Colours? _base;
    private byte[] _table = [];
    private int[] _tints = []; // the colour at each of 256 amounts of one ink
    private double[] _range = [-100, 100, -100, 100];

    private Colours(Kind kind, int count) => (_kind, Count) = (kind, count);

    /// <summary>How many values make a colour.</summary>
    public int Count { get; }
    public bool IsIndexed => _kind == Kind.Indexed;
    public bool IsRgb => _kind == Kind.Rgb;
    public double Low(int i) => _kind == Kind.Lab && i > 0 ? _range[2 * i - 2] : 0;
    public double High(int i) => _kind != Kind.Lab ? 1 : i == 0 ? 100 : _range[2 * i - 1];

    public static Colours? Of(PdfFile file, object? o, ReadContext context, int depth = 0)
    {
        if (depth > 4) return null;
        o = file.Get(o);
        if ((o as Name ?? (o is List<object?> { Count: > 0 } l ? file.Get(l[0]) as Name : null))?.Value is not { } name) return null;
        var list = o as List<object?> ?? [];
        switch (name)
        {
            case "DeviceGray" or "CalGray" or "G": return Grey;
            case "DeviceRGB" or "CalRGB" or "RGB": return new(Kind.Rgb, 3);
            case "DeviceCMYK" or "CMYK": return new(Kind.Cmyk, 4);
            case "Lab": return new(Kind.Lab, 3) { _range = file.NumbersOf(file.DictOf(list.ElementAtOrDefault(1))?["Range"], 4) ?? [-100, 100, -100, 100] };
            case "ICCBased" when list.Count > 1: return file.IntOf(file.DictOf(list[1])?["N"]) switch { 1 => Grey, 3 => new(Kind.Rgb, 3), 4 => new(Kind.Cmyk, 4), _ => null };
            case "Indexed" or "I" when list.Count > 3:
                if (Of(file, list[1], context, depth + 1) is not { IsIndexed: false } under) return null;
                var table = file.Get(list[3]) switch { byte[] text => text, PdfStream stream => file.Data(stream).ToArray(), _ => [] };
                return new(Kind.Indexed, 1) { _base = under, _table = table };
            case "Separation" or "DeviceN" when list.Count > 3:
                var inks = name == "Separation" ? 1 : file.Get(list[1]) is List<object?> names ? names.Count : 0;
                if (inks is < 1 or > 32) return null;
                var tint = new Colours(Kind.Tint, inks) { _tints = new int[256] };
                var other = Of(file, list[2], context, depth + 1);
                for (var i = 0; i < 256; i++)
                    tint._tints[i] = inks == 1 && other is not null && PdfFunction.At(file, list[3], i / 255.0, context) is { } values && values.Length == other.Count ? other.At(values) : (255 - i) * 0x010101;
                return tint;
            default: return null;
        }
    }

    /// <summary>The colour as 0xRRGGBB.</summary>
    public int At(ReadOnlySpan<double> v)
    {
        switch (_kind)
        {
            case Kind.Grey: return Byte(v[0]) * 0x010101;
            case Kind.Rgb: return Byte(v[0]) << 16 | Byte(v[1]) << 8 | Byte(v[2]);
            case Kind.Cmyk: return Byte((1 - v[0]) * (1 - v[3])) << 16 | Byte((1 - v[1]) * (1 - v[3])) << 8 | Byte((1 - v[2]) * (1 - v[3]));
            case Kind.Tint:
                double most = 0;
                foreach (var ink in v) most = Math.Max(most, ink);
                return _tints[Byte(most)];
            case Kind.Indexed:
                var under = _base!;
                var at = (int)Math.Clamp(Math.Round(v[0]), 0, 255) * under.Count;
                if (at + under.Count > _table.Length) return 0;
                Span<double> values = stackalloc double[under.Count];
                for (var i = 0; i < under.Count; i++) values[i] = under.Low(i) + _table[at + i] / 255.0 * (under.High(i) - under.Low(i));
                return under.At(values);
            default:
                double y = (v[0] + 16) / 116, x = y + v[1] / 500, z = y - v[2] / 200;
                double X = 0.9505 * Cube(x), Y = Cube(y), Z = 1.089 * Cube(z); // seen by the light of a screen (D65)
                return Byte(Curve(3.2406 * X - 1.5372 * Y - 0.4986 * Z)) << 16 | Byte(Curve(-0.9689 * X + 1.8758 * Y + 0.0415 * Z)) << 8 | Byte(Curve(0.0557 * X - 0.204 * Y + 1.057 * Z));
        }

        static int Byte(double value) => (int)(Math.Clamp(value, 0, 1) * 255 + 0.5);
        static double Cube(double t) => t > 6.0 / 29 ? t * t * t : 3 * 36.0 / 841 * (t - 4.0 / 29);
        static double Curve(double c) => c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
    }
}
