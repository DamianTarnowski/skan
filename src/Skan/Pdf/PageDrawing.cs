using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>A change of coordinates: x' = A·x + C·y + E, y' = B·x + D·y + F.</summary>
internal readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
{
    public static readonly Matrix One = new(1, 0, 0, 1, 0, 0);

    /// <summary>First <paramref name="m"/>, then <paramref name="n"/>.</summary>
    public static Matrix operator *(in Matrix m, in Matrix n) =>
        new(m.A * n.A + m.B * n.C, m.A * n.B + m.B * n.D, m.C * n.A + m.D * n.C, m.C * n.B + m.D * n.D, m.E * n.A + m.F * n.C + n.E, m.E * n.B + m.F * n.D + n.F);

    public (double X, double Y) At(double x, double y) => (x * A + y * C + E, x * B + y * D + F);

    /// <summary>The upright rectangle around a rectangle that this matrix may have turned.</summary>
    public Bounds Around(double x0, double y0, double x1, double y1)
    {
        var ((ax, ay), (bx, by), (cx, cy), (dx, dy)) = (At(x0, y0), At(x1, y0), At(x0, y1), At(x1, y1));
        return new(Math.Min(Math.Min(ax, bx), Math.Min(cx, dx)), Math.Min(Math.Min(ay, by), Math.Min(cy, dy)), Math.Max(Math.Max(ax, bx), Math.Max(cx, dx)), Math.Max(Math.Max(ay, by), Math.Max(cy, dy)));
    }
}

/// <summary>A piece of text as it was drawn: the ends of its base line, from the upper left corner of the page, and the height of the font.</summary>
internal struct Glyph
{
    public string Text;
    public double X0, Y0, X1, Y1, Size;
    public PdfFont? Font;
    public int Colour; // 0xRRGGBB, or -1 when it cannot be told
    public int Mark; // index into PageDrawing.Marks, or -1
    public short Angle; // of the base line, clockwise, in degrees
    public bool IsInvisible, IsInHiddenLayer;
    public bool IsCut; // outside of the part of the page through which it is drawn
    public bool IsWindow; // only a shape through which what is painted later is seen
    public bool IsCopy; // the value of a field that is printed on the page as well
    public bool IsApart; // the value of a field over something else that is printed there
    public HiddenReason? Hidden;
}

/// <summary>A straight line, level or upright, or a rectangle so thin that it looks like one.</summary>
internal readonly record struct Rule(double X0, double Y0, double X1, double Y1);

/// <summary>What an area does to the text under it. A picture is told apart, because scans often have their text under them.</summary>
internal enum Cover : byte { None, Paint, Picture }

/// <summary>A filled area. <paramref name="Before"/> is the number of glyphs drawn before it, so it lies under those that come later, and over the others when it covers them.</summary>
internal readonly record struct Fill(Bounds Bounds, int Colour, int Before, Cover Cover)
{
    /// <summary>What else the figure is made of, for one with openings: what stands in them is not under the paint.</summary>
    public Shape? Shape { get; init; }

    /// <summary>Whether a point lies in one of its openings.</summary>
    public bool IsOpenAt(double x, double y, ReadContext context) => Shape is not null && Shape.IsOpenAt(x, y, context);
}

/// <summary>A small figure, what it is painted with, and which of the filled areas are its own: those before <paramref name="First"/> lie under it, those from <paramref name="Next"/> on over it.</summary>
internal readonly record struct Figure(Bounds Bounds, int Colour, int First, int Next);

/// <summary>
/// The figures within a filled figure. Whether they leave it open or paint it again is told as a program that draws it would: by how many times, and in which direction, all of them go around a point.
/// </summary>
/// <param name="isEvenOdd">Which of the two rules of PDF the figure is filled by.</param>
/// <param name="around">How many times the outer figure goes around what is in it; below zero the other way round.</param>
internal sealed class Shape(bool isEvenOdd, int around)
{
    private const int MostBands = 64;

    private readonly List<(Bounds Box, (double X, double Y)[] Edge)> _all = [];
    private List<int>[]? _bands; // which of them there are at each height, once they are many
    private double _top, _step;

    public void Add(Bounds box, (double X, double Y)[] edge) => _all.Add((box, edge));

    public bool IsOpenAt(double x, double y, ReadContext context)
    {
        var times = around;
        if (_all.Count <= 16)
        {
            context.Work(1);
            foreach (var one in _all) times += Around(one, x, y, context);
        }
        else
        {
            _bands ??= Bands(context);
            var here = _bands[(int)Math.Clamp((y - _top) / _step, 0, _bands.Length - 1)];
            context.Work(1 + here.Count / 8);
            foreach (var i in here) times += Around(_all[i], x, y, context);
        }
        return isEvenOdd ? times % 2 == 0 : times == 0;
    }

    private static int Around(in (Bounds Box, (double X, double Y)[] Edge) figure, double x, double y, ReadContext context)
    {
        var (box, edge) = figure;
        if (x < box.Left || x > box.Right || y < box.Top || y > box.Bottom) return 0;
        context.Work(1 + edge.Length / 4);
        var times = 0;
        for (int i = 0, k = edge.Length - 1; i < edge.Length; k = i++)
            if (edge[i].Y > y != edge[k].Y > y && x < edge[i].X + (y - edge[i].Y) / (edge[k].Y - edge[i].Y) * (edge[k].X - edge[i].X)) times += edge[i].Y > y ? 1 : -1;
        return times;
    }

    private List<int>[] Bands(ReadContext context)
    {
        _top = _all.Min(a => a.Box.Top);
        var bands = new List<int>[Math.Min(MostBands, _all.Count / 4)];
        _step = Math.Max(1e-3, (_all.Max(a => a.Box.Bottom) - _top) / bands.Length);
        for (var b = 0; b < bands.Length; b++) bands[b] = [];
        for (var i = 0; i < _all.Count; i++)
        {
            int from = (int)Math.Clamp((_all[i].Box.Top - _top) / _step, 0, bands.Length - 1), to = (int)Math.Clamp((_all[i].Box.Bottom - _top) / _step, 0, bands.Length - 1);
            context.Work(1 + (to - from) / 4);
            for (var b = from; b <= to; b++) bands[b].Add(i);
        }
        return bands;
    }
}

internal readonly record struct DrawnPicture(Bounds Bounds, PdfStream? Stream, Dict Dict, ReadOnlyMemory<byte> Inline, int Mark, int Before);

/// <summary>What marks in the content say about a part of it: its number in the structure of the document, or that it is no part of the text, such as a page number.</summary>
internal readonly record struct ContentMark(int Number, bool IsArtifact, string? Kind);

internal readonly record struct DrawnLink(Bounds Bounds, string Address);

/// <summary>Everything a page draws that matters for its text.</summary>
internal sealed class PageDrawing(double width, double height, List<Glyph>? glyphs = null)
{
    public double Width { get; } = width;
    public double Height { get; } = height;
    public List<Glyph> Glyphs { get; } = glyphs ?? [];
    public List<Rule> Rules { get; } = [];
    /// <summary>Painted points, so small that only many of them in a row are a line.</summary>
    public List<Rule> Dots { get; } = [];
    /// <summary>Small figures that are neither lines nor boxes, such as a letter that is drawn and not written.</summary>
    public List<Figure> Figures { get; } = [];
    public List<Fill> Fills { get; } = [];
    public List<DrawnPicture> Pictures { get; } = [];
    public List<ContentMark> Marks { get; } = [];
    public List<DrawnLink> Links { get; } = [];

    /// <summary>The fields of a form that were filled in: from which glyph to which, and where.</summary>
    public List<(int From, int To, Bounds Place)> Fields { get; } = [];

    /// <summary>How many shapes can be seen, and how many of them are more than level and upright lines.</summary>
    public int Shapes { get; set; }

    /// <inheritdoc cref="Shapes"/>
    public int Curves { get; set; }

    /// <summary>Glyphs drawn that nothing gives a meaning to.</summary>
    public int Unreadable { get; set; }

    /// <summary>Texts that have no place on the page: too small or too far away to be drawn at all, or not what is drawn.</summary>
    public Dictionary<HiddenReason, StringBuilder> Unseen { get; } = [];

    /// <summary>How much of the page lies under pictures, from 0 to 1.</summary>
    public double PictureShare()
    {
        double area = 0;
        foreach (var p in Pictures) area += Math.Max(0, Math.Min(Width, p.Bounds.Right) - Math.Max(0, p.Bounds.Left)) * Math.Max(0, Math.Min(Height, p.Bounds.Bottom) - Math.Max(0, p.Bounds.Top));
        return Math.Min(1, area / Math.Max(1, Width * Height));
    }
}
