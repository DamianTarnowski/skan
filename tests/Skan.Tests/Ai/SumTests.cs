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
    // "VAT 23%" is the name of an amount.
    [InlineData("Usługi | Netto | VAT 23% | Brutto\nA | 1 000,00 | 230,00 | 1 230,00\nB | 2 000,00 | 460,00 | 2 460,00\nRazem | 3 000,00 | 690,00 | 3 690,00", "1:3a 2:3a 3:1 3:2 3:3 3:3a")]
    // One row of shares under the amounts.
    [InlineData("Wyszczególnienie | 2024 | 2025\nPrzychody A | 120 000,00 | 145 000,00\nPrzychody B | 5 000,00 | 6 000,00\nPrzychody razem | 125 000,00 | 151 000,00\nMarża brutto (%) | 36,0 | 37,1\nMarża netto | 6,0% | 7,1%", "3:1 3:2")]
    // The balance of Polish law: the totals of the parts stand over them, and the last one under all.
    [InlineData("Bilans | 2024 | 2025\nA. Aktywa trwałe | 500 000 | 600 000\nI. Wartości niematerialne | 100 000 | 120 000\nII. Rzeczowe aktywa | 400 000 | 480 000\nB. Aktywa obrotowe | 300 000 | 350 000\nI. Zapasy | 120 000 | 140 000\nII. Należności | 180 000 | 210 000\nAKTYWA RAZEM | 800 000 | 950 000", "1:1 1:2 4:1 4:2 7:1 7:2")]
    [InlineData("Bilans | 2024 | 2025\nAKTYWA RAZEM | 800 000 | 950 000\nWartości niematerialne | 100 000 | 120 000\nRzeczowe aktywa | 400 000 | 480 000\nAktywa trwałe | 500 000 | 600 000\nZapasy | 120 000 | 140 000\nNależności | 180 000 | 210 000\nAktywa obrotowe | 300 000 | 350 000", "1:1 1:2 4:1 4:2 7:1 7:2")]
    // What was there only in the first year stands at the top.
    [InlineData("Pozycja | 2023 | 2024 | 2025\nZaniechana | 120 000,00 | - | -\nA | - | 110 000,00 | 120 000,00\nB | 50 000,00 | 55 000,00 | 60 000,00\nRazem | 170 000,00 | 165 000,00 | 180 000,00", "4:1 4:2 4:3")]
    // One year that left out the first row.
    [InlineData("Item | 2022 | 2023 | 2024 | 2025\n1 | 10 000,00 | 12 000,00 | 14 000,00 | 10 000,00\n2 | 80 000,00 | 90 000,00 | 100 000,00 | 110 000,00\n3 | 30 000,00 | 40 000,00 | 50 000,00 | 55 000,00\nTotal | 120 000,00 | 142 000,00 | 164 000,00 | 165 000,00", "4:1 4:2 4:3 4:4!175000.00")]
    // Two years, and one of them is right: a part that was nought in that year, a wrong number that is near to the largest part, and one with few digits after many parts.
    [InlineData("Costs | 2029 | 2030\nOil | 5 210 | 6 100\nRates | - | 380\nGlass | 1 874 | 2 231\nTotal | 7 084 | 8 911", "4:1 4:2!8711")]
    [InlineData("Należności | 2029 | 2030\nDługoterminowe | 1,2 | 0,2\nKrótkoterminowe | 668,3 | 558,3\nRazem | 669,5 | 555,5", "3:1 3:2!558.5")]
    [InlineData("Koszty | 2029 | 2030\nA | 21,1 | 30,2\nB | 9,4 | 8,8\nC | 7,3 | 6,1\nD | 52,6 | 49,9\nE | 3,3 | 1,7\nF | 11,8 | 12,4\nG | 65,2 | 60,3\nH | 38,0 | 13,6\nRazem | 208,7 | 181,0", "9:1 9:2!183.0")]
    // One part in a column, and a total that is another number.
    [InlineData("Assets | At cost | At value | Hedges | In the books\nShares | | 207.1 | | 207.1\nLoans | 12.3 | | | 12.3\nLamps | 704.1 | | | 704.1\nOil | 20.0 | | | 20.0\nSwaps | | | 11.1 | 11.1\nTotal | 736.4 | 201.1 | 11.1 | 954.6", "6:1 6:2!207.1 6:4")]
    // The gap is the line in between: it may be "of which", whatever its name says.
    [InlineData("Costs | 2029 | 2030\nOil | 5 210 | 6 100\nRates | - | 380\nGlass | 1 874 | 2 231\nTotal | 7 084 | 8 331", "4:1 4:2")]
    public void Tables_of_invoices_and_reports(string rows, string expected) => Assert.Equal(expected, Of(Rows(rows)));

    [Fact]
    public void Exact_numbers_of_a_sheet()
    {
        static TableCell Cell(int row, int column, double value, string text) => new(row, column, text) { Number = value };
        // Large ones that cancel out.
        var large = new Table(4, 2, [.. new[] { 100.00, 200.00 }.SelectMany((fee, c) => new[] { Cell(0, c, 100_000_000_000.01, "100,000,000,000.01"), Cell(1, c, -100_000_000_000, "-100,000,000,000.00"), Cell(2, c, fee, fee.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)), Cell(3, c, fee + 0.01, (fee + 0.01).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)) }).OrderBy(c => c.Row).ThenBy(c => c.Column)]);
        Assert.Equal("3:0 3:1", Of(large));
        // "0.00" is a number with two decimals, and ten of them do not make up for 4.96.
        var small = new Table(13, 2, [new(0, 0, "a"), Cell(0, 1, 100_000, "100 000.00"), new(1, 0, "b"), Cell(1, 1, 200_000, "200 000.00"), .. Enumerable.Range(2, 10).Select(r => Cell(r, 1, 0.004, "0.00")), new(12, 0, "Total"), Cell(12, 1, 300_005, "300 005.00")]);
        Assert.Equal("", Of(small));
        // Numbers that were typed as text are rounded as in print, whatever the years over them are.
        var typed = new Table(4, 3, [new(0, 0, "Year"), Cell(0, 1, 2024, "2024"), Cell(0, 2, 2025, "2025"), new(1, 0, "a"), Cell(1, 1, 1000, "1000"), new(1, 2, "1200.4"), new(2, 0, "b"), Cell(2, 1, 1000, "1000"), new(2, 2, "300.4"), new(3, 0, "Total"), Cell(3, 1, 2000, "2000"), new(3, 2, "1501")]);
        Assert.DoesNotContain("!", Of(typed));
    }

    [Theory]
    // A year in which one number is that of the two before, and the real total after it.
    [InlineData("Year | Revenue | Costs | CapEx | Cash | Heads\nI | 1 000 000 | 800 000 | 100 000 | 200 000 | 100\nII | 1 200 000 | 820 000 | 110 000 | 210 000 | 105\nIII | 2 200 000 | 1 500 000 | 115 000 | 220 000 | 110\nTotal | 4 400 000 | 3 120 000 | 325 000 | 630 000 | 315", "4:1 4:2 4:3 4:4 4:5")]
    // Four of five columns differ, all by the same.
    [InlineData("Item | 1 | 2 | 3 | 4 | 5\nBase | 100 000,00 | 100 000,00 | 100 000,00 | 100 000,00 | 100 000,00\nUsage | 50 000,00 | 50 000,00 | 50 000,00 | 50 000,00 | 50 000,00\nBudget | 150 000,00 | 180 000,00 | 180 000,00 | 180 000,00 | 180 000,00", "")]
    // 2 000.4 + 1 000.4 + 150.5, and noughts that were 0.4 each: nobody can tell, so nothing is said.
    [InlineData("Item | 2024 | 2025\nA | 1 000.0 | 2 000\nB | 1 000.0 | 1 000\nC | 500.0 | 150.5\nTotal | 2 500.0 | 3 151.3", "4:1")]
    [InlineData("Item | 2024 | 2025\nA | 10 000 | 12 000\nB | 5 000 | 6 000\nC | 0 | 0\nD | 0 | 0\nE | 0 | 0\nF | 0 | 0\nTotal | 15 000 | 18 002", "7:1")]
    // Shares, averages and prices are no sums.
    [InlineData("Goods | Pieces | Share\nOil | 1 200 | 60%\nGlass | 800 | 40%\nRazem | 2 000 | 100%", "3:1")]
    [InlineData("Goods | Sold | Average price\nOil | 12 200 | 105,20\nGlass | 8 810 | 311,80\nRazem | 21 010 | 191,90", "3:1")]
    // A line of details that adds up only where it is empty is not proven to be a part.
    [InlineData("Assets | 2030 | 2031\nCash | 7 431 | 6 980\nof which in the tower | - | 210\nLamps | 51 200 | 49 870\nTotal | 58 631 | 56 850", "4:1 4:2")]
    // Numbers that are too short to mean anything.
    [InlineData("Team | Won | Lost\nNorth | 2 | 1\nSouth | 3 | 4\nEast | 5 | 7", "")]
    // The parts stand under a heading, and what is over it is of another total.
    [InlineData("Item | Budget | Actual\nRent | 1000 | 800\nPay | 900 | 400\nTax | 600 | 300\nRevenue | |\nTotal revenue | 2500 | 1200\nSales | 1200 | 700\nFees | 1300 | 500", "5:1 5:2")]
    [InlineData("Item | Budget | Actual\nRent | 10000 | 8000\nPay | 9000 | 4000\nTax | 6000 | 3000\nRevenue | |\nTotal revenue | 25000 | 12000\nSales | 12000 | 7000\nFees | 13000 | 5000", "5:1 5:2")]
    // An average near to the sum, because one part is much the largest or the other is nought.
    [InlineData("Item | Units | Net | Average price\nA | 99 | 99000 | 1000\nB | 1 | 20 | 20\nTotal | 100 | 99020 | 990.20", "3:1 3:2")]
    [InlineData("Item | Units | Net | Average price\nA | 999 | 999000 | 1000\nB | 1 | 5 | 5\nTotal | 1000 | 999005 | 999.005", "3:1 3:2")]
    [InlineData("Item | Units | Weight | Net | Average price\nSold | 900 | 4500 | 900000 | 1000\nFree | 100 | 500 | 0 | 0\nTotal | 1000 | 5000 | 900000 | 900", "3:1 3:2")]
    [InlineData("Item | Units | Net | Average price\nA | 900 | 900000 | 1000\nB | 100 | -10000 | -100\nTotal | 1000 | 890000 | 890", "3:1 3:2")]
    // A line that is taken away, and one that has words where the others have numbers.
    [InlineData("Transaction | Count | Net amount\nOnline sales | 3000 | 100000\nStore sales | 4000 | 50000\nLess: refunds | 100 | 10000\nTotal | 7100 | 140000", "4:1")]
    [InlineData("Branch | Sales | Unique clients\nA | 3000 | 1000\nB | 4000 | 500\nLess: overlap | n/a | 100\nTotal | 7000 | 1400", "4:1")]
    [InlineData("Branch | Sales | Unique clients\nA | 3000 | 1000\nB | 4000 | 500\nLess: overlap | - | 100\nTotal | 7000 | 1400", "4:1")]
    [InlineData("Branch | Sales | Unique clients\nA | 3000 | 1000\nB | 4000 | 500\nLess: overlap | n/a | 100\nTotal | 7000 | 1450", "4:1")]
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
        // A number that is wrong down and across is told once.
        var both = DocumentTools.For(With(Rows("Costs | 2029 | 2030 | 2031 | Total\nOil | 5 210 | 6 100 | 7 205 | 18 515\nGlass | 1 874 | 2 231 | 1 102 | 5 207\nLamps | 3 300 | 3 100 | 3 010 | 9 410\nTotal | 10 384 | 11 431 | 11 317 | 33 192")));
        var text = (await both.Single(t => t.Name == "read_document").InvokeAsync(new(), token))!.ToString()!;
        Assert.Equal(text.IndexOf("33192 where", StringComparison.Ordinal), text.LastIndexOf("33192 where", StringComparison.Ordinal));
        Assert.Contains("33192 where the parts give 33132 (", text);
        // And when the two do not give the same, with both.
        var unlike = DocumentTools.For(With(Rows("Item | Net | Tax | Gross\nA | 10000 | 1000 | 11000\nB | 20000 | 2100 | 22100\nC | 35000 | 3100 | 38100\nD | 40000 | - | 40500\nTotal | 105000 | 6200 | 112000")));
        Assert.Contains("112000 where the parts give 111700 down the column and 111200 across the row (table 1, row 6)", (await unlike.Single(t => t.Name == "read_document").InvokeAsync(new(), token))!.ToString());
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
