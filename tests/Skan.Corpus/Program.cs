using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Skan;
using Skan.Reading;

// Reads every file of a folder and writes down what came out and how long it took, for the programs that compare it with the answers of others.
//
//     dotnet run --project tests/Skan.Corpus -c Release -- words|text|md <folder or file> <where to> [--threads 4] [--seconds 60] [--pattern *.pdf] [--net]
//
// "words" writes the words of the pages, one in a line, with hidden text left in its place, which is how other readers give it; "md" and "text" write what a user gets.
// Exceptions are not caught by the library here, so that each one is seen; --net turns that off.

string Value(string name, string otherwise) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : otherwise;
var (mode, input, output) = (args[0], args[1], args[2]);
Readers.Strict = !args.Contains("--net");
var seconds = double.Parse(Value("--seconds", "1e9"), CultureInfo.InvariantCulture);
Directory.CreateDirectory(output);
var files = File.Exists(input) ? [input] : Directory.EnumerateFiles(input, Value("--pattern", "*"), SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
var lines = new ConcurrentBag<string>();
var all = Stopwatch.StartNew();
var options = new ReadOptions { HiddenText = mode == "words" ? HiddenTextMode.Keep : HiddenTextMode.Separate, Words = mode == "words" };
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
        if (Document.Read(data, options with { FileName = Path.GetFileName(file) }) is ReadResult.Done { Document: var document })
        {
            pages = document.Pages.Count;
            text = mode switch
            {
                "words" when document.Pages.Count > 0 => string.Concat(document.Pages.SelectMany(p => p.Words).Select(w => w.Text + "\n")),
                "md" => document.ToMarkdown(new() { Styles = !args.Contains("--plain"), PageHeadersAndFooters = args.Contains("--frames") }),
                _ => document.ToText(),
            };
            detail = string.Join(' ', document.Warnings.Select(w => w.Kind).Distinct());
        }
        else if (Document.Read(data, options with { FileName = Path.GetFileName(file) }) is ReadResult.Rejected rejected) (outcome, detail) = (rejected.Reason.ToString().ToLowerInvariant(), rejected.Message);
    }
    catch (Exception e)
    {
        outcome = "exception";
        detail = $"{e.GetType().Name} {(e.StackTrace ?? "").Split('\n')[0].Trim()} {e.Message}";
    }
    var time = watch.Elapsed.TotalMilliseconds;
    File.WriteAllText(Path.Combine(output, Path.GetFileNameWithoutExtension(file) + (mode == "md" ? ".md" : ".txt")), text, new UTF8Encoding(false));
    lines.Add(string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(file)}\t{outcome}\t{time:F1}\t{pages}\t{text.Length}\t0\t\t{detail.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')}"));
});
File.WriteAllLines(Path.Combine(output, "stats-0.tsv"), lines.Order(StringComparer.Ordinal));
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{lines.Count} of {files.Length} files in {all.Elapsed.TotalSeconds:F1} s, peak memory {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB: ")
    + string.Join(", ", lines.GroupBy(l => l.Split('\t')[1]).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
foreach (var line in lines.Where(l => l.Split('\t')[1] == "exception").Take(12)) Console.WriteLine(line);
