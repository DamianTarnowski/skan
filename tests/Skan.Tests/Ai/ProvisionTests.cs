using System.Diagnostics;
using System.Text.Json;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Ai;

public class ProvisionTests
{
    private static Document Doc(params Block[] blocks) => new() { Format = DocumentFormat.Docx, Blocks = blocks };

    /// <summary>Lines as blocks: "# " starts a heading, "[1)] " an item with that mark, "[] " a bullet, everything else is a paragraph.</summary>
    internal static Document Lines(string text) => Doc([.. text.ReplaceLineEndings("\n").Trim().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(Line)]);

    private static Block Line(string line) => line.StartsWith("# ") ? new Heading(line[2..], 2) : line.StartsWith('[') && line.IndexOf("] ") is var end and > 0
        ? new ListItem(line[(end + 2)..]) { Marker = end > 1 ? line[1..end] : null } : new Paragraph(line);

    /// <summary>The addresses of all provisions, "> " before quoted ones. Each has to be found by its own address.</summary>
    internal static string[] Addresses(Document document)
    {
        var tree = document.Provisions();
        Assert.All(tree.All, p => Assert.True(tree.Find(p.Address).Contains(p), $"{p.Address} is not found"));
        return [.. tree.All.Select(p => p.IsQuoted ? "> " + p.Address : p.Address)];
    }

    private static Provision One(Document document, string address) => Assert.Single(document.Provisions().Find(address));

    private const string Act = """
        # USTAWA
        z dnia 5 maja 2031 r.
        # o latarniach
        # Rozdział 1
        # Przepisy ogólne
        Art. 1. 1. Ustawa określa zasady stawiania latarni, o których mowa w art. 7 ust. 2.
        [2.] Latarnią jest:
        [1)] słup z lampą, w tym:
        [a)] z drewna,
        [b)] z żeliwa, jeżeli:
        [] jest malowany,
        [] nie rdzewieje;
        [2)] lampa na ścianie
        – jeżeli świeci po zmroku.
        [2a.] Przepisu ust. 2 nie stosuje się do latarni morskich.
        Art. 2. (uchylony)
        # Rozdział 2
        # Obowiązki
        Art. 3. Latarnik obowiązany jest do:
        [1)] zapalania;
        [2)] gaszenia.
        Art. 3a. Przepis art. 3 pkt 2 stosuje się latem.
        """;

    [Fact]
    public void An_act_is_a_tree_of_what_it_is_cited_by()
    {
        var document = Lines(Act);
        Assert.Equal(
        [
            "rozdział 1", "art. 1", "art. 1 ust. 1", "art. 1 ust. 2", "art. 1 ust. 2 pkt 1", "art. 1 ust. 2 pkt 1 lit. a", "art. 1 ust. 2 pkt 1 lit. b", "art. 1 ust. 2 pkt 1 lit. b tiret 1", "art. 1 ust. 2 pkt 1 lit. b tiret 2",
            "art. 1 ust. 2 pkt 2", "art. 1 ust. 2a", "art. 2", "rozdział 2", "art. 3", "art. 3 pkt 1", "art. 3 pkt 2", "art. 3a",
        ], Addresses(document));
        var tree = document.Provisions();
        Assert.Same(tree, document.Provisions());
        Assert.Equal(["Przepisy ogólne", "Obowiązki"], tree.Roots.Select(r => r.Title));
        var first = tree.All[2];
        Assert.Equal(("rozdział 1, art. 1 ust. 1", "1", ProvisionKind.Paragraph), (first.Path, first.Number, first.Kind));
        Assert.Equal((5, 8, 5), (first.FirstBlock, first.Start, first.LastBlock)); // two units in one block
        Assert.StartsWith("1. Ustawa określa", first.ToText());
        // What follows the list belongs to the paragraph and not to its last point.
        Assert.Equal("2) lampa na ścianie", One(document, "art. 1 ust. 2 pkt 2").ToText());
        Assert.EndsWith("– jeżeli świeci po zmroku.", One(document, "art. 1 ust. 2").ToText());
        Assert.Equal("Point, 2 inside", tree.All[4].ToString());
    }

    [Fact]
    public void An_address_may_be_written_in_many_ways()
    {
        var document = Lines(Act);
        foreach (var address in (string[])["art. 1 ust. 2 pkt 1 lit. b", "Art 1 ust 2 pkt 1 lit b", "ART.1 UST.2 PKT 1 LIT. B", "artykuł 1 ustęp 2 punkt 1 litera b)", "art. 1 ust. 2 pkt 1 lit. b.", "rozdział 1 art. 1 ust. 2 pkt 1 lit. b", "art.1ust.2pkt1lit.b"])
            Assert.Equal("art. 1 ust. 2 pkt 1 lit. b", One(document, address).Address);
        Assert.Equal("art. 1 ust. 2a", One(document, "art. 1 ust. 2a zdanie pierwsze").Address);
        Assert.Equal("art. 1 ust. 2 pkt 1 lit. b tiret 2", One(document, "art. 1 ust. 2 pkt 1 lit. b tiret drugie").Address);
        // Nothing similar is offered instead, and nothing that is only a part of an address.
        foreach (var address in (string[])["art. 7 ust. 2", "art. 1 ust. 9", "pkt 1", "art. 1 pkt 1", "art. 10", "art. 1 ust. 1 pkt 1", "", "art.", "ustawa o latarniach", "art. 1 ust. 1–2", new string('(', 100_000)])
            Assert.Empty(document.Provisions().Find(address));
    }

    [Fact]
    public void A_contract_of_Word_with_numbers_it_counts_itself()
    {
        static string Item(string text, int level) => P(text, $"<w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"5\"/></w:numPr>");
        const string Middle = "<w:jc w:val=\"center\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"5\"/></w:numPr>";
        var numbering = ("word/numbering.xml", Element("w:numbering", """
            <w:abstractNum w:abstractNumId="1"><w:lvl w:ilvl="0"><w:start w:val="1"/><w:numFmt w:val="decimal"/><w:lvlText w:val="§ %1"/></w:lvl>
            <w:lvl w:ilvl="1"><w:start w:val="1"/><w:numFmt w:val="decimal"/><w:lvlText w:val="%2."/></w:lvl><w:lvl w:ilvl="2"><w:start w:val="1"/><w:numFmt w:val="decimal"/><w:lvlText w:val="%3)"/></w:lvl>
            <w:lvl w:ilvl="3"><w:start w:val="1"/><w:numFmt w:val="lowerLetter"/><w:lvlText w:val="%4)"/></w:lvl></w:abstractNum><w:num w:numId="5"><w:abstractNumId w:val="1"/></w:num>
            """));
        var document = Read(Docx(P("UMOWA NAJMU") + P("zawarta w Gdyni między Anną Nowak a spółką Latarnia, zwanymi dalej Stronami.") + P("Przedmiot umowy", Middle) + Item("Wynajmujący oddaje lokal do używania.", 1)
            + Item("Lokal składa się z:", 1) + Item("dwóch pokoi;", 2) + Item("kuchni, w której jest:", 2) + Item("piec,", 3) + Item("zlew.", 3) + Item("Najemca zna stan lokalu.", 1)
            + P("Czynsz", Middle) + Item("Czynsz wynosi 1200 zł.", 1) + Item("Płatny jest do dnia, o którym mowa w § 1 ust. 2.", 1), numbering));
        Assert.Equal(["§ 1", "§ 1 ust. 1", "§ 1 ust. 2", "§ 1 ust. 2 pkt 1", "§ 1 ust. 2 pkt 2", "§ 1 ust. 2 pkt 2 lit. a", "§ 1 ust. 2 pkt 2 lit. b", "§ 1 ust. 3", "§ 2", "§ 2 ust. 1", "§ 2 ust. 2"], Addresses(document));
        Assert.Equal(["Przedmiot umowy", "Czynsz"], document.Provisions().Roots.Select(r => r.Title));
        Assert.Equal("1. Czynsz wynosi 1200 zł.", One(document, "§2 ustęp 1").ToText().Trim());
    }

    [Fact]
    public void A_contract_in_a_PDF_with_sections_in_the_middle()
    {
        static string Middle(string text) => new string(' ', 60) + text;
        var document = Assert.IsType<ReadResult.Done>(Document.Read(SamplePdf.Make(
        [
            ["UMOWA O DZIEŁO", "", "zawarta dnia 3 marca 2031 r. w Sopocie między Janem Polnym a Ewą Leśną, którzy", "postanawiają co następuje, i oświadczają, że się znają.", "", Middle("§ 1"), "", "1. Wykonawca maluje obraz latarni morskiej, zgodnie ze szkicem, o którym mowa",
                "w § 2 ust. 1 pkt 1, w terminie do końca maja.", "2. Obraz ma być:", "1) olejny;", "2) większy od drzwi.", "", Middle("§ 2"), "", "1. Zamawiający dostarcza:"],
            ["1) szkic;", "2) ramę.", "2. Wynagrodzenie wynosi 5000 zł i jest płatne po odbiorze obrazu.", "", Middle("§ 3"), "", "Zmiany umowy wymagają formy pisemnej."],
        ]))).Document;
        Assert.Equal(["§ 1", "§ 1 ust. 1", "§ 1 ust. 2", "§ 1 ust. 2 pkt 1", "§ 1 ust. 2 pkt 2", "§ 2", "§ 2 ust. 1", "§ 2 ust. 1 pkt 1", "§ 2 ust. 1 pkt 2", "§ 2 ust. 2", "§ 3"], Addresses(document));
        var over = One(document, "§ 2 ust. 1");
        Assert.Equal((1, 2), (over.Page, over.LastPage));
        Assert.Equal([1, 2], over.Areas.Select(a => a.Page).Distinct());
    }

    [Fact]
    public void An_English_contract_known_by_numbers_alone()
    {
        var document = Lines("""
            # LEASE AGREEMENT
            # 1. Definitions
            1.1 In this Agreement the following words have the meanings given below, unless Clause 2.2 says otherwise.
            1.2 "Lighthouse" means the tower at the end of the pier and everything in it that shines.
            # 2. Rent
            2.1 The Tenant shall pay the rent on the first day of each month, without any deduction.
            2.2 The rent is not due when:
            (a) the lamp is broken; or
            (b) the Landlord:
            (i) is away for a month; or
            (ii) has locked the door.
            2.3 Interest runs from the day after the day on which the rent is due.
            """);
        Assert.Equal(["Clause 1", "Clause 1.1", "Clause 1.2", "Clause 2", "Clause 2.1", "Clause 2.2", "Clause 2.2(a)", "Clause 2.2(b)", "Clause 2.2(b)(i)", "Clause 2.2(b)(ii)", "Clause 2.3"], Addresses(document));
        Assert.Equal("Rent", One(document, "2").Title);
        foreach (var address in (string[])["2.2(b)(i)", "Section 2.2(b)(i)", "clause 2.2 (b) (i)", "cl. 2.2(B)(I)"]) Assert.Equal("Clause 2.2(b)(i)", One(document, address).Address);
    }

    [Fact]
    public void Articles_and_schedules_in_English()
    {
        var document = Lines("""
            # ARTICLE I
            # The Lamp
            Section 1.1 The lamp burns from dusk till dawn.
            Section 1.2 The keeper shall:
            (a) light it; and
            (b) put it out, as Section 1.1 requires.
            # ARTICLE II
            # The Keeper
            Section 2.1 The keeper lives in the tower.
            # Schedule 1
            # Working hours
            1. The keeper sleeps by day.
            2. Nobody wakes the keeper.
            """);
        Assert.Equal(["Article I", "Section 1.1", "Section 1.2", "Section 1.2(a)", "Section 1.2(b)", "Article II", "Section 2.1", "Schedule 1", "Schedule 1, paragraph 1", "Schedule 1, paragraph 2"], Addresses(document));
        Assert.Equal("Section 1.2(b)", One(document, "sec 1.2(b)").Address);
        Assert.Equal("The Keeper", One(document, "Article 2").Title);
        Assert.Equal("Working hours", One(document, "Schedule 1").Title);
        Assert.Equal("Schedule 1, paragraph 2", One(document, "schedule 1, paragraph 2").Address);
    }

    [Fact]
    public void German_paragraphs()
    {
        var document = Lines("""
            # § 1 Leuchtturm
            (1) Der Leuchtturm und das Licht gehören der Stadt.
            (2) Die Lampe ist nicht zu löschen, wenn
            1. der Wärter schläft oder
            2. das Meer
            a) ruhig ist oder
            b) nicht zu sehen ist.
            # § 2 Wärter
            Der Wärter wohnt nach § 1 Abs. 2 im Turm.
            """);
        Assert.Equal(["§ 1", "§ 1 Abs. 1", "§ 1 Abs. 2", "§ 1 Abs. 2 Nr. 1", "§ 1 Abs. 2 Nr. 2", "§ 1 Abs. 2 Nr. 2 Buchst. a", "§ 1 Abs. 2 Nr. 2 Buchst. b", "§ 2"], Addresses(document));
        Assert.Equal("§ 1 Abs. 2 Nr. 2 Buchst. b", One(document, "Paragraph 1 Absatz 2 Satz 1 Nummer 2 Buchstabe b").Address);
    }

    [Fact]
    public void Quoted_provisions_belong_to_the_one_that_quotes_them()
    {
        var document = Lines("""
            # USTAWA
            o zmianie ustawy o latarniach
            Art. 1. W ustawie z dnia 5 maja 2031 r. o latarniach wprowadza się następujące zmiany:
            [1)] art. 5 otrzymuje brzmienie:
            „Art. 5. 1. Latarnik zwany „strażnikiem” mieszka w wieży.
            [2.] Strażnik:
            [1)] nie śpi;
            [2)] nie śpiewa.”;
            [2)] w art. 7 ust. 3 otrzymuje brzmienie: „3. Lampę gasi się o świcie.”;
            [3)] uchyla się art. 9.
            Art. 2. Ustawa wchodzi w życie z dniem ogłoszenia.
            """);
        Assert.Equal(["art. 1", "art. 1 pkt 1", "> art. 5", "> art. 5 ust. 1", "> art. 5 ust. 2", "> art. 5 ust. 2 pkt 1", "> art. 5 ust. 2 pkt 2", "art. 1 pkt 2", "> ust. 3", "art. 1 pkt 3", "art. 2"], Addresses(document));
        Assert.Equal("art. 1 pkt 1, „art. 5 ust. 2”", One(document, "art. 5 ust. 2").Path);
        // The provision of this act comes before one of the same address that is only quoted.
        var both = Lines(string.Join('\n', document.Blocks.OfType<TextBlock>().Select(b => (b is ListItem { Marker: var m } ? $"[{m}] " : "") + b.Text)).Replace("Art. 5.", "Art. 2.")).Provisions().Find("art. 2");
        Assert.Equal([true, false], both.Select(p => p.IsQuoted).Order().Reverse());
        Assert.False(both[0].IsQuoted);
    }

    [Fact]
    public void Pages_and_notes_do_not_end_a_provision()
    {
        var document = Doc(new Paragraph("Art. 1. Latarnia świeci:") { Page = 1 }, new ListItem("zimą, gdy jest") { Marker = "1)", Page = 1 }, new Paragraph("1) Zima trwa do marca.") { Page = 1, Role = BlockRole.Footnote },
            new Paragraph("Dziennik – 2 –") { Page = 2, Role = BlockRole.PageHeader }, new Paragraph("ciemno;") { Page = 2 }, new ListItem("latem.") { Marker = "2)", Page = 2 }, new Paragraph("Art. 2. Ustawa się kończy.") { Page = 2 });
        Assert.Equal(["art. 1", "art. 1 pkt 1", "art. 1 pkt 2", "art. 2"], Addresses(document));
        var first = One(document, "art. 1 pkt 1");
        Assert.Equal((1, 4, 1, 2), (first.FirstBlock, first.LastBlock, first.Page, first.LastPage));
        Assert.Null(document.Provisions().At(2));
        Assert.Equal("art. 1 pkt 1", document.Provisions().At(4, 3)!.Address);
        Assert.Null(document.Provisions().At(100));
    }

    [Fact]
    public void Annexes_and_the_same_address_twice()
    {
        var document = Lines("""
            # REGULAMIN
            § 1. Regulamin określa zasady zwiedzania latarni. Cennik jest w załączniku nr 1.
            § 2. 1. Bilet kupuje się w kasie.
            [2.] Dzieci wchodzą bez biletu.
            Załącznik nr 1 do regulaminu
            # Cennik
            § 1. Bilet kosztuje 10 zł.
            § 2. Bilet ulgowy kosztuje 5 zł.
            Załącznik nr 2
            [1.] Latarnię zamyka się o zmroku.
            [2.] Pies czeka na dole.
            """);
        var found = document.Provisions().Find("§ 2");
        Assert.Equal(["§ 2", "załącznik nr 1 § 2"], found.Select(p => p.Address));
        Assert.Equal("załącznik nr 1, § 2", found[1].Path);
        Assert.Equal("Cennik", One(document, "załącznik nr 1").Title);
        Assert.Equal("załącznik nr 2 ust. 2", One(document, "Załącznik 2 ust. 2").Address);
        Assert.Equal(2, document.Provisions().Find("§ 1").Count);
    }

    [Theory]
    [InlineData("# Lista\n[1.] mleko\n[2.] chleb\n[3.] masło i sól do zupy, o której mowa w art. 5 książki kucharskiej\n[a)] drobna\n[b)] gruba")]
    [InlineData("# 1 Introduction\nWe measure lamps, and Section 2 says how they were measured by us and by others.\n# 2 Methods\n# 2.1 Data\nThe data come from forty towers that stand by the sea, and we thank those who keep them.\n# 2.2 Models\nWe follow Section 2.1 and fit a line to it, which is good enough for most of the towers here.\n# 3 Results\nThey shine.")]
    [InlineData("Dzień dobry,\nw nawiązaniu do § 5 ust. 2 umowy proszę o odpowiedź.\n§ 5 ust. 2 mówi, że termin minął.\nArt. 7 ust. 1 też.\nPozdrawiam")]
    [InlineData("Contents\nSection 1: Lamps\nSection 2: Towers\nSection 3: Keepers")]
    public void A_document_of_another_kind_has_none(string text)
    {
        var document = Lines(text);
        Assert.True(document.Provisions().IsEmpty);
        Assert.Empty(document.Provisions().Roots);
        Assert.Empty(document.Provisions().Find("§ 5"));
        Assert.All(document.Chunks(new() { IncludeAddress = true }), c => Assert.Null(c.Address));
    }

    [Fact]
    public void Raised_numbers_and_numbers_of_footnotes()
    {
        var raised = new TextSpan(6, 1, TextStyle.Superscript);
        var document = Doc(new Paragraph("Art. 1. Latarnie są wysokie."), new Paragraph("Art. 11. Wieże są jeszcze wyższe.") { Spans = [raised] }, new Paragraph("Art. 2.4) 1. Lampy są jasne; 2.5) Knoty są z lnu.") { Spans = [new(7, 2, TextStyle.Superscript), new(31, 2, TextStyle.Superscript)] },
            new Paragraph("Art. 3–5. (pominięte)"), new Paragraph("Art. 6. Koniec."));
        Assert.Equal(["art. 1", "art. 1¹", "art. 2", "art. 2 ust. 1", "art. 2 ust. 2", "art. 3–5", "art. 6"], Addresses(document));
        foreach (var address in (string[])["art. 1¹", "art. 1^1", "art. 1(1)"]) Assert.Equal("art. 1¹", One(document, address).Address);
        Assert.Empty(document.Provisions().Find("art. 11"));
    }

    [Fact]
    public void What_is_repealed_together_is_one_provision()
    {
        var document = Lines("""
            Art. 1. 1. Latarnia nie gaśnie w nocy.
            [2–4.] (uchylone)
            [5.] Latarnik ma:
            [1)] czapkę;
            [2–3)] (uchylone)
            [4)] płaszcz.
            Art. 2. Latarnia ma drzwi.
            Art. 3–40. (pominięte)
            Art. 41. Latarnia ma okno.
            Art. 41a–41f. (uchylone)
            Rozdział 2
            Zmiany w przepisach Art. 42–43. (pominięte)
            Art. 44. Latarnia ma dach.
            § 1. Dach jest czerwony.
            § 2-3. (uchylone)
            § 4. Dach nie przecieka.
            Art. 45. Do latarni morskich nie stosuje się przepisów o domach.
            Art. 46–48 stosuje się do latarni, które stoją nad morzem i świecą.
            Art. 46–99999999999. (uchylone)
            Art. 46–999999. (uchylone)
            """);
        Assert.Equal(["art. 1", "art. 1 ust. 1", "art. 1 ust. 2–4", "art. 1 ust. 5", "art. 1 ust. 5 pkt 1", "art. 1 ust. 5 pkt 2–3", "art. 1 ust. 5 pkt 4", "art. 2", "art. 3–40", "art. 41", "art. 41a–41f", "rozdział 2", "art. 42–43", "art. 44",
            "art. 44 § 1", "art. 44 § 2–3", "art. 44 § 4", "art. 45", "art. 46–999999"], Addresses(document));
        foreach (var address in (string[])["art. 3–40", "art. 3-40", "Art. 3 – 40", "art. 3", "art. 17", "art. 17a", "art. 40"]) Assert.Equal("art. 3–40", One(document, address).Address);
        Assert.Equal("art. 41", One(document, "art. 41").Address);
        Assert.Equal("art. 41a–41f", One(document, "art. 41c").Address);
        Assert.Equal("art. 1 ust. 2–4", One(document, "art. 1 ust. 3").Address);
        Assert.Equal("art. 1 ust. 5 pkt 2–3", One(document, "art. 1 ust. 5 pkt 2").Address);
        Assert.Equal("Art. 2. Latarnia ma drzwi.", One(document, "art. 2").ToText());
        foreach (var address in (string[])["art. 41g", "art. 3–39", "art. 17 ust. 1", "art. 1 ust. 1–2", "art. 3–"]) Assert.Empty(document.Provisions().Find(address));
    }

    [Fact]
    public void Chunks_say_which_provisions_they_hold()
    {
        static int Words(string text) => text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;
        static string Many(int count) => "Słowo nie " + string.Join(' ', Enumerable.Repeat("słowo", count - 2)) + ".";
        var document = Lines($"Art. 1. {Many(12)}\nArt. 2. {Many(18)}\nArt. 3. 1. {Many(20)}\n[2.] {Many(25)}\n[3.] {Many(20)}\nArt. 4. {Many(5)}");
        var options = new ChunkOptions { MaxTokens = 40, MinTokens = 5, CountTokens = Words };
        var chunks = document.Chunks(options);
        Assert.Equal([("art. 1", "art. 2"), ("art. 3 ust. 1", "art. 3 ust. 1"), ("art. 3 ust. 2", "art. 3 ust. 2"), ("art. 3 ust. 3", "art. 4")], chunks.Select(c => (c.Address, c.LastAddress)));
        var told = document.Chunks(options with { IncludeAddress = true });
        Assert.Contains(told, c => c.Text.StartsWith("art. 3 ust. 2\n\n2. Słowo nie"));
        Assert.All(told, c => Assert.StartsWith(c.Address!, c.Text));
        Assert.All(told, c => Assert.InRange(c.Tokens, 1, 40));
        Assert.All(told, c => Assert.True(c.Repeated > 0));
        // In a paragraph longer than a chunk each part says where it is.
        var parts = Lines($"Art. 1. {Many(12)}\nArt. 2. 1. Tak.\n[2.] {string.Join(' ', Enumerable.Repeat(Many(9), 12))}").Chunks(options);
        Assert.True(parts.Count(c => c.Address == "art. 2 ust. 2" && c.LastAddress == "art. 2 ust. 2") >= 2);
    }

    [Fact]
    public void An_article_that_fits_is_not_torn()
    {
        static string Many(int count) => "The " + string.Join(' ', Enumerable.Repeat("word", count - 1)) + ".";
        var document = Lines($"Article 1. {Many(20)}\nArticle 2. It has:\n(a) {Many(10)}\n(b) {Many(10)}\nArticle 3. {Many(3)}");
        var options = new ChunkOptions { MaxTokens = 40, MinTokens = 5, CountTokens = t => t.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Length };
        Assert.Equal(["Article 1", "Article 2"], document.Chunks(options).Select(c => c.Address));
        Assert.Equal("Article 3", document.Chunks(options)[1].LastAddress);
        Assert.Contains(document.Chunks(options with { KeepProvisions = false }), c => c.Text.Contains("Article 1.") && c.Text.Contains("Article 2."));
    }

    [Fact]
    public void A_quotation_says_which_provision_it_is_in()
    {
        var document = Lines(Act);
        var tree = document.Provisions();
        Assert.Equal("art. 1 ust. 2 pkt 1 lit. a", tree.At(Assert.Single(document.Locate("z drewna")))!.Address);
        Assert.Equal("art. 1 ust. 2 pkt 1", tree.At(Assert.Single(document.Locate("z drewna, b) z żeliwa")))!.Address);
        Assert.Equal("art. 1 ust. 1", tree.At(Assert.Single(document.Locate("zasady stawiania latarni")))!.Address);
        Assert.Null(tree.At(Assert.Single(document.Locate("z dnia 5 maja 2031 r."))));
        // Over the end of an article there is no address but the chapter.
        Assert.Equal(ProvisionKind.Chapter, tree.At(Assert.Single(document.Locate("latarni morskich. Art. 2.")))!.Kind);
    }

    [Fact]
    public void The_tree_as_JSON()
    {
        using var json = JsonDocument.Parse(Lines(Act).Provisions().ToJson());
        var chapter = json.RootElement.GetProperty("provisions")[0];
        Assert.Equal(("chapter", "1", "Przepisy ogólne"), (chapter.GetProperty("kind").GetString(), chapter.GetProperty("number").GetString(), chapter.GetProperty("title").GetString()));
        var paragraph = chapter.GetProperty("children")[0].GetProperty("children")[0];
        Assert.Equal(("art. 1 ust. 1", "rozdział 1, art. 1 ust. 1", 5, 8), (paragraph.GetProperty("address").GetString(), paragraph.GetProperty("path").GetString(), paragraph.GetProperty("firstBlock").GetInt32(), paragraph.GetProperty("start").GetInt32()));
        Assert.Equal("{\"skanProvisions\":1,\"provisions\":[]}", Doc().Provisions().ToJson());
    }

    public static TheoryData<string> Hostile => ["points", "restarts", "articles", "same", "nested", "dotted", "long", "quotes", "inside", "brackets", "contents", "ranges", "annexes", "chapters", "spans"];

    [Theory, MemberData(nameof(Hostile))]
    public void A_text_made_to_be_slow_is_not(string kind)
    {
        var clock = Stopwatch.StartNew();
        var memory = GC.GetAllocatedBytesForCurrentThread();
        var document = Doc(Slow(kind, 300_000));
        var tree = document.Provisions();
        var deepest = 0;
        var isRight = true;
        foreach (var unit in tree.All)
        {
            var depth = 0;
            for (var above = unit; above is not null; above = above.Parent) depth++;
            deepest = Math.Max(deepest, depth);
            isRight &= unit.LastBlock > unit.FirstBlock || unit.LastBlock == unit.FirstBlock && unit.End >= unit.Start;
        }
        Assert.InRange(deepest, 0, 20);
        Assert.True(isRight);
        Assert.True(tree.Find("art. 1").Count <= tree.Count);
        Assert.NotEmpty(tree.ToJson());
        Assert.True(clock.Elapsed < Patience.Seconds(12), $"{kind}: {clock.Elapsed}");
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - memory, 0, 3L << 30);
    }

    [Theory, InlineData("points"), InlineData("restarts"), InlineData("articles"), InlineData("quotes"), InlineData("inside"), InlineData("chapters")]
    public void Chunks_of_a_text_made_to_be_slow(string kind)
    {
        var clock = Stopwatch.StartNew();
        var chunks = Doc(Slow(kind, 40_000)).Chunks(new() { IncludeAddress = true });
        Assert.All(chunks, c => Assert.InRange(c.Tokens, 1, 512));
        Assert.Contains(chunks, c => c.Address is not null);
        Assert.True(clock.Elapsed < Patience.Seconds(12), $"{kind}: {clock.Elapsed}");
    }

    private static Block[] Slow(string kind, int many)
    {
        static IEnumerable<Block> Start() => [new Paragraph("Art. 1. Ustawa nie jest krótka i ma się dobrze:"), new Paragraph("Art. 2. Ustawa ma:")];
        return kind switch
        {
            "points" => [.. Start(), .. Enumerable.Range(1, many).Select(i => new ListItem("x;") { Marker = i + ")" })],
            "restarts" => [.. Start(), .. Enumerable.Range(0, many).Select(i => new ListItem(i % 2 == 0 ? "x:" : "y") { Marker = i % 3 == 0 ? "1." : i % 3 == 1 ? "1)" : "a)" })],
            "articles" => [.. Enumerable.Range(1, many).Select(i => new Paragraph($"Art. {i}. X."))],
            "same" => [.. Enumerable.Range(1, many).Select(_ => new Paragraph("Art. 1. X."))],
            "nested" => [.. Start(), .. Enumerable.Range(0, many / 3).Select(i => new ListItem("x:") { Marker = (i % 4) switch { 0 => "1.", 1 => "1)", 2 => "a)", _ => "(1)" } })],
            "dotted" => [new Paragraph(string.Join('.', Enumerable.Repeat("1", 1_000_000)) + " x"), .. Enumerable.Range(1, many).Select(i => new Paragraph($"1.{i}. The tenant shall pay the rent and the landlord shall take it."))],
            "long" => [.. Start(), new Paragraph(new string('1', 5_000_000)), new Paragraph("Art. " + new string('I', 5_000_000)), new Paragraph(new string(' ', 5_000_000) + "Art. 3. x")],
            "quotes" => [.. Start(), .. Enumerable.Range(0, many).Select(i => new Paragraph("„Art. 5. „§ 1. x:"))],
            "inside" => [.. Start(), new Paragraph(string.Concat(Enumerable.Range(1, many).Select(i => $"x; {i})1) ")))],
            "brackets" => [.. Start(), new Paragraph(string.Concat(Enumerable.Repeat(": „", 1_000_000))), new Paragraph(new string('„', 3_000_000)), new Paragraph(string.Concat(Enumerable.Repeat(")1)", 1_000_000)))],
            "contents" => [.. Enumerable.Range(0, many).Select(i => new Paragraph(i % 2 == 0 ? "Spis treści" : $"Art. {i}. X."))],
            "ranges" => [.. Start(), .. Enumerable.Range(0, many).Select(i => new Paragraph($"Art. {2 * i + 3}–{2 * i + 4}. (uchylone)")), new Paragraph(string.Concat(Enumerable.Repeat("x Art. 1–2. (uchylone) ", many)))],
            "annexes" => [.. Start(), .. Enumerable.Range(0, many).Select(i => new Paragraph(i % 2 == 0 ? $"Załącznik nr {i}" : "x"))],
            "chapters" => [.. Start(), .. Enumerable.Range(0, many).SelectMany(i => (Block[])[new Heading($"Rozdział {i}", 1), new Paragraph($"Art. {i + 3}. X.")])],
            _ => [.. Start(), new Paragraph(new string('x', many) + string.Concat(Enumerable.Repeat(": „", 1000))) { Spans = [.. Enumerable.Range(0, many).Select(i => new TextSpan(i, 1, i % 2 == 0 ? TextStyle.Superscript : TextStyle.Bold))] }],
        };
    }
}
