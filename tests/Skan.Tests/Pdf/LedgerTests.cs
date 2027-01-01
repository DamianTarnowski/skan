using System.Diagnostics;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>Invoices, statements and lists of creditors without lines between the columns: rows are known by their amounts.</summary>
public class LedgerTests
{
    private static string Right(double x, double y, string text, double size = 10, string font = "F1") => At(x - Width(text, size), y, text, size, font);

    private static string[] Row(Table table, int row) => [.. Enumerable.Range(0, table.ColumnCount).Select(c => table[row, c]?.Text ?? "")];

    /// <summary>The columns of an invoice: number, name, quantity, price, net, tax, gross. The quantity stands close to the price.</summary>
    private static string Item(double y, params string[] cells) =>
        At(60, y, cells[0]) + At(76, y, cells[1]) + Right(300, y, cells[2]) + Right(300 + 5 + Width(cells[3], 10), y, cells[3]) + Right(430, y, cells[4]) + Right(465, y, cells[5]) + Right(540, y, cells[6]);

    private static readonly string Parties = Lines(60, 720, 12, "Seller", "Alpha Building Ltd", "1 Field Street", "00-001 Example") + Lines(320, 720, 12, "Buyer", "Beta Transport", "2 Forest Street", "00-002 Testing");

    private static readonly string Headings = At(60, 656, "No", 10, "F2") + At(76, 656, "Goods or service", 10, "F2") + Right(300, 656, "Qty", 10, "F2") + Right(360, 656, "Price", 10, "F2") + Right(430, 656, "Net", 10, "F2") + Right(465, 656, "Tax", 10, "F2") + Right(540, 656, "Gross", 10, "F2");

    [Fact]
    public void Seller_and_buyer_side_by_side_do_not_cut_the_table_under_them()
    {
        var document = Strict.Read(OnePage(Parties + Headings
            + Item(636, "1", "Accounting, November", "1", "149.99", "149.99", "23%", "184.49")
            + Item(618, "2", "Copy paper A4, 500 sheets", "24", "28.50", "684.00", "23%", "841.32")
            + Item(600, "3", "Service of the air conditioning", "1", "89.00", "89.00", "8%", "96.12") + At(76, 588, "with new filters")
            + At(60, 556, "To be paid: 1,121.93 within fourteen days of the date of this invoice, by transfer.")));
        var table = Assert.Single(document.Blocks.OfType<Table>(), t => t.ColumnCount > 2);
        Assert.Equal((4, 7, 1), (table.RowCount, table.ColumnCount, table.HeaderRows));
        Assert.Equal(["No", "Goods or service", "Qty", "Price", "Net", "Tax", "Gross"], Row(table, 0));
        Assert.Equal(["1", "Accounting, November", "1", "149.99", "149.99", "23%", "184.49"], Row(table, 1));
        Assert.Equal(["2", "Copy paper A4, 500 sheets", "24", "28.50", "684.00", "23%", "841.32"], Row(table, 2));
        Assert.Equal(["3", "Service of the air conditioning with new filters", "1", "89.00", "89.00", "8%", "96.12"], Row(table, 3));
        var text = document.ToText();
        Assert.Contains("Alpha Building Ltd", text);
        Assert.Contains("To be paid: 1,121.93", text);
    }

    [Fact]
    public void One_row_under_its_headings_is_a_table()
    {
        var table = Assert.Single(Strict.Read(OnePage(Parties + Headings + Item(638, "1", "Accounting", "2", "150.00", "300.00", "23%", "369.00") + At(60, 590, "Thank you for your order."))).Blocks.OfType<Table>(), t => t.ColumnCount > 2);
        Assert.Equal(["1", "Accounting", "2", "150.00", "300.00", "23%", "369.00"], Row(table, 1));
    }

    [Fact]
    public void Rows_that_were_each_set_for_themselves_keep_their_columns()
    {
        // As programs print that make a table of its own of every row: the columns wander, and no white lane goes down the page.
        static string Set(double y, double name, double price, double quantity, double tax, params string[] c) => At(62, y, c[0]) + At(name, y, c[1]) + At(price, y, c[2]) + At(quantity, y, c[3]) + At(tax, y, c[4]) + Right(540, y, c[5]);
        string Rule(double y) => FormattableString.Invariant($"0.6 w 60 {y} m 540 {y} l S ");
        var table = Assert.Single(Strict.Read(OnePage(
            At(60, 700, "Item", 10, "F2") + At(150, 700, "Description", 10, "F2") + At(260, 700, "Price", 10, "F2") + At(360, 700, "Quantity", 10, "F2") + At(440, 700, "Tax", 10, "F2") + Right(540, 700, "Amount", 10, "F2") + Rule(694)
            + Set(680, 160, 225, 340, 436, "1", "Rent", "86.5500", "2 pcs", "19 %", "173.10") + Rule(664)
            + Set(650, 130, 262, 368, 448, "2", "Navigation, insured", "5.0400", "2 pcs", "19 %", "10.08") + Rule(634)
            + Set(620, 156, 228, 344, 438, "3", "Insurance", "23.1000", "2 pcs", "19 %", "46.20") + Rule(604)
            + Set(590, 132, 254, 366, 447, "4", "Smallest own share", "15.5500", "2 pcs", "19 %", "31.10") + Rule(574))).Blocks.OfType<Table>());
        Assert.Equal((5, 6), (table.RowCount, table.ColumnCount));
        Assert.Equal(["Item", "Description", "Price", "Quantity", "Tax", "Amount"], Row(table, 0));
        Assert.Equal(["2", "Navigation, insured", "5.0400", "2 pcs", "19 %", "10.08"], Row(table, 2));
        Assert.Equal(["4", "Smallest own share", "15.5500", "2 pcs", "19 %", "31.10"], Row(table, 4));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Spaces_that_fill_a_label_up_do_not_part_the_number_printed_over_them(bool numberFirst)
    {
        // The label is as long as its column, and the value is printed where the last spaces are.
        string label = At(72, 700, "Invoice:   ", 10), number = At(72 + Width("Invoice: ", 10) + 0.01, 700, "181301674", 10);
        Assert.Equal("Invoice: 181301674", Strict.Read(OnePage(numberFirst ? number + label : label + number)).ToText().Trim());
        // However little of the digit before it the space covers.
        foreach (var x in (double[])[0.2, 0.56, 1.3, 2.7])
            Assert.Equal("Invoice: 181301674", Strict.Read(OnePage(At(72, 700, "Invoice:     ", 10) + At(72 + Width("Invoice:", 10) + 2 + x, 700, "181301674", 10))).ToText().Trim());
        // Each of them drawn for itself, and the space last.
        Assert.Equal("181301674", Strict.Read(OnePage(At(77.56, 700, "81301674", 10) + At(72, 700, "1", 10) + At(72.01, 700, " ", 10))).ToText().Trim());
        // A space that was typed between two words parts them, also where the font leaves no white.
        Assert.Equal("one two", Strict.Read(OnePage("BT /F1 10 Tf 72 700 Td [(one) 278 ( ) 278 (two)] TJ ET")).ToText().Trim());
    }

    [Fact]
    public void A_date_broken_in_a_narrow_column_stays_one_date()
    {
        static string Entry(double y, string day, string what, string amount, string balance) =>
            At(60, y, day[..8]) + At(60, y - 11, day[8..]) + At(110, y, what) + At(110, y - 11, "Transfer 2026/04") + Right(430, y, amount) + Right(540, y, balance);
        var table = Assert.Single(Strict.Read(OnePage(At(60, 700, "Date") + At(110, 700, "What for") + Right(430, 700, "Amount") + Right(540, 700, "Balance")
            + Entry(680, "2026-04-05", "Rent for April", "-1,200.00", "3,450.10") + Entry(650, "2026-04-07", "Beta Transport", "615.00", "4,065.10") + Entry(620, "2026-04-11", "Salary of April", "-2,000.00", "2,065.10"))).Blocks.OfType<Table>());
        Assert.Equal((4, 4), (table.RowCount, table.ColumnCount));
        Assert.Equal(["2026-04-05", "Rent for April Transfer 2026/04", "-1,200.00", "3,450.10"], Row(table, 1));
        Assert.Equal(["2026-04-11", "Salary of April Transfer 2026/04", "-2,000.00", "2,065.10"], Row(table, 3));
    }

    [Fact]
    public void Letters_all_as_wide_as_each_other_do_not_part_a_number_from_its_unit()
    {
        // A font that was cut down to the letters in use and does not say that it is one of a typewriter.
        static string Typed(double x, double y, string text) => FormattableString.Invariant($"BT /F9 10 Tf {x} {y} Td ({text}) Tj ET ");
        static string Typewritten(double y, params string[] c) => Typed(58, y, c[0]) + Typed(156, y, c[1]) + Typed(275, y, c[2]) + Typed(358, y, c[3]) + Typed(444, y, c[4]) + Typed(514, y, c[5]);
        var document = Strict.Read(With(b =>
        {
            b.MoreFonts = $"/F9 {b.Add($"<</Type/Font/Subtype/Type1/BaseFont/ABCDEF+T1/Encoding/WinAnsiEncoding/FirstChar 32/LastChar 126/Widths[{string.Join(' ', Enumerable.Repeat(600, 95))}]>>")} 0 R";
            b.Page(Typewritten(700, "No", "Description", "Price", "Quantity", "Tax", "Net") + Typewritten(684, "1", "Citric acid", "1.0000", "-5 pcs", "19 %", "-5.00") + Typed(156, 673, "sold in one bottle of 100 ml each")
                + Typewritten(650, "2", "Jam sugar", "1.4500", "-2 pcs", "7 %", "-2.90") + Typed(156, 639, "sold in one box of 250 g each"));
        }));
        var table = Assert.Single(document.Blocks.OfType<Table>());
        Assert.Equal(["1", "Citric acid sold in one bottle of 100 ml each", "1.0000", "-5 pcs", "19 %", "-5.00"], Row(table, 1));
        Assert.Equal(["2", "Jam sugar sold in one box of 250 g each", "1.4500", "-2 pcs", "7 %", "-2.90"], Row(table, 2));
    }

    [Fact]
    public void Two_such_tables_close_to_each_other_stay_two()
    {
        static string Tax(double y, params string[] c) => At(60, y, c[0]) + Right(300, y, c[1]) + Right(400, y, c[2]) + Right(540, y, c[3]);
        var document = Strict.Read(OnePage(Headings + Item(636, "1", "Accounting", "1", "149.99", "149.99", "23%", "184.49") + Item(618, "2", "Paper", "24", "28.50", "684.00", "23%", "841.32")
            + At(60, 580, "Tax by rate", 12, "F2") + Tax(556, "Rate", "Net", "Tax", "Gross") + Tax(540, "Standard rate", "833.99", "191.82", "1,025.81") + Tax(524, "Lower rate", "89.00", "7.12", "96.12")));
        var tables = document.Blocks.OfType<Table>().ToList();
        Assert.Equal([(3, 7), (3, 4)], tables.Select(t => (t.RowCount, t.ColumnCount)));
        Assert.Equal(["Lower rate", "89.00", "7.12", "96.12"], Row(tables[1], 2));
        Assert.Contains(document.Blocks.OfType<TextBlock>(), b => b.Text == "Tax by rate");
    }

    [Fact]
    public void A_column_of_text_beside_the_rows_is_not_taken_into_them()
    {
        string[] prose = ["The committee met twice and went", "through the reports that had been", "sent to it in the spring. Most of", "them were whole, and those that", "were not went back to the people", "who wrote them, with a list of the", "things that were missing in them.", "The second meeting was held in", "October and dealt with the plan"];
        static string Entry(double y, params string[] c) => At(330, y, c[0]) + Right(430, y, c[1]) + Right(485, y, c[2]) + Right(540, y, c[3]);
        var column = Enumerable.Range(0, 4).SelectMany(_ => prose).ToArray();
        // The rows stand at the height of lines in the other column, as they often do.
        var document = Strict.Read(OnePage(Lines(60, 700, 12, column) + Lines(330, 700, 12, prose[..7])
            + Entry(592, "Model", "First", "Second", "Third") + Entry(580, "Rules", "12.50", "13.75", "14.25") + Entry(568, "Words", "22.50", "23.75", "24.25") + Entry(556, "Both", "32.50", "33.75", "34.25") + Lines(330, 532, 12, prose)));
        var table = Assert.Single(document.Blocks.OfType<Table>());
        Assert.Equal((4, 4), (table.RowCount, table.ColumnCount));
        Assert.Equal(["Words", "22.50", "23.75", "24.25"], Row(table, 2));
        // Four times in the left column, once over the table and once under it.
        Assert.Equal(6, document.ToText().ReplaceLineEndings(" ").Split("sent to it in the spring. Most of them were whole").Length - 1);
    }

    [Fact]
    public void A_table_under_a_column_of_text_beside_rows_keeps_its_first_column()
    {
        // Above, a text goes on beside the rows; below, the first column of another table stands where that text was.
        static string Short(double y, string name, string quantity, string price, string sum) => At(300, y, name) + Right(420, y, quantity) + Right(480, y, price) + Right(540, y, sum);
        static string Long(double y, string name, string quantity, string price, string sum) => At(60, y, name) + Right(420, y, quantity) + Right(480, y, price) + Right(540, y, sum);
        var tables = Strict.Read(OnePage(Lines(60, 740, 12, [.. Enumerable.Repeat("text that goes on for many lines here", 16)])
            + Short(704, "Paper", "2", "10.00", "20.00") + Short(692, "Ink", "1", "35.50", "35.50") + Short(680, "Pens", "10", "1.20", "12.00")
            + Long(440, "Service", "Hours", "Price", "Sum") + Long(424, "Cleaning of the office", "12", "40.00", "480.00") + Long(408, "Repair of the roof", "30", "90.00", "2,700.00") + Long(392, "Garden", "8", "35.00", "280.00"))).Blocks.OfType<Table>().ToList();
        Assert.Contains(tables, t => t[0, 0]?.Text == "Paper" && t.ColumnCount == 4);
        var last = Assert.Single(tables, t => t.Cells.Any(c => c.Text == "2,700.00"));
        Assert.Equal(["Repair of the roof", "30", "90.00", "2,700.00"], Row(last, 2));
    }

    [Fact]
    public void A_row_without_its_first_thing_does_not_lose_the_second_to_it()
    {
        // The rows were set each for itself, and the name of the first is so long that it stands over the quantities of the others.
        var table = Assert.Single(Strict.Read(OnePage(
            At(60, 716, "Name", 10, "F2") + At(330, 716, "Qty", 10, "F2") + Right(430, 716, "Price", 10, "F2") + Right(540, 716, "Sum", 10, "F2")
            + At(60, 700, "A long description of what was delivered to the site") + At(312, 700, "10") + Right(430, 700, "5.00") + Right(540, 700, "50.00")
            + At(60, 680, "Short") + At(270, 680, "1") + Right(430, 680, "5.00") + Right(540, 680, "5.00")
            + At(270, 660, "2") + Right(430, 660, "10.00") + Right(540, 660, "20.00"))).Blocks.OfType<Table>());
        Assert.Equal(["Short", "1", "5.00", "5.00"], Row(table, 2));
        Assert.Equal(["", "2", "10.00", "20.00"], Row(table, 3));
    }

    [Fact]
    public void A_text_that_ends_beside_the_rows_does_not_take_the_names_of_those_under_it()
    {
        static string Short(double y, string name, string quantity, string price, string sum) => At(300, y, name) + Right(420, y, quantity) + Right(480, y, price) + Right(540, y, sum);
        static string Long(double y, string name, string quantity, string price, string sum) => At(60, y, name) + Right(420, y, quantity) + Right(480, y, price) + Right(540, y, sum);
        var document = Strict.Read(OnePage(Lines(60, 740, 12, [.. Enumerable.Repeat("text that goes on for many lines here", 6)])
            + Short(704, "Paper", "2", "10.00", "20.00") + Short(692, "Ink", "1", "35.50", "35.50") + Short(680, "Pens", "10", "1.20", "12.00")
            + Long(620, "Cleaning of the office", "12", "40.00", "480.00") + Long(604, "Repair of the roof", "30", "90.00", "2,700.00") + Long(588, "Care of the garden", "8", "35.00", "280.00")));
        var last = Assert.Single(document.Blocks.OfType<Table>(), t => t.Cells.Any(c => c.Text == "2,700.00"));
        Assert.Contains(last.Cells, c => c.Text == "Repair of the roof" && c.Row == last.Cells.First(x => x.Text == "2,700.00").Row);
        Assert.Equal(6, document.ToText().Split("text that goes on for many lines here").Length - 1);
    }

    [Fact]
    public void A_description_does_not_go_into_an_empty_column_that_it_covers()
    {
        static string Entry(double y, string id, double x, string text, string price, string sum) => (id.Length > 0 ? At(60, y, id) : "") + At(x, y, text) + Right(430, y, price) + Right(540, y, sum);
        var table = Assert.Single(Strict.Read(OnePage(Entry(700, "1", 100, "fee for the site", "5.00", "10.00") + Entry(684, "2", 100, "fee for the site", "6.00", "12.00")
            + Entry(668, "", 54.02, "Overhead fee for the site", "7.00", "14.00"))).Blocks.OfType<Table>());
        Assert.Equal(["", "Overhead fee for the site", "7.00", "14.00"], Row(table, table.RowCount - 1));
    }

    [Fact]
    public void Pages_full_of_rows_that_make_no_table_take_no_longer_than_others()
    {
        // Every row could begin a table, and none follows the one before.
        var rows = new System.Text.StringBuilder();
        for (var i = 0; i < 12_000; i++) rows.Append(At(60 + i * 37 % 200, 800 - i * 0.06, $"{i % 90 + 10}.25  {i % 80 + 10}.50  {i % 70 + 10}.75", 1 + i % 3));
        var watch = Stopwatch.StartNew();
        Document.Read(OnePage(rows.ToString()));
        Assert.True(watch.Elapsed < Patience.Seconds(15), $"{watch.Elapsed}");
    }

    [Fact]
    public void A_page_of_thousands_of_rows_between_two_lines_is_read_in_their_number_and_not_in_its_square()
    {
        // Both ways of finding tables see it, and every row of one is looked for in the other. The page is as high as a house: letters too small to see would be left out.
        static double Seconds(int count)
        {
            var height = count * 11 + 60;
            var rows = new System.Text.StringBuilder($"0.6 w 60 {height - 19} m 540 {height - 19} l S 0.6 w 60 20 m 540 20 l S ");
            for (var r = 0; r < count; r++) for (var c = 0; c < 12; c++) rows.Append(At(62 + c * 40, height - 22 - r * 11, $"{10 + (r * 7 + c) % 90}.25", 8));
            var file = With(b =>
            {
                b.Size = (600, height);
                b.Page(rows.ToString());
            });
            var watch = Stopwatch.StartNew();
            Assert.Equal(count, Assert.Single(Strict.Read(file).Blocks.OfType<Table>()).RowCount);
            return watch.Elapsed.TotalSeconds;
        }
        // Four times the rows take about four times as long, and would take more than ten times if each were compared with all. The machine may be busy, so one good try is enough.
        Seconds(500);
        Assert.Contains(Enumerable.Range(0, 4), _ => Seconds(2_000) * 8 > Seconds(8_000));
    }
}
