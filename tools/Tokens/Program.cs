// Compares ChunkOptions.EstimateTokens with real tokenizers on texts from a folder, whole and in chunks, and counts how often Chunks calls the tokenizer.
using Microsoft.ML.Tokenizers;
using Skan;

var o200k = TiktokenTokenizer.CreateForEncoding("o200k_base");
var cl100k = TiktokenTokenizer.CreateForEncoding("cl100k_base");
Console.WriteLine("| Text | Characters | o200k_base | Estimate | Chunks of 512: 5th, 50th, 95th | Largest chunk, really | Calls a chunk with o200k_base | cl100k_base |");
Console.WriteLine("|---|---|---|---|---|---|---|---|");
foreach (var file in Directory.EnumerateFiles(args[0], "*.txt").Order(StringComparer.Ordinal))
{
    var text = File.ReadAllText(file);
    var document = new Document { Format = DocumentFormat.Text, Blocks = [.. text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(p => new Paragraph(p.Replace('\n', ' ').Trim()))] };
    text = document.ToMarkdown();
    var real = o200k.CountTokens(text);
    var chunks = document.Chunks();
    var each = chunks.Select(c => (double)c.Tokens / o200k.CountTokens(c.Text)).Order().ToArray();
    var calls = 0;
    var own = document.Chunks(new() { CountTokens = t => { calls++; return o200k.CountTokens(t); } });
    if (own.Any(c => o200k.CountTokens(c.Text) > 512)) throw new InvalidOperationException("A chunk is too large.");
    Console.WriteLine(FormattableString.Invariant(
        $"| {Path.GetFileNameWithoutExtension(file)} | {text.Length} | {real} | {100.0 * ChunkOptions.EstimateTokens(text) / real - 100:+0;-0;0}% | {each[each.Length / 20]:0.00} {each[each.Length / 2]:0.00} {each[^(each.Length / 20 + 1)]:0.00} | {chunks.Max(c => o200k.CountTokens(c.Text))} | {(double)calls / own.Count:0.0} ({document.Blocks.Count} blocks, {own.Count} chunks) | {100.0 * ChunkOptions.EstimateTokens(text) / cl100k.CountTokens(text) - 100:+0;-0;0}% |"));
}
