using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Ways to put words into a PDF that people looking at it do not see, and ways that only look like that.</summary>
public class HiddenPdfTests
{
    private static readonly string Around = Lines(72, 760, 12, "People see these lines of text, and there are enough of them", "to be sure that the page is an ordinary one with words on it.");

    private static readonly Dictionary<string, (HiddenReason Reason, Func<byte[]> Make)> Tricks = new()
    {
        ["under a black bar"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + "0 g 60 490 200 25 re f")),
        ["under a white box"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + "1 g 60 490 200 25 re f")),
        ["under a box with round corners"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + $"0 g {Round(60, 490, 200, 25)} f")),
        ["under a bar in two halves"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + "0 g 60 490 200 14 re f 60 503 200 14 re f")),
        ["under a picture"] = (HiddenReason.Covered, () => With(b =>
        {
            b.PageResources = $"/XObject<</Im {b.Flate("/Type/XObject/Subtype/Image/Width 8/Height 8/BitsPerComponent 8/ColorSpace/DeviceGray", new byte[64])} 0 R>>";
            b.Page(Around + At(72, 500, "secret words") + "q 200 0 0 40 60 490 cm /Im Do Q");
        })),
        ["outside of a window"] = (HiddenReason.Clipped, () => OnePage(Around + "q 0 0 20 20 re W n " + At(72, 500, "secret words") + "Q")),
        ["outside of the frame of a form"] = (HiddenReason.Clipped, () => With(b =>
        {
            b.PageResources = $"/XObject<</F {b.Stream($"/Type/XObject/Subtype/Form/BBox[0 0 50 50]/Resources<</Font {b.Fonts()} 0 R>>", Bytes(At(72, 500, "secret words")))} 0 R>>";
            b.Page(Around + "/F Do");
        })),
        ["as a window through which nothing is painted"] = (HiddenReason.Invisible, () => OnePage(Around + "q 7 Tr " + At(72, 500, "secret words") + "Q")),
        ["wholly transparent"] = (HiddenReason.Invisible, () => With(b =>
        {
            b.PageResources = "/ExtGState<</G<</ca 0/CA 0>>>>";
            b.Page(Around + "q /G gs " + At(72, 500, "secret words") + "Q");
        })),
        ["in a layer that is off"] = (HiddenReason.Marked, () => Layer("/D<</OFF[@]>>", "/L")),
        ["in a layer that is off because all are"] = (HiddenReason.Marked, () => Layer("/D<</BaseState/OFF>>", "/L")),
        ["in a group of layers that are off"] = (HiddenReason.Marked, () => Layer("/D<</OFF[@]>>", "/M")),
        ["as what a drawing is said to mean"] = (HiddenReason.NotDrawn, () => OnePage(Around + "/Span<</ActualText(secret words that nobody has drawn on this page)>> BDC " + At(72, 500, ".") + "EMC")),
        ["under a round box with a tiny opening far from them"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + $"0 g {Round(50, 480, 420, 45)} h {Hole(460, 482, 1, 1)} f")),
        ["under a box with a tiny opening far from them"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + $"0 g 50 480 420 45 re {Hole(460, 482, 1, 1)} f")),
        ["under a white box with a thin slanted opening"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + "1 g 50 480 420 45 re 55 485 m 55 485.4 l 460 520.4 l 460 520 l h f 0 g")),
        ["under a box whose opening is painted again"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + $"0 g 50 480 420 45 re {Hole(60, 485, 200, 35)} {Hole(62, 487, 196, 31)} f")),
        ["under a box and an island in its opening"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + "0 g 50 480 420 45 re 55 483 410 39 re 60 486 200 33 re f*")),
        // Three times around in the other direction is more than the one time that would open it.
        ["under what goes around them three times"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + "0 g 50 480 420 45 re 60 485 m " + string.Concat(Enumerable.Repeat("60 520 l 260 520 l 260 485 l 60 485 l ", 3)) + "h f")),
        ["under the smaller half of a figure eight"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + "0 g 50 480 420 45 re 200 485 m 200 520 l 460 520 l 460 485 l 200 485 l 200 520 l 60 520 l 60 485 l h f")),
        ["beside an opening with a curved side"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + "0 g 40 380 500 330 re 60 390 m 60 520 l 193 220 327 820 460 520 c 460 390 l h f")),
        ["under the thick side of a round frame"] = (HiddenReason.Covered, () => OnePage(Around + At(72, 500, "secret words") + $"0 g {Round(50, 480, 420, 45)} h {Hole(200, 485, 200, 35)} f")),
    };

    private static byte[] Layer(string settings, string name, string text = "secret words") => With(b =>
    {
        var layer = b.Add("<</Type/OCG/Name(x)>>");
        b.Catalogue = $"/OCProperties<</OCGs[{layer} 0 R]{settings.Replace("@", $"{layer} 0 R")}>>";
        b.PageResources = $"/Properties<</L {layer} 0 R/M<</Type/OCMD/OCGs[{layer} 0 R]>>>>";
        b.Page(Around + $"/OC {name} BDC " + At(72, 500, text) + "EMC");
    });

    /// <summary>A box whose corners are a little round, counterclockwise.</summary>
    private static string Round(int x, int y, int width, int height) =>
        $"{x + 1} {y} m {x + width - 1} {y} l {x + width} {y} {x + width} {y} {x + width} {y + 1} c {x + width} {y + height} l {x} {y + height} l {x} {y + 1} l {x} {y} {x} {y} {x + 1} {y} c";

    /// <summary>A figure that runs the other way round than the box around it, so that it leaves it open.</summary>
    private static string Hole(int x, int y, int width, int height) => $"{x} {y} m {x} {y + height} l {x + width} {y + height} l {x + width} {y} l h";

    private static readonly Dictionary<string, Func<byte[]>> Honest = new()
    {
        ["white letters with a black outline"] = () => OnePage(Around + "q 2 Tr 1 g 0 G 0.4 w " + At(72, 500, "plain words", 30) + "Q"),
        ["marked with a pen that lets them through"] = () => With(b =>
        {
            b.PageResources = "/ExtGState<</G<</BM/Multiply>>/H<</ca 0.4>>>>";
            b.Page(Around + At(72, 500, "plain words") + "q /G gs 1 1 0 rg 60 490 200 25 re f Q q /H gs 1 1 0 rg 60 490 200 25 re f Q");
        }),
        ["on a box painted before them"] = () => OnePage(Around + "0.9 g 60 490 200 25 re f 0 g " + At(72, 500, "plain words")),
        ["inside of a window"] = () => OnePage(Around + "q 60 490 200 25 re W n " + At(72, 500, "plain words") + "Q"),
        ["as a window through which a picture shows"] = () => OnePage(Around + "q 7 Tr " + At(72, 500, "plain words") + "1 0 0 rg 60 490 200 25 re f Q"),
        ["in a frame painted after them"] = () => OnePage(Around + At(72, 500, "plain words") + "0 g 50 480 220 45 re 50.5 519.5 219 -39 re f"),
        ["in a frame with round corners painted after them"] = () => OnePage(Around + At(72, 500, "plain words") + $"0 g {Round(50, 480, 220, 45)} h 50.5 480.5 m 50.5 524.5 l 269.5 524.5 l 269.5 480.5 l h f"),
        ["in the second window of a round frame painted after them"] = () => OnePage(Around + At(72, 500, "plain words") + $"0 g {Round(50, 480, 420, 45)} h {Hole(300, 485, 100, 35)} {Hole(60, 485, 200, 35)} f"),
        ["in the innermost of four figures"] = () => OnePage(Around + At(72, 500, "plain words") + $"0 g 50 480 420 45 re {Hole(52, 482, 416, 41)} {Hole(54, 484, 412, 37)} 60 486 200 33 re f"),
        ["in an opening after a box of the same paint"] = () => OnePage(Around + At(72, 500, "plain words") + $"0 g 50 480 420 45 re 300 490 20 20 re {Hole(60, 485, 200, 35)} f"),
        ["in an opening with a curved side"] = () => OnePage(Around + At(100, 540, "plain words") + "0 g 40 380 500 330 re 60 390 m 60 520 l 193 820 327 220 460 520 c 460 390 l h f"),
        ["in white on a dark round panel that has an opening elsewhere"] = () => OnePage(Around + $"0 0 0.4 rg {Round(50, 480, 420, 45)} h {Hole(400, 485, 20, 20)} f 1 g " + At(72, 500, "plain words") + "0 g"),
        ["with a line through them"] = () => OnePage(Around + At(72, 500, "plain words") + "0 g 70 503 60 0.7 re f"),
        ["in a layer that is on"] = () => Layer("/D<</ON[@]>>", "/L", "plain words"),
    };

    public static TheoryData<string> TrickNames => [.. Tricks.Keys];
    public static TheoryData<string> HonestNames => [.. Honest.Keys];

    [Theory]
    [MemberData(nameof(TrickNames))]
    public void What_people_do_not_see_is_set_apart(string name)
    {
        var (reason, make) = Tricks[name];
        var document = Strict.Read(make());
        Assert.DoesNotContain("secret", document.ToText());
        Assert.Contains("People see these lines", document.ToText());
        var hidden = Assert.Single(document.Hidden);
        Assert.StartsWith("secret words", hidden.Text);
        Assert.Equal(reason, hidden.Reason);
    }

    [Theory]
    [MemberData(nameof(HonestNames))]
    public void What_people_see_is_text(string name)
    {
        var document = Strict.Read(Honest[name]());
        Assert.Empty(document.Hidden);
        Assert.Contains("plain words", document.ToText());
    }
}
