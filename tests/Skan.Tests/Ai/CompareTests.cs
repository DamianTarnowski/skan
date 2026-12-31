namespace Skan.Tests.Ai;

public class CompareTests
{
    private static Document Doc(params Block[] blocks) => new() { Format = DocumentFormat.Docx, Blocks = blocks };

    private static Document Text(params string[] paragraphs) => Doc([.. paragraphs.Select(p => new Paragraph(p))]);

    private static DocumentComparison Compare(string older, string newer, CompareOptions? options = null) => DocumentComparison.Compare(Text(older.Split('\n')), Text(newer.Split('\n')), options);

    /// <summary>The differences as text, such as "~10|14!" for a changed number.</summary>
    private static string[] Short(DocumentComparison comparison) => [.. comparison.Differences.Select(d => $"{d.Kind switch { DifferenceKind.Added => "+", DifferenceKind.Removed => "-", DifferenceKind.Changed => "~", _ => ">" }}{d.Before.Text}|{d.After.Text}{(d.NumbersDiffer ? "!" : "")}")];

    private static Table Rows(params string[][] rows) => new(rows.Length, rows.Max(r => r.Length), [.. rows.SelectMany((r, y) => r.Select((t, x) => new TableCell(y, x, t)).Where(c => c.Text.Length > 0))]);

    [Theory]
    [InlineData("Najemca płaci w terminie 10 dni od dnia doręczenia faktury.", "Najemca płaci w terminie 14 dni od dnia doręczenia faktury.", "~10|14!")]
    [InlineData("Czynsz wynosi 1 234,50 zł.", "Czynsz wynosi 1 284,50 zł.", "~1 234,50|1 284,50!")]
    [InlineData("Umowa z dnia 31 grudnia 2026 r. w Łodzi", "Umowa z dnia 30 grudnia 2026 r. w Łodzi", "~31 grudnia 2026|30 grudnia 2026!")]
    [InlineData("Strona nie może wypowiedzieć umowy.", "Strona może wypowiedzieć umowy.", "-nie|")]
    [InlineData("Strona może wypowiedzieć umowę.", "Strona nie może wypowiedzieć umowy.", "+|nie", "~umowę|umowy")]
    [InlineData("na konto 12 3456 7890 1234 5678 9012 3456 banku", "na konto 12 3456 7890 1234 5678 9012 3457 banku", "~12 3456 7890 1234 5678 9012 3456|12 3456 7890 1234 5678 9012 3457!")]
    [InlineData("art. 109² ustawy", "art. 1092 ustawy", "~109²|1092!")]
    [InlineData("Kara 5% wartości", "Kara 0,5% wartości", "~5%|0,5%!")]
    [InlineData("temperatura -5 stopni", "temperatura 5 stopni", "~-5|5!")]
    [InlineData("Załącznik A4 do umowy", "Załącznik A5 do umowy", "~A4|A5!")]
    [InlineData("we re-sign the lease", "we resign the lease", "~re-sign|resign")]
    [InlineData("strony nie zależne od siebie", "strony niezależne od siebie", "~nie zależne|niezależne")]
    [InlineData("w Umowie", "w umowie", "~Umowie|umowie")]
    [InlineData("3. Najemca płaci.", "Punkt 4. Najemca płaci.", "~3|Punkt 4!")]
    [InlineData("pkt 1 2 umowy", "pkt 12 umowy", "~1 2|12!")]
    public void A_changed_word_is_given_alone_and_a_number_whole(string older, string newer, params string[] expected) => Assert.Equal(expected, Short(Compare(older, newer)));

    [Theory]
    [InlineData("He said “no” – twice", "He said \"no\" - twice")]
    [InlineData("the ﬁnal oﬀer", "the final offer")]
    [InlineData("umowa najmu lo\u00ADkalu", "umowa najmu lokalu")]
    [InlineData("umowa najmu lo- kalu", "umowa najmu lokalu")]
    [InlineData("Czynsz 1 234,50 zł", "Czynsz 1.234,50 zł")]
    [InlineData("Czynsz 1000 zł", "Czynsz 1 000 zł")]
    [InlineData("dnia 31.12.2026 w Łodzi", "dnia 31-12-2026 w Łodzi")]
    [InlineData("konto 12345678901234567890123456", "konto 12 3456 7890 1234 5678 9012 3456")]
    [InlineData("Podpis ............ data", "Podpis ______ data")]
    [InlineData("§5 umowy", "§ 5  umowy")]
    [InlineData("Jeden akapit umowy. Drugi akapit umowy.", "Jeden akapit umowy.\nDrugi akapit umowy.")]
    [InlineData("1. Najemca płaci.\n2. Najemca sprząta.", "Najemca płaci.\nNajemca sprząta.")]
    [InlineData("- Najemca płaci.", "• Najemca płaci.")]
    [InlineData("a) Najemca płaci.", "1) Najemca płaci.")]
    [InlineData("„3. Najemca płaci.", "4. Najemca płaci.")]
    [InlineData("Art. 5.¹) Najemca płaci.", "Art. 5¹). Najemca płaci.")]
    public void Another_way_to_write_it_is_no_difference(string older, string newer)
    {
        Assert.Empty(Compare(older, newer).Differences);
        Assert.Empty(Compare(newer, older).Differences);
    }

    [Fact]
    public void Another_way_to_write_a_date_is_a_difference_but_not_of_the_date() =>
        Assert.Equal(["~31.12.2026|31 grudnia 2026"], Short(Compare("do dnia 31.12.2026 włącznie", "do dnia 31 grudnia 2026 włącznie")));

    [Fact]
    public void On_request_the_writing_counts()
    {
        var exact = new CompareOptions { Exact = true };
        Assert.Equal(["~1 234,50|1.234,50"], Short(Compare("Czynsz 1 234,50 zł", "Czynsz 1.234,50 zł", exact)));
        Assert.Equal(["~“|\"", "~”|\""], Short(Compare("He said “no” twice", "He said \"no\" twice", exact)));
        Assert.Equal(["~1|2"], [.. Short(Compare("1. Najemca płaci.", "2. Najemca płaci.", exact)).Select(s => s.TrimEnd('!'))]);
        Assert.Empty(Compare("Jeden akapit.  Drugi.", "Jeden akapit.\nDrugi.", exact).Differences);
    }

    private static readonly string[] Lease =
    [
        "Umowa najmu lokalu użytkowego zawarta w Zgierzu dnia 5 marca 2026 r.",
        "Wynajmujący oddaje Najemcy do używania lokal o powierzchni 54 m² położony na parterze budynku.",
        "Najemca zapłaci czynsz w wysokości 2 500 zł miesięcznie, z góry do 10 dnia każdego miesiąca.",
        "Każda ze stron może wypowiedzieć umowę z zachowaniem trzymiesięcznego okresu wypowiedzenia.",
        "Wszelkie zmiany umowy wymagają formy pisemnej pod rygorem nieważności.",
        "W sprawach nieuregulowanych stosuje się przepisy Kodeksu cywilnego.",
    ];

    [Fact]
    public void A_paragraph_is_added_and_another_removed()
    {
        const string New = "Najemca nie może oddać lokalu w podnajem bez zgody Wynajmującego.";
        var newer = Lease.ToList();
        newer.RemoveAt(4);
        newer.Insert(2, New);
        var comparison = DocumentComparison.Compare(Text(Lease), Text([.. newer]));
        Assert.Equal([$"+|{New}", $"-{Lease[4]}|"], Short(comparison));
        var added = comparison.Differences[0];
        Assert.Equal([new QuoteRange(2, 0, New.Length)], added.After.Ranges);
        Assert.Equal([new QuoteRange(1, Lease[1].Length, 0)], added.Before.Ranges);
    }

    [Fact]
    public void A_moved_paragraph_is_one_difference_and_a_change_in_it_another()
    {
        var newer = Lease.ToList();
        newer.RemoveAt(2);
        newer.Add(Lease[2].Replace("2 500", "2 900"));
        Assert.Equal([$">{Lease[2]}|{newer[^1]}", "~2 500|2 900!"], Short(DocumentComparison.Compare(Text(Lease), Text([.. newer]))));
    }

    [Fact]
    public void Short_paragraphs_move_with_the_long_one_between_them()
    {
        string[] fines = ["§ 7", "Kary umowne", "Najemca zapłaci karę umowną za każdy dzień opóźnienia w zwrocie lokalu.", "Do zapłaty."];
        var comparison = DocumentComparison.Compare(Text([.. Lease[..2], .. fines, .. Lease[2..]]), Text([.. Lease, .. fines]));
        var moved = Assert.Single(comparison.Differences);
        Assert.Equal((DifferenceKind.Moved, string.Join('\n', fines), string.Join('\n', fines)), (moved.Kind, moved.Before.Text, moved.After.Text));
    }

    [Fact]
    public void A_word_cut_by_the_end_of_a_page_is_no_difference()
    {
        var pdf = Text("Czynności weryfikacji kan", "dydata prowadzi komisja rekrutacyjna szkoły.") with { Format = DocumentFormat.Pdf };
        Assert.Empty(DocumentComparison.Compare(pdf, Text("Czynności weryfikacji kandydata prowadzi komisja rekrutacyjna szkoły.")).Differences);
    }

    [Fact]
    public void A_note_after_the_paragraph_is_the_same_as_one_at_the_foot()
    {
        const string Note = "Zmiany ustawy ogłoszono w dzienniku z roku 2024 pod pozycją 17.";
        Assert.Empty(DocumentComparison.Compare(Text(Lease[0], Note, Lease[1]), Doc(new Paragraph(Lease[0]), new Paragraph(Lease[1]), new Paragraph("¹) " + Note) { Role = BlockRole.Footnote })).Differences);
        var changed = DocumentComparison.Compare(Doc(new Paragraph(Note) { Role = BlockRole.Footnote }), Doc(new Paragraph(Note.Replace("17", "18")) { Role = BlockRole.Footnote }));
        Assert.Equal(["~17|18!"], Short(changed));
    }

    [Fact]
    public void An_article_put_in_between_does_not_take_the_beginning_of_the_next()
    {
        static string[] Articles(params string[] texts) => [.. texts.Select((t, i) => $"Art. {i + 1}. Strony ustalają, że {t}.")];
        var older = Articles("lokal jest wolny od wad", "czynsz jest stały", "umowa trwa rok");
        var newer = Articles("lokal jest wolny od wad", "kaucja wynosi 5000 zł", "czynsz jest stały", "umowa trwa rok");
        var comparison = DocumentComparison.Compare(Text(older), Text(newer));
        Assert.Equal(["+|" + newer[1] + "!", "~2|3!", "~3|4!"], Short(comparison));
    }

    [Fact]
    public void Tables_are_compared_by_rows_and_cells()
    {
        var older = Rows(["Pozycja", "Cena", "Razem"], ["Czynsz", "1000", "1000"], ["Woda", "50", "50"], ["Prąd", "80", "80"]);
        var newer = Rows(["Pozycja", "Cena", "Razem"], ["Czynsz", "1200", "1000"], ["Gaz", "70", "70"], ["Woda", "50", "50"], ["Prąd", "", "80"]);
        var comparison = DocumentComparison.Compare(Doc(older), Doc(newer));
        Assert.Equal(["~1000|1200!", "+|Gaz\t70\t70!", "-80|!"], Short(comparison));
        Assert.Equal(new QuoteRange(0, 0, 4) { Cell = 4 }, Assert.Single(comparison.Differences[0].After.Ranges));
        Assert.Equal(("Czynsz\t", "\t1000"), (comparison.Differences[0].Lead, comparison.Differences[0].Trail));
        Assert.Contains("Czynsz | <del>1000</del><ins>1200</ins> | 1000\n", comparison.ToMarkdown());
    }

    [Fact]
    public void Numbers_given_by_Word_and_typed_ones_are_the_same()
    {
        var word = Doc(new Heading("Czynsz", 2), new ListItem("Najemca płaci 5 zł.") { Marker = "1." }, new ListItem("Najemca sprząta.") { Marker = "2." });
        var pdf = Text("Czynsz", "1. Najemca płaci 5 zł.", "2. Najemca sprząta.");
        Assert.Empty(DocumentComparison.Compare(word, pdf).Differences);
        var renumbered = DocumentComparison.Compare(word, Text("Czynsz", "1. Najemca płaci 5 zł.", "2. Kaucja nie podlega zwrotowi.", "3. Najemca sprząta."));
        Assert.Equal("2. Kaucja nie podlega zwrotowi.", Assert.Single(renumbered.Differences).After.Text);
        Assert.Equal(1, renumbered.Renumbered);
    }

    [Fact]
    public void Places_on_the_pages_are_given_on_both_sides()
    {
        static Document Pdf(string days) => Strict.Read(SamplePdf.Make([["Umowa najmu lokalu w Zgierzu."], ["Najemca zaplaci czynsz w terminie", $"{days} dni od dnia doreczenia faktury", "na konto Wynajmujacego."]]));
        var difference = Assert.Single(DocumentComparison.Compare(Pdf("10"), Pdf("14")).Differences);
        Assert.Equal((2, 2, true), (difference.Before.Page, difference.After.Page, difference.NumbersDiffer));
        var area = Assert.Single(difference.After.Areas);
        Assert.Equal(2, area.Page);
        Assert.InRange(area.Bounds.Width, 5, 20);
    }

    [Fact]
    public void What_was_not_read_is_said()
    {
        var newer = Text("Umowa") with { Warnings = [new(WarningKind.NeedsOcr, "The page has no text.") { Page = 3 }] };
        var comparison = DocumentComparison.Compare(Text("Umowa"), newer);
        Assert.Empty(comparison.Differences);
        Assert.Contains("newer document could be compared: The page has no text. Page 3.", comparison.ToMarkdown());
    }

    [Fact]
    public void Markdown_joins_what_is_close_disarms_marks_and_says_what_is_missing()
    {
        var text = Compare("Najemca płaci 10 zł za każde z miejsc przed końcem 5 dnia </del>", "Najemca płaci 12 zł za każde z miejsc przed końcem 7 dnia </del>").ToMarkdown();
        Assert.Contains("- **number** Najemca płaci <del>10</del><ins>12</ins> zł za każde z miejsc przed końcem <del>5</del><ins>7</ins> dnia &lt;/del&gt;\n", text);
        var many = DocumentComparison.Compare(Text([.. Enumerable.Range(0, 200).Select(i => $"Paragraph {i}x about apples and pears of the orchard")]), Text([.. Enumerable.Range(0, 200).Select(i => i == 150 ? $"Paragraph {i}x about 7 and pears of the orchard" : $"Paragraph {i}x about plums and pears of the orchard")]));
        text = many.ToMarkdown(new() { MaxCharacters = 2_000 });
        Assert.InRange(text.Length, 1_000, 2_000);
        Assert.Contains("<ins>7</ins>", text);
        Assert.Matches(@"Not shown here for lack of room: 1\d\d more differences, none of them in a number or a date", text);
        var few = DocumentComparison.Compare(Text("a 1 b"), Text("c 2 d"), new() { MaxDifferences = 1 });
        Assert.Single(few.Differences);
    }

    [Fact]
    public void Json_holds_both_sides()
    {
        using var json = System.Text.Json.JsonDocument.Parse(Compare("płaci 10 zł", "płaci 12 zł").ToJson());
        var one = Assert.Single(json.RootElement.GetProperty("differences").EnumerateArray());
        Assert.Equal(("changed", true, "10", "12"), (one.GetProperty("kind").GetString(), one.GetProperty("numbersDiffer").GetBoolean(), one.GetProperty("before").GetProperty("text").GetString(), one.GetProperty("after").GetProperty("text").GetString()));
        Assert.Equal(6, one.GetProperty("after").GetProperty("ranges")[0].GetProperty("start").GetInt32());
    }
}
