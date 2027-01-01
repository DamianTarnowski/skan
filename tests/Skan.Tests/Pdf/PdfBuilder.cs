using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Skan.Tests.Pdf;

/// <summary>Writes small PDF files by hand, right ones and wrong ones.</summary>
internal sealed class PdfBuilder
{
    private readonly List<byte[]> _objects = []; // number 1 is the catalogue, 2 the page tree
    private readonly List<int> _pages = [];
    private int _font;

    /// <summary>More entries of the catalogue, of the trailer.</summary>
    public string Catalogue { get; set; } = "";
    public string Trailer { get; set; } = "";
    public string PageResources { get; set; } = "";
    public string PageEntries { get; set; } = "";
    public (int Width, int Height) Size { get; set; } = (595, 842);

    public PdfBuilder()
    {
        Add("");
        Add("");
    }

    public static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);

    public int Add(string value) => Add(Bytes(value));

    public int Add(byte[] value)
    {
        _objects.Add(value);
        return _objects.Count;
    }

    public void Set(int number, string value) => _objects[number - 1] = Bytes(value);

    public int Stream(string entries, byte[] data) => Add([.. Bytes($"<<{entries}/Length {data.Length}>>\nstream\n"), .. data, .. Bytes("\nendstream")]);

    public int Flate(string entries, byte[] data) => Stream(entries + "/Filter/FlateDecode", Zip(data));

    public static byte[] Zip(byte[] data)
    {
        var to = new MemoryStream();
        using (var zip = new ZLibStream(to, CompressionLevel.Optimal, true)) zip.Write(data);
        return to.ToArray();
    }

    /// <summary>Entries for the fonts of all pages, to be set before the first of them.</summary>
    public string MoreFonts { get; set; } = "";

    /// <summary>Helvetica and Helvetica-Bold as /F1 and /F2, in the encoding of Windows.</summary>
    public int Fonts()
    {
        if (_font > 0) return _font;
        var widths = "/FirstChar 32/LastChar 126/Widths[" + string.Join(' ', Enumerable.Range(32, 95).Select(c => Width((char)c))) + "]";
        var plain = Add($"<</Type/Font/Subtype/TrueType/BaseFont/Helvetica/Encoding/WinAnsiEncoding{widths}>>");
        var bold = Add($"<</Type/Font/Subtype/TrueType/BaseFont/Helvetica-Bold/Encoding/WinAnsiEncoding{widths}>>");
        return _font = Add($"<</F1 {plain} 0 R/F2 {bold} 0 R{MoreFonts}>>");
    }

    /// <summary>Widths that are good enough: narrow letters are narrower.</summary>
    public static int Width(char c) => "iljt.,:;!'|()[] ".Contains(c) ? 278 : "mwMW".Contains(c) ? 800 : 540;

    public static double Width(string text, double size) => text.Sum(c => Width(c)) * size / 1000;

    public int Page(string content, string? entries = null)
    {
        var stream = Flate("", Bytes(content));
        var page = Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {Size.Width} {Size.Height}]/Contents {stream} 0 R/Resources<</Font {Fonts()} 0 R{PageResources}>>{entries ?? PageEntries}>>");
        _pages.Add(page);
        return page;
    }

    /// <summary>Takes an object that is already there as the next page.</summary>
    public void Adopt(int page) => _pages.Add(page);

    public static string At(double x, double y, string text, double size = 10, string font = "F1") =>
        string.Create(CultureInfo.InvariantCulture, $"BT /{font} {size} Tf 1 0 0 1 {x} {y} Tm ({text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)")}) Tj ET\n");

    /// <summary>Lines of text one under another, from <paramref name="top"/> downwards.</summary>
    public static string Lines(double x, double top, double step, params string[] lines) => string.Concat(lines.Select((l, i) => At(x, top - i * step, l)));

    public byte[] Build(bool brokenTable = false)
    {
        Set(1, $"<</Type/Catalog/Pages 2 0 R{Catalogue}>>");
        Set(2, $"<</Type/Pages/Count {_pages.Count}/Kids[{string.Join(' ', _pages.Select(p => $"{p} 0 R"))}]>>");
        var to = new MemoryStream();
        void Write(string text) => to.Write(Bytes(text));
        Write("%PDF-1.7\n");
        var places = new List<long>();
        for (var i = 0; i < _objects.Count; i++)
        {
            places.Add(to.Length);
            Write($"{i + 1} 0 obj\n");
            to.Write(_objects[i]);
            Write("\nendobj\n");
        }
        var start = to.Length;
        Write($"xref\n0 {places.Count + 1}\n0000000000 65535 f \n");
        foreach (var place in places) Write($"{place + (brokenTable ? 7 : 0):0000000000} 00000 n \n");
        Write($"trailer\n<</Size {places.Count + 1}/Root 1 0 R{Trailer}>>\nstartxref\n{start}\n%%EOF\n");
        return to.ToArray();
    }

    public static byte[] OnePage(string content) => With(b => b.Page(content));

    public static byte[] With(Action<PdfBuilder> make)
    {
        var builder = new PdfBuilder();
        make(builder);
        return builder.Build();
    }
}
