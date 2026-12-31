using System.Globalization;
using System.Text.Json;
using Skan;
using Skan.Values;

/// <summary>Measures of numbers and dates that are read out of texts.</summary>
internal static class ValueChecks
{
    /// <summary>
    /// values: the cells of sheets hold the number behind their text, so the text alone can be read as if the table were printed and compared with it. A text agrees when it is the number
    /// rounded to the digits it shows.
    /// </summary>
    public static void Sheets(string[] files, string output)
    {
        using var wrong = new StreamWriter(Path.Combine(output, "values.tsv"));
        int books = 0, all = 0, dates = 0, same = 0, scaled = 0, open = 0, other = 0, none = 0, exact = 0;
        foreach (var file in files)
        {
            if (Document.Read(File.ReadAllBytes(file), new() { FileName = Path.GetFileName(file) }) is not ReadResult.Done { Document: var document }) continue;
            var tables = document.Blocks.OfType<Table>().ToList();
            if (!tables.Exists(t => t.Cells.Any(c => c.Number is not null))) continue;
            books++;
            var printed = tables.ConvertAll(t => t with { Cells = [.. t.Cells.Select(c => c with { Number = null })] });
            var mark = (document with { Blocks = [.. printed] }).FindDecimalMark();
            for (var t = 0; t < tables.Count; t++)
            {
                var (known, read) = (tables[t].Values(), printed[t].Values(mark));
                for (var c = 0; c < known.Count; c++)
                {
                    if (tables[t].Cells[c] is not { Number: { } number } cell) continue;
                    all++;
                    if (known[c] is not { } value) { dates++; if (read[c] is not null) wrong.WriteLine($"date?\t{Path.GetFileName(file)}\t{number.ToString("R", CultureInfo.InvariantCulture)}\t{JsonSerializer.Serialize(cell.Text)}\t{read[c]?.ToString(CultureInfo.InvariantCulture)}"); continue; }
                    if ((double)value == number) exact++;
                    var reader = new TextValues();
                    reader.Read(printed[t].Cells[c]);
                    var what = "none";
                    if (read[c] is { } got && reader.Numbers is [var one])
                    {
                        var settled = one.In(got == one.Value / one.Of || -got == one.Value / one.Of ? DecimalMark.Unknown : one.Doubt == ',' ? DecimalMark.Comma : DecimalMark.Point);
                        var room = 0.5000001 * Math.Pow(10, settled.LastDigit) / one.Of + 1e-9 * Math.Abs(number);
                        what = Math.Abs((double)got - number) <= room ? "same" : settled.Showing(value) is not null ? "scaled" : "wrong";
                    }
                    else if (reader.Numbers is [{ IsAll: true }]) what = "open";
                    switch (what) { case "same": same++; break; case "scaled": scaled++; break; case "wrong": other++; break; case "open": open++; break; default: none++; break; }
                    if (what != "same") wrong.WriteLine($"{what}\t{Path.GetFileName(file)}\t{number.ToString("R", CultureInfo.InvariantCulture)}\t{JsonSerializer.Serialize(cell.Text)}\t{read[c]?.ToString(CultureInfo.InvariantCulture)}");
                }
            }
        }
        Console.WriteLine($"{books} workbooks, {all} cells with a number behind; {dates} show something else than a number (dates, times); of the other {all - dates}: {same} the same, {scaled} shown in thousands, {open} left open, {other} wrong, {none} not simply a number; {exact} decimals equal to the double");
    }

    /// <summary>locate: a file with lines of path, "number" or "date" and value; writes the places that are given for each.</summary>
    public static void Locate(string questions, string output)
    {
        using var to = new StreamWriter(Path.Combine(output, "located.jsonl"));
        foreach (var file in File.ReadLines(questions).Select(l => l.Split('\t')).GroupBy(l => l[0]))
        {
            if (Document.Read(File.ReadAllBytes(file.Key)) is not ReadResult.Done { Document: var document }) continue;
            foreach (var line in file)
            {
                var found = line[1] == "date" ? document.LocateDate(DateOnly.ParseExact(line[2], "yyyy-MM-dd", CultureInfo.InvariantCulture), 10_000) : document.LocateNumber(decimal.Parse(line[2], CultureInfo.InvariantCulture), 10_000);
                to.WriteLine(JsonSerializer.Serialize(new { file = file.Key, kind = line[1], value = line[2], found = found.Select(m => new { kind = m.Kind.ToString(), text = m.Text, page = m.Page, areas = m.Areas.Select(a => new[] { a.Page, a.Bounds.Left, a.Bounds.Top, a.Bounds.Right, a.Bounds.Bottom }) }) }));
            }
        }
    }
}
