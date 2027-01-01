using System.Diagnostics;
using System.Text;
using Skan.Tests.Pdf;

namespace Skan.Tests.Ai;

/// <summary>Contracts as they are really printed. Each case stands for some that were found among 255 English ones; the texts are made up.</summary>
public class ContractTests
{
    private static readonly Func<string, Document> Lines = ProvisionTests.Lines;
    private static readonly Func<Document, string[]> Addresses = ProvisionTests.Addresses;

    private const string Preamble = """
        # LIGHTHOUSE KEEPING AGREEMENT
        This Agreement is made between the Harbour and the Keeper, and the parties hereby agree that each party shall keep the terms of this Agreement and the schedules hereto.

        """;

    [Fact]
    public void Clauses_with_one_number_are_enough()
    {
        var document = Lines(Preamble + """
            1. Term. This Agreement shall begin on the first of May and run for two years.
            2.LAMP AND OIL
            The Harbour shall deliver the oil before the first of each month.
            3. Duties. The Keeper shall:
            (a) light the lamp at dusk; and
            (b) put it out at dawn.
            4. Notices. Notices under Section 3(b) shall be in writing.
            """);
        Assert.Equal(["Clause 1", "Clause 2", "Clause 3", "Clause 3(a)", "Clause 3(b)", "Clause 4"], Addresses(document));
        Assert.Equal("Clause 3(b)", Assert.Single(document.Provisions().Find("Section 3(b)")).Address);
    }

    [Fact]
    public void The_same_numbers_in_another_paper_are_none()
    {
        // No word in it is one of a contract.
        var document = Lines("""
            # HOW TO KEEP A LIGHTHOUSE
            1. Light the lamp at dusk and look whether it burns well.
            2. Write the hour into the book on the table.
            3. Put the lamp out at dawn and clean the glass.
            4. Go to sleep.
            """);
        Assert.Equal(0, document.Provisions().Count);
    }

    [Fact]
    public void Sections_lie_in_articles_with_Roman_numbers()
    {
        var document = Lines(Preamble + """
            ARTICLE I
            THE LAMP
            1.1 Light. The Keeper shall light the lamp.
            1.2 Oil. The Harbour shall deliver the oil.
            ARTICLE II
            MONEY
            2.1 Wage. The Harbour shall pay the wage.
            2.2 Interest. No interest is due.
            """);
        foreach (var number in (string[])["1.1", "1.2", "2.1", "2.2"]) Assert.EndsWith(number, Assert.Single(document.Provisions().Find("Section " + number)).Address);
        Assert.StartsWith("2.2 Interest.", Assert.Single(document.Provisions().Find("Section 2.2")).ToText());
    }

    [Theory]
    [InlineData("ARTICLE I THE LAMP 1.1 Light. The Keeper shall light the lamp.", "ARTICLE II MONEY 2.1 Wage. The Harbour shall pay it.")]
    [InlineData("1. THE LAMP 1.1 Light. The Keeper shall light the lamp.", "2. MONEY 2.1 Wage. The Harbour shall pay it.")]
    public void A_title_may_have_its_first_clause_in_the_same_paragraph(string first, string second)
    {
        var document = Lines($"{Preamble}\n{first}\n1.2 Oil. The Harbour shall deliver the oil.\n{second}\n2.2 Interest. No interest is due.\n3. END");
        var tree = document.Provisions();
        foreach (var number in (string[])["1.1", "1.2", "2.1", "2.2"]) Assert.StartsWith(number, Assert.Single(tree.Find("Section " + number)).ToText());
        Assert.DoesNotContain("Wage", tree.Find(first.StartsWith('1') ? "Clause 2" : "Article II")[0].Title ?? "");
    }

    [Fact]
    public void A_reference_in_a_title_does_not_part_it()
    {
        var document = Lines(Preamble + """
            1. Oil as in Section 1.1 Above. The Harbour shall deliver the oil.
            2. Wage. The Harbour shall pay it.
            3. Interest. No interest is due.
            """);
        Assert.Equal(["Clause 1", "Clause 2", "Clause 3"], Addresses(document));
    }

    [Fact]
    public void Contents_in_a_table_do_not_take_the_numbers_from_the_text()
    {
        // The numbers of the contents are in cells, and the first "1." of a paragraph is the clause itself. It comes again in the schedule.
        var longer = " It shall be done with care, at the right hour, in every weather, and by nobody else than the Keeper, who shall write into the book of the lighthouse what was done and when.";
        var text = Lines($"""
            {Preamble}
            TABLE OF CONTENTS
            1. Lamp.{longer}
            2. Oil.{longer}
            3. Wage.{longer}
            4. Notices.{longer}
            SCHEDULE A
            1. One lamp of brass.
            2. Two cans of oil.
            """);
        Assert.Equal(["Clause 1", "Clause 2", "Clause 3", "Clause 4"], Addresses(text)[..4]);
    }

    /// <summary>A page whose paragraphs have their numbers far out in the margin.</summary>
    private static Document Hanging(params (string Number, string[] Lines)[] clauses)
    {
        var (page, y) = (new StringBuilder(), 740.0);
        foreach (var (number, lines) in clauses)
        {
            if (number.Length > 0) page.Append(PdfBuilder.At(72, y, number));
            foreach (var line in lines) { page.Append(PdfBuilder.At(180, y, line)); y -= 12; }
            y -= 12;
        }
        return Assert.IsType<ReadResult.Done>(Document.Read(PdfBuilder.OnePage(page.ToString()))).Document;
    }

    private static string Shown(Document document) => string.Join("\n", document.Blocks.OfType<TextBlock>().Select(b => b is ListItem { Marker: { } marker } ? $"{marker} {b.Text}" : b.Text));

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Numbers_that_hang_in_the_margin_stay_with_their_clauses(int count)
    {
        (string, string[])[] clauses =
        [
            ("1.1", ["The Keeper shall light the lamp at dusk and", "shall put it out at dawn on every day of the", "year, whatever the weather is."]),
            ("1.2", ["The Harbour shall deliver the oil before the", "first day of each month, in cans of brass, and", "shall take the empty ones back."]),
            ("(a)", ["The cans are the property of the Harbour and", "the Keeper shall not sell them."]),
            ("(b)", ["Nobody shall cook with the oil of the lamp, at", "any hour of the day or of the night."]),
            ("1.3", ["The wage is due on the last day of each month", "and shall be paid in coins that are in use in", "the town on that day."]),
        ];
        Assert.Equal(string.Join("\n", clauses[..count].Select(c => $"{c.Item1} {string.Join(' ', c.Item2)}")), Shown(Hanging(clauses[..count])));
    }

    [Fact]
    public void Numbers_of_lines_in_the_margin_are_not_put_into_the_text()
    {
        string[] text = ["The keeper lights the lamp at dusk and", "puts it out at dawn on every day of the", "year, whatever the weather is, and then", "sleeps until noon, when the oil comes up", "the hill on the back of a small donkey.", "Nobody else has ever seen the donkey on", "its way, but the cans are there at noon."];
        var page = string.Concat(text.Select((line, i) => PdfBuilder.At(72, 740 - 12 * i, $"{i + 1}") + PdfBuilder.At(180, 740 - 12 * i, line)));
        Assert.Contains("at dusk and puts it out at dawn on every day of the year, whatever", Shown(Assert.IsType<ReadResult.Done>(Document.Read(PdfBuilder.OnePage(page))).Document));
    }

    [Theory]
    [InlineData("1. A 1.1 ")]
    [InlineData("1.1 A ")]
    [InlineData("ARTICLE I 1.1 B ")]
    [InlineData("1. ")]
    public void Titles_made_to_be_slow_are_not(string again)
    {
        var line = new StringBuilder();
        while (line.Length < 300) line.Append(again);
        var text = new StringBuilder(Preamble);
        while (text.Length < 2_000_000) text.Append(line).Append('\n');
        var document = Lines(text.ToString());
        var watch = Stopwatch.StartNew();
        _ = document.Provisions().Count;
        Assert.True(watch.Elapsed < Patience.Seconds(20), $"{watch.Elapsed} for {again}");
    }

    [Fact]
    public void Thousands_of_numbers_in_the_margin_take_no_time()
    {
        // All rows nearly on the same height, so that each number could belong to each of them.
        var page = new StringBuilder("BT /F1 1 Tf ");
        for (var i = 0; i < 6_000; i++) page.Append(System.Globalization.CultureInfo.InvariantCulture, $"1 0 0 1 20 {700 - i * 0.01:0.00} Tm (1.{i % 900}) Tj 1 0 0 1 {300 + i % 7} {700 - i * 0.01:0.00} Tm (word) Tj ");
        var file = PdfBuilder.OnePage(page.Append("ET").ToString());
        var watch = Stopwatch.StartNew();
        _ = Document.Read(file);
        Assert.True(watch.Elapsed < Patience.Seconds(20), $"{watch.Elapsed}");
    }

    [Fact]
    public void A_clause_that_was_not_read_does_not_take_the_next_ones_with_it()
    {
        // 2.1 stands in a picture, and 2.1.1 and all that comes after it have to be found still.
        var document = Lines(Preamble + """
            1. THE LAMP
            1.1 Light. The Keeper shall light the lamp.
            2. MONEY
            2.1.1 The Harbour shall pay the wage.
            2.1.2 No interest is due.
            2.2 Oil. The oil is free.
            3. THE END
            3.1 Term. It ends after two years.
            """);
        Assert.Equal(["Clause 1", "Clause 1.1", "Clause 2", "Clause 2.1.1", "Clause 2.1.2", "Clause 2.2", "Clause 3", "Clause 3.1"], Addresses(document));
    }

    [Fact]
    public void Seven_point_nought_is_the_seventh()
    {
        var document = Lines(Preamble + """
            1.0 THE LAMP
            1.1 Light. The Keeper shall light the lamp.
            2.0 MONEY
            2.1 Wage. The Harbour shall pay the wage.
            3.0 THE END
            3.1 Term. It ends after two years, as Section 2.0 says.
            """);
        Assert.Equal(["Clause 1", "Clause 1.1", "Clause 2", "Clause 2.1", "Clause 3", "Clause 3.1"], Addresses(document));
        Assert.Equal("Clause 2", Assert.Single(document.Provisions().Find("Section 2.0")).Address);
    }

    [Fact]
    public void A_contract_that_is_an_exhibit_has_its_clauses_in_it()
    {
        var document = Lines("""
            EXHIBIT 10.4

            """ + Preamble + """
            1. Term. This Agreement shall begin on the first of May and run for two years.
            2. Duties. The Keeper shall light the lamp at dusk.
            3. Notices. Notices under Section 2 shall be in writing.
            """);
        Assert.EndsWith("Clause 2", Assert.Single(document.Provisions().Find("Section 2")).Address);
    }

    [Fact]
    public void Clauses_may_be_cited_as_articles()
    {
        var text = Preamble + """
            1. THE LAMP
            1.1 Light. The Keeper shall light the lamp.
            2. MONEY
            2.1 Wage. The Harbour shall pay the wage.
            3. THE END
            3.1 Term. It ends after two years, as Article 2 says.
            """;
        Assert.Equal("Clause 2", Assert.Single(Lines(text).Provisions().Find("Article 2")).Address);
        // Not where there are articles: then the clause is not what is meant.
        Assert.DoesNotContain(Lines(Preamble + """
            ARTICLE I
            THE LAMP
            1. Light. The Keeper shall light the lamp.
            2. Oil. The Harbour shall deliver the oil.
            3. Glass. The glass is cleaned at noon.
            ARTICLE II
            MONEY
            1. Wage. The Harbour shall pay the wage.
            """).Provisions().Find("Article 3"), _ => true);
    }

    [Fact]
    public void Contents_of_which_a_part_was_read_as_text_are_contents_still()
    {
        // The first number after the title comes again only once more, in the middle of the contract.
        var document = Lines(Preamble + """
            TABLE OF CONTENTS
            2.2 Interest
            3. The end
            3.1 Term
            3.2 Notices
            This Agreement, dated the first of May, is made between the Harbour, which owns the lighthouse and the land around it, and the Keeper, who has kept the lamp since the storm of the year before.
            1. THE LAMP
            1.1 Light. The Keeper shall light the lamp at dusk on every day of the year, whatever the weather is, and shall put it out at dawn, when the sun stands over the sea and no ship needs it any more.
            1.2 Oil. The Harbour shall deliver the oil before the first day of each month, in cans of brass, and shall take the empty ones back on the same day, without asking the Keeper for any money.
            2. MONEY
            2.1 Wage. The Harbour shall pay the wage on the last day of each month, in coins or by a bill that the bank in the town accepts, and shall write down the sum in the book on the table.
            2.2 Interest. No interest is due.
            3. THE END
            3.1 Term. It ends after two years.
            3.2 Notices. They shall be in writing.
            """);
        Assert.Equal(["Clause 1", "Clause 1.1", "Clause 1.2", "Clause 2", "Clause 2.1", "Clause 2.2", "Clause 3", "Clause 3.1", "Clause 3.2"], Addresses(document));
    }

    // ---- what a review found

    [Fact]
    public void One_point_nought_is_looked_up_as_it_is_printed()
    {
        var document = Lines("""
            Section 1 General provisions.
            Section 1.0 Specific fee.
            Section 1.1 Rules.
            """);
        Assert.Equal("1.0", Assert.Single(document.Provisions().Find("Section 1.0")).Number);
    }

    [Fact]
    public void An_article_that_is_not_in_the_tree_is_not_found_in_an_exhibit()
    {
        var clauses = string.Concat(Enumerable.Range(1, 8).Select(i => $"{i}. Terms. The Keeper shall do the work of the day number {i}.\n"));
        Assert.Empty(Lines(Preamble + clauses + "ARTICLE 9\nGOVERNING LAW\nThe law of England applies.\nEXHIBIT A\n" + clauses + "9. Spare rope.").Provisions().Find("Article 9"));
        Assert.Empty(Lines(Preamble + clauses + "EXHIBIT A\n" + clauses + "9. Spare rope.").Provisions().Find("Article 9"));
    }

    [Fact]
    public void An_amount_in_an_article_starts_no_clause()
    {
        var document = Lines("""
            Article 1. The minimum load shall be 1.1 MW.
            Article 2. The maximum load shall be 2.1 MW.
            Article 3. The amount is USD 3.1 Million.
            3.1 Due date.
            3.2 Penalties.
            """);
        Assert.Equal("3.1 Due date.", Assert.Single(document.Provisions().Find("Article 3.1")).ToText().Trim());
    }

    [Theory]
    [InlineData("Article 1", "Article 2")]
    [InlineData("Section 1.1", "Section 1.2")]
    public void Articles_with_their_names_in_the_margin_stay_apart(string first, string second)
    {
        var document = Hanging((first, ["The service is due."]), (second, ["The service is due."]));
        Assert.Equal(2, document.Provisions().Count);
        var tight = Assert.IsType<ReadResult.Done>(Document.Read(PdfBuilder.OnePage(PdfBuilder.At(72, 740, first) + PdfBuilder.At(180, 740, "The service is due.") + PdfBuilder.At(72, 726, second) + PdfBuilder.At(180, 726, "The service is due.")))).Document;
        Assert.Equal(2, tight.Provisions().Count);
    }

    [Fact]
    public void Paragraphs_that_every_section_has_do_not_make_contents_of_the_first()
    {
        var document = Lines("""
            TABLE OF CONTENTS
            Section 1. Scope.
            (1) Scope.
            (2) Rule.
            (3) Other.
            The Harbour, which owns the lighthouse and the land around it, and the Keeper, who has kept the lamp since the storm of the year before, agree on all that is written down here.
            Section 2. Duration.
            (1) Scope.
            (2) Rule.
            (3) Other.
            Section 3. Fees.
            """);
        Assert.Equal(["Section 1", "Section 2", "Section 3"], document.Provisions().Roots.Select(r => r.Address));
    }

    [Fact]
    public void Two_clauses_with_parts_are_enough_also_in_a_contract()
    {
        var document = Lines("""
            1. General terms.
            1.1 The parties shall perform the work and each party shall be paid under this agreement.
            1.2 The price shall be paid in cash and shall include all taxes.
            2. More terms.
            2.1 The parties shall deliver the goods to the other party.
            2.2 The parties shall abide by the terms of this agreement.
            """);
        Assert.Equal(6, document.Provisions().Count);
    }

    [Fact]
    public void A_chapter_does_not_take_the_limits_of_its_article()
    {
        var document = Lines("""
            Chapter 1 Scope
            Article 1. The rules apply.
            Article 2. The following limits apply:
            1.1.1 Specific limits.
            1.1.2 Exceptions.
            Article 3. The regulation ends.
            """);
        Assert.Single(document.Provisions().Find("Article 2 Clause 1.1.1"));
    }

    [Fact]
    public void The_order_of_an_annex_does_not_change_that_of_the_act()
    {
        var document = Lines("""
            Section 1 Scope
            Article 1. The law applies.
            Article 2. It shall enter into force.
            ANNEX A
            Section 1.1 Testing.
            """);
        Assert.Single(document.Provisions().Find("Section 1 Article 1"));
    }

    [Fact]
    public void Prices_beside_weights_are_a_table()
    {
        var document = Hanging(("1.50", ["50 kg"]), ("2.50", ["100 kg"]), ("3.50", ["150 kg"]), ("4.50", ["200 kg"]));
        Assert.DoesNotContain("50 kg 2.50", Shown(document));
        var tight = Assert.IsType<ReadResult.Done>(Document.Read(PdfBuilder.OnePage(string.Concat(Enumerable.Range(0, 3).Select(i => PdfBuilder.At(72, 740 - i * 14, $"{i + 1}.50") + PdfBuilder.At(180, 740 - i * 14, $"{50 * (i + 1)} kg")))))).Document;
        Assert.Equal(3, Assert.Single(tight.Blocks.OfType<Table>()).RowCount);
    }

    [Fact]
    public void Short_contents_are_contents_also_before_a_long_preamble()
    {
        const string Long = "The Harbour, which owns the lighthouse and the land around it, and the Keeper, who has kept the lamp since the storm of the year before, agree on all that is written down here.";
        var document = Lines($"""
            TABLE OF CONTENTS
            Section 1 Scope
            Section 2 Duration
            Section 3 Fees
            {Long}
            {Long}
            Section 1 Scope of work.
            Section 2 Duration of work.
            Section 3 Fees for work.
            """);
        Assert.Equal("Section 2 Duration of work.", Assert.Single(document.Provisions().Find("Section 2")).ToText().Trim());
    }

    [Fact]
    public void Every_fifth_line_may_have_its_number_in_the_margin()
    {
        var page = new StringBuilder();
        for (var i = 1; i <= 15; i++)
        {
            if (i % 5 == 0) page.Append(PdfBuilder.At(72, 740 - i * 14, $"{i}"));
            page.Append(PdfBuilder.At(180, 740 - i * 14, "the witness said that the lamp was burning and that"));
        }
        var document = Assert.IsType<ReadResult.Done>(Document.Read(PdfBuilder.OnePage(page.ToString()))).Document;
        Assert.DoesNotContain("10 the witness", Shown(document));
    }

    [Fact]
    public void What_a_machine_shall_do_is_no_contract()
    {
        var document = Lines("""
            1. The motor shall run and the light shall blink.
            2. The brake shall close, the alarm shall sound and the fan shall stop.
            3. The light shall fade, the gate shall open, the lock shall engage, the pump shall start and the bell shall ring.
            """);
        Assert.Equal(0, document.Provisions().Count);
    }

    [Fact]
    public void An_exhibit_with_a_dotted_number_holds_its_own_clauses()
    {
        var clauses = """
            1. Terms. The Keeper shall light the lamp.
            2. Money. The Harbour shall pay the wage.
            3. The end. It ends after two years.

            """;
        var provisions = Lines(Preamble + clauses + "EXHIBIT 10.4\n" + clauses).Provisions();
        Assert.Equal(["Clause 2", "Exhibit 10.4, Clause 2"], provisions.Find("Clause 2").Select(p => p.Address));
        Assert.Single(provisions.Find("Exhibit 10.4 Clause 2"));
        // Over the whole contract it is only the name it was filed under, also when every page says so.
        Assert.Equal("Clause 2", Assert.Single(Lines("EXHIBIT 10.4\n" + Preamble + clauses + "EXHIBIT 10.4\n4. Notices. They shall be in writing.").Provisions().Find("Clause 2")).Address);
    }

    [Fact]
    public void A_clause_starts_a_paragraph_also_without_a_gap()
    {
        string[] lines =
        [
            "4.4 Oil. The Harbour shall deliver the oil before the first day of each", "month, and the sum due for it is 2.5 per cent of the wage, or", "2.5 Million in the coins of the town.",
            "4.5 Survival. What is said in this part is good also after the end.", "4.6. \"Lamp\" means the lamp at the top, and its height above the sea is", "3.14 Metres more than that of the old one.", "5.1 Notices. They shall be in writing.", "The lamp burns with a heat of no more than that of the wood, which is", "15.5 MJ/kg, and the whole of it costs the Harbour no more than that.", "64.000 Euro a year.",
        ];
        var page = string.Concat(lines.Select((line, i) => PdfBuilder.At(72, 740 - i * 12, line)));
        var document = Assert.IsType<ReadResult.Done>(Document.Read(PdfBuilder.OnePage(page))).Document;
        Assert.Equal(["4.4 Oil.", "4.5 Surv", "4.6. \"La", "5.1 Noti", "The lamp"], Shown(document).Split('\n').Select(t => t[..8]));
    }
}
