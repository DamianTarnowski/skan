using Skan.Pdf.Layout;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>
/// Finds scanned writing on a page that also has text of its own: a letter that went through a scanner and got a footer or a stamp of a program on it, or an annex whose pages are pictures under a printed header.
/// Its text would go missing without a word. Photographs, charts, logos and backgrounds must not be taken for it, because somebody pays for every page that is recognised.
/// <para>Nothing is unpacked for this. What tells them apart is how the picture is kept, how large and how fine it is, how many bytes it has, and where the text of the page stands.</para>
/// </summary>
internal static class ScannedParts
{
    private const int MostPictures = 2_000, MostWords = 20_000;

    /// <summary>Pixels to an inch, as scanners make them, with room for a page that was made smaller or larger. A drawing that a program wrote out as points is often far finer.</summary>
    private const double Coarsest = 70, CoarsestInk = 120, Finest = 1_250;

    /// <summary>The fewest bytes for each square point of the page: an empty sheet or a pale background takes less.</summary>
    private const double LeastInk = 0.008, LeastTone = 0.05;

    /// <summary>Words no further apart than this, in points, belong to one stamp. While they are being put together there may be more places than stamps.</summary>
    private const double Near = 20;
    /// <summary>Letters of this size over black and white are a watermark or a stamp.</summary>
    private const double HugeInk = 60;
    private const int MostStamps = 3, MostPlaces = 12;

    /// <param name="Box">Where it is.</param>
    /// <param name="IsInk">Whether it is black and white, one bit for each pixel. Hardly anything but scanned writing and drawings is kept like that.</param>
    /// <param name="Bytes">How long it is as it is packed.</param>
    /// <param name="Density">Pixels to an inch.</param>
    private readonly record struct Part(Bounds Box, bool IsInk, long Bytes, double Density);

    public static List<Bounds> Find(PageDrawing page, Frame frame, List<LayoutWord> layout, PdfFile file, ReadContext context)
    {
        if (page.Pictures.Count is 0 or > MostPictures || layout.Count > MostWords || page.PictureShare() < 0.03) return [];
        // Huge letters across a page are a watermark: they do not say that somebody wrote the text there.
        var words = layout.Where(w => !(w.Size > 24 && w.Angle is not (0 or 90 or 180 or 270))).Select(w => (Box: frame.Out(w.Bounds), w.Size, w.Text)).ToList();
        var output = new List<Bounds>();
        foreach (var part in Whole(page, file, context))
        {
            context.Work(1 + words.Count / 4);
            var (box, area) = (part.Box, part.Box.Width * part.Box.Height);
            if (part.Bytes < (part.IsInk ? LeastInk : LeastTone) * area || part.Density > Finest || part.Density < (part.IsInk ? CoarsestInk : Coarsest)) continue;
            if (!(part.IsInk ? IsWriting(box, page, words, context) : IsSheet(box, page, words, context))) continue;
            // The layers of one scan, and those that lie in another, are one.
            if (output.FindIndex(b => Share(b, box) > 0.8) is >= 0 and var same) output[same] = output[same].Union(box); else output.Add(box);
        }
        return output;
    }

    /// <summary>The pictures of the page, those that were cut into strips or tiles put together again.</summary>
    private static List<Part> Whole(PageDrawing page, PdfFile file, ReadContext context)
    {
        var parts = new List<Part>();
        foreach (var drawn in page.Pictures)
        {
            context.Work(2);
            var b = drawn.Bounds;
            b = new(Math.Max(0, b.Left), Math.Max(0, b.Top), Math.Min(page.Width, b.Right), Math.Min(page.Height, b.Bottom));
            int width = file.IntOf(drawn.Dict["Width"] ?? drawn.Dict["W"]), height = file.IntOf(drawn.Dict["Height"] ?? drawn.Dict["H"]);
            if (b.Width < 1 || b.Height < 1 || width <= 2 || height <= 2) continue;
            var isInk = file.Get(drawn.Dict["ImageMask"] ?? drawn.Dict["IM"]) is true || file.IntOf(drawn.Dict["BitsPerComponent"] ?? drawn.Dict["BPC"]) == 1 || Filter(drawn.Dict, file) is "CCITTFaxDecode" or "CCF" or "JBIG2Decode";
            // The page may be turned, and the picture with it, so the sides are not compared one by one.
            var next = new Part(b, isInk, drawn.Stream?.Length ?? drawn.Inline.Length, Math.Sqrt((double)width * height / (b.Width * b.Height)) * 72);
            while (parts.Count > 0 && parts[^1] is var last && last.IsInk == next.IsInk && AreOne(last.Box, next.Box))
            {
                parts.RemoveAt(parts.Count - 1);
                next = new(last.Box.Union(next.Box), next.IsInk, last.Bytes + next.Bytes, Math.Min(last.Density, next.Density));
            }
            parts.Add(next);
        }
        return parts;
    }

    private static string? Filter(Dict dict, PdfFile file) => file.Get(dict["Filter"] ?? dict["F"]) is List<object?> { Count: > 0 } many ? file.NameOf(many[^1]) : file.NameOf(dict["Filter"] ?? dict["F"]);

    /// <summary>Whether two pictures share a whole side.</summary>
    private static bool AreOne(Bounds a, Bounds b) =>
        Math.Abs(a.Left - b.Left) < 1 && Math.Abs(a.Right - b.Right) < 1 && (Math.Abs(a.Bottom - b.Top) < 1.5 || Math.Abs(a.Top - b.Bottom) < 1.5)
        || Math.Abs(a.Top - b.Top) < 1 && Math.Abs(a.Bottom - b.Bottom) < 1 && (Math.Abs(a.Right - b.Left) < 1.5 || Math.Abs(a.Left - b.Right) < 1.5);

    /// <summary>How much of the smaller one lies in the other.</summary>
    private static double Share(Bounds a, Bounds b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) * Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top)) / Math.Max(1, Math.Min(a.Width * a.Height, b.Width * b.Height));

    /// <summary>Black on white, as wide as the text of a page, with next to no text on it and no caption that calls it a figure.</summary>
    private static bool IsWriting(Bounds box, PageDrawing page, List<(Bounds Box, double Size, string Text)> words, ReadContext context)
    {
        if (box.Width < 0.7 * page.Width || box.Height < 0.05 * page.Height) return false;
        double under = 0;
        for (var i = 0; i < words.Count; i++)
        {
            var (word, size, text) = words[i];
            if (size > HugeInk) continue;
            var middle = (word.Top + word.Bottom) / 2;
            if (middle > box.Top && middle < box.Bottom && word.Right > box.Left && word.Left < box.Right) under += (word.Width + size) * 1.5 * size;
            else if (i + 1 < words.Count && Math.Min(Math.Abs(word.Top - box.Bottom), Math.Abs(word.Bottom - box.Top)) < 40 && (i == 0 || words[i - 1].Box.Bottom < word.Top || words[i - 1].Box.Left > word.Left) && Structure.IsCaption($"{text} {words[i + 1].Text}")) return false;
        }
        context.Work(1);
        return under < 0.25 * box.Width * box.Height;
    }

    /// <summary>
    /// Grey or coloured, and so perhaps a photograph: only a whole sheet of paper counts, when all the text on the page stands at its edges, or together in a few small places, as stamps do. Titles of
    /// covers are larger, the text of a slide or of a letter with a background is all over it, and the names on a map stand in many places.
    /// </summary>
    private static bool IsSheet(Bounds box, PageDrawing page, List<(Bounds Box, double Size, string Text)> words, ReadContext context)
    {
        if (box.Width < 0.75 * page.Width || box.Height < 0.7 * page.Height || !IsPaper(page.Width, page.Height)) return false;
        int letters = 0, large = 0;
        var places = new List<Bounds>();
        foreach (var (word, size, text) in words)
        {
            letters += text.Length;
            if (word.Bottom < 0.09 * page.Height || word.Top > 0.91 * page.Height || word.Right < 0.06 * page.Width || word.Left > 0.94 * page.Width) continue;
            if (size > 13) large += text.Length; // a printed head may be as large as it likes
            var place = word;
            for (var i = places.Count - 1; i >= 0; i--)
            {
                if (places[i].Left > place.Right + Near || places[i].Right < place.Left - Near || places[i].Top > place.Bottom + Near || places[i].Bottom < place.Top - Near) continue;
                place = place.Union(places[i]);
                places.RemoveAt(i);
            }
            places.Add(place);
            if (places.Count > MostPlaces) return false;
        }
        context.Work(words.Count);
        // A line that runs over the page is text and no stamp.
        return large * 3 <= letters && places.Count <= MostStamps && places.TrueForAll(p => p.Width < 0.6 * page.Width) && places.Sum(p => p.Width * p.Height) < 0.08 * page.Width * page.Height;
    }

    /// <summary>A4 and its kin, Letter or Legal, upright or not. Slides have other shapes.</summary>
    private static bool IsPaper(double width, double height)
    {
        var shape = Math.Max(width, height) / Math.Max(1, Math.Min(width, height));
        return Math.Abs(shape - 1.414) < 0.035 || Math.Abs(shape - 1.294) < 0.02 || Math.Abs(shape - 1.647) < 0.03;
    }
}
