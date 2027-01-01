using System.Diagnostics;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Ai;

/// <summary>"art. 7 ust. 2", "§ 5", "Section 5.2(b)": where they stand, where they lead and when they lead nowhere.</summary>
public class ReferenceTests
{
    private const string Contract = """
        # UMOWA NR 7
        zawarta dnia 5 maja 2031 r. między Latarnikiem a Portem
        # § 1
        # Przedmiot umowy
        1. Przedmiotem umowy jest świecenie.
        2. Świecenie obejmuje:
        [1)] zapalanie;
        [2)] gaszenie;
        [3)] czyszczenie:
        [a)] szkła,
        [b)] schodów.
        # § 2
        # Wynagrodzenie
        1. Port płaci 100 zł miesięcznie.
        2. Zapłata następuje w terminie 14 dni.
        3. HERE
        # § 3
        # Kary umowne
        1. Kary nalicza Port.
        2. Kary nie mogą przekroczyć 20% ceny.
        # § 4
        Umowę sporządzono w dwóch egzemplarzach.
        """;

    private const string Act = """
        # USTAWA
        z dnia 5 maja 2031 r.
        # o latarniach
        Art. 1. 1. Ustawa określa zasady stawiania latarni.
        [2.] Latarnią jest:
        [1)] słup z lampą;
        [2)] lampa na ścianie.
        Art. 2. Latarnik zapala i gasi.
        Art. 2a. Latem latarnik śpi.
        Art. 3. 1. HERE
        [2.] Kto gasi cudzą latarnię, podlega grzywnie.
        Art. 4. Ustawa wchodzi w życie z dniem ogłoszenia.
        """;

    private const string English = """
        # LIGHTHOUSE KEEPING AGREEMENT
        This Agreement is made between the Harbour and the Keeper, and the parties hereby agree to the terms of this Agreement.
        1. Term. This Agreement shall begin on the first of May.
        2. Duties.
        2.1 Lamp. The Keeper shall:
        [(a)] light the lamp; and
        [(b)] put it out.
        2.2 Glass. The Keeper shall clean the glass.
        3. Fees. HERE
        4. Notices. They shall be in writing.
        5. Law. The law of the sea applies to this Agreement.
        """;

    private const string German = """
        # Leuchtturmvertrag
        zwischen dem Hafen und dem Wärter wird folgender Vertrag geschlossen:
        # § 1 Gegenstand
        (1) Der Wärter betreibt das Licht.
        (2) Er hat insbesondere
        [1.] das Licht anzuzünden,
        [2.] es zu löschen.
        # § 2 Vergütung
        (1) Der Hafen zahlt monatlich.
        (2) HERE
        # § 3 Schluss
        Änderungen bedürfen der Schriftform.
        """;

    /// <summary>What the references in a sentence lead to: "address" of this document, "?address" when it is unclear, "!address" when it is missing, "address @ act" elsewhere.</summary>
    private static string Of(string document, string sentence)
    {
        var read = ProvisionTests.Lines(document.Replace("HERE", sentence));
        return string.Join(" | ", read.References().Where(r => read.Blocks[r.Place.Ranges[0].Block] is TextBlock t && t.Text.Contains(sentence)).Select(r => r.State switch
        {
            ReferenceState.Found => r.Address,
            ReferenceState.Missing => "!" + r.Address,
            ReferenceState.Unclear => "?" + r.Address,
            _ => r.Act is null ? r.Address + " @" : $"{r.Address} @ {r.Act}",
        }));
    }

    [Theory]
    [InlineData("Kary określa § 3.", "§ 3")]
    [InlineData("Za czynności z § 1 ust. 2 pkt 3 lit. b) Port płaci osobno.", "§ 1 ust. 2 pkt 3 lit. b")]
    [InlineData("W przypadku, o którym mowa w ust. 2, nalicza się odsetki.", "§ 2 ust. 2")] // what the text leaves out is told
    [InlineData("Stosuje się § 1 ust. 2 pkt 1 i 3 oraz § 3 ust. 1, 2.", "§ 1 ust. 2 pkt 1 | § 1 ust. 2 pkt 3 | § 3 ust. 1 | § 3 ust. 2")]
    [InlineData("Czynności z § 1 ust. 2 pkt 1–3 są płatne.", "§ 1 ust. 2 pkt 1–3")]
    [InlineData("Kary z § 3 niniejszej umowy i § 1 umowy są niezależne.", "§ 3 | § 1")]
    [InlineData("Zgodnie z ust. 2 w § 3 kara jest ograniczona.", "§ 3 ust. 2 | § 3")]
    [InlineData("Z zastrzeżeniem § 2 ust. 1 zdanie drugie zapłata jest ostateczna.", "§ 2 ust. 1")]
    public void In_a_Polish_contract(string sentence, string expected) => Assert.Equal(expected, Of(Contract, sentence));

    [Theory]
    [InlineData("Stosuje się § 9.", "!§ 9")]
    [InlineData("Karę z § 3 ust. 5 płaci Latarnik.", "!§ 3 ust. 5")]
    [InlineData("Mowa o czynnościach z § 1 ust. 2 pkt 4.", "!§ 1 ust. 2 pkt 4")]
    [InlineData("Stosuje się ust. 8.", "!§ 2 ust. 8")]
    [InlineData("Mowa o czynnościach z § 3 ust. 1 pkt 4.", "!§ 3 ust. 1 pkt 4")] // ust. 1 has no points at all
    public void A_reference_to_nothing(string sentence, string expected) => Assert.Equal(expected, Of(Contract, sentence));

    [Theory]
    [InlineData("Stosuje się art. 483 § 1 k.c.", "art. 483 § 1 @ k.c.")]
    [InlineData("Stosuje się art. 483 § 1, 484 § 2 i 473 § 1 kc.", "art. 483 § 1 @ kc | art. 484 § 2 @ kc | art. 473 § 1 @ kc")]
    [InlineData("Na podstawie art. 353 1 kc strony ustalają cenę.", "art. 353¹ @ kc")]
    [InlineData("Na podstawie art. 647(1) § 2 Kodeksu cywilnego za dostawy odpowiada Port.", "art. 647¹ § 2 @ Kodeksu cywilnego")]
    [InlineData("Wykonawca działa zgodnie z art. 7 ustawy Pzp w celu świecenia.", "art. 7 @ ustawy Pzp")]
    [InlineData("Zgodnie z art. 15 ust. 1 ustawy z dnia 11 marca 2004 r. o podatku od towarów i usług, Port jest podatnikiem.", "art. 15 ust. 1 @ ustawy z dnia 11 marca 2004 r. o podatku od towarów i usług")]
    [InlineData("Wzór stanowi załącznik nr 2 do umowy.", "załącznik nr 2 @")] // there is no annex in this file at all
    [InlineData("Świecenie reguluje art. 12.", "art. 12 @")] // a contract made of sections has no articles
    public void Of_another_act(string sentence, string expected) => Assert.Equal(expected, Of(Contract, sentence));

    [Theory]
    [InlineData("Zapłata następuje w ciągu § 5 i 30 dni.", "!§ 5")] // 30 days are no section
    [InlineData("Port płaci 5% ceny, a pkt widokowy jest otwarty.", "")]
    [InlineData("Wykonawca zapłaci za art. papiernicze i ust. kredytowe.", "")]
    public void What_is_no_reference(string sentence, string expected) => Assert.Equal(expected, Of(Contract, sentence));

    [Fact]
    public void A_point_that_names_its_own_number_means_something_else()
    {
        const string polish = "# UMOWA NR 7\n§ 1. Przedmiotem umowy jest świecenie.\n§ 2. Kontrola\n[1.] Latarnik spełnia wymóg zatrudnienia.\n[2.] Port może żądać:\n[1)] dokumentów co do wymogu z pkt 1,\n[2)] wyjaśnień.\n§ 3. Umowa trwa rok.";
        Assert.Equal((ReferenceState.Unclear, "§ 2 ust. 2 pkt 1"), Assert.Single(ProvisionTests.Lines(polish).References()) is var r ? (r.State, r.Address) : default);
        Assert.Equal(ReferenceState.Found, Assert.Single(ProvisionTests.Lines(polish.Replace("z pkt 1", "z niniejszego pkt 1")).References()).State);
    }

    [Theory]
    [InlineData("Latarnik, o którym mowa w art. 2, czyści latarnie określone w art. 1 ust. 2 pkt 2.", "art. 2 | art. 1 ust. 2 pkt 2")]
    [InlineData("Przepisy art. 1–2a stosuje się zimą.", "art. 1–2a")]
    [InlineData("Przepisu ust. 2 nie stosuje się zimą.", "art. 3 ust. 2")]
    [InlineData("w art. 26a:", "?art. 26a")] // and below it what becomes of it in another act
    [InlineData("Latarnik, o którym mowa w ust. 19 części I Karty Morskiej, pływa.", "?ust. 19")]
    [InlineData("Stosuje się art. 2 niniejszej ustawy i art. 4 ustawy.", "art. 2 | art. 4")]
    [InlineData("Stosuje się art. 9.", "!art. 9")]
    [InlineData("Stosuje się art. 2 ustawy – Prawo oświatowe.", "art. 2 @ ustawy – Prawo oświatowe")]
    [InlineData("Stosuje się art. 2 ustawy zmienianej w art. 4 zimą.", "art. 2 @ ustawy zmienianej w art. 4")]
    [InlineData("Stosuje się Kodeks morski oraz przepisy wydane na podstawie art. 2 tej ustawy.", "art. 2 @ tej ustawy")]
    [InlineData("Stosuje się § 1 ust. 2 rozporządzenia Prezesa Rady Ministrów z dnia 5 maja 2030 r. w sprawie latarń.", "§ 1 ust. 2 @ rozporządzenia Prezesa Rady Ministrów z dnia 5 maja 2030 r. w sprawie latarń")]
    public void In_a_Polish_act(string sentence, string expected) => Assert.Equal(expected, Of(Act, sentence));

    [Theory]
    [InlineData("They are due under Section 2.1(b) hereof.", "Clause 2.1(b)")]
    [InlineData("They are due under Sections 2.1(a) and (b), 2.2 and 4.", "Clause 2.1(a) | Clause 2.1(b) | Clause 2.2 | Clause 4")]
    [InlineData("They are due under clause (b) of Section 2.1.", "Clause 2.1(b) | Clause 2.1")]
    [InlineData("They are due under this Agreement and Section 2.2 (Glass) of this Agreement.", "Clause 2.2")]
    [InlineData("They are due under Section 2.1(a) or 2.1(b) of the Indenture, as applicable.", "Section 2.1(a) @ the Indenture | Section 2.1(b) @ the Indenture")]
    [InlineData("They are due under Section 2.7.", "!Section 2.7")]
    [InlineData("They are due under Section 9.", "!Section 9")]
    [InlineData("They are due under Section 13(d) of the Securities Exchange Act of 1934.", "Section 13(d) @ the Securities Exchange Act of 1934")]
    [InlineData("They are due under Section 2.2 of the License Agreement.", "Section 2.2 @ the License Agreement")]
    [InlineData("They are free under 11 U.S.C. § 365(n).", "Section 365(n) @ 11 U.S.C.")]
    [InlineData("The sums are set forth in Exhibit B.", "Exhibit B @")]
    [InlineData("The Keeper cleans each section 30 times.", "")]
    // A list whose end tells which agreement it is about, and one whose end tells nothing of the kind.
    [InlineData("They are due under Section 6.4 (Record Retention), Section 6.5 (Liability; Costs) and Section 6.10 (Orders) of the Separation Agreement apply.", "Section 6.4 @ the Separation Agreement | Section 6.5 @ the Separation Agreement | Section 6.10 @ the Separation Agreement")]
    [InlineData("They are due under Section 6.4 (Costs Net of Taxes) through Section 6.10 (Survival) of the Separation Agreement apply.", "Section 6.4 @ the Separation Agreement | Section 6.10 @ the Separation Agreement")]
    [InlineData("They are due under Section 2.2 (Glass) and Section 6.10 of the Separation Agreement apply.", "?Section 2.2 | Section 6.10 @ the Separation Agreement")]
    [InlineData("They are due under Section 2.2 (Glass) and Section 6.10 (Orders).", "Clause 2.2 | !Section 6.10")]
    // What is "this" stays of this one, and so does what stands before it.
    [InlineData("They are due under this Section 2.1, Section 6.4 (Record Retention) through Section 6.10 (Orders) of the Separation Agreement.", "Clause 2.1 | Section 6.4 @ the Separation Agreement | Section 6.10 @ the Separation Agreement")]
    [InlineData("They are due under Section 2.2 (Glass), this Section 2.1 (Oil) and Section 6.10 (Orders) of the Separation Agreement apply.", "Clause 2.2 | Clause 2.1 | Section 6.10 @ the Separation Agreement")]
    [InlineData("They are due under this Section 2.1 (Oil) and Section 6.10 of the Separation Agreement apply.", "Clause 2.1 | Section 6.10 @ the Separation Agreement")]
    public void In_an_English_contract(string sentence, string expected) => Assert.Equal(expected, Of(English, sentence));

    [Theory]
    [InlineData("Die Vergütung umfasst die Leistungen nach § 1 Abs. 2 Nr. 2.", "§ 1 Abs. 2 Nr. 2")]
    [InlineData("Absatz 1 bleibt unberührt.", "§ 2 Abs. 1")]
    [InlineData("Es gilt § 3 dieses Vertrages.", "§ 3")]
    [InlineData("Es gilt § 8.", "!§ 8")]
    [InlineData("Es gelten die §§ 631 ff. BGB.", "§ 631 @ BGB")]
    [InlineData("Es gilt § 15 Abs. 1 des Umsatzsteuergesetzes.", "§ 15 Abs. 1 @ des Umsatzsteuergesetzes")]
    public void In_a_German_contract(string sentence, string expected) => Assert.Equal(expected, Of(German, sentence));

    [Fact]
    public void Each_tells_where_it_stands_and_what_it_leads_to()
    {
        var document = ProvisionTests.Lines(Contract.Replace("HERE", "Karę z § 3 ust. 2 i § 1 ust. 2 pkt 1–3 płaci Latarnik."));
        var found = document.References();
        Assert.Equal(["§ 3 ust. 2", "§ 1 ust. 2 pkt 1–3"], found.Select(r => r.Place.Text));
        Assert.All(found, r => Assert.Equal("§ 2 ust. 3", r.From?.Address));
        Assert.Equal("2. Kary nie mogą przekroczyć 20% ceny.", Assert.Single(found[0].To).ToText().Trim());
        Assert.Equal(["§ 1 ust. 2 pkt 1", "§ 1 ust. 2 pkt 2", "§ 1 ust. 2 pkt 3"], found[1].To.Select(u => u.Address));
        Assert.Same(found, document.References());
    }

    [Fact]
    public void A_list_goes_on_with_what_its_introduction_names()
    {
        var document = ProvisionTests.Lines("""
            # USTAWA
            z dnia 5 maja 2031 r.
            # o latarniach
            Art. 1. 1. Latarnię stawia się w celu:
            [1)] świecenia;
            [2)] ozdoby;
            [3)] nauki.
            [2.] Zgodę na latarnię stawianą w celu, o którym mowa w ust. 1:
            [1)] pkt 1 – wydaje port;
            [2)] pkt 2 lub 3 – wydaje gmina.
            Art. 2. Ustawa wchodzi w życie z dniem ogłoszenia.
            """);
        Assert.Equal(["art. 1 ust. 1", "art. 1 ust. 1 pkt 1", "art. 1 ust. 1 pkt 2", "art. 1 ust. 1 pkt 3"], document.References().Select(r => r.Address));
        Assert.All(document.References(), r => Assert.Equal(ReferenceState.Found, r.State));
    }

    [Fact]
    public void What_changes_another_act_speaks_of_that_act()
    {
        var document = ProvisionTests.Lines("""
            # USTAWA
            z dnia 5 maja 2031 r.
            # o zmianie ustawy o latarniach
            Art. 1. W ustawie z dnia 3 maja 2029 r. o latarniach wprowadza się następujące zmiany:
            [1)] w art. 2 uchyla się ust. 3;
            [2)] w art. 77 w ust. 1 skreśla się wyraz „latarnik”.
            Art. 2. Ustawa wchodzi w życie z dniem ogłoszenia.
            """);
        Assert.NotEmpty(document.References());
        Assert.All(document.References(), r => Assert.Equal((ReferenceState.Elsewhere, "ustawie z dnia 3 maja 2029 r. o latarniach"), (r.State, r.Act)));
    }

    [Fact]
    public void What_was_left_out_is_not_missing()
    {
        var document = ProvisionTests.Lines(Act.Replace("Latem latarnik śpi.", "(pominięty)").Replace("HERE", "Stosuje się art. 2a ust. 4."));
        Assert.Equal(ReferenceState.Unclear, Assert.Single(document.References()).State);
    }

    [Fact]
    public void Dots_of_a_list_have_no_numbers_to_miss()
    {
        var document = ProvisionTests.Lines(Contract.Replace("2. Kary nie mogą przekroczyć 20% ceny.", "2. Kary nalicza się za:\n[•] ciemność,\n[•] brud.").Replace("HERE", "Kara z § 3 ust. 2 tiret 2 jest stała."));
        Assert.Equal(ReferenceState.Unclear, Assert.Single(document.References()).State);
    }

    [Fact]
    public void A_number_that_was_not_read_as_a_provision_is_not_missing()
    {
        // Two paragraphs were glued together: 2.3 is there, although the tree does not have it.
        var document = ProvisionTests.Lines(English.Replace("clean the glass.", "clean the glass. 2.3 Stairs. The Keeper shall sweep the stairs.").Replace("HERE", "They are due under Section 2.3."));
        Assert.NotEqual(ReferenceState.Missing, Assert.Single(document.References(), r => r.Place.Text == "Section 2.3").State);
    }

    [Fact]
    public void The_number_of_a_provision_is_no_reference_to_it()
    {
        var document = ProvisionTests.Lines("""
            # DISTRIBUTION AGREEMENT
            TABLE OF CONTENTS
            Section 1 Term
            Section 2 Price
            # Section 1 Term
            This Agreement lasts a year, as the parties agree.
            # Section 2 Price
            The price is fixed by Section 1.
            """);
        Assert.Equal("Section 1", Assert.Single(document.References()).Place.Text);
        // A table of contents that became one paragraph.
        Assert.Empty(ProvisionTests.Lines("Section 5.1: The Lamp Section 5.2: The Glass Section 5.3: The Stairs Section 5.4: The Sea").References());
        Assert.Empty(ProvisionTests.Lines("Section 2.1: p Values Section 2.2: Significance Section 2.3: Confidence Section 2.4: Effect Sizes").References());
        Assert.Equal(2, ProvisionTests.Lines("Annex A – Lamps; Annex B – Glass; and Annex C – Stairs").References().Count);
        Assert.Equal(2, ProvisionTests.Lines("Section 5.1 and Section 5.2 tell what the Keeper does.").References().Count);
    }

    [Fact]
    public void In_the_cell_of_a_table()
    {
        var document = new Document
        {
            Format = DocumentFormat.Docx,
            Blocks = [.. ProvisionTests.Lines(Contract.Replace("HERE", "Ceny podaje tabela.")).Blocks, new Table(1, 2, [new(0, 0, "Kara"), new(0, 1, "§ 3 ust. 2 umowy")])],
        };
        var reference = Assert.Single(document.References());
        Assert.Equal((ReferenceState.Found, "§ 3 ust. 2", 1), (reference.State, reference.Address, reference.Place.Ranges[0].Cell));
    }

    [Fact]
    public void A_document_without_provisions_has_references_too()
    {
        var reference = Assert.Single(ProvisionTests.Lines("Pismo w sprawie faktury\nFaktura ma datę według art. 106e ust. 1 ustawy o podatku od towarów i usług.").References());
        Assert.Equal((ReferenceState.Elsewhere, "art. 106e ust. 1", "ustawy o podatku od towarów i usług"), (reference.State, reference.Address, reference.Act));
        Assert.Empty(new Document { Format = DocumentFormat.Docx, Blocks = [] }.References());
    }

    public static TheoryData<string> Hostile =>
    [
        "art. 1, 2, 3, 4, 5, 6, 7, 8, ", "art. 1 ust. 1 pkt 1 ", "art. 1 i ", "ust. 9 ", "§ § § ", "Section 5 of ", "clause (a) of ", "Section 1(a)(b)(c)(d)(e)(f)(g)(h)", "Section 1 (Aa), ", "Section 1 (Aa) and 11 U.S.C. § 5 (Bb), ", "Section 1 (Aa Aa Aa Aa Aa Aa ", "(((((", "Section 1 and (a) or (b) ", "pkt pkt pkt ", "art. 1 ustawy ustawy o ", "art. 1 Aa Ab Ac ",
        "art. 1 w ust. 2 w art. 3 w ", "the Act the Act Section 1 ", "art. 1 – 2 – 3 – ", "zał. nr nr nr ", "art. 99999 ", "art. 1 – 99999 ", "pkt 7–9 ",
    ];

    [Theory, MemberData(nameof(Hostile))]
    public void A_text_made_to_be_slow_is_not(string piece)
    {
        var isEnglish = piece.Contains("ection") || piece.Contains("lause");
        // All in one paragraph, and then in many behind a tree with many provisions.
        foreach (var body in (string[])[string.Concat(Enumerable.Repeat(piece, 2_000_000 / piece.Length)), string.Join('\n', Enumerable.Repeat("Stosuje się " + piece, 20_000))])
        {
            var start = string.Join('\n', Enumerable.Range(1, 3000).Select(i => isEnglish ? $"{i}. Term. The Keeper lights the lamp." : $"Art. {i}. Ustawa ma artykuły."));
            var document = ProvisionTests.Lines((isEnglish ? English : Act) + "\n" + start + "\n" + body);
            document.Provisions();
            var clock = Stopwatch.StartNew();
            var memory = GC.GetAllocatedBytesForCurrentThread();
            Assert.All(document.References(), r => Assert.True(r.Address.Length < 400 && (r.Act?.Length ?? 0) <= 200 && r.Place.Ranges.Count == 1));
            Assert.True(clock.Elapsed < Patience.Seconds(12), $"{piece}: {clock.Elapsed}");
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - memory, 0, 3L << 30);
        }
    }

    [Fact]
    public void In_a_file_from_Word()
    {
        var document = Read(Docx(P("UMOWA NR 1") + P("§ 1. Przedmiotem umowy jest świecenie.") + P("§ 2. Port płaci za świecenie z § 1 umowy.") + P("§ 3. Kary z § 7 umowy nalicza Port.")));
        Assert.Equal([(ReferenceState.Found, "§ 1"), (ReferenceState.Missing, "§ 7")], document.References().Select(r => (r.State, r.Address)));
    }
}
