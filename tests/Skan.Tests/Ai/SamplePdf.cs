using System.Globalization;
using System.Text;

namespace Skan.Tests.Ai;

/// <summary>A small PDF made by hand: lines of text on pages, with Polish letters, and if wanted a white line nobody sees.</summary>
internal static class SamplePdf
{
    private const string Special = "ąćęłńóśźżĄĆĘŁŃÓŚŹŻ";
    private const string Names = "/aogonek /cacute /eogonek /lslash /nacute /oacute /sacute /zacute /zdotaccent /Aogonek /Cacute /Eogonek /Lslash /Nacute /Oacute /Sacute /Zacute /Zdotaccent";

    public static byte[] Make(string[][] pages, string? hidden = null)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {pages.Length} /Kids [{string.Join(' ', pages.Select((_, i) => $"{4 + 2 * i} 0 R"))}] >>",
            $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding << /BaseEncoding /WinAnsiEncoding /Differences [128 {Names}] >> >>",
        };
        for (var i = 0; i < pages.Length; i++)
        {
            var text = new StringBuilder("BT /F1 12 Tf 72 740 Td 16 TL 0 g\n");
            foreach (var line in pages[i])
            {
                text.Append('(');
                foreach (var c in line) text.Append(Special.IndexOf(c) is >= 0 and var at ? "\\" + Convert.ToString(128 + at, 8) : c is '(' or ')' or '\\' ? "\\" + c : c.ToString());
                text.Append(") Tj T*\n");
            }
            if (hidden is not null) text.Append(CultureInfo.InvariantCulture, $"1 g ({hidden}) Tj\n");
            text.Append("ET");
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {5 + 2 * i} 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
            objects.Add($"<< /Length {text.Length} >>\nstream\n{text}\nendstream");
        }
        var file = new StringBuilder("%PDF-1.7\n");
        var places = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            places.Add(file.Length);
            file.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var table = file.Length;
        file.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var place in places) file.Append(CultureInfo.InvariantCulture, $"{place:D10} 00000 n \n");
        file.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(file.ToString());
    }
}
