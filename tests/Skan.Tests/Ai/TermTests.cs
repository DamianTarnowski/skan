using System.Diagnostics;
using System.Text;
using Skan.Extensions.AI;

namespace Skan.Tests.Ai;

/// <summary>Words that a contract or an act gives a meaning of its own.</summary>
public class TermTests
{
    private static string Of(string text) => string.Join(" | ", ProvisionTests.Lines(text).Terms().Select(t => $"{t.Name}: {t.Meaning}"));

    [Theory]
    [InlineData("\"Affiliate\" means any entity that controls a Party.", "Affiliate: means any entity that controls a Party.")]
    [InlineData("“Lamp” or “Light” shall mean the lamp of the tower.", "Lamp: shall mean the lamp of the tower. | Light: shall mean the lamp of the tower.")]
    [InlineData("As used in this Agreement, the term “Keeper” shall include his heirs. The Keeper lives in the tower.", "Keeper: shall include his heirs.")]
    [InlineData("“Price”, when used in this Agreement, means 100 euros.", "Price: means 100 euros.")]
    [InlineData("“Storm” has the meaning set forth in Section 4.2.", "Storm: has the meaning set forth in Section 4.2.")]
    [InlineData("1.3 Date of Delivery means the day on which the Lamp arrives.", "Date of Delivery: means the day on which the Lamp arrives.")]
    [InlineData("10.1 Event of Default. An Event of Default shall mean any of these.", "Event of Default: shall mean any of these.")]
    [InlineData("Port Ltd., a company of the Isle (the “Port”), and John Keeper (“Keeper”) agree.", "Port: Port Ltd., a company of the Isle | Keeper: and John Keeper")]
    [InlineData("Port Ltd. (hereinafter referred to as \"the Port\") owns the tower.", "Port: Port Ltd.")]
    [InlineData("Port Ltd. and John Keeper (each, a “Party” and collectively, the “Parties”) agree.", "Party: Port Ltd. and John Keeper | Parties: Port Ltd. and John Keeper")]
    [InlineData("It starts on the day of signing (such date, the “Effective Date”).", "Effective Date: It starts on the day of signing (such date")]
    [InlineData("John Keeper, hereinafter called the Lessor, owns it.", "Lessor: John Keeper")]
    [InlineData("The program and its text (the SOURCE CODE) belong to the Port (THE PORT AUTHORITY).", "SOURCE CODE: The program and its text")]
    [InlineData("“Tax” means VAT. The term “Fee” means 7 euros, and “Box” means a box.", "Tax: means VAT. | Fee: means 7 euros, and | Box: means a box.")]
    [InlineData("It is governed by New York law. Lighthouse Inc., a Delaware corporation (\"Seller\"), agrees.", "Seller: Lighthouse Inc., a Delaware corporation")]
    [InlineData("Herein, \"Tax\" means value added tax; the Buyer shall pay it.", "Tax: means value added tax")]
    [InlineData("By \"Oil\" means any of these: the black; the clear. It burns.", "Oil: means any of these: the black; the clear.")]
    [InlineData("It is between (a) Lighthouse Ltd.; and (b) Port Ltd. (together the \"Parties\").", "Parties: It is between (a) Lighthouse Ltd.; and (b) Port Ltd.")]
    [InlineData("Lighthouse Inc. (\"Lighthouse\"), BP (\"Oil\")", "Lighthouse: Lighthouse Inc. | Oil: BP")]
    [InlineData("Lighthouse Inc. (\"Company\")'s parent (\"Parent\") and the Sellers' rights survive.", "Company: Lighthouse Inc. | Parent: 's parent")]
    [InlineData("Party A: Lighthouse Ltd.", "Party A: Lighthouse Ltd.")]
    [InlineData("It follows the General Data Protection Regulation (GDPR) and the list (ABC).", "GDPR: General Data Protection Regulation")]
    [InlineData("Section 1. Affiliate means an entity controlled by a Party.", "Affiliate: means an entity controlled by a Party.")]
    [InlineData("Section 1. \"Fee\" means 100 euros. \"Tax\" means VAT. \"Term\" means one year.", "Fee: means 100 euros. | Tax: means VAT. | Term: means one year.")]
    public void In_English(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    [InlineData("Gminą Latarniowo, zwaną dalej „Zamawiającym”, a Janem Latarnikiem, zwanym dalej „Wykonawcą”, zwanymi łącznie „Stronami”.", "Zamawiającym: Gminą Latarniowo | Wykonawcą: a Janem Latarnikiem | Stronami: Gminą Latarniowo, zwaną dalej „Zamawiającym”, a Janem Latarnikiem")]
    [InlineData("z Janem Latarnikiem, zwanym dalej Wykonawcą, przy czym obie strony działają w dobrej wierze.", "Wykonawcą: z Janem Latarnikiem")]
    [InlineData("Ustawa z dnia 23 kwietnia 1964 r. – Kodeks cywilny (dalej jako „KC”) stosuje się.", "KC: Ustawa z dnia 23 kwietnia 1964 r. – Kodeks cywilny")]
    [InlineData("Zgodnie ze specyfikacją warunków zamówienia (dalej: SWZ), a także z umową.", "SWZ: Zgodnie ze specyfikacją warunków zamówienia")]
    [InlineData("Przez siłę wyższą rozumie się zdarzenie, którego nie dało się przewidzieć.", "siłę wyższą: rozumie się zdarzenie, którego nie dało się przewidzieć.")]
    [InlineData("Ilekroć w niniejszym rozdziale jest mowa o najbliższej latarni, należy przez to rozumieć latarnię na tej samej wyspie.", "najbliższej latarni: należy przez to rozumieć latarnię na tej samej wyspie.")]
    [InlineData("Wykonawca poda numer identyfikacji podatkowej (NIP) i adres (Hel).", "NIP: numer identyfikacji podatkowej")]
    [InlineData("Za dzień zapłaty uznaje się dzień obciążenia rachunku.", "dzień zapłaty: uznaje się dzień obciążenia rachunku.")]
    [InlineData("z Janem Latarnikiem, zwanym w treści umowy „Wykonawcą”.", "Wykonawcą: z Janem Latarnikiem")]
    [InlineData("Latarnia Sp. z o.o. (zwana w dalszej części niniejszej umowy „Zamawiającym”)", "Zamawiającym: Latarnia Sp. z o.o.")]
    [InlineData("Opracowania wykonane w ramach niniejszej umowy, zwane dalej „Utworami”.", "Utworami: Opracowania wykonane w ramach niniejszej umowy")]
    [InlineData("Lampy wydane na podstawie umowy, w dalszej części niniejszej umowy zwane „Lampami”.", "Lampami: Lampy wydane na podstawie umowy")]
    [InlineData("Za siłę wyższą nie uznaje się deszczu.", "")]
    [InlineData("Przez siłę wyższą nie rozumie się deszczu.", "")]
    [InlineData("Latarnia Sp. z o.o. (określaną jako „Zamawiający”)", "Zamawiający: Latarnia Sp. z o.o.")]
    [InlineData("z Janem Latarnikiem, zwanym w treści umowy Wykonawcą;", "Wykonawcą: z Janem Latarnikiem")]
    [InlineData("Roboty takie w dalszej części umowy nazwane są „robotami zaniechanymi”.", "robotami zaniechanymi: Roboty takie")]
    [InlineData("4. Za datę zapłaty strony uważać będą datę obciążenia rachunku.", "datę zapłaty: uważać będą datę obciążenia rachunku.")]
    [InlineData("Za chwilę doręczenia faktury uznawać się będzie chwilę jej wpływu.", "chwilę doręczenia faktury: uznawać się będzie chwilę jej wpływu.")]
    [InlineData("14. Datą odbioru lampy jest dzień podpisania protokołu.", "Datą odbioru lampy: jest dzień podpisania protokołu.")]
    [InlineData("Siłą wyższą w rozumieniu niniejszej umowy jest sztorm.", "Siłą wyższą: w rozumieniu niniejszej umowy jest sztorm.")]
    [InlineData("Wykonanie zadania pod nazwą „Budowa nowej latarni morskiej wraz z drogą i z domem latarnika na wyspie, a także z przystanią, z magazynem oleju i z ogrodem” (zwanego dalej „Przedmiotem”).", "Przedmiotem: Wykonanie zadania pod nazwą „Budowa nowej latarni morskiej wraz z drogą i z domem latarnika na wyspie, a także z przystanią, z magazynem oleju i z ogrodem”")]
    [InlineData("[3)] „Robotach” – należy przez to rozumieć roboty opisane w ofercie;", "Robotach: należy przez to rozumieć roboty opisane w ofercie")]
    public void In_Polish(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    [InlineData("Die Hafen GmbH (im Folgenden „Auftraggeber“) und Herr Licht (nachfolgend „Wärter“ genannt) schließen diesen Vertrag.", "Auftraggeber: Die Hafen GmbH | Wärter: und Herr Licht")]
    [InlineData("Herr Licht, nachstehend Auftragnehmer (AN) genannt, wohnt im Turm.", "Auftragnehmer: Herr Licht | AN: Herr Licht")]
    [InlineData("Er errichtet »eine Photovoltaikanlage einschließlich aller Nebenanlagen sowie der dazugehörigen Trafostation auf dem Grundstück Musterstraße 12 in München« (nachfolgend »Anlage« genannt).", "Anlage: Er errichtet »eine Photovoltaikanlage einschließlich aller Nebenanlagen sowie der dazugehörigen Trafostation auf dem Grundstück Musterstraße 12 in München«")]
    [InlineData("Höhere Gewalt im Sinne dieses Vertrages sind Stürme.", "Höhere Gewalt: im Sinne dieses Vertrages sind Stürme.")]
    [InlineData("„Leuchtmittel“ bezeichnet alle Lampen im Turm.", "Leuchtmittel: bezeichnet alle Lampen im Turm.")]
    public void In_German(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void A_list_of_definitions_needs_no_words_of_its_own()
    {
        Assert.Equal("latarni: budowla ze światłem | latarnik: osoba, która o nią dba.", Of("Art. 2. Użyte w ustawie określenia oznaczają:\n[1)] latarni – budowla ze światłem;\n[2)] latarnik – osoba, która o nią dba.\nArt. 3. Latarnik dba o latarnię.\n[1)] olej – raz w tygodniu;"));
        // One that has a list of its own does not end the list, and words that lead to a term are no part of it.
        Assert.Equal(["Affiliate", "Business Day", "Notice"], ProvisionTests.Lines("# AGREEMENT\n# Section 1. Definitions\n1.1. “Affiliate” shall mean any of the following:\n[(a)] any entity controlled by it;\n1.2. Business Day – any day other than Sunday.\n1.3. The term Notice means a letter.").Terms().Select(t => t.Name));
        Assert.Equal("dzień roboczy: rozumie się każdy dzień od poniedziałku do piątku.", Of("# § 1. Definicje\n[1.] Przez dzień roboczy rozumie się każdy dzień od poniedziałku do piątku."));
        // Without such a list, a dash says nothing.
        Assert.Equal("", Of("Latarnik kupuje:\n[1)] olej – 5 litrów;\n[2)] szkło – 3 sztuki."));
    }

    [Theory]
    [InlineData("He said \"no\" and left.")]
    [InlineData("The goods are sold \"as is\" (\"as is\" included).")]
    [InlineData("By \"means of\" a rope he climbed.")]
    [InlineData("This means that the Keeper pays.")]
    [InlineData("Hereafter, the Company shall pay.")]
    [InlineData("Latarnik spełnia wymogi, przez które rozumie się czystość.")]
    [InlineData("Wykonawca „Latarnia” sp. z o.o. złożył ofertę.")]
    [InlineData("Dalej Wykonawca zapala światło.")]
    [InlineData("Dniem jest dzień, a nocą noc.")]
    [InlineData("Latarnia zwana w okolicy światłem stoi na skale.")]
    public void What_is_no_definition(string text) => Assert.Equal("", Of(text));

    [Fact]
    public void A_provision_tells_which_terms_it_uses()
    {
        var document = ProvisionTests.Lines("""
            # UMOWA NR 7
            Umowa między Gminą Latarniowo, zwaną dalej „Zamawiającym”, a Janem Latarnikiem, zwanym dalej „Wykonawcą”.
            § 1. Definicje
            [1)] „Robotach” – należy przez to rozumieć roboty opisane w ofercie;
            [2)] „Robotach Dodatkowych” – należy przez to rozumieć wszystkie inne.
            § 2. Wykonawca wykona Roboty Dodatkowe dla Zamawiającego.
            § 3. Wykonawczy projekt robót jest załącznikiem.
            """);
        Assert.Equal(["Wykonawcą", "Robotach Dodatkowych", "Zamawiającym"], document.TermsIn(document.Provisions().Find("§ 2")[0]).Select(t => t.Name));
        // "Wykonawczy" is another word, and "robót" without a capital letter another thing.
        Assert.Empty(document.TermsIn(document.Provisions().Find("§ 3")[0]));
        // What a provision defines itself needs no explaining.
        Assert.Empty(document.TermsIn(document.Provisions().Find("§ 1")[0]));
    }

    [Fact]
    public void English_words_are_the_same_only_with_an_s()
    {
        var document = ProvisionTests.Lines("# AGREEMENT\nSection 1. “Service” means cleaning. “Party” means each of the two.\nSection 2. The Parties order Services.\nSection 3. The Server of the Partner is down.");
        Assert.Equal(["Party", "Service"], document.TermsIn(document.Provisions().Find("Section 2")[0]).Select(t => t.Name));
        Assert.Empty(document.TermsIn(document.Provisions().Find("Section 3")[0]));
    }

    [Theory]
    [InlineData("“Party” means either of them.", "Part II applies to all deliveries.", "")]
    [InlineData("“Party” means either of them. “Parties” means both.", "Each Party has a lamp.", "Party: means either of them.")]
    [InlineData("“Party” means either of them. “Parties” means both.", "The Parties have a lamp.", "Parties: means both.")]
    [InlineData("“Party” means either of them. “Parties” means both.", "The Parties and each Party have a lamp.", "Parties: means both. | Party: means either of them.")]
    [InlineData("“Notes” means the paper.", "Not later than in May the Issuer pays.", "")]
    [InlineData("“Common Agricultural Policy” (CAP) means the one of the Union. Local Area Wireless (LAW) is meant.", "Applicable Laws and Caps hold.", "")]
    [InlineData("“SLA” means the level of service.", "There are two SLAs.", "SLA: means the level of service.")]
    [InlineData("“Party A” means the Port. “Party” means either of them.", "It is sent to the other Party. A copy is kept.", "Party: means either of them.")]
    [InlineData("“U.S. Person” means a citizen.", "No U.S. Person may buy.", "U.S. Person: means a citizen.")]
    [InlineData("“Boxes” means those on the quay.", "One Box is open.", "Boxes: means those on the quay.")]
    public void The_form_that_is_written_the_same_comes_first(string definitions, string use, string expected)
    {
        var document = ProvisionTests.Lines($"# AGREEMENT\nSection 1. {definitions}\nSection 2. {use}\nSection 3. Nothing else is agreed.");
        Assert.Equal(expected, string.Join(" | ", document.TermsIn(document.Provisions().Find("Section 2")[0]).Select(t => $"{t.Name}: {t.Meaning}")));
    }

    [Fact]
    public void In_Polish_another_case_is_the_same_name()
    {
        var document = ProvisionTests.Lines("# UMOWA\nz Janem Latarnikiem, zwanym dalej „Wykonawcą”.\n§ 1. Umowa dotyczy lampy.\n§ 2. Przez „Wykonawcę” rozumie się także podwykonawcę. Rozliczenia z Wykonawcą są miesięczne.\n§ 3. Rozliczenia z Wykonawcą są jawne.");
        Assert.Empty(document.TermsIn(document.Provisions().Find("§ 2")[0]));
        Assert.Equal("rozumie się także podwykonawcę.", Assert.Single(document.TermsIn(document.Provisions().Find("§ 3")[0])).Meaning);
    }

    [Fact]
    public void Many_may_ask_at_the_same_time()
    {
        var text = "# AGREEMENT\n" + string.Concat(Enumerable.Range(0, 200).Select(i => $"“Lamp {i}” means {i}.\n")) + string.Concat(Enumerable.Range(1, 200).Select(i => $"Section {i}. Lamp {i - 1} is lit.\n"));
        for (var round = 0; round < 20; round++)
        {
            var document = ProvisionTests.Lines(text);
            var sections = document.Provisions().All;
            Parallel.For(0, 200, i => Assert.Equal($"Lamp {i}", Assert.Single(document.TermsIn(sections[i])).Name));
        }
    }

    [Fact]
    public void Names_that_are_too_long_are_none()
    {
        Assert.Equal("", Of("Jan Latarnik, zwany dalej A" + new string('a', 200)));
        Assert.Equal("", Of("# Definicje\nA" + new string('a', 200) + ": osoba"));
    }

    [Fact]
    public void In_German_the_tenant_is_not_the_rent()
    {
        var document = ProvisionTests.Lines("# MIETVERTRAG\n§ 1. Herr Licht (im Folgenden „Mieter“) wohnt im Turm.\n§ 2. Die Miete beträgt 100 Euro.\n§ 3. Die Pflichten des Mieters sind klein.\n§ 4. Der Hafen gehört der Stadt und dem Land.");
        Assert.Empty(document.TermsIn(document.Provisions().Find("§ 2")[0]));
        Assert.Equal("Mieter", Assert.Single(document.TermsIn(document.Provisions().Find("§ 3")[0])).Name);
    }

    [Fact]
    public void A_contract_in_an_annex_defines_nothing_for_the_one_before_it()
    {
        var document = ProvisionTests.Lines("""
            # AGREEMENT
            Section 1. The Fee is payable in May. The Lamp is lit.
            Section 2. Delivery is due in June.
            Section 3. “Lamp” means the one in the tower.
            # EXHIBIT A
            # MAINTENANCE AGREEMENT
            Section 1. “Fee” means 7 euros.
            Section 2. The Fee is payable monthly, for the Lamp too.
            """);
        var of = document.Provisions().All.Where(p => p.Kind == ProvisionKind.Section).Select(p => string.Join(", ", document.TermsIn(p).Select(t => t.Name))).ToArray();
        // A definition that comes later in the same contract holds for what stands before it.
        Assert.Equal(["Lamp", "", "", "", "Fee, Lamp"], of);
    }

    [Fact]
    public void Names_of_one_word_are_found_in_slow_texts_too()
    {
        var text = new StringBuilder("# AGREEMENT\n“Fee” means 100 euros.\n");
        for (var i = 0; i < 2500; i++) text.Append($"“Rate {i}” means {i}.\n");
        for (var i = 0; i < 10_000; i++) text.Append(i == 0 ? "Section 1. Rate" : " Rate");
        text.Append(" Fee.\nSection 2. Payment.\nSection 3. Nothing else.");
        var document = ProvisionTests.Lines(text.ToString());
        Assert.Equal("Fee", Assert.Single(document.TermsIn(document.Provisions().Find("Section 1")[0])).Name);
    }

    [Fact]
    public void Of_several_definitions_the_nearest_one_above_holds()
    {
        var document = ProvisionTests.Lines("""
            # AGREEMENT
            Section 1. “Fee” means 100 euros.
            Section 2. The Fee is due in May.
            # EXHIBIT A
            # MAINTENANCE AGREEMENT
            Section 1. “Fee” means 7 euros.
            Section 2. The Fee is due in June.
            """);
        Assert.Equal(["means 100 euros.", "means 7 euros."], document.Provisions().All.Where(p => p.ToText().StartsWith("Section 2.")).Select(p => Assert.Single(document.TermsIn(p)).Meaning));
    }

    [Fact]
    public void A_term_is_marked_where_it_stands()
    {
        var document = ProvisionTests.Lines("# UMOWA\nz Janem Latarnikiem, zwanym dalej „Wykonawcą”, zawarta w dniu 1 maja.");
        var term = Assert.Single(document.Terms());
        Assert.Null(term.From);
        var range = Assert.Single(term.Place.Ranges);
        Assert.Equal("Wykonawcą", ((Paragraph)document.Blocks[range.Block]).Text.Substring(range.Start, range.Length));
        Assert.Throws<ArgumentNullException>(() => document.TermsIn(null!));
    }

    [Theory]
    [InlineData("Wykonawcą", "Wykonawca Wykonawcy Wykonawcę Wykonawcom Wykonawców", "Wykonawczy Wykonanie wykonawca")]
    [InlineData("Stronami", "Strona Strony Stron Stronom Stronach", "Stronnik strony Stronnicy")]
    [InlineData("Umowie", "Umowa Umowy Umowę Umową Umów", "Umowny umowa")]
    [InlineData("Dokumentacji Projektowej", "Dokumentacja Projektowa|Dokumentację Projektową", "Dokumentacja|Dokumentacja Techniczna")]
    [InlineData("KC", "KC", "KCS kc Ke")]
    public void Polish_words_in_other_cases(string term, string same, string other)
    {
        foreach (var (words, isSame) in new[] { (same, true), (other, false) })
            foreach (var word in words.Split(words.Contains('|') ? '|' : ' '))
            {
                var document = ProvisionTests.Lines($"# UMOWA\n§ 1. „{term}” – należy przez to rozumieć to, co się należy.\n§ 2. Oto {word} w tej umowie.");
                // "Umów" has another vowel, and is not found: said here so that it is known.
                Assert.True((document.TermsIn(document.Provisions().Find("§ 2")[0]).Count == 1) == (isSame && word != "Umów"), word);
            }
    }

    [Fact]
    public async Task The_tool_explains_the_words_of_a_provision()
    {
        var law = ProvisionTests.Lines("# AGREEMENT\nSection 1. “Service” means cleaning.\nSection 2. The Service costs 100 euros.\nSection 3. Nothing else is agreed.");
        var tool = DocumentTools.For(law).Single(t => t.Name == "read_provision");
        Assert.Contains("\"definedTerms\":[{\"term\":\"Service\",\"meaning\":\"means cleaning.\",\"definedIn\":\"Section 1\"}]", (await tool.InvokeAsync(new() { ["address"] = "Section 2" }, TestContext.Current.CancellationToken))!.ToString());
        Assert.DoesNotContain("definedTerms", (await tool.InvokeAsync(new() { ["address"] = "Section 3" }, TestContext.Current.CancellationToken))!.ToString());
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("\"a\" ")]
    [InlineData("“A”, ")]
    [InlineData("(“A”) ")]
    [InlineData("(")]
    [InlineData("the the ")]
    [InlineData("(the \"A\" or ")]
    [InlineData("zwanym dalej ")]
    [InlineData("razem „A” ")]
    [InlineData("zwanymi łącznie „A”, ")]
    [InlineData("zwanym dalej A ")]
    [InlineData("dalej, dalej: ")]
    [InlineData("mowa o X, należy przez to rozumieć ")]
    [InlineData("przez X rozumie się ")]
    [InlineData("hereinafter called as ")]
    [InlineData("\"A\" when used in ")]
    [InlineData("\"A\", ")]
    [InlineData("means ")]
    [InlineData("\"A\" means a. ")]
    [InlineData("''")]
    [InlineData(",,a")]
    [InlineData("(AB) ")]
    [InlineData("(the ")]
    [InlineData("(the A")]
    [InlineData("Za ")]
    [InlineData("uznaje się ")]
    [InlineData("Za A uznaje się ")]
    [InlineData("zwanym w ")]
    [InlineData("zwana razem Strony ")]
    [InlineData("zusammen Parteien ")]
    [InlineData("nachstehend A (B) ")]
    [InlineData("A w rozumieniu niniejszej ")]
    [InlineData("Party A: ")]
    [InlineData("Aa")]
    [InlineData("\u00AD")]
    public void Texts_made_to_be_slow(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, 1_000_000 / piece.Length));
        var document = new Document { Format = DocumentFormat.Docx, Blocks = [new Heading("AGREEMENT", 1), new Paragraph("Section 1. " + text), new Paragraph("Section 2. " + text), new Paragraph("Section 3. \"A\" means b.")] };
        var clock = Stopwatch.StartNew();
        _ = document.Terms();
        foreach (var provision in document.Provisions().Roots) _ = document.TermsIn(provision);
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"{clock.Elapsed}");
    }

    [Fact]
    public void Long_gaps_and_long_words()
    {
        var clock = Stopwatch.StartNew();
        var gap = new Document { Format = DocumentFormat.Docx, Blocks = [new Paragraph("1." + new string(' ', 200_000) + string.Concat(Enumerable.Repeat("\"A\" means x. ", 100_000)))] };
        Assert.Equal(100_000, gap.Terms().Count);
        var rates = new Document
        {
            Format = DocumentFormat.Docx,
            Blocks = [new Heading("AGREEMENT", 1), .. Enumerable.Range(0, 20_000).Select(i => new Paragraph($"\"Rate {i}\" means {i}.")), new Paragraph("Section 1. Rate " + new string('x', 1_000_000)), new Paragraph("Section 2. Rate 7."), new Paragraph("Section 3. Payment.")],
        };
        Assert.Equal([0, 1, 0], rates.Provisions().Roots.Select(p => rates.TermsIn(p).Count));
        // The same word defined again and again, and asked for in every provision.
        var same = new Document { Format = DocumentFormat.Docx, Blocks = [new Heading("AGREEMENT", 1), .. Enumerable.Range(0, 20_000).Select(_ => new Paragraph("\"Fee\" means 1.")), .. Enumerable.Range(1, 20_000).Select(i => new Paragraph($"Section {i}. The Fee is due."))] };
        Assert.All(same.Provisions().Roots, p => Assert.Single(same.TermsIn(p)));
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"{clock.Elapsed}");
    }

    [Fact]
    public void Many_terms_with_the_same_beginning()
    {
        var document = new Document { Format = DocumentFormat.Docx, Blocks = [.. Enumerable.Range(0, 100_000).Select(i => new Paragraph($"“Term{i}” means {i}.")), new Paragraph("Section 1. " + string.Concat(Enumerable.Repeat("Term Terms ", 100_000))), new Paragraph("Section 2. Terms."), new Paragraph("Section 3. Terms.")] };
        var clock = Stopwatch.StartNew();
        Assert.Equal(100_000, document.Terms().Count);
        foreach (var provision in document.Provisions().Roots) _ = document.TermsIn(provision);
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"{clock.Elapsed}");
    }
}
