using System.Diagnostics;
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
    public void In_English(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    [InlineData("Gminą Latarniowo, zwaną dalej „Zamawiającym”, a Janem Latarnikiem, zwanym dalej „Wykonawcą”, zwanymi łącznie „Stronami”.", "Zamawiającym: Gminą Latarniowo | Wykonawcą: a Janem Latarnikiem | Stronami: Gminą Latarniowo, zwaną dalej „Zamawiającym”, a Janem Latarnikiem")]
    [InlineData("z Janem Latarnikiem, zwanym dalej Wykonawcą, przy czym obie strony działają w dobrej wierze.", "Wykonawcą: z Janem Latarnikiem")]
    [InlineData("Ustawa z dnia 23 kwietnia 1964 r. – Kodeks cywilny (dalej jako „KC”) stosuje się.", "KC: Ustawa z dnia 23 kwietnia 1964 r. – Kodeks cywilny")]
    [InlineData("Zgodnie ze specyfikacją warunków zamówienia (dalej: SWZ), a także z umową.", "SWZ: Zgodnie ze specyfikacją warunków zamówienia")]
    [InlineData("Przez siłę wyższą rozumie się zdarzenie, którego nie dało się przewidzieć.", "siłę wyższą: rozumie się zdarzenie, którego nie dało się przewidzieć.")]
    [InlineData("Ilekroć w niniejszym rozdziale jest mowa o najbliższej latarni, należy przez to rozumieć latarnię na tej samej wyspie.", "najbliższej latarni: należy przez to rozumieć latarnię na tej samej wyspie.")]
    [InlineData("[3)] „Robotach” – należy przez to rozumieć roboty opisane w ofercie;", "Robotach: należy przez to rozumieć roboty opisane w ofercie")]
    public void In_Polish(string text, string expected) => Assert.Equal(expected, Of(text));

    [Theory]
    [InlineData("Die Hafen GmbH (im Folgenden „Auftraggeber“) und Herr Licht (nachfolgend „Wärter“ genannt) schließen diesen Vertrag.", "Auftraggeber: Die Hafen GmbH | Wärter: und Herr Licht")]
    [InlineData("„Leuchtmittel“ bezeichnet alle Lampen im Turm.", "Leuchtmittel: bezeichnet alle Lampen im Turm.")]
    public void In_German(string text, string expected) => Assert.Equal(expected, Of(text));

    [Fact]
    public void A_list_of_definitions_needs_no_words_of_its_own()
    {
        Assert.Equal("latarni: budowla ze światłem | latarnik: osoba, która o nią dba.", Of("Art. 2. Użyte w ustawie określenia oznaczają:\n[1)] latarni – budowla ze światłem;\n[2)] latarnik – osoba, która o nią dba.\nArt. 3. Latarnik dba o latarnię.\n[1)] olej – raz w tygodniu;"));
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
    public void Many_terms_with_the_same_beginning()
    {
        var document = new Document { Format = DocumentFormat.Docx, Blocks = [.. Enumerable.Range(0, 100_000).Select(i => new Paragraph($"“Term{i}” means {i}.")), new Paragraph("Section 1. " + string.Concat(Enumerable.Repeat("Term Terms ", 100_000))), new Paragraph("Section 2. Terms."), new Paragraph("Section 3. Terms.")] };
        var clock = Stopwatch.StartNew();
        Assert.Equal(100_000, document.Terms().Count);
        foreach (var provision in document.Provisions().Roots) _ = document.TermsIn(provision);
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"{clock.Elapsed}");
    }
}
