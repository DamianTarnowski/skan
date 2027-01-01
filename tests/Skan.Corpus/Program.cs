using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Skan;
using Skan.Reading;

// Reads every file of a folder and writes down what came out and how long it took, for the programs that compare it with the answers of others.
//
//     dotnet run --project tests/Skan.Corpus -c Release -- words|text|md|changes|json|hidden|units|chunks <folder or file> <where to> [--threads 4] [--seconds 60] [--pattern *.pdf] [--net]
//
// "words" writes the words of the pages, one in a line, with hidden text left in its place, which is how other readers give it; "md" and "text" write what a user gets.
// "chunks" writes a list of texts for a model (--characters 1800 or --tokens 512; --bare without addresses, --anywhere cut without regard to provisions).
// "--recognized 1.5,0.7,0.02" first makes a scan of a PDF that a program for OCR has read, see AsRecognized.
// Exceptions are not caught by the library here, so that each one is seen; --net turns that off.

// One provision in a line, for a judge that knows them from elsewhere: whose it is, its address in short names, the start and the end of its text, its page, its kind and its title.
static string Unit(Provision unit)
{
    static string Name(Provision u) => (u.Kind switch { ProvisionKind.Annex => "anne", ProvisionKind.Part => "part", ProvisionKind.Book => "book", ProvisionKind.Title => "titl", ProvisionKind.Division => "bran", ProvisionKind.Chapter => "chpt", ProvisionKind.Subchapter => "schp",
        ProvisionKind.Article => "arti", ProvisionKind.Section => "para", ProvisionKind.Clause => "clau", ProvisionKind.Paragraph => "pass", ProvisionKind.Point => "pint", ProvisionKind.Letter => "lett", ProvisionKind.Item => "item", _ => "tire" });
    static string Short(string number) => string.Concat(number.Select((c, i) => "⁰¹²³⁴⁵⁶⁷⁸⁹".IndexOf(c) is >= 0 and var digit ? (i > 0 && !"⁰¹²³⁴⁵⁶⁷⁸⁹".Contains(number[i - 1]) ? "_" : "") + digit : c.ToString()));
    var path = new List<string>();
    for (var u = unit; u is not null; u = u.Parent)
        if (u.Kind >= ProvisionKind.Article || unit.Kind < ProvisionKind.Article && u.Kind != ProvisionKind.Annex) path.Insert(0, Name(u) + "_" + Short(u.Number));
    var text = unit.ToText().ReplaceLineEndings(" ").Replace('\t', ' ');
    return $"{(unit.Kind < ProvisionKind.Article ? "group" : unit.IsQuoted ? "quoted" : "own")}\t{string.Join('-', path)}\t{text[..Math.Min(text.Length, 90)]}\t{text[^Math.Min(text.Length, 90)..]}\t{unit.Page}\t{Name(unit)}\t{unit.Title}\t{unit.Path}\n";
}
string Value(string name, string otherwise) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : otherwise;
var (mode, input, output) = (args[0], args[1], args[2]);
Readers.Strict = !args.Contains("--net");
var seconds = double.Parse(Value("--seconds", "1e9"), CultureInfo.InvariantCulture);
if (mode is not ("glyphs" or "tagged" or "two")) Directory.CreateDirectory(output);
var files = File.Exists(input) ? [input] : Directory.EnumerateFiles(input, Value("--pattern", "*"), SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
// A file whose name comes more than once gets its folders in the name of its result, or one result would quietly take the place of another.
var twice = files.GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key!).ToHashSet(StringComparer.OrdinalIgnoreCase);
string NameOf(string path) => Path.GetFileNameWithoutExtension(path) is var name && twice.Contains(name) ? Path.GetRelativePath(input, path).Replace('\\', '_').Replace('/', '_') : name;
if (mode == "ai")
{
    AiChecks.Run(files, output, int.Parse(Value("--threads", "4"), CultureInfo.InvariantCulture), seconds);
    return;
}
if (mode is "compare" or "same" or "two" or "versions")
{
    var part = Value("--part", "work");
    if (mode == "versions") CompareChecks.Texts(files, output, part, int.Parse(Value("--every", "20"), CultureInfo.InvariantCulture)); else if (mode == "compare") CompareChecks.Plant(files, output, part, args.Contains("--cross"), int.Parse(Value("--every", "20"), CultureInfo.InvariantCulture)); else if (mode == "same") CompareChecks.Same(files, output, part, args.Contains("--bare")); else CompareChecks.Two(input, output);
    return;
}
if (mode == "pages")
{
    // A document cut into its pages: every letter of it stands on one of them, and what is on a page are the words that the page has.
    long letters = 0, cut = 0, words = 0, strange = 0;
    int documents = 0, pages = 0, unequal = 0;
    foreach (var path in files)
    {
        if (Document.Read(File.ReadAllBytes(path), new() { FileName = Path.GetFileName(path) }) is not ReadResult.Done { Document: { Pages.Count: > 0 } whole }) continue;
        documents++;
        long full = Letters(whole.Blocks, null).Values.Sum(), here = 0;
        foreach (var one in whole.ByPage())
        {
            pages++;
            var number = one.Pages[0].Number;
            var own = Letters(one.Blocks, number);
            here += own.Values.Sum();
            if (one.Pages[0].Words.Count == 0) continue;
            var printed = new Dictionary<Rune, long>();
            foreach (var word in one.Pages[0].Words) Count(word.Text, printed);
            var missing = own.Sum(l => Math.Max(0, l.Value - printed.GetValueOrDefault(l.Key)));
            words += own.Values.Sum();
            strange += missing;
            if (missing > 20) Console.WriteLine($"{Path.GetFileName(path)} page {number}: {missing} of {own.Values.Sum()} letters are not among its words");
        }
        letters += full;
        cut += here;
        if (full != here && ++unequal <= 20) Console.WriteLine($"{Path.GetFileName(path)}: {full} letters, {here} on its pages");
    }
    Console.WriteLine($"{documents} documents, {pages} pages, {letters} letters, {cut} on the pages, {unequal} documents where they differ; {strange} of {words} letters are not among the words of their page");
    return;

    static void Count(string text, Dictionary<Rune, long> to)
    {
        foreach (var rune in text.EnumerateRunes()) if (Rune.IsLetterOrDigit(rune)) to[rune] = to.GetValueOrDefault(rune) + 1;
    }

    // The header that is repeated on a page keeps the page on which it is printed, and does not count.
    static Dictionary<Rune, long> Letters(IEnumerable<Block> blocks, int? page)
    {
        var to = new Dictionary<Rune, long>();
        foreach (var block in blocks)
            if (block is TextBlock text) Count(text.Text, to);
            else if (block is Table table) foreach (var cell in table.Cells) if (page is null || (cell.Page ?? table.Page) is not { } own || own == page) Count(cell.Text, to);
        return to;
    }
}
if (mode is "values" or "locate")
{
    if (mode == "values") ValueChecks.Sheets(files, output); else ValueChecks.Locate(input, output);
    return;
}
if (mode == "lines")
{
    // The lines of one page as the layout sees them, before columns are looked for.
    var context = new ReadContext(new(), new(), default);
    var file = new Skan.Pdf.PdfFile(File.ReadAllBytes(input), context);
    var drawing = new Skan.Pdf.PageReader(file, context).Read(file.Pages()[int.Parse(Value("--page", "1"), CultureInfo.InvariantCulture) - 1], 1);
    var frame = Skan.Pdf.Layout.Frame.Of(drawing);
    foreach (var line in Skan.Pdf.Layout.LineBuilder.Lines(Skan.Pdf.Layout.WordBuilder.Words(drawing, frame.Turn, (in _) => true), context).OrderBy(l => l.Base))
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{line.Base,6:F1} {line.Left,6:F1}-{line.Right,-6:F1} {line.Size,5:F1} {(line.IsBold ? "b" : " ")} {line.Text}"));
    return;
}
if (mode == "rows")
{
    // What the model of the rows of a table sees, one table in a line of JSON, for artifacts that teach it.
    var file = "";
    using var to = new StreamWriter(Path.Combine(output, "rows.jsonl"), true, new UTF8Encoding(false));
    Skan.Pdf.Layout.RowModel.Seen = (lines, signs, rows) => to.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
    {
        file, rows, blind = Skan.Pdf.Layout.TableModel.IsBlind, lines = lines.Select(l => new { @base = Math.Round(l.Base, 1), size = Math.Round(l.Size, 1), cells = l.Cells.ToDictionary(c => c.Key, c => c.Value.Text) }), signs = signs.Select(s => s.Select(v => Math.Round(v, 4))),
    }));
    using var shapes = new StreamWriter(Path.Combine(output, "shapes.jsonl"), true, new UTF8Encoding(false));
    Skan.Pdf.Layout.TableModel.Seen = (words, signs) => shapes.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { file, blind = Skan.Pdf.Layout.TableModel.IsBlind, text = string.Join(' ', words.Select(w => w.Text)), signs = signs.Select(v => Math.Round(v, 4)) }));
    foreach (var isBlind in (bool[])[false, true])
        foreach (var path in files)
        {
            file = Path.GetFileNameWithoutExtension(path);
            Skan.Pdf.Layout.TableModel.IsBlind = isBlind;
            Document.Read(File.ReadAllBytes(path));
        }
    Skan.Pdf.Layout.TableModel.IsBlind = false;
    return;
}
if (mode == "glyphs")
{
    // glyphs <file> <page>
    var context = new ReadContext(new(), new(), default);
    var file = new Skan.Pdf.PdfFile(File.ReadAllBytes(input), context);
    foreach (var g in new Skan.Pdf.PageReader(file, context).Read(file.Pages()[int.Parse(output, CultureInfo.InvariantCulture) - 1], 1).Glyphs) Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{g.Text}\t{g.X0:F2}\t{g.X1:F2}\t{g.Y0:F2}\t{g.Size:F2}\t{g.Angle}\t{g.Hidden}\t{g.Font?.Name}"));
    return;
}
if (mode == "tagged")
{
    // Tables that the tags of a file describe are a measure for those that are found by looking at the page: how many of their cells come out with the same text in the same row and column.
    foreach (var path in files)
    {
        try
        {
            var context = new ReadContext(new(), new(), default);
            var file = new Skan.Pdf.PdfFile(File.ReadAllBytes(path), context);
            var tags = new Skan.Pdf.PdfTags(file, context);
            if (!tags.HasTables) continue;
            var reader = new Skan.Pdf.PageReader(file, context);
            var layout = new Skan.Pdf.Layout.PageLayout(context);
            var pages = file.Pages();
            int described = 0, taken = 0, cells = 0, same = 0;
            for (var i = 0; i < pages.Count; i++)
            {
                var drawing = reader.Read(pages[i], i + 1);
                Skan.Pdf.Layout.HiddenGlyphs.Mark(drawing, context);
                var frame = Skan.Pdf.Layout.Frame.Of(drawing);
                List<Skan.Pdf.Layout.LayoutWord> Words() => Skan.Pdf.Layout.WordBuilder.Words(drawing, frame.Turn, (in g) => g.Hidden is null);
                var marks = drawing.Marks.ConvertAll(m => m.Number >= 0 ? tags.Find(pages[i].Object, m.Number) : null);
                var here = Words().Where(w => w.Mark >= 0).Select(w => marks[w.Mark]?.Cell?.Table).OfType<Skan.Pdf.TagTable>().Distinct().Count();
                if (here == 0) continue;
                described += here;
                var good = new Skan.Pdf.Layout.TableFinder(context).Tagged(drawing, frame, marks, Words());
                taken += good.Count;
                var found = layout.Read(drawing, frame, Words(), null).Where(r => r.Table is not null).Select(r => r.Table!).ToList();
                foreach (var table in good)
                {
                    var mine = new HashSet<(int, int, string)>(found.Where(f => f.Bounds.Top < table.Bounds.Bottom && f.Bounds.Bottom > table.Bounds.Top).SelectMany(f => f.Cells).Where(c => c.Text.Length > 0).Select(c => (c.Row, c.Column, c.Text)));
                    var full = table.Cells.Where(c => c.Text.Length > 0).ToList();
                    var hits = full.Count(c => mine.Contains((c.Row, c.Column, c.Text)));
                    (cells, same) = (cells + full.Count, same + hits);
                    if (args.Contains("--each")) Console.WriteLine($"  page {i + 1}: {table.Rows}x{table.Columns}, {full.Count} cells, {hits} the same; found: {string.Join(", ", found.Select(f => $"{f.Rows}x{f.Columns}"))}");
                }
            }
            Console.WriteLine($"{described}\t{taken}\t{cells}\t{same}\t{Path.GetRelativePath(File.Exists(input) ? Path.GetDirectoryName(input)! : input, path)}");
        }
        catch (Exception e) when (e is ReadStopped) { Console.WriteLine($"-\t-\t-\t-\t{path}: {e.Message}"); }
    }
    return;
}
if (mode == "profile")
{
    // Where the time and the memory of one PDF go: reads its pages one by one.
    var bytes = File.ReadAllBytes(input);
    for (var page = 1; page <= int.Parse(Value("--pages", "5000"), CultureInfo.InvariantCulture); page++)
    {
        var (before, clock) = (GC.GetTotalAllocatedBytes(), Stopwatch.StartNew());
        if (Document.Read(bytes, new() { FirstPage = args.Contains("--from-start") ? 1 : page, LastPage = page }) is not ReadResult.Done { Document: var one } || page > one.PageCount) break;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{clock.Elapsed.TotalMilliseconds,9:F1} ms {(GC.GetTotalAllocatedBytes() - before) / 1024,9} kB  page {page}: {one.Pages.Sum(p => p.Words.Count)} words, {one.Blocks.Count} blocks"));
    }
    foreach (var whole in (ReadOptions[])[new(), new() { Words = false }, new() { HiddenText = HiddenTextMode.Keep }])
    {
        var (before, clock) = (GC.GetTotalAllocatedBytes(), Stopwatch.StartNew());
        var result = Document.Read(bytes, whole);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{clock.Elapsed.TotalMilliseconds,9:F1} ms {(GC.GetTotalAllocatedBytes() - before) / 1024,9} kB  whole, words {whole.Words}, hidden {whole.HiddenText}: {(result as ReadResult.Done)?.Document.PageCount} pages, {(result as ReadResult.Done)?.Document.Hidden.Sum(h => h.Text.Length)} hidden characters"));
    }
    return;
}
var lines = new ConcurrentBag<string>();
var all = Stopwatch.StartNew();
var options = new ReadOptions { HiddenText = mode == "words" && !args.Contains("--seen") ? HiddenTextMode.Keep : HiddenTextMode.Separate, Words = mode is "words" or "pages" || args.Contains("--recognized") };
Parallel.ForEach(files, new() { MaxDegreeOfParallelism = int.Parse(Value("--threads", "4"), CultureInfo.InvariantCulture) }, file =>
{
    if (all.Elapsed.TotalSeconds > seconds) return;
    var watch = Stopwatch.StartNew();
    string text = "", outcome = "ok", detail = "";
    var pages = 0;
    try
    {
        var data = File.ReadAllBytes(file);
        watch.Restart();
        if (mode == "chunks")
        {
            // Texts as they are given to a model, each with the address of its provisions in front: a list of strings for each document.
            if (Document.Read(data, options with { FileName = Path.GetFileName(file) }) is not ReadResult.Done { Document: var cut }) return;
            var length = int.Parse(Value("--characters", "0"), CultureInfo.InvariantCulture);
            var how = new ChunkOptions { IncludeAddress = !args.Contains("--bare"), KeepProvisions = !args.Contains("--anywhere"), MaxTokens = length > 0 ? length : int.Parse(Value("--tokens", "512"), CultureInfo.InvariantCulture) };
            if (length > 0) how = how with { CountTokens = t => t.Length, MinTokens = length / 8 };
            var chunks = cut.Chunks(how);
            pages = chunks.Count;
            text = System.Text.Json.JsonSerializer.Serialize(chunks.Select(c => c.Text), new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        else if (mode == "damage")
        {
            // Reads the file damaged in many ways; what matters is that nothing gets out of the library and that nothing takes long.
            var slowest = 0.0;
            for (var seed = int.Parse(Value("--seed", "1"), CultureInfo.InvariantCulture); all.Elapsed.TotalSeconds < seconds && pages < int.Parse(Value("--rounds", "20"), CultureInfo.InvariantCulture); seed++, pages++)
            {
                detail = $"seed {seed}";
                var clock = Stopwatch.StartNew();
                Document.Read(Skan.Tests.Damage.Do(data, seed), new() { FileName = Path.GetFileName(file), PictureData = seed % 2 == 0 });
                if (clock.Elapsed.TotalSeconds > slowest) (slowest, text) = (clock.Elapsed.TotalSeconds, $"{clock.Elapsed.TotalSeconds:0.0} s with seed {seed}");
            }
            if (slowest > 10) outcome = "slow";
            detail = text;
        }
        else if (mode == "take")
        {
            // Takes the odd pages out, reads them again and compares the words with those of the whole file: "ok" when they are the same.
            if (Document.Read(data) is not ReadResult.Done { Document: var whole }) return;
            int[] odd = [.. Enumerable.Range(1, Math.Min(whole.PageCount!.Value, 200)).Where(p => p % 2 == 1)];
            var taken = PdfPages.Take(data, odd);
            outcome = taken is PagesResult.Done { Data: var small } && Document.Read(small) is ReadResult.Done { Document: var again }
                ? again.PageCount == odd.Length && odd.Select((p, i) => again.Pages[i].Words.Count == whole.Pages[p - 1].Words.Count && again.Pages[i].Words.Zip(whole.Pages[p - 1].Words, (a, b) => a.Text == b.Text && Math.Abs(a.Bounds.Left - b.Bounds.Left) < 0.01 && Math.Abs(a.Bounds.Top - b.Bounds.Top) < 0.01).All(same => same)).All(same => same) ? "ok" : "differs" : taken.ToString()!;
            pages = odd.Length;
            if (taken is PagesResult.Done { Data: var file2 }) File.WriteAllBytes(Path.Combine(output, Path.GetFileName(file)), file2.Span);
        }
        else if (Document.Read(data, options with { FileName = Path.GetFileName(file) }) is ReadResult.Done { Document: var document })
        {
            pages = document.Pages.Count;
            if (Value("--recognized", "") is { Length: > 0 } how) document = AsRecognized.Make(document, data, how.Replace("{0}", Path.GetFileNameWithoutExtension(file)));
            text = mode switch
            {
                "words" when document.Pages.Count > 0 => string.Concat(document.Pages.SelectMany(p => p.Words).Select(w => w.Text + "\n")),
                "parts" => string.Concat(document.Blocks.Select(b => $"{b.Role}\t{System.Text.Json.JsonSerializer.Serialize(new Document { Format = DocumentFormat.Text, Blocks = [b] }.ToText())}\n")), // of a mail
                "hidden" => string.Concat(document.Hidden.Select(h => $"{h.Page}\t{h.Reason}\t{h.Text}\n")),
                "json" => document.ToJson(),
                "changes" => document.ToMarkdown(new() { Changes = true }),
                "again" => Document.FromJson(document.ToJson()).ToJson() == System.Text.RegularExpressions.Regex.Replace(document.ToJson(), ",\"size\":\\d+", "") ? "" /* the size stands for bytes that were not written */ : throw new InvalidOperationException("JSON there and back differs"),
                "md" => document.ToMarkdown(new() { Styles = !args.Contains("--plain"), PageHeadersAndFooters = args.Contains("--frames"), Tables = args.Contains("--pipes") ? TableStyle.Pipes : TableStyle.HtmlWhenMerged }),
                "tables" => string.Concat(document.Blocks.OfType<Table>().SelectMany((t, i) => t.Cells.Select(c => $"{i}\t{c.Page ?? t.Page}\t{c.Row}\t{c.Column}\t{c.RowSpan}\t{c.ColumnSpan}\t{c.Text.ReplaceLineEndings(" ").Replace('\t', ' ')}\n"))),
                "units" => string.Concat(document.Provisions().All.Select(u => Unit(u) + (document.Provisions().Find(u.Address).Contains(u) ? "" : $"lost\t{u.Address}\n"))), // each is to be found by its own address
                "blocks" => string.Concat(document.Blocks.Select(b => $"{b.Page}\t{b.Role}\t{b.GetType().Name}\t{b.Bounds}\t{(b is TextBlock { Parts.Count: > 0 } whole ? string.Join('/', whole.Parts.Select(p => p.Area.Page)) : "")}\t{(b is TextBlock t ? t.Text.ReplaceLineEndings(" ") : "")}\n")),
                "pages" => string.Concat(document.Pages.Select(p => $"{p.Number}\t{p.Content}\t{(p.NeedsOcr ? "ocr" : "")}\t{string.Join(' ', p.ScannedParts)}\t{p.Words.Sum(w => w.Text.Length)}\n")),
                _ => document.ToText(),
            };
            detail = string.Join(' ', document.Warnings.Select(w => w.Kind).Distinct());
        }
        else if (Document.Read(data, options with { FileName = Path.GetFileName(file) }) is ReadResult.Rejected rejected) (outcome, detail) = (rejected.Reason.ToString().ToLowerInvariant(), rejected.Message);
    }
    catch (Exception e)
    {
        outcome = "exception";
        detail += $" {e.GetType().Name} {(e.StackTrace ?? "").Split('\n')[0].Trim()} {e.Message}";
    }
    var time = watch.Elapsed.TotalMilliseconds;
    File.WriteAllText(Path.Combine(output, NameOf(file) + (mode switch { "md" => ".md", "chunks" => ".json", _ => ".txt" })), text, new UTF8Encoding(false));
    lines.Add(string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(file)}\t{outcome}\t{time:F1}\t{pages}\t{text.Length}\t0\t\t{detail.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')}"));
});
File.WriteAllLines(Path.Combine(output, "stats-0.tsv"), lines.Order(StringComparer.Ordinal));
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{lines.Count} of {files.Length} files in {all.Elapsed.TotalSeconds:F1} s, peak memory {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB: ")
    + string.Join(", ", lines.GroupBy(l => l.Split('\t')[1]).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
foreach (var line in lines.Where(l => l.Split('\t')[1] is "exception" or "slow").Take(12)) Console.WriteLine(line);
