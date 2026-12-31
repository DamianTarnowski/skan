namespace Skan.Tests.Ai;

public class LocateTests(ITestOutputHelper log)
{
    private static Document Doc(params Block[] blocks) => new() { Format = DocumentFormat.Docx, Blocks = blocks };

    private static QuoteMatch? One(string text, string quote, LocateOptions? options = null) => Doc(new Paragraph(text)).Locate(quote, options).SingleOrDefault();

    [Theory]
    [InlineData("The tenant pays the rent.", "tenant pays")]
    [InlineData("The tenant pays the rent.", "  tenant\n   pays ")]
    [InlineData("Kwota 1 000 zł brutto", "1\u00A0000 zł")]
    [InlineData("Zażółć gęślą jaźń.", "gęślą jaźń.")]
    [InlineData("第一条 租赁期限为三年。", "租赁期限")]
    [InlineData("x 😀 y", "😀 y")]
    public void The_same_text_is_an_exact_match(string text, string quote) => Assert.Equal(QuoteMatchKind.Exact, One(text, quote)?.Kind);

    [Theory]
    [InlineData("He said “no” – twice", "said \"no\" - twice")]
    [InlineData("Napisał „nie” i wyszedł", "Napisał \"nie\" i wyszedł")]
    [InlineData("it’s here", "it's here")]
    [InlineData("the ﬁnal oﬀer", "the final offer")]
    [InlineData("the final offer", "the ﬁnal oﬀer")]
    [InlineData("umowa najmu lo- kalu", "umowa najmu lokalu")]
    [InlineData("umowa najmu lokalu", "umowa najmu lo-\nkalu")]
    [InlineData("umowa najmu lo\u00ADkalu", "umowa najmu lokalu")]
    [InlineData("flaga biało- czerwona", "flaga biało-czerwona")]
    [InlineData("flaga biało-czerwona", "flaga biało‑czerwona")]
    [InlineData("lata 2024–2026", "lata 2024-2026")]
    [InlineData("a word — and another", "a word—and another")]
    [InlineData("o\u0301smy dzień", "ósmy dzień")]
    [InlineData("§5 umowy", "§ 5 umowy")]
    [InlineData("the end .", "the end.")]
    [InlineData("and so on…", "and so on...")]
    [InlineData("zero\u200Bwidth", "zerowidth")]
    [InlineData("The total is 5 EUR", "The **total** is 5 EUR")]
    [InlineData("area of 20 m²", "area of 20 m2")]
    [InlineData("第一条 租赁期限", "第一条租赁期限")]
    public void Another_way_to_write_it_is_a_normalized_match(string text, string quote) => Assert.Equal(QuoteMatchKind.Normalized, One(text, quote)?.Kind);

    [Theory]
    [InlineData("The rent is 1000 EUR", "The rent is 1001 EUR")]
    [InlineData("The rent is 1000 EUR", "rent is 100")]
    [InlineData("art. 109 of the act", "art. 10")]
    [InlineData("pays 2,5 EUR", "5 EUR")]
    [InlineData("pays 5,50 EUR", "pays 5")]
    [InlineData("pays 1\u00A0000 EUR", "pays 1")]
    [InlineData("pays 1\u00A0000 EUR", "000 EUR")]
    [InlineData("1000 EUR", "1 000 EUR")]
    [InlineData("at -5 degrees", "5 degrees")]
    [InlineData("at -5 degrees", "at 5 degrees")]
    [InlineData("items 1, 2", "items 1,2")]
    [InlineData("we re-sign it", "we resign it")]
    [InlineData("we resign it", "we re-sign it")]
    [InlineData("to gether", "together")]
    [InlineData("a half: 1½ litre", "11/2 litre")]
    [InlineData("the tenant shall not pay", "the tenant shall pay")]
    [InlineData("The Tenant pays", "the tenant pays")]
    [InlineData("anything", "")]
    [InlineData("anything", " \n ")]
    [InlineData("anything", "—")]
    [InlineData("", "anything")]
    public void What_is_only_similar_is_not_there(string text, string quote) => Assert.Null(One(text, quote));

    [Fact]
    public void The_size_of_letters_is_forgiven_only_on_request_and_said_so()
    {
        Assert.Equal(QuoteMatchKind.IgnoringCase, One("The TENANT pays", "the tenant pays", new() { IgnoreCase = true })?.Kind);
        Assert.Equal(QuoteMatchKind.Exact, One("The TENANT pays", "The TENANT pays", new() { IgnoreCase = true })?.Kind);
        Assert.Equal(QuoteMatchKind.Exact, One("art. 109", "art. 10", new() { PartsOfWords = true })?.Kind);
    }

    [Fact]
    public void A_raised_digit_is_a_part_of_the_number_but_not_of_the_word()
    {
        var document = Doc(new Paragraph("see art. 1092 and the words1 here") { Spans = [new(12, 1, TextStyle.Superscript), new(26, 0, 0), new(27, 1, TextStyle.Superscript)] });
        Assert.Equal("see art. 109² and the words¹ here\n", document.ToText());
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(document.Locate("art. 109²")).Kind);
        Assert.Equal(QuoteMatchKind.Normalized, Assert.Single(document.Locate("art. 1092")).Kind);
        Assert.Empty(document.Locate("art. 109"));
        Assert.Single(document.Locate("and the words"));
    }

    [Fact]
    public void Ranges_point_at_the_text_of_the_blocks()
    {
        var table = new Table(2, 2, [new(0, 0, "Name"), new(0, 1, "Price"), new(1, 0, "Apple"), new(1, 1, "3 EUR")]) { Name = "Goods" };
        var document = Doc(new Heading("§ 1", 1), new Paragraph("The buyer – that is „Oak” – pays."), new ListItem("in cash") { Marker = "a)" }, new ListItem("by card") { Marker = "b)" }, table);
        var match = Assert.Single(document.Locate("buyer - that is \"Oak\" - pays"));
        Assert.Equal([new QuoteRange(1, 4, 28)], match.Ranges);
        Assert.Equal("buyer – that is „Oak” – pays", match.Text);
        Assert.Equal([new QuoteRange(4, 0, 5) { Cell = 2 }, new QuoteRange(4, 0, 5) { Cell = 3 }], Assert.Single(document.Locate("| Apple | 3 EUR |")).Ranges);
        Assert.Equal([new QuoteRange(2, 0, 7), new QuoteRange(3, 0, 7)], Assert.Single(document.Locate("a) in cash\nb) by card")).Ranges);
        Assert.Equal([new QuoteRange(2, 0, 7), new QuoteRange(3, 0, 7)], Assert.Single(document.Locate("- in cash\n- by card")).Ranges);
        Assert.Equal([new QuoteRange(0, 0, 3), new QuoteRange(1, 0, 9)], Assert.Single(document.Locate("## § 1\n\nThe buyer")).Ranges);
        Assert.Equal([new QuoteRange(4, 0, 0)], Assert.Single(document.Locate("Goods")).Ranges);
        Assert.Null(match.Page);
        Assert.Empty(match.Areas);
    }

    [Fact]
    public void Whatever_the_outputs_give_is_found()
    {
        var document = Doc(
            new Heading("Rent & *costs*", 2),
            new Paragraph("The rent is due <monthly>, see a page about it.") { Spans = [new(4, 4, TextStyle.Bold), new(31, 6, 0) { Link = "https://example.com/a_(b)" }] },
            new Table(2, 2, [new(0, 0, "a|b"), new(0, 1, "c"), new(1, 0, "two\nlines"), new(1, 1, "10%")]),
            new ListItem("one"), new ListItem("two") { Level = 1, Marker = "§ 2." }, new Paragraph("# not a heading"), new Paragraph("CO2") { Spans = [new(2, 1, TextStyle.Subscript)] });
        foreach (var part in document.ToMarkdown().Split("\n\n")) Assert.NotEmpty(document.Locate(part));
        foreach (var line in document.ToText().Split('\n', StringSplitOptions.RemoveEmptyEntries)) Assert.NotEmpty(document.Locate(line));
    }

    [Fact]
    public void The_best_places_come_first()
    {
        var document = Doc(new Paragraph("the \"thing\" and THE “THING”"), new Paragraph("the “thing”"), new Paragraph("the “thing”"));
        var found = document.Locate("the “thing”", new() { IgnoreCase = true });
        Assert.Equal([QuoteMatchKind.Exact, QuoteMatchKind.Exact, QuoteMatchKind.Normalized, QuoteMatchKind.IgnoringCase], found.Select(m => m.Kind));
        Assert.Equal([1, 2, 0, 0], found.Select(m => m.Ranges[0].Block));
        Assert.Equal(1, document.Locate("the “thing”", new() { MaxMatches = 1 }).Count(m => m.Kind == QuoteMatchKind.Exact));
    }

    /// <summary>Words of 5 points a letter and 10 high, lines 12 apart.</summary>
    private static List<Word> Lay(double left, double top, params string[] lines)
    {
        var words = new List<Word>();
        foreach (var line in lines)
        {
            var x = left;
            foreach (var word in line.Split(' '))
            {
                words.Add(new(word, new(x, top, x + 5 * word.Length, top + 10)));
                x += 5 * word.Length + 5;
            }
            top += 12;
        }
        return words;
    }

    private static Bounds Around(IEnumerable<Word> words) => words.Select(w => w.Bounds).Aggregate((a, b) => a.Union(b));

    [Fact]
    public void Lines_on_the_page_are_given()
    {
        var first = Lay(50, 50, "the same words", "stand here");
        var second = Lay(50, 100, "and the same words", "stand here and are di-", "vided, too");
        var document = new Document
        {
            Format = DocumentFormat.Pdf,
            Pages = [new(1) { Words = [.. first, .. second] }],
            Blocks = [new Paragraph("the same words stand here") { Page = 1, Bounds = Around(first) }, new Paragraph("and the same words stand here and are divided, too") { Page = 1, Bounds = Around(second) }],
        };
        var match = Assert.Single(document.Locate("words stand here and are divided"));
        Assert.Equal([new PageArea(1, new(115, 100, 140, 110)), new(1, new(50, 112, 160, 122)), new(1, new(50, 124, 80, 134))], match.Areas);
        Assert.Equal([50.0, 100.0], document.Locate("the same words").Select(m => m.Areas.Single().Bounds.Top));
        Assert.Equal(1, match.Page);
    }

    [Fact]
    public void Without_words_the_whole_block_is_given()
    {
        var bounds = new Bounds(1, 2, 3, 4);
        var document = new Document { Format = DocumentFormat.Pptx, Pages = [new(2)], Blocks = [new Paragraph("some words") { Page = 2, Bounds = bounds }] };
        Assert.Equal([new PageArea(2, bounds)], Assert.Single(document.Locate("words")).Areas);
    }

    [Fact]
    public void A_quotation_goes_on_over_the_page_past_the_footer()
    {
        var head = Lay(50, 700, "The tenant shall pay the");
        var foot = Lay(50, 760, "page 1");
        var tail = Lay(50, 50, "rent in advance.");
        Document With(params Block[] blocks) => new() { Format = DocumentFormat.Pdf, Blocks = blocks, Pages = [new(1) { Words = [.. head, .. foot] }, new(2) { Words = tail }] };
        PageArea[] expected = [new(1, new(105, 700, 170, 710)), new(2, new(50, 50, 70, 60))];
        // The reader may give it as two blocks with the footer between them, or as one that starts on the first page.
        var two = With(new Paragraph("The tenant shall pay the") { Page = 1, Bounds = Around(head) }, new Paragraph("page 1") { Page = 1, Role = BlockRole.PageFooter }, new Paragraph("rent in advance.") { Page = 2, Bounds = Around(tail) });
        var one = With(new Paragraph("The tenant shall pay the rent in advance.") { Page = 1, Bounds = Around(head) });
        foreach (var document in (Document[])[two, one])
        {
            var match = Assert.Single(document.Locate("shall pay the rent"));
            Assert.Equal(QuoteMatchKind.Exact, match.Kind);
            Assert.Equal(expected, match.Areas);
            Assert.Equal((1, 2), (match.Page, match.LastPage));
            Assert.Equal([new PageArea(2, new(75, 50, 130, 60))], Assert.Single(document.Locate("in advance")).Areas);
        }
        Assert.Single(two.Locate("page 1"));
    }

    [Fact]
    public void A_footnote_between_two_parts_does_not_hide_the_sentence()
    {
        var document = Doc(new Paragraph("The first part"), new Paragraph("a note") { Role = BlockRole.Footnote }, new Paragraph("and the second"));
        Assert.Single(document.Locate("first part and the second"));
        Assert.Single(document.Locate("first part a note and the second"));
        Assert.Single(document.Locate("a note"));
    }

    [Fact]
    public void Words_of_a_cell_are_found_although_the_page_goes_line_by_line()
    {
        var left = Lay(50, 50, "one two", "three"); var right = Lay(150, 50, "four five", "six");
        Word[] words = [left[0], left[1], right[0], right[1], left[2], right[2]];
        var table = new Table(1, 2, [new(0, 0, "one two three") { Bounds = Around(left) }, new(0, 1, "four five six") { Bounds = Around(right) }]) { Page = 1, Bounds = Around(words) };
        var document = new Document { Format = DocumentFormat.Pdf, Blocks = [table], Pages = [new(1) { Words = words }] };
        Assert.Equal([new PageArea(1, new(70, 50, 85, 60)), new(1, new(50, 62, 75, 72)), new(1, new(150, 50, 170, 60))], Assert.Single(document.Locate("two three four")).Areas);
    }

    [Fact]
    public void Folding_takes_every_character_there_is()
    {
        for (var c = 0; c <= char.MaxValue; c++)
        {
            var text = "ab" + (char)c + (char)c + "\u0301 cd";
            Assert.Single(Doc(new Paragraph(text)).Locate("cd"));
            _ = Doc(new Paragraph("x")).Locate(text);
        }
    }

    [Theory]
    [InlineData("a", "a", "b")]
    [InlineData("a-", "a-", "ab")]
    [InlineData("ab-", "ab-", "a b")]
    [InlineData("a ", "a ", "b")]
    [InlineData("1.", "1.", "2")]
    [InlineData("\u0301", "\u0301", "x")]
    [InlineData("-", "-", "x")]
    public void A_text_made_to_be_slow_is_not(string unit, string part, string end)
    {
        var text = string.Concat(Enumerable.Repeat(unit, 1_000_000 / unit.Length));
        var quote = string.Concat(Enumerable.Repeat(part, 100_000 / part.Length)) + end;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Empty(Doc(new Paragraph(text)).Locate(quote, new() { IgnoreCase = true }));
        Assert.True(clock.Elapsed < Patience.Seconds(60), clock.Elapsed.ToString());
    }

    private static DocumentPage Page(int number, params string[] lines) =>
        new(number) { Words = [.. lines.SelectMany((line, row) => line.Split(' ').Select((word, i) => new Word(word, new(50 + 40 * i, 100 + 20 * row, 85 + 40 * i, 110 + 20 * row))))] };

    [Fact]
    public void A_sentence_on_the_second_page_of_a_paragraph_is_shown_there()
    {
        var document = Doc(new Paragraph("This is the first sentence of all. This is the second sentence.") { Page = 1, Bounds = new(50, 100, 550, 110) }) with
        {
            Pages = [Page(1, "This is the first sentence", "footer"), Page(2, "header", "of all. This is the second sentence.")],
        };
        var match = Assert.Single(document.Locate("This is the second sentence."));
        Assert.Equal((2, 2), (match.Page, match.LastPage));
        Assert.Equal(120, Assert.Single(match.Areas).Bounds.Top);
        Assert.Equal([1, 2], Assert.Single(document.Locate("the first sentence of all")).Areas.Select(a => a.Page));
    }

    [Fact]
    public void The_number_of_a_footnote_is_not_looked_for_on_the_next_page()
    {
        var document = Doc(new Paragraph("The agreement shall terminate1") { Page = 1, Bounds = new(50, 100, 550, 110) }) with { Pages = [Page(1, "The agreement shall terminate"), Page(2, "1 of 5")] };
        Assert.Equal([1], Assert.Single(document.Locate("The agreement shall terminate1")).Areas.Select(a => a.Page));
    }

    [Fact]
    public void A_cell_on_another_page_is_not_shown_at_the_place_of_the_table()
    {
        var table = new Table(2, 1, [new(0, 0, "first"), new(1, 0, "second") { Page = 2 }]) { Page = 1, LastPage = 2, Bounds = new(50, 500, 550, 750) };
        var match = Assert.Single(Doc(table).Locate("second"));
        Assert.Equal(2, match.Page);
        Assert.Empty(match.Areas);
    }

    [Fact]
    public void The_right_letters_win_over_others_at_the_same_place()
    {
        var document = Doc(new Paragraph("See"), new Paragraph("note") { Role = BlockRole.Footnote }, new Paragraph("NOTE"));
        Assert.Contains(document.Locate("See NOTE", new() { IgnoreCase = true }), m => m.Kind != QuoteMatchKind.IgnoringCase);
    }

    [Theory]
    [InlineData("The fee is 100 EUR.", "fee is 10-")]
    [InlineData("Net income: (-50)", "50")]
    [InlineData("delta=-50", "50")]
    [InlineData("the range [-50, 50000]", "50")]
    public void A_part_of_a_number_or_one_without_its_minus_is_not_found(string text, string quote) => Assert.Null(One(text, quote));

    [Theory]
    [InlineData("say `hello` twice", "'hello'")]
    [InlineData("ax\u200B\u0301yb", "ax\u0301yb")]
    public void Signs_that_look_alike_or_like_nothing_are_folded(string text, string quote) => Assert.NotNull(One(text, quote));

    [Fact]
    public void One_match_of_ten_million_does_not_take_memory_for_all()
    {
        var document = Doc(new Paragraph(string.Concat(Enumerable.Repeat("a ", 5_000_000))));
        Assert.Single(document.Locate("a", new() { MaxMatches = 1 })); // the index is made here
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Single(document.Locate("a", new() { MaxMatches = 1 }));
        Assert.Single(document.Locate("**a**", new() { MaxMatches = 1, IgnoreCase = true }));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 300_000_000);
    }

    [Fact]
    public void Pages_of_empty_words_are_counted_each_time_they_are_gone_through()
    {
        var empty = Enumerable.Repeat(new Word("-", new(0, 0, 1, 1)), 50_000).ToArray();
        var document = Doc(new Paragraph(string.Concat(Enumerable.Repeat("abcd ", 20_000))) { Page = 1, Bounds = new(0, 0, 9, 9) }) with { Pages = [.. Enumerable.Range(1, 12).Select(i => new DocumentPage(i) { Words = empty })] };
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.NotEmpty(document.Locate("abcd", new() { MaxMatches = 100_000 }));
        log.WriteLine($"{(GC.GetAllocatedBytesForCurrentThread() - before) >> 20} MB");
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20L << 30); // not the time, which depends on the machine
    }

    [Fact]
    public void Json_of_long_signs_is_counted_before_it_is_copied()
    {
        var json = new string('\u20AC', 10_000_000);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<System.Text.Json.JsonException>(() => Document.FromJson(json, new() { MaxBytes = 10_000_000 }));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_000_000);
    }

    [Fact]
    public void A_table_that_says_it_is_endless_is_written_soon()
    {
        var document = Document.FromJson("""{"skan":1,"format":"xlsx","blocks":[{"type":"table","rows":2147483647,"columns":1000000,"cells":[{"row":0,"column":0,"text":"a"},{"row":2147483646,"column":999999,"text":"b"}]}]}""");
        Assert.InRange(document.ToMarkdown().Length + document.ToText().Length + document.ToJson().Length + document.Blocks.OfType<Table>().Sum(t => t.ToHtml().Length + t.ToCsv().Length) + document.Chunks().Sum(c => c.Text.Length), 10, 2_000_000);
    }
}
