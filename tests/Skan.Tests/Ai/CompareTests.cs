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
    [InlineData("„3. Najemca płaci.", "„4. Najemca płaci.", "~3|4!")]
    [InlineData("pkt 1 2 umowy", "pkt 12 umowy", "~1 2|12!")]
    public void A_changed_word_is_given_alone_and_a_number_whole(string older, string newer, params string[] expected) => Assert.Equal(expected, Short(Compare(older, newer)));

    [Theory]
    [InlineData("Najemca płaci w terminie trzydziestu dni.", "Najemca płaci w terminie czternastu dni.")]
    [InlineData("kwota dwadzieścia złotych", "kwota dwadzieścia pięć złotych")]
    [InlineData("kwota dwadzieścia pięć złotych", "kwota dwadzieścia złotych")]
    [InlineData("within thirty days of notice", "within ninety days of notice")]
    [InlineData("for one month after", "for two months after")]
    [InlineData("for two months after", "for one month after")]
    [InlineData("within 30 days of notice", "within sixty days of notice")]
    [InlineData("innerhalb von dreißig Tagen", "innerhalb von vierzig Tagen")]
    [InlineData("the parties shall pay", "the three parties shall pay")]
    [InlineData("większością dwóch trzecich głosów", "większością trzech czwartych głosów")]
    [InlineData("większością trzech czwartych głosów", "większością dwóch czwartych głosów")]
    [InlineData("a majority of two thirds of votes", "a majority of three quarters of votes")]
    [InlineData("zysk 20 zł po dziesięciu dniach", "zysk 20 zł po siedmiu dniach")]
    [InlineData("The Buyer shall cure any breach promptly.", "The Buyer shall cure any breach within ten days.")]
    [InlineData("Liability is capped at market value.", "Liability is capped at zero.")]
    [InlineData("kara w wysokości jednej trzeciej wynagrodzenia", "kara w wysokości jednej czwartej wynagrodzenia")]
    [InlineData("mit einer Mehrheit von einem Drittel der Stimmen", "mit einer Mehrheit von einem Viertel der Stimmen")]
    [InlineData("a majority of two and one third percent", "a majority of three and one third percent")]
    [InlineData("w wysokości dwudziestu pięciu setnych procenta", "w wysokości trzydziestu pięciu setnych procenta")]
    [InlineData("The penalty is one third of five hundred dollars.", "The penalty is one third of two thousand dollars.")]
    [InlineData("pursuant to point three of Annex I", "pursuant to point five of Annex I")]
    public void A_number_in_words_counts_as_a_number(string older, string newer) => Assert.Contains(Compare(older, newer).Differences, d => d.NumbersDiffer);

    [Theory]
    [InlineData("within 30 days of notice", "within thirty days of notice")]
    [InlineData("w terminie trzydziestu dni", "w terminie 30 dni")]
    [InlineData("thirty days of notice", "thirty working days of notice")]
    [InlineData("the party shall pay", "one of the party shall pay")]
    [InlineData("the party shall pay", "the one party shall pay")]
    [InlineData("ten dokument", "dokument")]
    [InlineData("pays thirty dollars soon", "paid thirty dollars soon")]
    [InlineData("the lease is void after that", "the lease is null and void after that")]
    public void The_same_number_in_words_or_none_does_not(string older, string newer)
    {
        Assert.NotEmpty(Compare(older, newer).Differences);
        Assert.DoesNotContain(Compare(older, newer).Differences, d => d.NumbersDiffer);
    }

    [Theory]
    [InlineData("Strona może wypowiedzieć umowę.", "Strona nie może wypowiedzieć umowę.", true)]
    [InlineData("The tenant may sublet the flat.", "The tenant may not sublet the flat.", true)]
    [InlineData("The tenant doesn't pay for water.", "The tenant does pay for water.", true)]
    [InlineData("za zgodą Wynajmującego", "bez zgody Wynajmującego", true)]
    [InlineData("umowa jest ważna od dziś", "umowa jest nieważna od dziś", true)]
    [InlineData("an unlawful act of a person", "a lawful act of a person", true)]
    [InlineData("Der Mieter darf untervermieten.", "Der Mieter darf nicht untervermieten.", true)]
    [InlineData("strony nie zależne od siebie", "strony niezależne od siebie", false)]
    [InlineData("stated in Annex 5 to it", "stated in Annex No. 5 to it", false)]
    [InlineData("Najemca płaci czynsz", "Najemca uiszcza czynsz", false)]
    [InlineData("nie płaci czynszu", "nie uiszcza czynszu", false)]
    [InlineData("There shall be a 30-day grace period.", "There shall be no 30-day grace period.", true)]
    [InlineData("Renewal applies: Yes.", "Renewal applies: No.", true)]
    [InlineData("under the Order of 1999", "under the Order No 5 of 1999", false)]
    [InlineData("Czynność prawna jest ważna.", "Czynność prawna jest bezwzględnie nieważna.", true)]
    [InlineData("Vertragsstrafe bei Erfüllung der Pflicht", "Vertragsstrafe bei Nichterfüllung der Pflicht", true)]
    [InlineData("The provision is not valid here.", "The provision is invalid here.", false)]
    [InlineData("Die Klausel ist nicht wirksam.", "Die Klausel ist unwirksam.", false)]
    [InlineData("Der Sitz liegt im Land.", "Der Sitz liegt im Inland.", false)]
    [InlineData("prior to closing the transaction", "prior to disclosing the transaction", false)]
    [InlineData("warunki, które strony uzgodniły", "warunki, niektóre strony uzgodniły", false)]
    public void A_word_that_turns_a_sentence_round_is_marked(string older, string newer, bool expected)
    {
        Assert.Equal(expected, Compare(older, newer).Differences.Any(d => d.NegationDiffers));
        Assert.Equal(expected, Compare(newer, older).Differences.Any(d => d.NegationDiffers));
        Assert.Equal(expected, Compare(older, newer).ToMarkdown().Contains("**not** ", StringComparison.Ordinal));
        Assert.Equal(expected, Compare(older, newer).ToJson().Contains("\"negationDiffers\":true", StringComparison.Ordinal));
    }

    [Fact]
    public void A_new_paragraph_is_not_marked_for_its_not()
    {
        var comparison = DocumentComparison.Compare(Text("Najemca płaci czynsz."), Text("Najemca płaci czynsz.", "Kaucja nie podlega zwrotowi w żadnym przypadku."));
        Assert.False(Assert.Single(comparison.Differences).NegationDiffers);
        // Nor when the numbers of the paragraphs around it move.
        var between = DocumentComparison.Compare(Text("1. Delivery is due on Monday.", "2. Payment is due on Friday."),
            Text("1. Delivery is due on Monday.", "2. No assignment without prior written consent.", "3. Payment is due on Friday."));
        Assert.DoesNotContain(between.Differences, d => d.NegationDiffers);
    }

    [Fact]
    public void A_number_at_the_end_of_the_cell_before_is_another() =>
        Assert.True(Assert.Single(DocumentComparison.Compare(Text("Notice period: thirty", "thirty days"), Text("Notice period: thirty", "days")).Differences).NumbersDiffer);

    // Each of these was once taken for the same, or could be.
    [Theory]
    [InlineData("Total: 1.234 EUR", "Total: 1,2340 EUR", "~1.234|1,2340!")]
    [InlineData("Total: 1.234 EUR", "Total: 1.2340 EUR", "~1.234|1.2340!")]
    [InlineData("The fee shall be ____ EUR.", "The fee shall be **** EUR.", "~____|****")]
    [InlineData("Item – 100 EUR", "Item 100 EUR", "-–|")]
    [InlineData("Valid from – May 5, 2026", "Valid from May 5, 2026", "-–|")]
    [InlineData("Term: 10.01.2026 – 31.12.2026", "Term: 10.01.2026 31.12.2026", "-–|")]
    [InlineData("≤ 30 days after notice", "≥ 30 days after notice", "~≤|≥")]
    [InlineData("€ 10,000.00 payable on signing", "₹ 10,000.00 payable on signing", "~€|₹")]
    [InlineData("− 50 EUR", "50 EUR", "~− 50|50!")]
    [InlineData("☐ The tenant agrees", "☒ The tenant agrees", "~☐|☒")]
    [InlineData("○ The tenant agrees", "● The tenant agrees", "~○|●")]
    [InlineData("Account 1234 56789¹", "Account 1234 567891", "~1234 56789¹|1234 567891!")]
    [InlineData("Annex A1 200", "Annex A1200", "~A1 200|A1200!")]
    [InlineData("Interest of 5 % a year", "Interest of 5 ‰ a year", "~5 %|5 ‰!")]
    [InlineData("a liability of 500 €", "a liability of 500 $", "~€|$")]
    public void A_change_that_looks_like_noise_is_told(string older, string newer, params string[] expected)
    {
        Assert.Equal(expected, Short(Compare(older, newer)));
        Assert.NotEmpty(Compare(newer, older).Differences);
        Assert.NotEmpty(Compare(older, newer, new() { Exact = true }).Differences);
    }

    [Fact]
    public void A_dash_beside_an_amount_is_not_its_minus()
    {
        Assert.True(Assert.Single(Compare("Settlement – 100 EUR", "Settlement -100 EUR").Differences).NumbersDiffer);
        Assert.NotEmpty(Compare("Settlement -100 EUR", "Settlement – 100 EUR").Differences);
    }

    [Fact]
    public void Two_cells_are_not_one_number()
    {
        static DocumentComparison Compared(string[] older, string[] newer) => DocumentComparison.Compare(Doc(Rows(older)), Doc(Rows(newer)));
        Assert.Contains(Compared(["10", "1.5"], ["101.5"]).Differences, d => d.NumbersDiffer);
        Assert.Contains(Compared(["1", "200", "500"], ["1200", "500"]).Differences, d => d.NumbersDiffer);
        Assert.Contains(Compared(["1.5", "205"], ["1.5205"]).Differences, d => d.NumbersDiffer);
    }

    [Theory]
    [InlineData("The landlord may re-lease the premises.", "The landlord may release the premises.", "~re-lease|release")]
    [InlineData("The director shall re-sign the contract.", "The director shall resign the contract.", "~re-sign|resign")]
    [InlineData("This clause is a part of the agreement.", "This clause is apart of the agreement.", "~a part|apart")]
    [InlineData("The buyer is not able to pay.", "The buyer is notable to pay.", "~not able|notable")]
    public void A_hyphen_or_a_space_inside_a_line_of_a_PDF_counts(string older, string newer, string expected)
    {
        Assert.Equal([expected], Short(DocumentComparison.Compare(Text(older), Strict.Read(SamplePdf.Make([[newer]])))));
        Assert.Equal([expected], Short(DocumentComparison.Compare(Text(older), Text(newer) with { Format = DocumentFormat.Pdf })));
    }

    [Fact]
    public void A_hyphen_where_a_line_ends_does_not_count()
    {
        Document pdf = Strict.Read(SamplePdf.Make([["The landlord of the house may at any time re-", "lease the premises to another tenant."]]), new() { Words = true });
        Assert.Empty(DocumentComparison.Compare(Text("The landlord of the house may at any time re-lease the premises to another tenant."), pdf).Differences);
        Assert.Empty(DocumentComparison.Compare(Text("The landlord of the house may at any time release the premises to another tenant."), pdf).Differences);
    }

    [Theory]
    [InlineData("5 %", "5 ‰")]
    [InlineData("500 €", "500 $")]
    [InlineData("5 %", "5")]
    public void A_note_with_another_sign_at_its_end_is_not_the_same_note(string older, string newer)
    {
        const string Start = "Late payment interest under this clause is ";
        var comparison = DocumentComparison.Compare(Text(Lease[0], "1) " + Start + older, Lease[1]), Doc(new Paragraph(Lease[0]), new Paragraph(Lease[1]), new Paragraph("1) " + Start + newer) { Role = BlockRole.Footnote }));
        Assert.Equal([DifferenceKind.Removed, DifferenceKind.Added], comparison.Differences.Select(d => d.Kind));
    }

    [Fact]
    public void A_note_is_known_before_moves_are_looked_for()
    {
        const string Note = "All amounts are exclusive of value added tax.";
        var added = Note.Replace("exclusive", "inclusive");
        var comparison = DocumentComparison.Compare(Text(Lease[0], "1) " + Note, Lease[1], Lease[2]), Doc(new Paragraph(Lease[0]), new Paragraph(Lease[1]), new Paragraph(Lease[2]), new Paragraph(added), new Paragraph("1) " + Note) { Role = BlockRole.Footnote }));
        Assert.Equal(["+|" + added], Short(comparison));
    }

    [Fact]
    public void Only_the_number_of_the_page_is_left_out_of_what_is_printed_on_every_page()
    {
        static Document Pages(params string[] headers) => Doc([.. headers.SelectMany((h, i) => (Block[])[new Paragraph(h) { Role = BlockRole.PageHeader, Page = i + 1 }, new Paragraph(Lease[i]) { Page = i + 1 }])]);
        static string[] Compared(Document older, Document newer) => Short(DocumentComparison.Compare(older, newer, new() { PageHeadersAndFooters = true }));
        Assert.NotEmpty(Compared(Pages("Annex 1 — Fee Schedule", "Annex 2 — Fee Schedule"), Pages("Annex 1 — Fee Schedule", "Annex 3 — Fee Schedule")));
        Assert.Contains(Compared(Pages("Contract 2025 — Page 1", "Contract 2025 — Page 2"), Pages("Contract 2025 — Page 1", "Contract 2026 — Page 2")), d => d.Contains("2026") && d.EndsWith('!'));
        Assert.Empty(Compared(Pages("Contract — Page 1", "Contract — Page 2"), Pages("", "Contract — Page 2")));
        // Pages counted from 7 on, and one more of them.
        Assert.Empty(Compared(Pages("Contract 2026, 7", "Contract 2026, 8", "Contract 2026, 9"), Pages("Contract 2026, 1", "Contract 2026, 2", "Contract 2026, 3")));
    }

    [Fact]
    public void What_is_left_out_or_moved_does_not_look_unchanged()
    {
        var comparison = Compare("Pay 100 EUR and shall be paid within 30 days.", "Pay 200 EUR and shall not be paid within 60 days.", new() { MaxDifferences = 2 });
        Assert.Equal((2, 1, 0), (comparison.Differences.Count, comparison.Omitted, comparison.OmittedInNumbers));
        Assert.DoesNotContain("shall not be paid within <del>", comparison.ToMarkdown().Split('\n').Single(l => l.Contains("<del>100")));
        Assert.StartsWith("3 differences: 1 added, 2 changed. In 2 a number", comparison.ToMarkdown());

        var moved = Compare("Pay 100 EUR. The buyer waives all refund claims. Deliver within 10 days.\n" + string.Join('\n', Lease), "Pay 200 EUR. Deliver within days.\n" + string.Join('\n', Lease) + "\nThe buyer waives all refund claims.");
        Assert.DoesNotContain(moved.ToMarkdown().Split('\n'), l => l.Contains("<ins>200") && l.Contains("waives") && l.Contains("<del>10</del>"));
    }

    [Fact]
    public void One_long_difference_does_not_hide_the_short_ones()
    {
        var (first, second) = (string.Join(' ', Enumerable.Range(0, 400).Select(i => "alfa" + (char)('a' + i % 26))), string.Join(' ', Enumerable.Range(0, 400).Select(i => "beta" + (char)('a' + i % 26))));
        var comparison = Compare(first + " 7\n" + Lease[0] + "\nTotal price: 100 EUR.", second + " 8\n" + Lease[0] + "\nTotal price: 1,000,000 EUR.");
        Assert.Contains("<del>100</del><ins>1,000,000</ins>", comparison.ToMarkdown(new() { MaxCharacters = 1_300 }));

        // One paragraph with very many differences becomes several lines.
        string Many(string word) => string.Join(' ', Enumerable.Range(0, 3000).Select(i => i % 6 == 0 ? word + i : "same"));
        var markdown = Compare(Many("x") + "\nTotal price: 100 EUR.", Many("y") + "\nTotal price: 1,000,000 EUR.").ToMarkdown(new() { MaxCharacters = 5_000 });
        Assert.InRange(markdown.Split("<ins>").Length, 20, 1000);
    }

    [Fact]
    public void The_sums_count_what_is_left_out()
    {
        var older = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"Position {(char)('a' + i % 26)}{(char)('a' + i / 26)} of the list costs {100 + i} EUR and is delivered."));
        var comparison = Compare(older, older.Replace("costs 1", "costs 2").Replace("delivered", "sent"), new() { MaxDifferences = 10 });
        Assert.Equal((10, 50, 20), (comparison.Differences.Count, comparison.Omitted, comparison.OmittedInNumbers));
        Assert.StartsWith("60 differences: 60 changed. In 30 a number", comparison.ToMarkdown());
        Assert.Contains("50 more differences, in 20 of which", comparison.ToMarkdown());
        Assert.Equal("60 differences, 30 of them in numbers", comparison.ToString());
        Assert.Contains("\"omittedInNumbers\":20", comparison.ToJson());
    }

    [Fact]
    public void A_space_between_thousands_is_no_other_number()
    {
        Assert.Equal(["~pay|remit"], [.. Short(Compare("pay 1 000 EUR", "remit 1000 EUR")).Select(d => d.Replace(" 1 000|", "|").Replace(" 1000", ""))]);
        Assert.DoesNotContain(Compare("pay 1 000 EUR", "pay 1000 EUR", new() { Exact = true }).Differences, d => d.NumbersDiffer);
    }

    [Fact]
    public void Only_paragraphs_with_no_other_difference_count_as_renumbered()
    {
        Assert.Equal(0, Compare("2. Buyer shall pay 100 EUR.", "3. Seller shall pay 100 EUR.").Renumbered);
        Assert.Equal(1, Compare("1. Scope of work\n2. Payment", "1. Scope of services\n3. Payment").Renumbered);
    }

    [Fact]
    public void A_point_that_went_far_away_is_no_point_past_a_note()
    {
        const string Clause = "The buyer waives all refund claims against the seller.";
        var comparison = DocumentComparison.Compare(Text(Lease[0] + " See Art. 5.¹) End", Lease[1], Clause), Text(Lease[0] + " See Art. 5¹) " + Clause + " . End", Lease[1]));
        Assert.Contains(comparison.Differences, d => d.Before.Text == "." || d.After.Text.Contains('.') && d.Kind != DifferenceKind.Moved);
    }

    [Fact]
    public void A_change_stays_in_its_cell_and_paragraph()
    {
        var table = DocumentComparison.Compare(Doc(Rows(["Consulting services January", "Widget 100", "100"])), Doc(Rows(["Consulting services January", "Widget", "100"])));
        Assert.Equal(1, Assert.Single(Assert.Single(table.Differences).Before.Ranges).Cell);
        var text = Compare("The buyer pays the seller\nthe seller", "The buyer pays\nthe seller");
        Assert.Equal(0, Assert.Single(Assert.Single(text.Differences).Before.Ranges).Block);
    }

    [Fact]
    public void An_accent_written_in_two_ways_is_one_date()
    {
        Assert.Empty(Compare("le 15 février 2026 à Lyon", "le 15 fe\u0301vrier 2026 à Lyon").Differences);
        Assert.Empty(Compare("dnia 15 października 2026 r.", "dnia 15 paz\u0301dziernika 2026 r.").Differences);
        var exact = new CompareOptions { Exact = true };
        Assert.Empty(Compare("do 31 grudnia 2026 r.", "do 31  grudnia\u00A02026 r.", exact).Differences);
        Assert.Empty(Compare("konto 1234 5678 9012", "konto 1234 5678\u00A09012", exact).Differences);
        Assert.Equal(["~–|—"], Short(Compare("Clause A – Clause B", "Clause A — Clause B", exact)));
    }

    [Fact]
    public void The_place_of_a_dash_is_that_of_the_dash()
    {
        Assert.Equal(["-–|"], Short(Compare("Cafe\u0301 – bar", "Cafe\u0301 bar")));
        Assert.Equal(["-–|"], Short(Compare("Cafe \U00020000 – bar", "Cafe \U00020000 bar")));
    }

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
