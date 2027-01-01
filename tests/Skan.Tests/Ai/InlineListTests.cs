using System.Diagnostics;
using System.Text;

namespace Skan.Tests.Ai;

/// <summary>Lists that run on inside one paragraph, as English contracts have them.</summary>
public class InlineListTests
{
    private const string Start = """
        # LIGHTHOUSE KEEPING AGREEMENT
        This Agreement is made between the Harbour and the Keeper, and the parties hereby agree that each party shall keep the terms of this Agreement and the schedules hereto.

        1. Term. This Agreement shall begin on the first of May.

        """;

    private const string End = "\n3. Notices. They shall be in writing.\n4. Law. The law of the sea applies.";

    private static Document Of(string clauses) => ProvisionTests.Lines(Start + clauses + End);

    private static string[] Inside(string clauses) => [.. ProvisionTests.Addresses(Of(clauses)).Where(a => a is not ("Clause 1" or "Clause 3" or "Clause 4"))];

    [Fact]
    public void Each_item_has_its_address_and_its_text()
    {
        var document = Of("2. Duties. The Keeper shall (a) light the lamp at dusk; (b) put it out at dawn; and (c) clean the glass.");
        Assert.Equal("(b) put it out at dawn; and", Assert.Single(document.Provisions().Find("Section 2(b)")).ToText().Trim());
        Assert.Equal("Clause 2(c)", document.Provisions().At(Assert.Single(document.Locate("clean the glass")))?.Address);
        // The clause itself is whole.
        Assert.Contains("light the lamp at dusk; (b) put it out", Assert.Single(document.Provisions().Find("Section 2")).ToText());
    }

    [Theory]
    [InlineData("2. Duties. The Keeper shall (a) light the lamp; and (b) clean (i) the glass, (ii) the brass and (iii) the stairs.", "2|2(a)|2(b)|2(b)(i)|2(b)(ii)|2(b)(iii)")]
    [InlineData("2. Duties. (a) The Keeper lights the lamp.\n(b) The Harbour pays for (1) the oil; and (2) the glass.\n(c) Nobody else comes up.", "2|2(a)|2(b)|2(b)(1)|2(b)(2)|2(c)")]
    [InlineData("2. Duties. The Keeper shall: (a) light the lamp; (b) put it out; and\n(c) clean the glass.", "2|2(a)|2(b)|2(c)")]
    [InlineData("2. Duties.\n(a) The lamp; (b) the oil; and (c) the glass.\n(d) The stairs.", "2|2(a)|2(b)|2(c)|2(d)")]
    [InlineData("2. Duties. (a)(i) The lamp is lit at dusk, and (ii) it is put out at dawn. (b) The glass is cleaned at noon.", "2|2(a)|2(a)(i)|2(a)(ii)|2(b)")]
    [InlineData("2. Duties. The Keeper shall (A) light the lamp, and (B) put it out.", "2|2(A)|2(B)")]
    public void They_lie_where_the_paragraph_says(string clauses, string addresses) => Assert.Equal(addresses.Split('|').Select(a => "Clause " + a), Inside(clauses));

    [Theory]
    [InlineData("2. Duties. Under clauses (a) and (b) of the old paper nothing is due.")]
    [InlineData("2. Duties. What is said in Section 1(a), (b) and (c) is done by the Keeper, and (d) by nobody.")]
    [InlineData("2. Duties. The Keeper has one (1) lamp, two (2) cans and three (3) cloths.")]
    [InlineData("2. Duties. The boat(s) and the can(s) are those of the Harbour (the owner) and the cloth is (b) the property of nobody.")]
    [InlineData("2. Duties. Paragraph (a) of the old paper is void, and paragraph (b) is good.")]
    [InlineData("2. Duties. The Keeper shall (a) light the lamp and (b) put it out. The Harbour shall (a) pay and (b) come up once a year.")]
    public void References_and_numbers_in_words_are_no_items(string clauses) => Assert.Equal(["Clause 2"], Inside(clauses));

    [Fact]
    public void Paragraphs_with_the_same_marks_take_the_place_of_those_inside()
    {
        var document = Of("2. Duties. The Keeper shall (a) be awake and (b) be sober.\n(a) The lamp is lit at dusk.\n(b) It is put out at dawn.");
        Assert.Equal("(a) The lamp is lit at dusk.", Assert.Single(document.Provisions().Find("Section 2(a)")).ToText().Trim());
    }

    [Fact]
    public void A_list_in_a_definition_without_a_number_is_none_of_the_clause()
    {
        Assert.Equal(["Clause 2"], Inside("2. Definitions. These words have a meaning of their own.\n\"Lamp\" means (a) the lamp at the top and (b) its glass.\n\"Oil\" means (a) the oil in the can and (b) that in the lamp."));
    }

    [Fact]
    public void What_comes_after_an_inner_list_goes_on_with_the_outer_one()
    {
        Assert.Equal(["Clause 2", "Clause 2(a)", "Clause 2(b)", "Clause 2(b)(i)", "Clause 2(b)(ii)", "Clause 2(c)"],
            Inside("2. Duties.\n(a) The lamp is lit at dusk.\n(b) The sum of\n(i) the wage for the month and (ii) the price of the oil is due on the last day.\n(c) The stairs are swept."));
    }

    [Theory]
    [InlineData("(a) x ")]
    [InlineData("(a) lamp (b) oil ")]
    [InlineData("(a)(i)(1)(A) x ")]
    [InlineData("((((")]
    [InlineData("(a) and (b) or ")]
    [InlineData("(i) x (v) y (x) z ")]
    public void Texts_made_to_be_slow_are_not(string again)
    {
        var text = new StringBuilder("Section 1. Term.\nSection 2. Duties. ");
        while (text.Length < 1_500_000) text.Append(again);
        text.Append("\nSection 3. Notices.");
        for (var i = 0; i < 20_000; i++) text.Append("\n\nA title\n\n(a) lamp; (b) oil");
        var document = Document.Read(Encoding.UTF8.GetBytes(text.Replace("\n", "\n\n").ToString())) is ReadResult.Done { Document: var done } ? done : null;
        Assert.NotNull(document);
        var clock = Stopwatch.StartNew();
        Assert.True(document.Provisions().Count > 0);
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"took {clock.Elapsed}");
    }
}
