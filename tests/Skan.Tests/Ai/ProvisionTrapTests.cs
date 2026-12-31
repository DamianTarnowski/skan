using System.Diagnostics;

namespace Skan.Tests.Ai;

/// <summary>Texts on which the tree of provisions was wrong once, or could be.</summary>
public class ProvisionTrapTests
{
    private static readonly Func<string, Document> Lines = ProvisionTests.Lines;
    private static readonly Func<Document, string[]> Addresses = ProvisionTests.Addresses;

    private static Provision One(Document document, string address) => Assert.Single(document.Provisions().Find(address));

    [Theory]
    [InlineData("„Art. 5. Ilekroć w ustawie jest mowa o:", "[1)] spółce, nie jest ona “podmiocie”", "Art. 6. Przepis nie jest długi.”")]
    [InlineData("„Art. 5. Ilekroć w ustawie jest mowa o:", "[1)] spółce, nie jest ona ”podmiocie”", "Art. 6. Przepis nie jest długi.”")]
    [InlineData("“Art. 5. Ilekroć w ustawie jest mowa o:", "[1)] spółce, nie jest ona „podmiocie”", "Art. 6. Przepis nie jest długi.”")]
    [InlineData(",,Art. 5. Ilekroć w ustawie jest mowa o:", "[1)] spółce, nie jest ona ,,podmiocie''", "Art. 6. Przepis nie jest długi.''")]
    [InlineData("„Art. 5. Ilekroć w ustawie jest mowa o:", "[1)] spółce, nie jest ona „podmiocie“", "Art. 6. Przepis nie jest długi.“")]
    public void Quotation_marks_of_all_kinds_are_paired(string first, string second, string third)
    {
        var document = Lines($"Art. 1. W ustawie o latarniach dodaje się art. 5 i 6 w brzmieniu:\n{first}\n{second}\n{third}\nArt. 2. Ustawa wchodzi w życie jutro.\nArt. 3. Koniec.");
        Assert.Equal(["art. 1", "> art. 5", "> art. 5 pkt 1", "> art. 6", "art. 2", "art. 3"], Addresses(document));
    }

    [Fact]
    public void A_repealed_range_is_not_hidden_by_a_quoted_article()
    {
        var document = Lines("""
            Art. 1. Latarnia nie gaśnie.
            Art. 2–4. (uchylone)
            Art. 5. W ustawie o wieżach wprowadza się zmiany:
            [1)] art. 3 otrzymuje brzmienie:
            „Art. 3. Wieża ma schody.”;
            [2)] uchyla się art. 7.
            Art. 6. Koniec.
            """);
        Assert.Equal(["art. 2–4", "art. 3"], document.Provisions().Find("art. 3").Select(p => p.Address));
    }

    [Fact]
    public void Own_provisions_come_before_those_of_an_annex()
    {
        // The same address in an annex is a second answer and not a wrong one: its own address says where it is.
        var document = Lines("""
            Section 1. The keeper lights the lamp.
            Section 2. The keeper is not to sleep.
            Schedule 1
            Section 1. The lamp is lit at six.
            Section 2. The lamp is put out at four.
            Section 3. There is no third lamp.
            """);
        Assert.Equal(["Section 1", "Schedule 1, Section 1"], document.Provisions().Find("Section 1").Select(p => p.Address));
        Assert.Equal("Schedule 1, Section 3", One(document, "Section 3").Address);
        Assert.Equal("Schedule 1, Section 1", One(document, "Schedule 1, Section 1").Address);
    }

    [Fact]
    public void Only_the_first_annex_of_an_announcement_is_the_act()
    {
        var document = Lines("""
            OBWIESZCZENIE MARSZAŁKA SEJMU
            [1.] Ogłasza się w załączniku jednolity tekst ustawy o latarniach.
            Załącznik do obwieszczenia Marszałka Sejmu
            USTAWA
            Art. 1. Ustawa określa, co się nie świeci.
            Art. 2. Latarnie są wymienione w załączniku.
            Załącznik do ustawy z dnia 5 maja 2031 r.
            Wykaz latarni
            [1.] Latarnia w Gdyni.
            [2.] Latarnia w Sopocie.
            """);
        Assert.Equal("art. 1", One(document, "art. 1").Address);
        Assert.Equal("załącznik ust. 2", One(document, "załącznik ust. 2").Address);
        Assert.Equal(["ust. 1", "załącznik ust. 1"], document.Provisions().Find("ust. 1").Select(p => p.Address));
    }

    [Fact]
    public void A_quoted_chapter_keeps_its_articles_though_their_numbers_go_on_here()
    {
        var document = Lines("""
            Art. 1. W ustawie o latarniach dodaje się rozdział 2 w brzmieniu:
            „Rozdział 2
            Zasady ogólne
            Art. 2. Latarnia nie jest wieżą.
            Art. 3. Wieża nie jest latarnią.”
            Art. 2. Ustawa wchodzi w życie po upływie 14 dni.
            Art. 3. Koniec.
            """);
        Assert.Equal(["art. 1", "> rozdział 2", "> art. 2", "> art. 3", "art. 2", "art. 3"], Addresses(document));
    }

    [Fact]
    public void A_quotation_whose_end_was_lost_ends_where_the_numbers_go_on()
    {
        var document = Lines("""
            Art. 1. W ustawie o latarniach art. 7 otrzymuje brzmienie:
            „Art. 7. Latarnia nie jest wieżą.
            Art. 2. Ustawa wchodzi w życie po upływie 14 dni.
            Art. 3. Koniec.
            """);
        Assert.Equal(["art. 1", "> art. 7", "art. 2", "art. 3"], Addresses(document));
    }

    [Fact]
    public void What_is_quoted_before_the_first_provision_is_none_of_this_document()
    {
        var document = Lines("""
            Whereas the Act of 2020 provides:
            "Article 1. The Authority shall light the lamps."
            "Article 2. The Authority shall put them out."
            Now therefore the Parties agree as follows:
            Article 1. Scope of this Agreement.
            Article 2. The term of the Agreement is a year.
            """);
        Assert.Equal(["Article 1", "Article 2"], Addresses(document));
        Assert.Equal(4, document.Provisions().Roots[0].FirstBlock);
    }

    [Fact]
    public void A_quotation_with_a_mark_before_each_paragraph_is_one()
    {
        foreach (var (open, close) in ((string, string)[])[("\"", "\""), ("“", "”")])
        {
            var document = Lines($"""
                Section 1. Section 10 of the Act is amended to read as follows:
                {open}Section 10. General rules for the lamps.
                {open}(a) The first rule;
                {open}(b) The second rule.{close}
                Section 2. The Board of the Act may:
                (a) amend Section 11 to read as follows:
                {open}Section 11. The Board may:
                {open}(a) sleep; or
                {open}(b) wake.{close}
                (b) do nothing.
                Section 3. The end.
                """);
            Assert.Equal(["Section 1", "> Section 10", "> Section 10(a)", "> Section 10(b)", "Section 2", "Section 2(a)", "> Section 11", "> Section 11(a)", "> Section 11(b)", "Section 2(b)", "Section 3"], Addresses(document));
        }
    }

    [Fact]
    public void Quoted_clauses_do_not_take_the_place_of_own_ones()
    {
        var document = Lines("""
            Article 1. Amendments
            The text of the older agreement is replaced by:
            "1.1 The Supplier shall deliver the lamps within 5 days."
            "1.2 The Supplier shall insure the lamps."
            1.1 The Buyer shall pay within 30 days.
            1.2 Late payments bear interest.
            1.3 Invoices are payable in cash.
            Article 2. The lamps are white.
            """);
        Assert.Equal(["Article 1", "Article 1.1", "Article 1.2", "Article 1.3", "Article 2"], Addresses(document).Where(a => a[0] != '>'));
        document = Lines("""
            Art. 1. W ustawie o latarniach wprowadza się zmiany:
            [1)] w art. 4 nie ma ust. 2;
            Po tej zmianie dodaje się przepis:
            „Art. 5. Latarnia jest biała.”
            [2)] uchyla się art. 7.
            Art. 2. Koniec.
            """);
        Assert.Equal(["art. 1", "art. 1 pkt 1", "art. 1 pkt 2", "art. 2"], Addresses(document).Where(a => a[0] != '>'));
    }

    [Fact]
    public void Numbers_with_brackets_that_touch_them()
    {
        var document = Lines("""
            Section 5(1) The keeper shall light the lamp.
            (2) The keeper shall not sleep.
            Section 6(1) and Section 5(2) apply to the keeper of the second lamp.
            Section 6(a)(i) The lamp of the tower is white.
            Section 6(a)(ii) The lamp of the pier is red.
            Section 6(b) The other lamps are green.
            Section 7. The end.
            """);
        Assert.Equal(["Section 5", "Section 5(1)", "Section 5(2)", "Section 6", "Section 6(a)", "Section 6(a)(i)", "Section 6(a)(ii)", "Section 6(b)", "Section 7"], Addresses(document));
        document = Lines("§ 1(1) Der Turm und das Licht gehören der Stadt.\n(2) Die Lampe ist nicht zu löschen.\n§ 2(1) Der Wärter wohnt im Turm.");
        Assert.Equal(["§ 1", "§ 1 Abs. 1", "§ 1 Abs. 2", "§ 2", "§ 2 Abs. 1"], Addresses(document));
    }

    [Fact]
    public void Numbers_filled_with_noughts()
    {
        var document = Lines("""
            ARTICLE 1 DEFINITIONS
            Section 1.01 Defined Terms. In this Agreement the lamp is a lamp.
            Section 1.02 Principles. All the lamps are equal.
            Section 1.10 Notices. All the notices are in writing.
            ARTICLE 2 PAYMENT
            2.01 The Buyer shall pay on 01.02.2031 to the Seller.
            2.02 The Seller shall deliver the lamps.
            01.02.2031 is the day of the first payment.
            """);
        Assert.Equal(["Article 1", "Section 1.01", "Section 1.02", "Section 1.10", "Article 2", "Article 2.01", "Article 2.02"], Addresses(document));
    }

    [Fact]
    public void Letters_after_numbers_may_be_capitals()
    {
        var document = Lines("""
            Section 1. The general duties of the keeper.
            Section 1A. The additional duties of the keeper.
            Section 2. The end of the duties.
            Schedule 1
            Section 1. The lamps.
            Schedule 1A
            Section 1. The towers.
            """);
        Assert.Equal(["Section 1", "Section 1A", "Section 2", "Schedule 1", "Schedule 1, Section 1", "Schedule 1A", "Schedule 1A, Section 1"], Addresses(document));
        document = Lines("# ROZDZIAŁ IV\nART. 5. Latarnia nie gaśnie.\n# ROZDZIAŁ IVA\nART. 5A. Latarnia nie jest wieżą.\nART. 6. Koniec.");
        Assert.Equal(["rozdział IV", "art. 5", "rozdział IVA", "art. 5A", "art. 6"], Addresses(document));
        foreach (var address in (string[])["rozdział IVa", "rozdział 4a", "ROZDZIAŁ IVA"]) Assert.Equal("rozdział IVA", One(document, address).Address);
        Assert.Equal("art. 5A", One(document, "art. 5a").Address);
    }

    [Fact]
    public void Roman_numbers_and_numbers_in_words_are_found_as_they_are_printed()
    {
        var document = Lines("ARTICLE IV\nThe Lamp\nSection 4.1 The lamp burns.\nARTICLE V\nThe Keeper\nSection 5.1 The keeper is not to sleep.");
        foreach (var address in (string[])["Article IV", "Article 4", "article iv"]) Assert.Equal("The Lamp", One(document, address).Title);
        Assert.Equal("Section 5.1", One(document, "Article V, Section 5.1").Address);
        document = Lines("Article One\nThe Lamp\n1.1 The lamp burns.\nArticle Two\nThe Keeper\n2.1 The keeper is not to sleep.");
        foreach (var address in (string[])["Article One", "Article 1"]) Assert.Equal("The Lamp", One(document, address).Title);
    }

    [Fact]
    public void Clauses_of_an_article_and_provisions_of_an_annex_without_a_number()
    {
        var document = Lines("Article 4 Payment\n4.1 The Buyer shall pay.\n4.2 The Buyer shall pay within 30 days:\n(a) by wire; or\n(b) in cash.\nArticle 5 Delivery\n5.1 The Seller shall deliver.");
        Assert.Equal(["Article 4", "Article 4.1", "Article 4.2", "Article 4.2(a)", "Article 4.2(b)", "Article 5", "Article 5.1"], Addresses(document));
        document = Lines("§ 1. Regulamin jest w załączniku.\n§ 2. Umowa nie ma końca.\nZałącznik\n# Regulamin\n# Dział I\nArt. 1. Latarnia nie gaśnie.\nArt. 2. 1. Latarnia jest biała.\n[2.] Wieża jest czerwona.");
        Assert.Equal(["§ 1", "§ 2", "załącznik", "załącznik dział I", "załącznik art. 1", "załącznik art. 2", "załącznik art. 2 ust. 1", "załącznik art. 2 ust. 2"], Addresses(document));
    }

    [Fact]
    public void The_letters_of_an_article_may_be_a_word_of_addresses()
    {
        var document = Lines("Art. 62zc. Latarnia nie gaśnie.\nArt. 62zd. 1. Wieża nie jest niska.\n[2.] Latarnia nie jest wieżą.\nArt. 63. 1. Koniec.");
        Assert.Equal(["art. 62zc", "art. 62zd", "art. 62zd ust. 1", "art. 62zd ust. 2", "art. 63", "art. 63 ust. 1"], Addresses(document));
        Assert.Equal("art. 63 ust. 1", One(document, "art.63ust.1zd.2").Address);
    }

    [Fact]
    public void Letters_that_could_be_Roman_numbers()
    {
        var document = Lines("""
            Section 1. The lamps are listed in the exhibits.
            Section 2. The lists are:
            (aa) the first list;
            (bb) the second list;
            (cc) the third list;
            (dd) the fourth list.
            Exhibit A
            Section 1. The white lamps.
            Exhibit B
            Section 1. The red lamps.
            Exhibit C
            Section 1. The green lamps.
            Exhibit D
            Section 1. The blue lamps.
            """);
        Assert.Equal(["Section 2(aa)", "Section 2(bb)", "Section 2(cc)", "Section 2(dd)", "Exhibit A", "Exhibit A, Section 1", "Exhibit B", "Exhibit B, Section 1", "Exhibit C", "Exhibit C, Section 1", "Exhibit D", "Exhibit D, Section 1"], Addresses(document).Skip(2));
        Assert.Empty(document.Provisions().Find("Exhibit 100"));
        document = Lines("Section A. The lamps are lit by the keeper.\nSection B. The lamps are put out.\nSection C. The keeper sleeps.\nSection D. The end.");
        Assert.Equal(["Section A", "Section B", "Section C", "Section D"], Addresses(document));
        document = Lines("Art. 1. W ustawie nie ma:\n" + string.Join('\n', "a b c ca cb cc cd ce cf cg ch ci cj d".Split(' ').Select(l => $"[{l})] latarni,")) + "\nArt. 2. Koniec.");
        Assert.Equal(16, Addresses(document).Length);
        Assert.Equal("art. 1 lit. ci", One(document, "art. 1 lit. ci").Address);
    }

    [Fact]
    public void A_list_of_Roman_numbers_after_the_letter_h()
    {
        var letters = string.Join('\n', "abcdefg".Select(l => $"({l}) approve the lamp;"));
        var document = Lines($"Section 1. The Board may:\n{letters}\n(h) approve any of the following:\n(i) a merger;\n(ii) an acquisition;\n(i) dissolve the company; and\n(j) sleep.\nSection 2. The end.");
        Assert.Equal(["Section 1(h)", "Section 1(h)(i)", "Section 1(h)(ii)", "Section 1(i)", "Section 1(j)", "Section 2"], Addresses(document).Skip(8));
        document = Lines($"Section 1. The Board may:\n{letters}\n(h) (i) approve a merger; or\n(ii) approve an acquisition;\n(i) dissolve the company:\n(i) at once; or\n(ii) later; and\n(j) sleep.\nSection 2. The end.");
        Assert.Equal(["Section 1(h)", "Section 1(h)(i)", "Section 1(h)(ii)", "Section 1(i)", "Section 1(i)(i)", "Section 1(i)(ii)", "Section 1(j)", "Section 2"], Addresses(document).Skip(8));
    }

    [Fact]
    public void A_reference_in_brackets_does_not_cut_a_clause()
    {
        var document = Lines("""
            # 1. Payment
            1.1 The Buyer shall pay for the lamps within thirty days.
            # 2. Delivery
            2.1 Subject to the exceptions (clauses 1.1, 2.2) Payment shall be made within 30 days.
            2.2 The Seller shall deliver the lamps to the tower.
            2.3 The Seller shall not deliver the lamps to the pier.
            """);
        Assert.Equal(["Clause 1", "Clause 1.1", "Clause 2", "Clause 2.1", "Clause 2.2", "Clause 2.3"], Addresses(document));
        Assert.EndsWith("within 30 days.", One(document, "2.1").ToText());
    }

    [Fact]
    public void A_section_called_contents_is_no_table_of_contents()
    {
        var document = Lines("§ 1\nInhalt\n(1) Der Vertrag regelt die Lieferung der Lampen.\n§ 2\nLaufzeit\n(1) Der Vertrag beginnt am 1. Januar und ist nicht kurz.\n§ 3\nVergütung\n(1) Die Vergütung ist hoch.");
        Assert.Equal(["§ 1", "§ 1 Abs. 1", "§ 2", "§ 2 Abs. 1", "§ 3", "§ 3 Abs. 1"], Addresses(document));
        document = Lines("Spis treści\nRozdział 1 Latarnie\nRozdział 2 Wieże\nRozdział 1\nLatarnie\nArt. 1. Latarnia nie gaśnie.\nRozdział 2\nWieże\nArt. 2. Wieża nie jest niska.");
        Assert.Equal(["rozdział 1", "art. 1", "rozdział 2", "art. 2"], Addresses(document));
    }

    [Fact]
    public void A_reference_to_a_dotted_section_starts_none()
    {
        foreach (var article in (string[])["", "ARTICLE II THE MONEY\n"])
        {
            var document = Lines($"""
                {article}Section 2.1. The Payment Terms.
                The Buyer shall pay for the lamps within 30 days.
                Section 5.3 of this Agreement does not apply to late fees under this paragraph.
                Section 5.3 Fees do not apply to it either.
                Section 2.2. The Invoices.
                Section 3.1. The Delivery of the lamps.
                Section 3.2. The end.
                """);
            Assert.Equal(["Section 2.1", "Section 2.2", "Section 3.1", "Section 3.2"], Addresses(document).Where(a => a.StartsWith("Section")));
        }
    }

    [Fact]
    public void Sections_in_three_levels()
    {
        foreach (var article in (string[])["", "ARTICLE IV THE MONEY\n"])
        {
            var document = Lines($"{article}Section 4. The Pricing.\nSection 4.1. The Base Price.\nSection 4.2. The Adjustments.\nSection 4.2.1. The Tax Adjustments.\nSection 4.2.2. The Other Adjustments.\nSection 4.3. The Payment Terms.\nSection 5. The end.");
            var four = One(document, article.Length > 0 ? "Article IV, Section 4" : "Section 4");
            Assert.Equal(["Section 4.1", "Section 4.2", "Section 4.3"], four.Children.Select(c => c.Address));
            Assert.Equal(["Section 4.2.1", "Section 4.2.2"], four.Children[1].Children.Select(c => c.Address));
        }
    }

    [Fact]
    public void The_name_of_an_annex_on_every_page_changes_nothing()
    {
        static Paragraph Header(int page) => new("Załącznik nr 1") { Page = page, Role = BlockRole.PageHeader };
        var document = new Document
        {
            Format = DocumentFormat.Pdf,
            Blocks =
            [
                new Paragraph("§ 1. Latarnie są w załączniku.") { Page = 1 }, new Paragraph("§ 2. Umowa nie ma końca.") { Page = 1 },
                Header(2), new Paragraph("§ 1. Latarnia ma:") { Page = 2 }, new ListItem("lampę, która nie gaśnie ani") { Marker = "1)", Page = 2 },
                Header(3), new Paragraph("w nocy, ani w dzień;") { Page = 3 }, new ListItem("drzwi.") { Marker = "2)", Page = 3 }, new Paragraph("§ 2. Wieża jest wysoka.") { Page = 3 },
                Header(4), new Paragraph("§ 3.") { Page = 4 }, Header(5), new Paragraph("Schody") { Page = 5 },
            ],
        };
        Assert.Equal(["§ 1", "§ 2", "załącznik nr 1", "załącznik nr 1 § 1", "załącznik nr 1 § 1 pkt 1", "załącznik nr 1 § 1 pkt 2", "załącznik nr 1 § 2", "załącznik nr 1 § 3"], Addresses(document));
        var tree = document.Provisions();
        Assert.Equal("załącznik nr 1 § 1 pkt 1", tree.At(6)!.Address);
        Assert.Equal((8, 3), (One(document, "załącznik nr 1 § 2").LastBlock, One(document, "załącznik nr 1 § 2").LastPage));
        Assert.Equal("Schody", One(document, "załącznik nr 1 § 3").Title);
    }

    [Fact]
    public void More_paragraphs_of_a_point_belong_to_it_when_the_list_goes_on()
    {
        var document = Lines("""
            Section 1. The Payment.
            (a) The Buyer shall pay the price on the closing date.
            Payment shall be made by wire to the account of the Seller.
            (b) The Seller shall deliver the lamps on the closing date:
            (i) to the tower; and
            (ii) to the pier.
            Delivery to the pier is made by boat.
            (c) The Buyer shall say thanks.
            This Section is not to be read aloud.
            Section 2. The end.
            """);
        var tree = document.Provisions();
        Assert.Equal(["Section 1", "Section 1(a)", "Section 1(a)", "Section 1(b)", "Section 1(b)(i)", "Section 1(b)(ii)", "Section 1(b)", "Section 1(c)", "Section 1", "Section 2"], Enumerable.Range(0, 10).Select(i => tree.At(i)!.Address));
    }

    [Fact]
    public void A_text_after_a_semicolon_is_not_a_part_of_the_point()
    {
        var document = Lines("§ 1. Latarnik nie ma:\n[1)] czapkę;\nDziennik latarni 2 Pozycja 204\n[2)] płaszcz.\n§ 2. Koniec.");
        Assert.Equal("1) czapkę;", One(document, "§ 1 pkt 1").ToText());
        Assert.Equal("§ 1", document.Provisions().At(2)!.Address);
    }

    [Fact]
    public void The_first_annex_may_stand_behind_the_line_of_all_annexes()
    {
        var document = Lines("""
            § 1. Program jest w załączniku nr 1, a wzór w załączniku nr 2.
            § 2. Rozporządzenie wchodzi w życie jutro.
            Załączniki do rozporządzenia Ministra Latarni z dnia 24 lutego 2031 r. (Dz. U. poz. 377) Załącznik nr 1 PROGRAM NAUKI
            [1.] Zapalanie lampy.
            [2.] Gaszenie lampy.
            Załącznik nr 2
            WZÓR
            """);
        Assert.Equal(["§ 1", "§ 2", "załącznik nr 1", "załącznik nr 1 ust. 1", "załącznik nr 1 ust. 2", "załącznik nr 2"], Addresses(document));
        Assert.Equal("PROGRAM NAUKI", One(document, "załącznik nr 1").Title);
    }

    [Fact]
    public void Numbers_that_start_again_in_a_new_part_do_not_lie_in_the_last_point_of_the_one_before()
    {
        var document = Lines("""
            § 1. Program jest w załączniku.
            § 2. Rozporządzenie wchodzi w życie jutro.
            Załącznik nr 1
            [1.] Poznanie zasad:
            [1)] zapalania lampy;
            [2)] gaszenia lampy.
            Staż na wieży
            Zakres wiedzy i umiejętności:
            [1.] Poznanie wieży:
            [1)] schodów;
            [2)] drzwi.
            [2.] Mycie okien.
            II. Praktyka
            [1.] Praktyka nie jest krótka.
            [2.] Praktyka kończy się wiosną.
            """);
        Assert.Equal(["ust. 1", "ust. 1 pkt 1", "ust. 1 pkt 2", "ust. 1", "ust. 1 pkt 1", "ust. 1 pkt 2", "ust. 2", "ust. 1", "ust. 2"], Addresses(document).Skip(3).Select(a => a["załącznik nr 1 ".Length..]));
        document = Lines("""
            § 1. Program jest w załączniku.
            § 2. Rozporządzenie wchodzi w życie jutro.
            Załącznik nr 1
            Moduł 1
            [1.] Nauka zapalania lampy.
            [2.] Nauka gaszenia lampy.
            [2.1.] Gaszenie nie jest trudne.
            Treści nauki
            [1.] Lampa nie jest świecą.
            [1.1.] Świeca nie jest lampą.
            [2.] Knot.
            """);
        Assert.Equal(["ust. 1", "ust. 2", "ust. 2.1", "ust. 1", "ust. 1.1", "ust. 2"], Addresses(document).Skip(3).Select(a => a["załącznik nr 1 ".Length..]));
        // A list right after the colon of a point of the same form still lies in it.
        document = Lines("§ 1. Latarnia nie gaśnie.\n[1.] Latarnia ma:\n[1.] lampę,\n[2.] drzwi.\n§ 2. Koniec.");
        Assert.Equal(["§ 1", "§ 1 ust. 1", "§ 1 ust. 1 ust. 1", "§ 1 ust. 1 ust. 2", "§ 2"], Addresses(document));
    }

    [Fact]
    public void Marks_that_follow_each_other_leave_no_provision_with_an_end_before_its_start()
    {
        foreach (var text in (string[])["Art. 1. Pierwszy nie jest długi.\nArt. 2. a) 1.1 Drugi.\nArt. 3. Trzeci.", "Art. 1. Pierwszy nie jest długi.\nArt. 2. Drugi:\n[a)] 1.1 Tekst.\nArt. 3. Trzeci.", "Art. 1. 1. 2. Pierwszy nie jest długi.\nArt. 2. 1) 2) 3) Drugi.\nArt. 3. Trzeci.",
            "Article 1. The first.\nArticle 2. (a) 2.1 The clause text.\nArticle 3. (a) (b) The third."])
            foreach (var unit in Lines(text).Provisions().All)
            {
                Assert.True(unit.LastBlock > unit.FirstBlock || unit.LastBlock == unit.FirstBlock && unit.End >= unit.Start, $"{text}: {unit.Address} {unit.FirstBlock}:{unit.Start}–{unit.LastBlock}:{unit.End}");
                Assert.NotNull(unit.Areas);
            }
    }

    [Theory, InlineData("raised"), InlineData("blank"), InlineData("quotes")]
    public void Marks_in_a_text_that_nobody_sees_take_no_time(string kind)
    {
        const int Many = 300_000;
        Block block = kind switch
        {
            "raised" => new Paragraph(string.Concat(Enumerable.Repeat(":\"", Many))) { Spans = [new(0, 2 * Many, TextStyle.Superscript)] },
            "blank" => new Paragraph(string.Concat(Enumerable.Repeat(":\"", Many / 2)) + new string('\u200B', 4 * Many)),
            _ => new Paragraph(string.Concat(Enumerable.Repeat(",,a'' “b” ", Many))),
        };
        var clock = Stopwatch.StartNew();
        var tree = new Document { Format = DocumentFormat.Docx, Blocks = [new Paragraph("Art. 1. Latarnia nie gaśnie:"), block, new Paragraph("Art. 2. Koniec.")] }.Provisions();
        Assert.Equal(2, tree.Roots.Count);
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"{kind}: {clock.Elapsed}");
    }
}
