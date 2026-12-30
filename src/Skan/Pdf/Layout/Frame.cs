namespace Skan.Pdf.Layout;

/// <summary>The page turned so that most of its text is level, for tables printed sideways and for text that runs down.</summary>
internal readonly struct Frame(short turn)
{
    public short Turn { get; } = turn;

    public Bounds In(Bounds b) => Turned(b, Turn);
    public Bounds Out(Bounds b) => Turned(b, (short)(360 - Turn));

    private static Bounds Turned(Bounds b, short turn) => (turn % 360) switch
    {
        90 => new(b.Top, -b.Right, b.Bottom, -b.Left),
        180 => new(-b.Right, -b.Bottom, -b.Left, -b.Top),
        270 => new(-b.Bottom, b.Left, -b.Top, b.Right),
        _ => b,
    };

    /// <summary>The direction of most of the text, when it is not level; 0 for a mixture.</summary>
    public static Frame Of(PageDrawing page)
    {
        Span<int> count = stackalloc int[4];
        var others = 0;
        foreach (var g in page.Glyphs) if (g.Angle % 90 == 0) count[g.Angle / 90 % 4]++; else others++;
        for (short i = 1; i < 4; i++) if (count[i] * 3 > (page.Glyphs.Count - others) * 2) return new((short)(i * 90));
        return new(0);
    }
}
