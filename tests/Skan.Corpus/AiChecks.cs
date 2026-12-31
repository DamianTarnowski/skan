using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Skan;

/// <summary>
/// Checks on real files what must hold for any document: its own words are found in it and where they are, chunks hold all of it, JSON gives it back.
///
///     dotnet run --project tests/Skan.Corpus -c Release -- ai (folder or file) (where to) [--threads 4] [--seconds 60]
/// </summary>
internal static class AiChecks
{
    private sealed class Sums
    {
        public int Files, Quotes, Exact, Normalized, Missing, WrongAreas, NoAreas, WholeBlocks, Printed, PrintedMissing, Chunks, OverLimit, Calls, Blocks, LostText, JsonDiffers;
        public double Read, Locate, First, Cut, Json;
    }

    public static void Run(string[] files, string output, int threads, double seconds)
    {
        var sums = new Sums();
        var notes = new ConcurrentBag<string>();
        var all = Stopwatch.StartNew();
        Parallel.ForEach(files, new() { MaxDegreeOfParallelism = threads }, file =>
        {
            if (all.Elapsed.TotalSeconds > seconds) return;
            var clock = Stopwatch.StartNew();
            if (Document.Read(File.ReadAllBytes(file), new() { FileName = Path.GetFileName(file) }) is not ReadResult.Done { Document: var document }) return;
            var own = new Sums { Files = 1, Read = clock.Elapsed.TotalMilliseconds, Blocks = document.Blocks.Count };
            try
            {
                Check(document, own, (kind, text) => notes.Add($"{kind}\t{Path.GetFileName(file)}\t{text.ReplaceLineEndings("⏎")}"));
            }
            catch (Exception e)
            {
                notes.Add($"exception\t{Path.GetFileName(file)}\t{e.GetType().Name} {e.StackTrace?.Split('\n')[0].Trim()}");
            }
            lock (sums)
                foreach (var field in typeof(Sums).GetFields())
                    field.SetValue(sums, field.FieldType == typeof(int) ? (object)((int)field.GetValue(sums)! + (int)field.GetValue(own)!) : (double)field.GetValue(sums)! + (double)field.GetValue(own)!);
        });
        File.WriteAllLines(Path.Combine(output, "ai-notes.tsv"), notes.Order(StringComparer.Ordinal));
        foreach (var field in typeof(Sums).GetFields()) Console.WriteLine(FormattableString.Invariant($"{field.Name,-15}{field.GetValue(sums):0.##}"));
        foreach (var group in notes.GroupBy(n => n.Split('\t')[0])) Console.WriteLine($"{group.Key}: {group.Count()}\n   " + string.Join("\n   ", group.Order(StringComparer.Ordinal).Take(6).Select(n => n.Length > 300 ? n[..300] : n)));
    }

    private static string Letters(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit));

    /// <summary>Without tags and addresses, on both sides, so that a text which looks like a tag is no difference.</summary>
    private static string Bare(string text) => Letters(Regex.Replace(Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(text, "</?[a-z]+( [^>]*)?>", "")).Replace("\\", ""), "</?[A-Za-z][^>]*>", ""), @"\]\([^)]*\)", ""));

    private static void Check(Document document, Sums sums, Action<string, string> note)
    {
        var random = new Random(1);
        var pages = document.Pages.ToDictionary(p => p.Number);
        var texts = document.Blocks.Select((b, i) => (Block: b, Index: i)).Where(b => b.Block is TextBlock { Text.Length: > 20 }).ToArray();
        var clock = Stopwatch.StartNew();
        _ = document.Locate("something that prepares the index");
        sums.First += clock.Elapsed.TotalMilliseconds;
        for (var n = 0; n < Math.Min(40, texts.Length); n++)
        {
            var (block, index) = texts[random.Next(texts.Length)];
            // As a model would quote it: some words from what ToText gave.
            var shown = new Document { Format = document.Format, Blocks = [block with { Role = BlockRole.Body }] }.ToText().TrimEnd('\n');
            var words = shown.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var from = random.Next(words.Length);
            var quote = string.Join(' ', words.Skip(from).Take(random.Next(3, 25)));
            if (Letters(quote).Length < 3) continue;
            sums.Quotes++;
            clock.Restart();
            var found = document.Locate(quote, new() { MaxMatches = 100_000, PartsOfWords = true });
            sums.Locate += clock.Elapsed.TotalMilliseconds;
            var here = found.FirstOrDefault(m => m.Ranges.Any(r => r.Block == index));
            if (here is null) { sums.Missing++; note("missing", quote); continue; }
            if (here.Kind == QuoteMatchKind.Exact) sums.Exact++; else { sums.Normalized++; note("not exact", quote + " | " + here.Text); }
            if (block.Page is not { } page || !pages.TryGetValue(page, out var known) || known.Words.Count == 0) continue;
            if (here.Areas.Count == 0) { sums.NoAreas++; note("no areas", quote); continue; }
            if (here.Areas.Count == 1 && here.Areas[0].Bounds == block.Bounds && words.Length > 30) { sums.WholeBlocks++; note("whole block", quote); continue; }
            var inside = string.Concat(here.Areas.SelectMany(a => pages[a.Page].Words.Where(w => (w.Bounds.Left + w.Bounds.Right) / 2 is var x && (w.Bounds.Top + w.Bounds.Bottom) / 2 is var y
                && x >= a.Bounds.Left - .01 && x <= a.Bounds.Right + .01 && y >= a.Bounds.Top - .01 && y <= a.Bounds.Bottom + .01)).Select(w => Letters(w.Text)));
            // Without the number of an item, which is a part of the match but has no place of its own.
            var expected = Letters(string.Concat(here.Ranges.Select(r => document.Blocks[r.Block] is TextBlock t ? t.Text.Substring(r.Start, r.Length) : "")));
            if (!inside.Contains(expected, StringComparison.Ordinal)) { sums.WrongAreas++; note("wrong areas", quote + " | " + inside); }
        }
        // As a person would copy it from the page: words in the order of the page, with its lines, hyphens included.
        foreach (var page in document.Pages.Where(p => p.Words.Count > 60).OrderBy(_ => random.Next()).Take(10))
        {
            var from = random.Next(page.Words.Count - 20);
            var line = new StringBuilder(page.Words[from].Text);
            for (var i = from + 1; i < from + 12; i++) line.Append(page.Words[i].Bounds.Top > page.Words[i - 1].Bounds.Bottom - 2 ? '\n' : ' ').Append(page.Words[i].Text);
            sums.Printed++;
            if (document.Locate(line.ToString(), new() { PartsOfWords = true }).Count == 0) { sums.PrintedMissing++; note("printed", line.ToString()); }
        }
        clock.Restart();
        var calls = 0;
        var chunks = document.Chunks(new() { CountTokens = t => { calls++; return ChunkOptions.EstimateTokens(t); } });
        sums.Cut += clock.Elapsed.TotalMilliseconds;
        (sums.Chunks, sums.Calls) = (chunks.Count, calls);
        sums.OverLimit += chunks.Count(c => c.Tokens > 512);
        // Headers of tables are repeated, so the text of tables is compared only by its amount.
        var text = document with { Blocks = [.. document.Blocks.Where(b => b is not Table)] };
        if (Letters(text.ToMarkdown(new() { Styles = false })) != string.Concat(text.Chunks(new() { Markdown = new() { Styles = false } }).Select(c => Letters(c.Text[c.Repeated..])))) { sums.LostText++; note("lost text", ""); }
        foreach (var table in document.Blocks.OfType<Table>())
        {
            var together = Bare(string.Concat(document.Chunks().Select(c => c.Text)));
            if (table.Cells.FirstOrDefault(c => c.Text.Length < 100 && !together.Contains(Bare(c.Text), StringComparison.Ordinal)) is { } lost) { sums.LostText++; note("lost cell", $"{lost.Row},{lost.Column} of {table.RowCount}x{table.ColumnCount}: {lost.Text}"); }
            break;
        }
        clock.Restart();
        var json = document.ToJson(new JsonOptions { Data = true });
        var back = Document.FromJson(json, new() { MaxBytes = int.MaxValue / 2 });
        sums.Json += clock.Elapsed.TotalMilliseconds;
        if (back.ToJson(new JsonOptions { Data = true }) != json || back.ToMarkdown() != document.ToMarkdown()) { sums.JsonDiffers++; note("json differs", ""); }
    }
}
