using System.Globalization;
using Skan;
using Skan.Reading;

/// <summary>
/// Makes of a PDF with text what a scan of it would be after a program for OCR had read it: the words alone, with boxes that are a little off, on paper that lies askew, with some of them missing.
/// So the blocks that come out can be compared with those of the PDF itself, whose words are known.
/// </summary>
internal static class AsRecognized
{
    /// <param name="document">The document as it was read, with its words.</param>
    /// <param name="data">Its file, for the lines that are drawn on the pages.</param>
    /// <param name="how">Points by which each side of a box may be off, degrees, the share of the words that are lost, and then "ink" for boxes around the ink alone, "lines" to tell the lines that are drawn, "text" for the text alone, "again" for a page that has its text already, as from an earlier OCR: "1.5,0.7,0.02,ink,lines".</param>
    public static Document Make(Document document, byte[] data, string how)
    {
        if (how.StartsWith("words:", StringComparison.Ordinal)) return Read(document, how[6..]);
        var parts = how.Split(',');
        double Number(int i) => double.Parse(parts[i], CultureInfo.InvariantCulture);
        var (off, turn, lost) = (Number(0), Number(1) * Math.PI / 180, Number(2));
        var random = new Random(20270101);
        var isAgain = parts.Contains("again");
        var bare = document with { Blocks = isAgain ? document.Blocks : [], Pages = [.. document.Pages.Select(p => p with { Words = isAgain ? p.Words : [], Content = isAgain ? PageContent.ScanWithText : PageContent.Scan, ScannedParts = [] })] };
        var context = new ReadContext(new(), new(), default);
        var file = parts.Contains("lines") ? new Skan.Pdf.PdfFile(data, context) : null;
        var pages = file?.Pages();
        var reader = file is null ? null : new Skan.Pdf.PageReader(file, context);
        return bare.WithRecognized(document.Pages.Select(page =>
        {
            if (parts.Contains("text")) return new RecognizedPage(page.Number) { Text = string.Join('\n', page.Words.GroupBy(w => Math.Round(w.Bounds.Bottom / 3)).Select(g => string.Join(' ', g.Select(w => w.Text)))) };
            double sign = page.Number % 2 == 0 ? 1 : -1, cos = Math.Cos(turn), sin = sign * Math.Sin(turn), x = page.Width / 2, y = page.Height / 2;
            Bounds Turned(Bounds b) => new Skan.Pdf.Matrix(cos, sin, -sin, cos, x - x * cos + y * sin, y - x * sin - y * cos).Around(b.Left, b.Top, b.Right, b.Bottom);
            double Off() => (2 * random.NextDouble() - 1) * off;
            var words = page.Words.Where(_ => random.NextDouble() >= lost).Select(w =>
            {
                var b = w.Bounds;
                if (parts.Contains("ink"))
                {
                    // About where the ink of most fonts ends; the box of the file reaches from the top to the bottom of the font.
                    var isHigh = w.Text.Any(c => char.IsUpper(c) || char.IsDigit(c) || "bdfhklt()".Contains(c));
                    var isLow = w.Text.Any(c => "gjpqy,;()ąę".Contains(c));
                    var foot = b.Bottom - 0.21 * b.Height;
                    b = new(b.Left, foot - (isHigh ? 0.68 : 0.47) * b.Height, b.Right, foot + (isLow ? 0.2 : 0.01) * b.Height);
                }
                b = Turned(b);
                return new Word(w.Text, new(b.Left + Off(), b.Top + Off(), b.Right + Off(), b.Bottom + Off())) { Confidence = 0.9 };
            }).ToList();
            return new RecognizedPage(page.Number)
            {
                Words = words,
                Lines = reader is null ? [] : [.. reader.Read(pages![page.Number - 1], page.Number).Rules.Select(r => Turned(new(r.X0, r.Y0, r.X1, r.Y1)))],
            };
        }));
    }

    /// <summary>
    /// Takes what a real program for OCR read on the only page of the file: "words:folder/{0}.tsv" has the size of the picture in the first line, and then left, top, right, bottom and text of each word.
    /// </summary>
    private static Document Read(Document document, string path)
    {
        var rows = File.ReadAllLines(path).Select(l => l.Split('\t')).ToList();
        double At(string[] row, int i) => double.Parse(row[i], CultureInfo.InvariantCulture);
        var bare = document with { Blocks = [], Pages = [document.Pages[0] with { Words = [], Content = PageContent.Scan, ScannedParts = [] }] };
        return bare.WithRecognized([new(document.Pages[0].Number) { Width = At(rows[0], 0), Height = At(rows[0], 1), Words = [.. rows.Skip(1).Select(r => new Word(r[4], new(At(r, 0), At(r, 1), At(r, 2), At(r, 3))))] }]);
    }
}
