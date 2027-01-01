using System.Diagnostics;
using Skan.Extensions.AI;

namespace Skan.Tests.Ai;

/// <summary>Totals of tables: which numbers are the sum of others, and where they are not.</summary>
public class SumTests
{
    /// <summary>A table from lines such as "Oil | 1 200,00 | 276,00".</summary>
    private static Table Rows(string text)
    {
        string[][] rows = [.. text.ReplaceLineEndings("\n").Trim().Split('\n').Select(r => r.Split('|', StringSplitOptions.TrimEntries))];
        return new(rows.Length, rows.Max(r => r.Length), [.. rows.SelectMany((r, y) => r.Select((t, x) => new TableCell(y, x, t)))]) { HeaderRows = 1 };
    }

    private static Document With(params Block[] blocks) => new() { Format = DocumentFormat.Pdf, Blocks = [.. blocks] };

    /// <summary>"row:column" of each sum, with "a" for one across, and with "!" and the right sum where it does not add up.</summary>
    private static string Of(Table table) => string.Join(" ", With(table).SumsOf(table).Select(s => $"{table.Cells[s.Cell].Row}:{table.Cells[s.Cell].Column}" + (s.IsAcross ? "a" : "") + (s.AddsUp ? "" : FormattableString.Invariant($"!{s.Sum}"))));

    [Fact]
    public void Totals_over_and_across()
    {
        var table = Rows("""
            Goods | Net | Tax | Gross
            Oil | 1 200,00 | 276,00 | 1 476,00
            Glass | 350,50 | 80,62 | 431,12
            Wicks | 99,90 | 22,98 | 122,88
            Razem | 1 650,40 | 379,60 | 2 030,00
            """);
        Assert.Equal("1:3a 2:3a 3:3a 4:1 4:2 4:3 4:3a", Of(table));
        var total = With(table).SumsOf(table).Single(s => table.Cells[s.Cell] is { Row: 4, Column: 1 });
        Assert.Equal((1650.40m, 1650.40m, true), (total.Printed, total.Sum, total.AddsUp));
        Assert.Equal(["1 200,00", "350,50", "99,90"], total.Parts.Select(p => table.Cells[p].Text).Order());
    }

    [Fact]
    public void A_total_can_be_right_one_way_and_wrong_the_other()
    {
        Assert.Equal("1:3a 2:3a 3:3a 4:3a!18450 5:1 5:2 5:3 5:3a!70110", Of(Rows("""
            Goods | Net | Tax | Gross
            Oil | 12000 | 2760 | 14760
            Glass | 20000 | 4600 | 24600
            Wicks | 10000 | 2300 | 12300
            Lamps | 15000 | 3450 | 18460
            Total | 57000 | 13110 | 70120
            """)));
    }

    [Fact]
    public void When_two_groups_of_parts_give_each_one_column_nobody_knows()
    {
        // The budget is right, and the actual total should be 10500. The last two rows alone give 10000 in both.
        Assert.Equal("", Of(Rows("Costs | Budget | Actual\nFreight | 1000 | 500\nParts | 4000 | 6000\nLabour | 6000 | 4000\nTotal | 11000 | 10000")));
    }

    [Fact]
    public void A_total_of_nought_is_one_when_others_show_what_it_adds_up()
    {
        Assert.Equal("3:1 3:2", Of(Rows("Costs | Pieces | Changes\nOil | 5210 | 6100\nGlass | 1874 | -6100\nTotal | 7084 | 0")));
    }

    [Fact]
    public void A_total_that_is_wrong_is_told_when_the_others_are_right()
    {
        Assert.Equal("3:1 3:2!8331 3:3", Of(Rows("""
            Costs | 2029 | 2030 | 2031
            Oil | 5 210 | 6 100 | 7 044
            Glass | 1 874 | 2 231 | 2 018
            Total | 7 084 | 8 313 | 9 062
            """)));
        // One column alone: nobody knows whether it was meant to be a sum.
        Assert.Equal("", Of(Rows("Costs | 2030\nOil | 6 100\nGlass | 2 231\nTotal | 8 313")));
        Assert.Equal("3:1", Of(Rows("Costs | 2030\nOil | 6 100\nGlass | 2 231\nTotal | 8 331")));
    }

    [Fact]
    public void Totals_of_totals_and_totals_that_stand_over_their_parts()
    {
        Assert.Equal("3:1 3:2 6:1 6:2 7:1 7:2", Of(Rows("""
            Assets | 2030 | 2031
            Tower | 51 200 | 49 870
            Lamp | 7 431 | 6 980
            Fixed assets | 58 631 | 56 850
            Oil | 1 204 | 1 377
            Cash | 20 318 | 31 002
            Current assets | 21 522 | 32 379
            Total | 80 153 | 89 229
            """)));
        Assert.Equal("1:1 1:2 2:1 2:2 5:1 5:2", Of(Rows("""
            Aktywa | 2030 | 2031
            A. Aktywa | 80 153 | 89 229
            I. Trwałe | 58 631 | 56 850
            1. Wieża | 51 200 | 49 870
            2. Lampa | 7 431 | 6 980
            II. Obrotowe | 21 522 | 32 379
            1. Olej | 1 204 | 1 377
            2. Gotówka | 20 318 | 31 002
            """)));
    }

    [Fact]
    public void Rounding_is_no_mistake()
    {
        Assert.Equal("4:1 4:2", Of(Rows("in millions | 2030 | 2031\nOil | 120.4 | 131.4\nGlass | 33.4 | 30.4\nWicks | 18.4 | 18.4\nTotal | 172.3 | 180.3")));
        Assert.Equal("3:1 3:2", Of(Rows("Costs | Pieces | Amount\nOil | 5210 | 120.4\nGlass | 1874 | 30.4\nTotal | 7084 | 151")));
        // A sheet holds the numbers behind what it shows.
        static TableCell Cell(int row, int column, double value) => new(row, column, value.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture)) { Number = value };
        var sheet = new Table(4, 2, [Cell(0, 0, 1200.4), Cell(0, 1, 3100.4), Cell(1, 0, 2300.4), Cell(1, 1, 4200.4), Cell(2, 0, 3400.4), Cell(2, 1, 5300.4), Cell(3, 0, 6901.2), Cell(3, 1, 12601.2)]);
        Assert.Equal("3:0 3:1", Of(sheet));
        // Whole numbers of a sheet are not rounded, so a difference of one is a difference.
        var whole = new Table(3, 3, [Cell(0, 0, 1200), Cell(0, 1, 3100), Cell(0, 2, 1450), Cell(1, 0, 2300), Cell(1, 1, 4200), Cell(1, 2, 1700), Cell(2, 0, 3500), Cell(2, 1, 7301), Cell(2, 2, 3150)]);
        Assert.Equal("2:0 2:1!7300 2:2", Of(whole));
        Assert.Equal("", Of(new Table(3, 1, [Cell(0, 0, 600_000_000), Cell(1, 0, 400_000_000), Cell(2, 0, 1_000_000_001)])));
    }

    [Theory]
    // Shares, averages and prices are no sums.
    [InlineData("Goods | Pieces | Share\nOil | 1 200 | 60%\nGlass | 800 | 40%\nRazem | 2 000 | 100%", "3:1")]
    [InlineData("Goods | Sold | Average price\nOil | 12 200 | 105,20\nGlass | 8 810 | 311,80\nRazem | 21 010 | 191,90", "3:1")]
    // A line of details that adds up only where it is empty is not proven to be a part.
    [InlineData("Assets | 2030 | 2031\nCash | 7 431 | 6 980\nof which in the tower | - | 210\nLamps | 51 200 | 49 870\nTotal | 58 631 | 56 850", "4:1 4:2")]
    // Numbers that are too short to mean anything.
    [InlineData("Team | Won | Lost\nNorth | 2 | 1\nSouth | 3 | 4\nEast | 5 | 7", "")]
    // A part that could not be read.
    [InlineData("Costs | 2029 | 2030\nOil | 5 210 | 6 100\nGlass | 1 874 | see note\nLamps | 3 000 | 1 000\nTotal | 10 084 | 9 331", "4:1")]
    public void What_is_not_said(string rows, string expected) => Assert.Equal(expected, Of(Rows(rows)));

    [Fact]
    public async Task Tools_tell_about_it()
    {
        var document = With(Rows("Costs | 2029 | 2030\nOil | 5 210 | 6 100\nGlass | 1 874 | 2 231\nTotal | 7 084 | 8 313"));
        var tools = DocumentTools.For(document);
        var token = TestContext.Current.CancellationToken;
        const string Told = "not the sum of their parts, although others in the same line are: 8313 where the parts give 8331 (table 1, row 4).";
        Assert.Contains(Told, (await tools.Single(t => t.Name == "read_document").InvokeAsync(new(), token))!.ToString());
        Assert.Contains(Told, (await tools.Single(t => t.Name == "read_tables").InvokeAsync(new() { ["table"] = 1 }, token))!.ToString());
        var right = DocumentTools.For(With(Rows("Costs | 2029 | 2030\nOil | 5 210 | 6 100\nGlass | 1 874 | 2 231\nTotal | 7 084 | 8 331")));
        Assert.DoesNotContain("not the sum", (await right.Single(t => t.Name == "read_document").InvokeAsync(new(), token))!.ToString());
    }

    public static TheoryData<string, int, int, Func<int, int, string>> Large => new()
    {
        { "zeros", 20_000, 10, (_, _) => "0" },
        { "ones", 20_000, 10, (_, _) => "1" },
        { "one and minus one", 20_000, 10, (r, _) => r % 2 == 0 ? "1" : "-1" },
        { "each twice the one before", 20_000, 10, (r, _) => r % 50 == 0 ? "1000" : (1000m * (1L << (r % 50 - 1))).ToString("0") },
        { "totals of everything", 20_000, 10, (r, _) => r % 3 == 2 ? "2000" : "1000" },
        { "very long numbers", 2_000, 50, (r, c) => new string((char)('1' + (r + c) % 9), 28) },
        { "very small numbers", 2_000, 50, (r, _) => "0," + new string('0', 26) + (1 + r % 9) },
        { "many columns", 10, 20_000, (r, c) => (1000 * r + c).ToString() },
        { "total in each row", 20_000, 3, (r, c) => c == 2 ? (2 * r + 2000).ToString() : (r + 1000).ToString() },
    };

    [Theory]
    [MemberData(nameof(Large), DisableDiscoveryEnumeration = true)]
    public void Tables_made_to_be_slow(string name, int rows, int columns, Func<int, int, string> text)
    {
        var table = new Table(rows, columns, [.. Enumerable.Range(0, rows).SelectMany(r => Enumerable.Range(0, columns).Select(c => new TableCell(r, c, r % 7 == 0 && c == 0 ? "Total" : text(r, c))))]);
        var document = With(table);
        var clock = Stopwatch.StartNew();
        _ = document.SumsOf(table);
        Assert.True(clock.Elapsed < Patience.Seconds(6), $"{name}: {clock.Elapsed}");
    }

    [Fact]
    public void Cells_far_from_each_other_take_no_room()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var slanted = new Table(1414, 1414, [.. Enumerable.Range(0, 1414).Select(i => new TableCell(i, i, "1000"))]);
        Assert.Empty(With(slanted).SumsOf(slanted));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000);
        var table = new Table(1_000_000, 16_000, [.. Enumerable.Range(0, 10_000).Select(i => new TableCell(i * 100, i, "1 234"))]);
        Assert.Empty(With(table).SumsOf(table));
        Assert.Empty(With().SumsOf(new(0, 0, [])));
        Assert.Throws<ArgumentNullException>(() => With().SumsOf(null!));
    }
}
