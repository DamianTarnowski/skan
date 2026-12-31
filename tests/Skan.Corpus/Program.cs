using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Skan;
using Skan.Reading;

// Reads every file of a folder and writes down what came out and how long it took, for the programs that compare it with the answers of others.
//
//     dotnet run --project tests/Skan.Corpus -c Release -- words|text|md|hidden <folder or file> <where to> [--threads 4] [--seconds 60] [--pattern *.pdf] [--net]
//
// "words" writes the words of the pages, one in a line, with hidden text left in its place, which is how other readers give it; "md" and "text" write what a user gets.
// Exceptions are not caught by the library here, so that each one is seen; --net turns that off.

string Value(string name, string otherwise) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : otherwise;
var (mode, input, output) = (args[0], args[1], args[2]);
Readers.Strict = !args.Contains("--net");
var seconds = double.Parse(Value("--seconds", "1e9"), CultureInfo.InvariantCulture);
Directory.CreateDirectory(output);
var files = File.Exists(input) ? [input] : Directory.EnumerateFiles(input, Value("--pattern", "*"), SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
if (mode == "ai")
{
    AiChecks.Run(files, output, int.Parse(Value("--threads", "4"), CultureInfo.InvariantCulture), seconds);
    return;
}
if (mode == "lines")
{
    // The lines of one page as the layout sees them, before columns are looked for.
    var context = new ReadContext(new(), new(), default);
    var file = new Skan.Pdf.PdfFile(File.ReadAllBytes(input), context);
    var drawing = new Skan.Pdf.PageReader(file, context).Read(file.Pages()[int.Parse(Value("--page", "1"), CultureInfo.InvariantCulture) - 1], 1);
    var frame = Skan.Pdf.Layout.Frame.Of(drawing);
    foreach (var line in Skan.Pdf.Layout.LineBuilder.Lines(Skan.Pdf.Layout.WordBuilder.Words(drawing, frame.Turn, _ => true), context).OrderBy(l => l.Base))
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{line.Base,6:F1} {line.Left,6:F1}-{line.Right,-6:F1} {line.Size,5:F1} {(line.IsBold ? "b" : " ")} {line.Text}"));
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
var options = new ReadOptions { HiddenText = mode == "words" && !args.Contains("--seen") ? HiddenTextMode.Keep : HiddenTextMode.Separate, Words = mode == "words" };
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
        if (mode == "damage")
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
            text = mode switch
            {
                "words" when document.Pages.Count > 0 => string.Concat(document.Pages.SelectMany(p => p.Words).Select(w => w.Text + "\n")),
                "hidden" => string.Concat(document.Hidden.Select(h => $"{h.Page}\t{h.Reason}\t{h.Text}\n")),
                "md" => document.ToMarkdown(new() { Styles = !args.Contains("--plain"), PageHeadersAndFooters = args.Contains("--frames"), Tables = args.Contains("--pipes") ? TableStyle.Pipes : TableStyle.HtmlWhenMerged }),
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
    File.WriteAllText(Path.Combine(output, Path.GetFileNameWithoutExtension(file) + (mode == "md" ? ".md" : ".txt")), text, new UTF8Encoding(false));
    lines.Add(string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(file)}\t{outcome}\t{time:F1}\t{pages}\t{text.Length}\t0\t\t{detail.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')}"));
});
File.WriteAllLines(Path.Combine(output, "stats-0.tsv"), lines.Order(StringComparer.Ordinal));
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{lines.Count} of {files.Length} files in {all.Elapsed.TotalSeconds:F1} s, peak memory {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB: ")
    + string.Join(", ", lines.GroupBy(l => l.Split('\t')[1]).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
foreach (var line in lines.Where(l => l.Split('\t')[1] is "exception" or "slow").Take(12)) Console.WriteLine(line);
