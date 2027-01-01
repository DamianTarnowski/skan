using Skan.Extensions.AI;

namespace Skan.Tests.Ai;

/// <summary>References that are easily taken for others: to another contract, to an annex, across sections. Each text comes from a review that looked for a wrong answer given as sure.</summary>
public class ReferenceScopeTests
{
    /// <summary>The references of a text, in order: "?" for unclear, "!" for nothing, "@" for another paper; with the first words of where they lead.</summary>
    private static string Of(string text) => string.Join(" | ", ProvisionTests.Lines(text).References().Select(r => r.State switch
    {
        ReferenceState.Found => $"{r.Address} → {string.Join(", ", r.To.Select(u => u.Path))}",
        ReferenceState.Missing => "!" + r.Address,
        ReferenceState.Unclear => "?" + r.Address,
        _ => $"{r.Address} @{r.Act}",
    }));

    [Fact]
    public void A_range_goes_over_the_end_of_a_section() =>
        Assert.Equal("Section 1(a)–2(b) → Section 1(a), Section 1(b), Section 2(a), Section 2(b)", Of("""
            Section 1. The supplier shall:
            [(a)] pack the goods;
            [(b)] store the goods.
            Section 2. The buyer shall:
            [(a)] inspect the goods;
            [(b)] accept the goods.
            Section 3. The cap applies to Sections 1(a) through 2(b).
            """));

    [Fact]
    public void A_range_does_not_go_into_an_annex() =>
        Assert.StartsWith("?Section 1–3", Of("""
            # SERVICE AGREEMENT
            Section 1. The buyer shall pay the price.
            Section 2. Sections 1 through 3 of this Agreement survive termination.
            # Schedule 1
            Section 1. The hourly rate is fixed.
            Section 2. Travel is payable separately.
            Section 3. Taxes are excluded.
            """));

    [Fact]
    public void A_number_stuck_to_the_first_paragraph_is_not_missing() =>
        Assert.DoesNotContain("!", Of("""
            # UMOWA
            § 1. Termin zapłaty określa § 4 ust. 2.
            § 2. Towar dostarcza sprzedawca.
            § 3. Odbioru dokonuje kupujący.
            § 4.1. Wynagrodzenie wynosi 1000 zł.
            [2.] Zapłata następuje w terminie 14 dni.
            """));

    [Theory]
    [InlineData("UMOWA SPRZEDAŻY", "umowy najmu", "§ 1 @umowy najmu")]
    [InlineData("UMOWA NAJMU", "umowy najmu", "§ 1 → § 1")]
    [InlineData("UMOWA SPRZEDAŻY", "umowy", "§ 1 → § 1")]
    [InlineData("UMOWA NR 7", "umowy najmu", "?§ 1")] // it may be this one
    [InlineData("UMOWA NR 7", "niniejszej umowy najmu", "§ 1 → § 1")]
    public void Another_contract_in_Polish(string title, string named, string expected) =>
        Assert.Equal(expected, Of($"# {title}\n§ 1. Przedmiotem umowy jest lokal.\n§ 2. Najemca zachowuje prawa wynikające z § 1 {named}.\n§ 3. Koszty ponosi kupujący."));

    [Theory]
    [InlineData("Kaufvertrag", "des Mietvertrags", "§ 1 @Mietvertrags")]
    [InlineData("Mietvertrag", "des Mietvertrags", "§ 1 → § 1")]
    [InlineData("Kaufvertrag", "des Vertrags", "§ 1 → § 1")]
    [InlineData("Vertrag", "des Mietvertrags", "?§ 1")]
    public void Another_contract_in_German(string title, string named, string expected)
    {
        var found = Of($"# {title}\n§ 1 Gegenstand\nDer Verkäufer verkauft das Grundstück.\n§ 2 Mietverhältnis\nDie Rechte aus § 1 {named} bleiben bestehen.\n§ 3 Kosten\nDer Käufer trägt die Kosten.");
        Assert.Equal(expected, found.Replace("des Mietvertrags", "Mietvertrags"));
    }

    [Theory]
    [InlineData("Schedule 1", "the Agreement", "Section 1 → Section 1")]
    [InlineData("Schedule 1", "this Schedule", "Schedule 1, Section 1 → Schedule 1, Section 1")]
    [InlineData("Schedule 1 – Form of License Agreement", "this Agreement", "Schedule 1, Section 1 → Schedule 1, Section 1")]
    public void An_annex_speaks_of_its_agreement(string annex, string named, string expected) =>
        Assert.Equal(expected, Of($"# SERVICE AGREEMENT\nSection 1. The annual fee is EUR 1000.\nSection 2. The agreement lasts one year.\n# {annex}\nSection 1. Services include maintenance.\nSection 2. The annual fee is payable under Section 1 of {named}.").Split(" | ")[^1]);

    [Fact]
    public void A_part_of_a_treaty_is_said_of_all_its_articles() =>
        Assert.Equal("?art. 1 | ?art. 2", Of("# USTAWA\nArt. 1. Ustawa określa zasady przewozu.\nArt. 2. Przewoźnik prowadzi ewidencję.\nArt. 3. Stosuje się art. 1 i 2 części I Konwencji."));

    [Theory]
    [InlineData("The parties agree that Section 1 (b) applies after delivery.", "?Section 1")]
    [InlineData("The parties agree that Section 1 (c) applies after delivery.", "Section 1 → Section 1")] // there is none, so it is an item of the sentence
    [InlineData("The parties agree that Section 1(b) applies after delivery.", "Section 1(b) → Section 1(b)")]
    public void A_bracket_that_stands_apart(string sentence, string expected) =>
        Assert.Equal(expected, Of($"Section 1. The supplier shall:\n[(a)] deliver the goods;\n[(b)] insure the goods.\nSection 2. {sentence}"));

    [Fact]
    public void A_point_behind_the_number_of_a_sentence() =>
        Assert.Equal("§ 1 Abs. 1 Nr. 2 → § 1 Abs. 1 Nr. 2", Of("""
            # Vertrag
            § 1 Pflichten
            [(1)] Der Lieferant hat folgende Pflichten:
            [1.] die Ware zu liefern;
            [2.] die Ware zu versichern.
            § 2 Haftung
            Die Haftung richtet sich nach § 1 Abs. 1 Satz 1 Nr. 2.
            """));

    [Fact]
    public void The_name_of_a_lease_ends_before_the_next_section() =>
        Assert.Equal("Section 1 @the Lease | Section 2 → Section 2", Of("# SERVICE AGREEMENT\nSection 1. The supplier shall provide maintenance.\nSection 2. The customer shall pay the fee.\nSection 3. Payment is governed by Section 1 of the Lease and Section 2 of this Agreement."));

    [Fact]
    public void A_list_starts_right_after_the_number()
    {
        var document = ProvisionTests.Lines("Section 1. (a) The seller shall deliver the goods. (b) The buyer shall pay the price.\nSection 2. Payment is governed by Section 1(b).\nSection 3. Nothing else is agreed.");
        Assert.Equal("(b) The buyer shall pay the price.", Assert.Single(Assert.Single(document.References()).To).ToText());
        Assert.Equal("(a) The seller shall deliver the goods.", Assert.Single(document.Provisions().Find("Section 1(a)")).ToText());
    }

    [Fact]
    public void What_is_given_cannot_be_changed_and_is_equal_to_its_copy()
    {
        var references = ProvisionTests.Lines("Section 1. The buyer shall pay.\nSection 2. Section 1 survives.\nSection 3. Nothing else is agreed.").References();
        Assert.Throws<NotSupportedException>(() => ((IList<ProvisionReference>)references).Clear());
        Assert.Equal(references[0], references[0] with { To = references[0].To.ToArray() });
        Assert.Equal(ReferenceState.Unclear, new ProvisionReference("Section 7", references[0].Place).State);
    }

    [Fact]
    public async Task The_tool_names_all_of_a_range_but_the_provision_itself()
    {
        var law = ProvisionTests.Lines("Section 1. The buyer shall pay.\nSection 2. The obligations in Sections 1 through 3 survive termination.\nSection 3. The supplier shall maintain insurance.");
        var tool = DocumentTools.For(law).Single(t => t.Name == "read_provision");
        var answer = (await tool.InvokeAsync(new() { ["address"] = "Section 2" }, TestContext.Current.CancellationToken))!.ToString()!;
        Assert.Contains("\"refersTo\":[\"Section 1\",\"Section 3\"]", answer);
    }

    [Fact]
    public void A_section_that_is_named_all_the_time_takes_no_longer_for_it()
    {
        var chapters = string.Concat(Enumerable.Range(1, 3_000).Select(i => $"# Schedule {i}\nSection 1. The prices are fixed.\n"));
        var document = ProvisionTests.Lines("# Chapter 1\nSection 1. The buyer shall pay.\nSection 2. " + string.Concat(Enumerable.Repeat("It is due under Section 1. ", 30_000)) + "\n" + chapters);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(30_000, document.References().Count);
        Assert.True(clock.Elapsed < Patience.Seconds(5), $"{clock.Elapsed}");
    }
}
