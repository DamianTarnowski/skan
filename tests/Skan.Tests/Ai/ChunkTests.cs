using System.Text;
using System.Text.RegularExpressions;

namespace Skan.Tests.Ai;

public partial class ChunkTests
{
    private static int Words(string text) => text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;

    private static Document Doc(params Block[] blocks) => new() { Format = DocumentFormat.Docx, Blocks = blocks };

    private static string Numbered(int from, int count, string word = "word") => string.Join(' ', Enumerable.Range(from, count).Select(i => word + i));

    private static readonly ChunkOptions Small = new() { MaxTokens = 20, MinTokens = 5, CountTokens = Words };

    [Fact]
    public void A_heading_stays_with_the_text_under_it()
    {
        var chunks = Doc(new Heading("One", 1), new Paragraph(Numbered(0, 14)), new Heading("Two", 2), new Paragraph(Numbered(20, 14)), new Heading("Three", 2), new Paragraph("short"), new Heading("Four", 1), new Paragraph("end"))
            .Chunks(Small);
        Assert.Equal(["# One\n\n" + Numbered(0, 14), "# One\n\n## Two\n\n" + Numbered(20, 14), "# One\n\n## Three\n\nshort\n\n# Four\n\nend"], chunks.Select(c => c.Text));
        Assert.Equal(["One", "Two"], chunks[1].Headings);
        Assert.Equal(["One", "Three"], chunks[2].Headings);
        Assert.Equal("## Two", chunks[1].Text[chunks[1].Repeated..][..6]);
        Assert.Equal((2, 3), (chunks[1].FirstBlock, chunks[1].LastBlock));
        Assert.Equal([0, 1, 2], chunks.Select(c => c.Index));
        var bare = Doc(new Heading("One", 1), new Paragraph(Numbered(0, 30))).Chunks(Small with { IncludeHeadings = false });
        Assert.DoesNotContain("One", bare[1].Text);
        Assert.Equal(["One"], bare[1].Headings);
    }

    [Fact]
    public void A_long_paragraph_is_cut_between_sentences()
    {
        var text = "According to art. 5 of the act the tenant pays every month. The landlord, i.e. J. Kowalski, gives a receipt. „Czy to pewne?” Tak, na 100 procent. " +
            "Nothing else is due, unless both of them agree to it in writing. That is all.";
        var chunks = Doc(new Paragraph(text)).Chunks(Small);
        Assert.Equal(
        [
            "According to art. 5 of the act the tenant pays every month. The landlord, i.e. J. Kowalski, gives a receipt.",
            "„Czy to pewne?” Tak, na 100 procent. Nothing else is due, unless both of them agree to it in writing.",
            "That is all.",
        ], Doc(new Paragraph(text)).Chunks(Small with { MinTokens = 0 }).Select(c => c.Text));
        Assert.All(chunks, c => Assert.InRange(c.Tokens, 1, 20));
    }

    [Fact]
    public void Overlap_repeats_whole_sentences_and_joins_them_with_what_follows()
    {
        var text = string.Join(' ', Enumerable.Range(0, 12).Select(i => $"Sentence number {i} is here."));
        var chunks = Doc(new Paragraph(text)).Chunks(Small with { Overlap = 5 });
        Assert.StartsWith("Sentence number 0 is", chunks[0].Text);
        Assert.Equal(0, chunks[0].Repeated);
        Assert.Equal("Sentence number 3 is here. Sentence number 4 is here. Sentence number 5 is here. Sentence number 6 is here.", chunks[1].Text);
        Assert.Equal("Sentence number 3 is here. ".Length, chunks[1].Repeated);
        // One sentence longer than the overlap gives its last words.
        var words = Doc(new Paragraph(Numbered(0, 40))).Chunks(Small with { Overlap = 5 });
        Assert.StartsWith(Numbered(16, 6), words[1].Text);
        // A new section repeats nothing.
        var sections = Doc(new Paragraph(Numbered(0, 18)), new Heading("New", 1), new Paragraph(Numbered(50, 10))).Chunks(Small with { Overlap = 5 });
        Assert.Equal("# New\n\n" + Numbered(50, 10), sections[1].Text);
    }

    [Fact]
    public void A_table_is_cut_between_rows_with_its_header_repeated()
    {
        var cells = new List<TableCell> { new(0, 0, "Name"), new(0, 1, "Price") };
        for (var r = 1; r <= 9; r++) cells.AddRange([new(r, 0, "thing" + r) { Page = 1 + r / 6, Bounds = new(0, r, 1, r + 1) }, new(r, 1, r + ",00") { Page = 1 + r / 6, Bounds = new(1, r, 2, r + 1) }]);
        var document = Doc(new Paragraph("Look:"), new Table(10, 2, cells) { HeaderRows = 1, Name = "Goods", Page = 1, LastPage = 2 });
        var chunks = document.Chunks(new() { MaxTokens = 40, MinTokens = 0, CountTokens = Words });
        Assert.StartsWith("Look:\n\n**Goods**\n\n| Name | Price |\n|---|---|\n| thing1 | 1,00 |\n", chunks[0].Text);
        Assert.All(chunks, c => Assert.Contains("**Goods**\n\n| Name | Price |\n|---|---|\n| thing", c.Text));
        Assert.Equal(Enumerable.Range(1, 9), chunks.SelectMany(c => Regex.Matches(c.Text, @"thing(\d)").Select(m => int.Parse(m.Groups[1].Value))));
        Assert.Equal((1, 2), (chunks[0].Page, chunks[^1].LastPage));
        Assert.Equal(2, chunks[^1].Areas[^1].Page);
        Assert.Equal(new Bounds(0, 6, 2, 10), chunks.SelectMany(c => c.Areas).Where(a => a.Page == 2).Select(a => a.Bounds).Aggregate((a, b) => a.Union(b)));
    }

    [Fact]
    public void A_long_cell_is_cut_under_the_header_of_its_column()
    {
        var table = new Table(2, 2, [new(0, 0, "Key"), new(0, 1, "Description"), new(1, 0, "k"), new(1, 1, Numbered(0, 60))]) { HeaderRows = 1 };
        var chunks = Doc(table).Chunks(new() { MaxTokens = 30, CountTokens = Words });
        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.Contains("Description |", c.Text));
        Assert.Equal(Enumerable.Range(0, 60).Select(i => "word" + i), chunks.SelectMany(c => Regex.Matches(c.Text, @"word\d+").Select(m => m.Value)));
    }

    [Fact]
    public void A_cut_through_merged_cells_leaves_the_others_under_their_headings()
    {
        var table = new Table(5, 3,
        [
            new(0, 0, "Region"), new(0, 1, "Sales") { ColumnSpan = 2 },
            new(1, 0, "North") { RowSpan = 4 }, new(1, 1, "a1"), new(1, 2, "a2"), new(2, 1, "b1"), new(2, 2, "b2"), new(3, 1, "c1"), new(3, 2, "c2"), new(4, 2, "d2"),
        ]) { HeaderRows = 1 };
        var chunks = Doc(table).Chunks(new() { MaxTokens = 12, MinTokens = 0, CountTokens = t => Regex.Matches(t, "<t[dh]").Count });
        Assert.Equal("<table>\n<tr><th>Region</th><th colspan=\"2\">Sales</th></tr>\n<tr><td rowspan=\"4\">North</td><td>a1</td><td>a2</td></tr>\n<tr><td>b1</td><td>b2</td></tr>\n<tr><td>c1</td><td>c2</td></tr>\n<tr><td></td><td>d2</td></tr>\n</table>", Assert.Single(chunks).Text);
        chunks = Doc(table).Chunks(new() { MaxTokens = 8, MinTokens = 0, CountTokens = t => Regex.Matches(t, "<t[dh]|\\|---").Count });
        Assert.Equal("<table>\n<tr><th>Region</th><th colspan=\"2\">Sales</th></tr>\n<tr><td rowspan=\"2\">North</td><td>a1</td><td>a2</td></tr>\n<tr><td>b1</td><td>b2</td></tr>\n</table>", chunks[0].Text);
        Assert.Contains("\n<tr><td></td><td>c1</td><td>c2</td></tr>", chunks[1].Text);
    }

    [Fact]
    public void A_list_that_fits_is_not_torn_and_its_first_sentence_goes_with_it()
    {
        Block[] list = [.. Enumerable.Range(0, 5).Select(i => new ListItem("item" + i))];
        var chunks = Doc([new Paragraph(Numbered(0, 8)), new Paragraph("The tenant pays:"), .. list]).Chunks(Small);
        Assert.Equal([Numbered(0, 8), "The tenant pays:\n\n- item0\n- item1\n- item2\n- item3\n- item4"], chunks.Select(c => c.Text));
    }

    [Fact]
    public void Styles_live_through_a_cut()
    {
        var text = "One two three. Four five six. Seven eight nine.";
        var chunks = Doc(new Paragraph(text) { Spans = [new(4, 20, TextStyle.Bold)] }).Chunks(new() { MaxTokens = 3, MinTokens = 0, CountTokens = Words });
        Assert.Equal(["One **two three.**", "**Four five** six.", "Seven eight nine."], chunks.Select(c => c.Text));
        Assert.Equal("One **two three. Four five** six. Seven eight nine.", Assert.Single(Doc(new Paragraph(text) { Spans = [new(4, 20, TextStyle.Bold)] }).Chunks()).Text);
    }

    [Fact]
    public void A_part_of_a_paragraph_is_shown_by_its_lines()
    {
        var words = Enumerable.Range(0, 40).Select(i => new Word("w" + (10 + i), new(50 + i % 8 * 20, 100 + i / 8 * 12, 65 + i % 8 * 20, 110 + i / 8 * 12))).ToList();
        var document = new Document
        {
            Format = DocumentFormat.Pdf, Pages = [new(3) { Words = words }],
            Blocks = [new Paragraph(string.Join(' ', words.Select(w => w.Text))) { Page = 3, Bounds = new(50, 100, 205, 158) }],
        };
        var chunks = document.Chunks(new() { MaxTokens = 16, MinTokens = 0, CountTokens = Words });
        Assert.Equal([new PageArea(3, new(50, 100, 205, 122))], chunks[0].Areas);
        Assert.Equal((3, 3), (chunks[1].Page, chunks[1].LastPage));
        Assert.Equal(124, chunks[1].Areas[0].Bounds.Top);
        Assert.Equal([new PageArea(3, new(50, 100, 205, 158))], Assert.Single(document.Chunks()).Areas);
    }

    [Fact]
    public void Nothing_in_gives_nothing_out()
    {
        Assert.Empty(Doc().Chunks());
        Assert.Empty(Doc(new Paragraph(""), new Paragraph(" "), new Heading("", 1), new Picture(), new Table(0, 0, [])).Chunks());
        Assert.Equal("# Only a heading", Assert.Single(Doc(new Heading("Only a heading", 1)).Chunks()).Text);
        Assert.Throws<ArgumentOutOfRangeException>(() => Doc().Chunks(new() { MaxTokens = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Doc().Chunks(new() { Overlap = 400 }));
    }

    // ---- On documents made at random

    private static Document Random(Random random, bool tables = true)
    {
        var next = 0;
        string Text(int most)
        {
            var to = new StringBuilder();
            for (var i = random.Next(1, most); i > 0; i--)
            {
                to.Append((random.Next(6) == 0 ? "ż" : "") + "w" + next++ + (random.Next(200) == 0 ? new string('x', random.Next(300)) : "") + (random.Next(8) == 0 ? "." : ""));
                if (i > 1) to.Append(random.Next(40) == 0 ? "\n" : random.Next(30) == 0 ? "  " : " ");
            }
            return to.ToString();
        }
        string Header() => new([.. Enumerable.Range(0, random.Next(1, 20)).Select(_ => (char)('A' + random.Next(26)))]);
        List<TextSpan> Spans(string text)
        {
            var spans = new List<TextSpan>();
            for (var at = random.Next(60); at < text.Length - 1; at += random.Next(100))
            {
                var length = random.Next(1, Math.Min(30, text.Length - at));
                spans.Add(new(at, length, (TextStyle)random.Next(4)) { Link = random.Next(5) == 0 ? "https://example.com/" + new string('Q', random.Next(1, 9)) : null });
                at += length;
            }
            return spans;
        }
        var blocks = new List<Block>();
        for (var i = random.Next(1, 40); i > 0; i--)
        {
            var text = Text(random.Next(4) == 0 ? 400 : 40);
            var spans = Spans(text);
            switch (random.Next(tables ? 10 : 8))
            {
                case 0 or 1: blocks.Add(new Heading(Text(8), random.Next(1, 7))); break;
                case 2 or 3 or 4: blocks.Add(new Paragraph(text + (random.Next(5) == 0 ? ":" : "")) { Spans = spans }); break;
                case 5: for (var k = random.Next(1, 12); k > 0; k--) blocks.Add(new ListItem(Text(random.Next(10) == 0 ? 60 : 8)) { Level = random.Next(3), Marker = random.Next(2) == 0 ? "a)" : null }); break;
                case 6: blocks.Add(new Code(text.Replace(". ", ".\n"))); break;
                case 7: blocks.Add(new Picture { Description = Text(20) }); break;
                default:
                    int rows = random.Next(1, 30), columns = random.Next(1, random.Next(3) == 0 ? 30 : 6), header = random.Next(3);
                    var cells = new List<TableCell>();
                    var taken = new HashSet<(int, int)>();
                    var merged = random.Next(3) == 0;
                    for (var r = 0; r < rows; r++)
                        for (var c = 0; c < columns; c++)
                        {
                            if (taken.Contains((r, c)) || r >= Math.Max(1, header) && random.Next(4) == 0) continue;
                            int down = 1, across = 1;
                            if (merged && random.Next(5) == 0) while (c + across < columns && across < 4 && !taken.Contains((r, c + across))) across++;
                            if (merged && random.Next(5) == 0) down = Math.Min(random.Next(1, 5), rows - r);
                            for (var a = 0; a < down; a++) for (var b = 0; b < across; b++) taken.Add((r + a, c + b));
                            cells.Add(new(r, c, r < Math.Max(1, header) ? Header() : Text(random.Next(20) == 0 ? 80 : 4)) { RowSpan = down, ColumnSpan = across });
                        }
                    blocks.Add(new Table(rows, columns, cells) { HeaderRows = Math.Min(header, rows), Name = random.Next(3) == 0 ? Header() : null });
                    break;
            }
        }
        return new() { Format = DocumentFormat.Docx, Blocks = blocks };
    }

    /// <summary>The letters and digits, without headers of tables (which are in capitals) and marks of Markdown.</summary>
    private static string Letters(string markdown) => NotLetters().Replace(markdown, "");

    [GeneratedRegex(@"</?(?:table|caption|tr|t[hd]|br|[abis])(?: [^>]*)?>|\]\(https://example\.com/Q*\)|[^a-zż0-9]")]
    private static partial Regex NotLetters();

    private static readonly (string Name, Func<string, int> Count)[] Counters =
    [
        ("words", Words), ("estimate", ChunkOptions.EstimateTokens), ("characters", t => t.Length), ("more than the sum", t => (int)Math.Pow(t.Length / 4.0, 1.2)), ("less than the sum", t => (int)Math.Sqrt(t.Length) * 3),
    ];

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public void Nothing_is_lost_and_nothing_is_repeated(int counter)
    {
        var count = Counters[counter].Count;
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var document = Random(random);
            var most = random.Next(4) switch { 0 => random.Next(4, 20), 1 => random.Next(20, 100), _ => random.Next(100, 600) };
            var options = new ChunkOptions { MaxTokens = most, MinTokens = random.Next(most / 2), Overlap = random.Next(2) == 0 ? 0 : random.Next(most / 2), IncludeHeadings = random.Next(3) > 0, CountTokens = count, Markdown = new() { Tables = (TableStyle)random.Next(3) } };
            var chunks = document.Chunks(options);
            Assert.Equal(Letters(document.ToMarkdown(options.Markdown)), string.Concat(chunks.Select(c => Letters(c.Text[c.Repeated..]))));
            foreach (var chunk in chunks)
            {
                Assert.Equal(count(chunk.Text), chunk.Tokens);
                Assert.True(chunk.Tokens <= most || chunk.Text.Length < 40 || most < 20 && chunk.Text.StartsWith("<table>"), $"seed {seed}: {chunk.Tokens} of {most} in {chunk.Text}");
                Assert.True(chunk.FirstBlock <= chunk.LastBlock);
                if (!options.IncludeHeadings && options.Overlap == 0) Assert.Equal(0, chunk.Repeated);
            }
            if (options.IncludeHeadings || most < 90) continue; // a header longer than a chunk is cut
            var together = string.Concat(chunks.Select(c => c.Text));
            foreach (var name in document.Blocks.OfType<Table>().Where(t => t.Cells.Count > 0).Select(t => t.Cells[0].Text)) Assert.Contains(name, together);
        }
    }

    [Theory]
    [InlineData(512, 0)] [InlineData(512, 64)] [InlineData(64, 0)] [InlineData(4000, 200)]
    public void The_tokenizer_is_not_called_much(int most, int overlap)
    {
        // One paragraph of two million characters, a table of 40,000 rows, 20,000 short paragraphs.
        Block[] blocks =
        [
            new Paragraph(string.Join(". ", Enumerable.Range(0, 25_000).Select(i => "Sentence " + Numbered(i, 9)))),
            new Table(40_000, 3, [.. Enumerable.Range(0, 120_000).Select(i => new TableCell(i / 3, i % 3, "cell " + i))]),
            .. Enumerable.Range(0, 20_000).Select(i => new Paragraph("A short paragraph " + i)),
        ];
        foreach (var block in blocks[..3])
        {
            var document = Doc(block is Paragraph { Text.Length: < 100 } ? blocks[2..] : [block]);
            long calls = 0, characters = 0;
            var length = document.ToMarkdown().Length;
            var chunks = document.Chunks(new() { MaxTokens = most, Overlap = overlap, CountTokens = t => { calls++; characters += t.Length; return ChunkOptions.EstimateTokens(t); } });
            TestContext.Current.TestOutputHelper?.WriteLine($"{block.GetType().Name}, {most}: {document.Blocks.Count} blocks, {length} characters, {chunks.Count} chunks, {calls} calls, {(double)characters / length:0.00} times the text");
            Assert.True(calls <= document.Blocks.Count + 24 * chunks.Count + 10, $"{calls} calls, {chunks.Count} chunks");
            Assert.True(characters <= 5L * length, $"{characters} characters, {length} in the text");
        }
    }

    [Fact]
    public void Documents_made_to_be_slow_are_not()
    {
        const int n = 100_000;
        (string, Block[])[] documents =
        [
            ("headings", [.. Enumerable.Range(0, n).Select(i => new Heading("h", i % 6 + 1))]),
            ("empty", [.. Enumerable.Range(0, n).Select(i => new Paragraph(""))]),
            ("one word", [new Paragraph(new string('x', 1_000_000))]),
            ("dots", [new Paragraph(new string('.', 1_000_000))]),
            ("dots and spaces", [new Paragraph(string.Concat(Enumerable.Repeat("a. ", 300_000)))]),
            ("lines", [new Code(new string('\n', 1_000_000))]),
            ("spans", [new Paragraph(new string('x', 500_000)) { Spans = [.. Enumerable.Range(0, 100_000).Select(i => new TextSpan(i * 5, 3, TextStyle.Bold))] }]),
            ("link", [new Paragraph(new string('x', 100_000)) { Spans = [new(0, 100_000, 0) { Link = "https://example.com/" + new string('x', 1_000_000) }] }]),
            ("accents", [new Paragraph("a" + new string('\u0301', 1_000_000))]),
            ("wide", [new Table(2, 16_384, [.. Enumerable.Range(0, 32_768).Select(i => new TableCell(i / 16_384, i % 16_384, "x"))]) { HeaderRows = 1 }]),
            ("sparse", [new Table(2_000, 16_384, [.. Enumerable.Range(0, 4_000).Select(i => new TableCell(i / 2, i % 2 * 16_383, "x"))])]),
            ("merged", [new Table(100_000, 2, [.. Enumerable.Range(0, 100_000).Select(i => new TableCell(i, 0, "x") { ColumnSpan = 2, RowSpan = i % 3 + 1 })])]),
            ("long name", [new Table(10_000, 1, [.. Enumerable.Range(0, 10_000).Select(i => new TableCell(i, 0, "x"))]) { Name = new string('n', 1_000_000) }]),
            ("long heading", [new Heading(new string('n', 1_000_000), 1), .. Enumerable.Range(0, 10_000).Select(i => new Paragraph("x"))]),
            ("header only", [new Table(50_000, 1, [.. Enumerable.Range(0, 50_000).Select(i => new TableCell(i, 0, "x"))]) { HeaderRows = 50_000 }]),
        ];
        Parallel.ForEach(documents, d =>
        {
            foreach (var most in (int[])[16, 512, 1_000_000])
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var chunks = Doc(d.Item2).Chunks(new() { MaxTokens = most, MinTokens = 0, Overlap = most / 10 });
                Assert.True(clock.Elapsed < Patience.Seconds(60), $"{d.Item1}, {most}: {clock.Elapsed}");
                Assert.True(d.Item1 is "empty" or "lines" || chunks.Count > 0, d.Item1);
            }
        });
    }

    [Fact]
    public void A_million_dots_before_a_word_are_gone_through_once()
    {
        Assert.NotEmpty(Doc(new Paragraph(new string('.', 1_000_000) + "a")).Chunks());
        Assert.NotEmpty(Doc(new Paragraph(new string('.', 500_000) + new string(' ', 500_000) + "a")).Chunks());
    }

    [Fact]
    public void A_giant_header_is_not_counted_again_for_every_row()
    {
        var counted = 0L;
        var table = new Table(2_001, 1, [new(0, 0, Numbered(0, 200_000)), .. Enumerable.Range(1, 2_000).Select(i => new TableCell(i, 0, Numbered(i, 30)))]);
        var chunks = Doc(table).Chunks(Small with { CountTokens = text => { counted += text.Length; return Words(text); } });
        Assert.InRange(counted, 1, 200_000_000);
        Assert.Contains("word2029", chunks[^1].Text);
        Assert.All(chunks, c => Assert.True(c.Tokens <= 20));
    }

    [Fact]
    public void Cells_far_apart_keep_their_addresses_in_every_chunk()
    {
        var chunks = Doc(new Table(3_000, 3_000, [.. Enumerable.Range(0, 3_000).Select(i => new TableCell(i, i, $"text{i}") { Address = i % 2 == 0 ? $"X{i}" : null })])).Chunks(Small);
        Assert.Contains(chunks, c => c.Text.Contains("- X1000: text1000\n- 1002, 1002: text1001"));
        Assert.All(chunks, c => Assert.DoesNotContain("|", c.Text));
    }

    [Fact]
    public void Rows_with_cells_at_both_ends_of_a_sheet_are_cut_quickly()
    {
        var chunks = Doc(new Table(5_000, 16_384, [.. Enumerable.Range(0, 5_000).SelectMany(i => (TableCell[])[new(i, 0, Numbered(i, 25)), new(i, 16_383, Numbered(i, 25, "last"))])])).Chunks(Small);
        Assert.Contains("last5023", chunks[^1].Text);
    }

    [Fact]
    public void Pages_of_a_chunk_go_from_the_first_to_the_last()
    {
        var chunk = Assert.Single(Doc(new Paragraph("two") { Page = 2 }, new Paragraph("one") { Page = 1 }).Chunks(Small));
        Assert.Equal((1, 2), (chunk.Page, chunk.LastPage));
        chunk = Assert.Single(Doc(new Table(2, 1, [new(0, 0, "a"), new(1, 0, "b")]) { Page = 1, LastPage = 3 }).Chunks(Small));
        Assert.Equal((1, 3), (chunk.Page, chunk.LastPage));
    }

    [Fact]
    public void Empty_lines_of_code_are_not_lost()
    {
        var code = Numbered(0, 12) + "\n\n" + Numbered(20, 4) + "\n" + Numbered(30, 25);
        var chunks = Doc(new Code(code)).Chunks(Small with { MaxTokens = 30 });
        Assert.True(chunks.Count > 1);
        Assert.StartsWith("```\n" + Numbered(0, 12) + "\n\n" + Numbered(20, 4), chunks[0].Text);
    }
}
