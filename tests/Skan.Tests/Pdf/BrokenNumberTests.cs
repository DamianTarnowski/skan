namespace Skan.Tests.Pdf;

/// <summary>A number that is printed in two sizes or at two heights is one number, and stands where it is printed.</summary>
public sealed class BrokenNumberTests
{
    private static string Read(string content)
    {
        var done = Assert.IsType<ReadResult.Done>(Document.Read(PdfBuilder.OnePage("BT /F1 12 Tf 72 700 Td " + content + " ET")));
        return string.Join(" | ", done.Document.Blocks.OfType<TextBlock>().Select(b => b.Text));
    }

    [Theory]
    [InlineData("(Total 12) Tj /F1 7 Tf (34) Tj /F1 12 Tf ( and 1516.) Tj", "Total 1234 and 1516.")]
    [InlineData("(Total 12) Tj /F1 7 Tf (,34) Tj /F1 12 Tf ( and 1516.) Tj", "Total 12,34 and 1516.")]
    [InlineData("(Total 12,) Tj /F1 7 Tf (34) Tj /F1 12 Tf ( and 1516.) Tj", "Total 12,34 and 1516.")]
    [InlineData("(Total ) Tj /F1 7 Tf (12) Tj /F1 12 Tf (34 and 1516.) Tj", "Total 1234 and 1516.")]
    // Higher or lower in the same size, at the end, in the middle and at the start.
    [InlineData("(Total 1234 and 15) Tj 5 Ts (16) Tj 0 Ts (.) Tj", "Total 1234 and 1516.")]
    [InlineData("(Total 1234 and 15) Tj -5 Ts (16) Tj 0 Ts (.) Tj", "Total 1234 and 1516.")]
    [InlineData("(Total 1234 and 15) Tj 3 Ts (16) Tj 0 Ts (.) Tj", "Total 1234 and 1516.")]
    [InlineData("(Total 1) Tj 5 Ts (2) Tj 0 Ts (34 and 1516.) Tj", "Total 1234 and 1516.")]
    [InlineData("5 Ts (12) Tj 0 Ts (34 is the total of 1516.) Tj", "1234 is the total of 1516.")]
    [InlineData("(Total 12) Tj /F1 7 Tf (34) Tj /F1 12 Tf ( and 15) Tj 5 Ts (16) Tj 0 Ts (.) Tj", "Total 1234 and 1516.")]
    [InlineData("/F1 11 Tf (19.) Tj /F1 7 Tf (99) Tj /F1 12 Tf -3 Ts ( USD) Tj", "19.99 USD")]
    [InlineData("(Total 1) Tj /F1 7 Tf (.234.567) Tj", "Total 1.234.567")]
    public void One_number_stays_one(string content, string expected) => Assert.Equal(expected, Read(content));

    [Theory]
    // A space is a space, whatever the size of what follows, and a small unit is no part of the number.
    [InlineData("(Total 12 ) Tj /F1 7 Tf (34) Tj /F1 12 Tf ( and 1516.) Tj", "Total 12 34 and 1516.")]
    [InlineData("(Total 12) Tj /F1 7 Tf (PLN) Tj /F1 12 Tf ( and 1516.) Tj", "Total 12 PLN and 1516.")]
    [InlineData("(Total 1234 and 15 ) Tj 5 Ts (16) Tj 0 Ts ( apart.) Tj", "Total 1234 and 15 16 apart.")]
    [InlineData("(2.) Tj 3 Ts (Lamps and 1516) Tj", "Lamps and 1516")] // an item of a list, and "2." is its mark
    [InlineData("(2.) Tj 3 Ts (2026 budget) Tj", "2026 budget")]
    // The number of a note that is hardly raised, a date beside a price, and a space that is drawn and taken back.
    [InlineData("(Year 2026) Tj /F1 7 Tf 1 Ts (1) Tj", "Year 2026 1")]
    [InlineData("[(Price 19.99 ) 278] TJ /F1 7 Tf (2026-01-03) Tj", "Price 19.99 2026-01-03")]
    [InlineData("(Price 19.99) Tj /F1 7 Tf (2026-01-03) Tj", "Price 19.99 2026-01-03")]
    [InlineData("(Price 19.99) Tj /F1 7 Tf (03.01.2026) Tj", "Price 19.99 03.01.2026")]
    [InlineData("(On 03.01.2026) Tj /F1 7 Tf (19.99) Tj", "On 03.01.2026 19.99")]
    [InlineData("(Price 19.99) Tj [-75] TJ /F1 9 Tf (2026-01-03) Tj /F1 12 Tf -3 Ts ( payment received) Tj", "Price 19.99 2026-01-03 payment received")]
    [InlineData("[(Income ) 260] TJ 3 Ts (Tax) Tj", "Income Tax")]
    // What is small and raised against most of the line is joined, also when the line begins higher.
    [InlineData("4 Ts (B.) Tj 0 Ts ( There are [) Tj /F1 9 Tf 3 Ts (*****) Tj /F1 12 Tf 0 Ts (] days) Tj", "B. There are [*****] days")]
    [InlineData("(Total 1234 and 15 ) Tj 5 Ts (16) Tj", "Total 1234 and 15 16")]
    public void Two_stay_two(string content, string expected) => Assert.Equal(expected, Read(content));

    [Fact]
    public void Lines_that_are_close_together_stay_lines()
    {
        // Two lines that touch each other at the sides only, and lines as close as they ever are.
        Assert.Equal("The first line says 1234 The second line says 5678", Read("(The first line says 1234) Tj 0 -9 Td (The second line says 5678) Tj"));
        Assert.Equal("One 1234 Two 5678", Read("(One 1234) Tj 0 -7.3 Td (Two 5678) Tj"));
    }
}
