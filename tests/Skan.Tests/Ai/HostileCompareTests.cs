using System.Diagnostics;
using System.Text;

namespace Skan.Tests.Ai;

/// <summary>Texts made so that comparing them would take for ever: there must be an answer in time, and it must say when it is a rough one.</summary>
public class HostileCompareTests(ITestOutputHelper log)
{
    private static Document Text(IEnumerable<string> paragraphs) => new() { Format = DocumentFormat.Text, Blocks = [.. paragraphs.Select(p => new Paragraph(p))] };

    private DocumentComparison Compare(Document older, Document newer, double seconds, CompareOptions? options = null)
    {
        var clock = Stopwatch.StartNew();
        var (before, busy) = (GC.GetTotalAllocatedBytes(), Environment.CpuUsage.TotalTime);
        var comparison = DocumentComparison.Compare(older, newer, options ?? new() { MaxDifferences = int.MaxValue });
        log.WriteLine($"{comparison}, {clock.Elapsed.TotalSeconds:F2} s, processor {(Environment.CpuUsage.TotalTime - busy).TotalSeconds:F2} s, {(GC.GetTotalAllocatedBytes() - before) >> 20} MB made");
        Assert.True(clock.Elapsed < Patience.Seconds(seconds), $"{clock.Elapsed}");
        clock.Restart();
        Assert.InRange(comparison.ToMarkdown().Length, 1, 40_000);
        Assert.True(clock.Elapsed < Patience.Seconds(seconds), $"Markdown: {clock.Elapsed}");
        return comparison;
    }

    /// <summary>What was removed from the one and added to the other must add up, however roughly they were compared.</summary>
    private static int Letters(Document document) => document.Blocks.OfType<TextBlock>().Sum(b => b.Text.Count(char.IsLetterOrDigit));

    private static void AddsUp(Document older, Document newer, DocumentComparison comparison) =>
        Assert.Equal(Letters(newer) - Letters(older), comparison.Differences.Where(d => d.Kind != DifferenceKind.Moved).Sum(d => d.After.Text.Count(char.IsLetterOrDigit) - d.Before.Text.Count(char.IsLetterOrDigit)));

    [Fact]
    public void One_word_a_million_times()
    {
        var older = Text([string.Concat(Enumerable.Repeat("a ", 1_000_000))]);
        var newer = Text([string.Concat(Enumerable.Repeat("a ", 700_000)) + "b " + string.Concat(Enumerable.Repeat("a ", 200_000))]);
        var comparison = Compare(older, newer, 10);
        AddsUp(older, newer, comparison);
        Assert.InRange(comparison.Differences.Count, 1, 10);
    }

    [Fact]
    public void Two_words_in_another_order_all_the_way()
    {
        // No row of words occurs only once, and the shortest way between the two is hundreds of thousands of steps long.
        static string Noise(int seed)
        {
            var random = new Random(seed);
            var text = new StringBuilder();
            for (var i = 0; i < 1_000_000; i++) text.Append(random.Next(2) == 0 ? "a " : "b ");
            return text.ToString();
        }
        var (older, newer) = (Text([Noise(1)]), Text([Noise(2)]));
        var comparison = Compare(older, newer, 15);
        Assert.True(comparison.IsRough);
        AddsUp(older, newer, comparison);
    }

    [Theory]
    [InlineData(1_000_000, 10)]
    [InlineData(30, 40_000)]
    public void Two_texts_of_twenty_megabytes_that_have_nothing_in_common(int words, int paragraphs)
    {
        Document Noise(int seed)
        {
            var random = new Random(seed);
            var text = new StringBuilder();
            return Text(Enumerable.Range(0, paragraphs).Select(p =>
            {
                text.Clear();
                for (var i = 0; i < words / (words > 1000 ? 4 : 1); i++)
                {
                    for (int n = 0, length = random.Next(3, 12); n < length; n++) text.Append((char)('a' + random.Next(26)));
                    text.Append(' ');
                }
                return text.ToString();
            }));
        }
        var (older, newer) = (Noise(1), Noise(2));
        AddsUp(older, newer, Compare(older, newer, 40));
    }

    [Fact]
    public void The_same_short_paragraph_a_hundred_thousand_times()
    {
        var older = Text(Enumerable.Repeat("Najemca płaci czynsz co miesiąc z góry.", 100_000));
        var newer = Text(Enumerable.Range(0, 100_000).Select(i => i % 3 == 0 ? "Najemca płaci czynsz co kwartał z góry." : "Najemca płaci czynsz co miesiąc z góry."));
        Assert.All(Compare(older, newer, 20).Differences, d => Assert.Equal(("miesiąc", "kwartał"), (d.Before.Text, d.After.Text)));
    }

    [Fact]
    public void Paragraphs_in_the_opposite_order()
    {
        string[] all = [.. Enumerable.Range(0, 50_000).Select(i => $"Paragraf{i} mówi o sprawie numer{i * 7} oraz o rzeczy{i * 13} w całości.")];
        var comparison = Compare(Text(all), Text(all.Reverse()), 20);
        Assert.InRange(comparison.Differences.Count(d => d.Kind == DifferenceKind.Moved), all.Length - 20, all.Length);
    }

    [Fact]
    public void A_table_of_half_a_million_cells_with_a_column_put_in()
    {
        static Document Sheet(int columns) => new() { Format = DocumentFormat.Xlsx, Blocks = [new Table(50_000, columns, [.. Enumerable.Range(0, 50_000).SelectMany(r => Enumerable.Range(0, columns).Select(c => new TableCell(r, c, c == 10 ? "nowa" : $"{r % 100 * c}")))])] };
        var comparison = Compare(Sheet(10), Sheet(11), 30);
        Assert.Equal(50_000, comparison.Differences.Count + comparison.Omitted);
    }

    [Fact]
    public void One_word_of_a_million_letters_and_a_row_of_accents()
    {
        Assert.Single(Compare(Text([new string('a', 1_000_000)]), Text([new string('a', 1_000_000) + "b"]), 5).Differences);
        Compare(Text(["a" + new string('\u0301', 1_000_000)]), Text(["a" + new string('\u0301', 999_999)]), 5);
        Compare(Text([new string('-', 1_000_000)]), Text([string.Concat(Enumerable.Repeat("- ", 500_000))]), 5);
        Compare(Text([string.Concat(Enumerable.Repeat("1 ", 500_000))]), Text([string.Concat(Enumerable.Repeat("1-", 500_000))]), 10);
    }

    [Fact]
    public void Changes_that_all_grow_into_one()
    {
        // Every change is next to the one before it with only a comma between, so all of them become one, which must not be gone through again for each.
        static string Row(char c) => string.Concat(Enumerable.Repeat("same ", 60_000)) + string.Concat(Enumerable.Range(0, 100_000).Select(i => $"{c}{i} , "));
        Compare(Text([Row('x')]), Text([Row('y')]), 10);
    }

    [Fact]
    public void One_long_text_against_many_short_ones()
    {
        var older = Text([string.Join(' ', Enumerable.Range(0, 500_000).Select(i => "w" + i % 5000))]);
        var newer = Text(Enumerable.Range(0, 2_500).Select(i => "w" + i * 2));
        AddsUp(older, newer, Compare(older, newer, 10));
        Assert.True(Compare(older, newer, 5, new() { MaxWork = 0 }).IsRough);
        var repeated = Text(Enumerable.Range(0, 100).Select(i => string.Concat(Enumerable.Repeat("word ", 5_000)) + "x" + i));
        Compare(repeated, Text(Enumerable.Range(0, 100).Select(i => i < 16 ? "word y" + i : "z" + i)), 10);
    }

    [Fact]
    public void Without_work_nothing_is_looked_for_in_large_texts()
    {
        static Document Words(string name) => Text(Enumerable.Range(0, 500).Select(p => string.Join(' ', Enumerable.Range(0, 1_000).Select(i => name + (p * 1_000 + i)))));
        Assert.True(Compare(Words("x"), Words("y"), 5, new() { MaxWork = 0 }).IsRough);
    }

    [Fact]
    public void A_search_cut_short_goes_on_in_both_texts()
    {
        string Row(char c) => string.Join(' ', Enumerable.Range(0, 2_000).Select(i => i < 501 ? $"{c}{i}" : "w" + i % 7));
        var comparison = Compare(Text([Row('x')]), Text([Row('y') + " end"]), 5);
        Assert.True(comparison.Likeness > 0.7, $"{comparison.Likeness}");
    }

    [Fact]
    public void Without_any_work_allowed_the_answer_is_rough_but_whole()
    {
        string[] all = [.. Enumerable.Range(0, 300).Select(i => $"Punkt {i} mówi o sprawie {i * 7} w całości.")];
        var (older, newer) = (Text(all), Text(all.Select((t, i) => i % 2 == 0 ? t.Replace("całości", "części") : t)));
        var comparison = Compare(older, newer, 5, new() { MaxWork = 0 });
        Assert.True(comparison.IsRough);
        AddsUp(older, newer, comparison);
    }

    [Fact]
    public void It_can_be_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => DocumentComparison.Compare(Text(["a"]), Text(["b"]), null, cancelled.Token));
    }

    [Fact]
    public void Any_two_texts_add_up_and_a_text_has_no_difference_from_itself()
    {
        string[] words = ["nie", "a", "b", "umowa", "1", "000", "5", "–", "-", "§", ".", ")", "2)", "1.", "10%", "(5)", "31.12.2026", "3", "maja", "2026", "lo-", "„x”", "²", "zł", ",", "\u00A0"];
        for (var seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            Block One() => random.Next(4) == 0
                ? new Table(2, 3, [.. Enumerable.Range(0, 6).Where(_ => random.Next(4) > 0).Select(i => new TableCell(i / 3, i % 3, Words(4)))])
                : random.Next(3) == 0 ? new ListItem(Words(12)) { Marker = random.Next(2) == 0 ? "1." : null } : new Paragraph(Words(20));
            string Words(int most) => string.Join(' ', Enumerable.Range(0, random.Next(most)).Select(_ => words[random.Next(words.Length)]));
            var older = new Document { Format = DocumentFormat.Docx, Blocks = [.. Enumerable.Range(0, random.Next(8)).Select(_ => One())] };
            var newer = new Document { Format = DocumentFormat.Docx, Blocks = [.. older.Blocks.Select(b => random.Next(3) == 0 ? One() : b)] };
            foreach (var exact in (bool[])[false, true])
            {
                var options = new CompareOptions { Exact = exact };
                Assert.Empty(DocumentComparison.Compare(older, older, options).Differences);
                var comparison = DocumentComparison.Compare(older, newer, options);
                comparison.ToMarkdown();
                comparison.ToJson();
                foreach (var difference in comparison.Differences)
                    foreach (var (document, side) in (ReadOnlySpan<(Document, DifferenceSide)>)[(older, difference.Before), (newer, difference.After)])
                        foreach (var range in side.Ranges)
                        {
                            var text = document.Blocks[range.Block] switch { TextBlock t => t.Text, Table t => range.Cell is { } c ? t.Cells[c].Text : "", _ => "" };
                            Assert.InRange(range.Start, 0, text.Length);
                            Assert.InRange(range.Length, 0, text.Length - range.Start);
                            if (range.Length > 0) Assert.Contains(text.Substring(range.Start, range.Length), side.Text);
                        }
                if (exact) AddsUp2(older, newer, comparison);
            }
        }

        static int All(Document d) => d.Blocks.Sum(b => b switch { ListItem i => Count(i.Marker ?? "") + Count(i.Text), TextBlock t => Count(t.Text), Table t => t.Cells.Sum(c => Count(c.Text)), _ => 0 });
        static int Count(string text) => text.Count(char.IsLetterOrDigit);
        static void AddsUp2(Document older, Document newer, DocumentComparison comparison) =>
            Assert.Equal(All(newer) - All(older), comparison.Differences.Where(d => d.Kind != DifferenceKind.Moved).Sum(d => Count(d.After.Text) - Count(d.Before.Text)));
    }
}
