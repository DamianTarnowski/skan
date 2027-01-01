using System.Diagnostics;
using Skan.Values;

namespace Skan.Tests.Ai;

/// <summary>Tables "w tys. zł", "in millions of euros", "TEUR": what is printed is not the amount.</summary>
public class ScaleTests
{
    private static Table Table(params string[][] rows) =>
        new(rows.Length, rows.Max(r => r.Length), [.. rows.SelectMany((r, y) => r.Select((t, x) => new TableCell(y, x, t)).Where(c => c.Text.Length > 0))]) { HeaderRows = 1 };

    private static Document With(params Block[] blocks) => new() { Format = DocumentFormat.Pdf, Blocks = [.. blocks] };

    private static string Scales(Document document) => string.Join(" ", document.Blocks.OfType<Table>().Last() is var table ? document.ScalesOf(table).Zip(table.Cells).Where(c => c.Second.Row > 0 && c.Second.Column > 0).Select(c => c.First?.ToString("0") ?? "?") : []);

    [Theory]
    [InlineData("w tys. zł", 3, "PLN")]
    [InlineData("(w tys. PLN)", 3, "PLN")]
    [InlineData("tys. zł", 3, "PLN")]
    [InlineData("Dane w tysiącach złotych", 3, "PLN")]
    [InlineData("W TYS. ZŁ", 3, "PLN")]
    [InlineData("[mln zł]", 6, "PLN")]
    [InlineData("w mln", 6, null)]
    [InlineData("w milionach złotych", 6, "PLN")]
    [InlineData("w mld zł", 9, "PLN")]
    [InlineData("In millions of euros", 6, "EUR")]
    [InlineData("In millions of euros Notes", 6, "EUR")]
    [InlineData("(in thousands)", 3, null)]
    [InlineData("$ in thousands", 3, "USD")]
    [InlineData("in thousands of US dollars", 3, "USD")]
    [InlineData("EUR million", 6, "EUR")]
    [InlineData("€ million", 6, "EUR")]
    [InlineData("€m", 6, "EUR")]
    [InlineData("£'000", 3, "GBP")]
    [InlineData("€000s", 3, "EUR")]
    [InlineData("USD '000", 3, "USD")]
    [InlineData("US$ bn", 9, "USD")]
    [InlineData("2024 TEUR", 3, "EUR")]
    [InlineData("TEUR1)", 3, "EUR")]
    [InlineData("31.12.2024\nTEUR", 3, "EUR")]
    [InlineData("T€", 3, "EUR")]
    [InlineData("in Tsd. €", 3, "EUR")]
    [InlineData("Mio. EUR", 6, "EUR")]
    [InlineData("in Mio. Euro", 6, "EUR")]
    [InlineData("en milliers d'euros", 3, "EUR")]
    [InlineData("k€", 3, "EUR")]
    [InlineData("en M€", 6, "EUR")]
    [InlineData("en miles de euros", 3, "EUR")]
    [InlineData("in migliaia di euro", 3, "EUR")]
    [InlineData("v tis. Kč", 3, "CZK")]
    [InlineData("v mil. Kč", 6, "CZK")]
    [InlineData("EUR", 0, "EUR")]
    [InlineData("2024 EUR", 0, "EUR")]
    public void Headings_say_the_scale(string text, int noughts, string? money) => Assert.Equal(new Scale((byte)noughts, money), new ScaleReader().Read(text, ScalePlace.Heading));

    [Theory]
    [InlineData("12 mln zł")]
    [InlineData("Umowy powyżej 1 mln zł")]
    [InlineData("TEUR 952")]
    [InlineData("(Vorjahr: TEUR 1.380)")]
    [InlineData("(Vorjahr: TEUR\n1.380)")]
    [InlineData("1 000 EUR netto")]
    [InlineData("1,000 EUR net")]
    [InlineData("Milestone")]
    [InlineData("m")]
    [InlineData("Wartość")]
    [InlineData("2024 EUR, 2023 TEUR")]
    [InlineData("500 miles")]
    public void Amounts_and_other_words_are_no_scale(string text) => Assert.Equal(0, new ScaleReader().Read(text, ScalePlace.Heading)?.Noughts ?? 0);

    [Theory]
    [InlineData("Dane w sprawozdaniu finansowym zostały wykazane w milionach złotych.", 6)]
    [InlineData("All amounts are presented in thousands of euros unless stated otherwise.", 3)]
    [InlineData("Die Beträge sind in Tausend Euro angegeben.", 3)]
    [InlineData("Wartość umowy to 5 milionów złotych.", null)]
    [InlineData("It was bought by people in millions of cars.", null)]
    [InlineData("Firma działa w tysiącach miast.", null)]
    public void A_sentence_may_speak_for_the_document(string text, int? noughts) => Assert.Equal(noughts, new ScaleReader().Read(text, ScalePlace.Sentence)?.Noughts);

    [Fact]
    public void An_amount_is_found_in_full_and_as_printed()
    {
        var document = With(Table(["w tys. zł", "2026", "2025"], ["Przychody", "1 234", "(56,7)"], ["Marża", "12%", "5 zł"]));
        var full = Assert.Single(document.LocateNumber(1_234_000));
        Assert.Equal((QuoteMatchKind.Normalized, "1 234", 1000m), (full.Kind, full.Text, full.Scale));
        var printed = Assert.Single(document.LocateNumber(1234));
        Assert.Equal((QuoteMatchKind.Exact, "1 234", 1000m), (printed.Kind, printed.Text, printed.Scale));
        Assert.Equal(1000, Assert.Single(document.LocateNumber(-56_700)).Scale);
        Assert.Empty(document.LocateNumber(56_700));
        // A percentage and an amount with its currency say themselves what they are.
        Assert.Empty(document.LocateNumber(12_000));
        Assert.Empty(document.LocateNumber(5_000));
        Assert.Equal(1, Assert.Single(document.LocateNumber(5)).Scale);
        Assert.Equal("1000 1000 1 1", Scales(document));
    }

    [Fact]
    public void What_is_nearest_decides()
    {
        Assert.Equal("1 1000", Scales(With(Table(["Aktywa", "2026 EUR", "2025 TEUR"], ["Kasa", "1.234.567,89", "1.100"]))));
        Assert.Equal("1000000 1000000", Scales(With(new Paragraph("(w mln zł)"), Table(["", "2026", "2025"], ["Kasa", "12,5", "13,1"]))));
        Assert.Equal("1000000 1000000", Scales(With(new Heading("Bilans w mln zł", 2), new Paragraph("Na koniec roku:"), Table(["", "2026", "2025"], ["Kasa", "12,5", "13,1"]))));
        Assert.Equal("1000000 1000000 1000 1000", Scales(With(Table(["w mln zł", "2026", "2025"], ["Przychody", "12,5", "13,1"], ["Podatek (w tys. zł)", "340", "350"]))));
        Assert.Equal("1000 1000 1 1", Scales(With(Table(["", "2026", "2025"], ["Przychody, w tys. zł", "340", "350"], ["Pracownicy", "34", "35"]))));
        Assert.Equal("1000000", Scales(With(new Paragraph("(w mln zł)") { Role = BlockRole.PageHeader, Page = 1 }, new Paragraph("Kasa"), Table(["", "2026"], ["Kasa", "12,5"]) with { Page = 1 })));
        Assert.Equal("1000", Scales(With(Table(["", "2026"], ["Kasa", "12,5"]) with { Name = "Bilans (w tys. zł)" })));
        Assert.Equal("1", Scales(With(Table(["", "2026"], ["Kasa", "12,5"]))));
    }

    [Fact]
    public void Units_in_a_line_over_the_table_go_to_its_columns()
    {
        var table = Table(["", "31.12.2026", "31.12.2025"], ["Kasse", "1.234.567,89", "1.100"]);
        Assert.Equal("1 1000", Scales(With(new Paragraph("EUR TEUR"), table)));
        Assert.Equal("1000 1000", Scales(With(new Paragraph("TEUR TEUR"), table)));
        Assert.Equal("1 1", Scales(With(new Paragraph("EUR TEUR EUR TEUR"), table))); // it cannot be told which is which
    }

    [Fact]
    public void A_table_that_goes_on_keeps_its_heading()
    {
        Table head = new(1, 3, [new(0, 0, "Art"), new(0, 1, "TEUR"), new(0, 2, "%")]) { HeaderRows = 1 }, rest = Table(["Kasse", "1.100,5", "3,5"], ["Bank", "2.200,5", "4,5"]);
        Assert.Equal("1000 1", Scales(With(head, rest)));
        // Two tables beside each other are likely in the same unit, but nobody says so.
        Assert.Equal("?", Scales(With(Table(["w tys. zł", "2026"], ["Kasa", "12"]), Table(["", "2026"], ["Bank", "13"]))));
    }

    [Fact]
    public void What_is_no_money_is_left_alone()
    {
        Assert.Equal("1 1000 1", Scales(With(Table(["w tys. zł", "Nota", "2026", "Zmiana %"], ["Kasa", "5", "1 200", "3,5"]))));
        Assert.Equal("? 1000", Scales(With(Table(["w tys. zł", "2026"], ["Zysk na akcję (EPS)", "1,23"], ["Kasa", "12"]))));
        // The currencies of a position, not full amounts.
        Assert.Equal("? ?", Scales(With(Table(["w tys.", "EUR", "USD"], ["Kasa", "12", "13"]))));
    }

    [Fact]
    public void A_sentence_for_the_whole_document_is_only_likely()
    {
        var table = Table(["", "2026"], ["Kasa", "1 234"]);
        var document = With(new Paragraph("Kwoty w sprawozdaniu przedstawiono w tysiącach złotych."), new Paragraph("a"), new Paragraph("b"), new Paragraph("c"), table);
        Assert.Equal("?", Scales(document));
        Assert.Equal((QuoteMatchKind.Uncertain, null), Assert.Single(document.LocateNumber(1_234_000)) is var match ? (match.Kind, match.Scale) : default);
        Assert.Equal("1", Scales(document with { Blocks = [new Paragraph("Other amounts are presented in millions of euros."), .. document.Blocks] }));
    }

    [Fact]
    public void A_sheet_that_shows_thousands_is_not_multiplied_twice()
    {
        // 1,234,567 shown by the format "#,##0," under a heading that says so, and a cell that holds 1234.5 itself.
        var document = With(new Table(3, 2, [new(0, 0, "w tys. zł"), new(0, 1, "2026"), new(1, 0, "Kasa"), new(1, 1, "1 235") { Number = 1_234_567 }, new(2, 0, "Bank"), new(2, 1, "1 235") { Number = 1_234.5 }]) { HeaderRows = 1 });
        Assert.Equal("1 235", Assert.Single(document.LocateNumber(1_234_567)).Text);
        Assert.Empty(document.LocateNumber(1_234_567_000));
        Assert.Equal(QuoteMatchKind.Normalized, Assert.Single(document.LocateNumber(1_234_500)).Kind);
    }

    [Fact]
    public void A_chunk_tells_the_scale_that_stands_outside_it()
    {
        var table = new Table(200, 2, [new(0, 0, ""), new(0, 1, "2026"), .. Enumerable.Range(1, 199).SelectMany(i => (TableCell[])[new(i, 0, $"Pozycja {i}"), new(i, 1, $"{i} 000,5")])]) { HeaderRows = 1, Page = 1 };
        var document = With(new Paragraph("(w tys. zł)") { Role = BlockRole.PageHeader, Page = 1 }, new Paragraph("Zestawienie") { Page = 1 }, table);
        var chunks = document.Chunks(new() { MaxTokens = 200 });
        Assert.True(chunks.Count > 5);
        Assert.All(chunks, c => Assert.Equal(1000, c.Scale));
        Assert.DoesNotContain("tys.", chunks[1].Text);
        // Two columns in two units: the header in the text says which is which.
        Assert.Equal(1, Assert.Single(With(Table(["", "2026 EUR", "2025 TEUR"], ["Kasa", "1.234.567,89", "1.100"])).Chunks()).Scale);
        Assert.Equal(1, Assert.Single(With(new Paragraph("Bez tabeli w tys. zł")).Chunks()).Scale);
    }

    // What a review by another program found.
    [Fact]
    public void A_full_amount_behind_a_cell_is_not_to_be_multiplied()
    {
        var document = With(new Table(3, 2, [new(0, 0, "in thousands"), new(0, 1, "2025"), new(1, 0, "Sales"), new(1, 1, "1 235") { Number = 1_234_567 }, new(2, 0, "Costs"), new(2, 1, "1 235") { Number = 1_234.5 }]) { HeaderRows = 1 });
        var table = (Table)document.Blocks[0];
        Assert.Equal([null, null, null, 1_234_567m, null, 1_234_500m], table.Values().Zip(document.ScalesOf(table), (v, s) => v * s).Select((v, i) => i == 1 ? null : v));
        Assert.Equal(1000, Assert.Single(document.LocateNumber(1_234_567)).Scale); // of what is printed
        Assert.Equal([1000m, 1000m], [document.ScalesOf(table, asPrinted: true)[3], document.ScalesOf(table, asPrinted: true)[5]]);
    }

    [Theory]
    [InlineData("12 million EUR", "1")]
    [InlineData("1 234 TEUR", "1")]
    [InlineData("Amounts are in euros, not in thousands of euros.", "1")]
    [InlineData("Kwoty w zł, a nie w tys. zł", "1")]
    [InlineData("31.12.2025 TEUR", "1000")]
    [InlineData("2025 TEUR", "1000")]
    [InlineData("TEUR1)", "1000")]
    [InlineData("In thousands of euros, unless otherwise stated", "1000")]
    public void Only_a_heading_over_a_table_is_one(string line, string scale) => Assert.Equal(scale, Scales(With(new Paragraph(line), Table(["Item", "2025"], ["Sales", "7"]))));

    [Theory]
    [InlineData("Revenue", "10", "1000000")]
    [InlineData("Margin %", "12", "1")]
    [InlineData("Margin (%)", "12", "1")]
    [InlineData("Number of employees", "12", "?")]
    public void The_name_of_a_row_may_say_that_it_is_no_money(string name, string value, string scale) => Assert.Equal(scale, Scales(With(Table(["in millions", "2025"], [name, value]))));

    [Fact]
    public void A_numbered_row_has_its_name_after_the_number()
    {
        var document = With(new Paragraph("in millions"), Table(["No.", "Item", "2025"], ["1", "Profit (in thousands)", "7"], ["2", "Sales", "8"]));
        Assert.Equal("7", Assert.Single(document.LocateNumber(7_000)).Text);
        Assert.Equal("8", Assert.Single(document.LocateNumber(8_000_000)).Text);
    }

    [Fact]
    public void An_amount_may_look_like_a_year()
    {
        var over = new Paragraph("in thousands");
        Assert.Equal("1000 1000", Scales(With(over, Table(["Item", "2025"], ["Sales", "7"], ["Cost", "2050"]))));
        Assert.Equal("1000 1000 1000 1000", Scales(With(over, Table(["Item", "2025", "2024"], ["Sales", "7", "8"], ["Cost", "2025", "8"]))));
        // A heading in the middle, and a column of years.
        Assert.Equal("1000 1000 1 1 1000 1000", Scales(With(over, Table(["Item", "2025", "2024"], ["Sales", "7", "8"], ["Costs", "2025", "2024"], ["Rent", "3", "4"]))));
        Assert.Equal("1 1000 1 1000", Scales(With(over, Table(["Name", "Founded", "Sales"], ["One", "1999", "7"], ["Two", "2004", "8"]))));
    }

    [Fact]
    public void A_loss_with_its_currency_is_printed_in_full()
    {
        var document = With(Table(["in thousands", "2025"], ["Loss", "-$5"], ["Other", "$7"], ["Sales", "9"]));
        Assert.Equal("1 1 1000", Scales(document));
        Assert.Empty(document.LocateNumber(-5_000));
    }

    [Fact]
    public void A_scale_that_is_only_likely_is_not_told_as_sure()
    {
        var document = With(new Paragraph("All amounts are presented in thousands of euros."), new Paragraph("One."), new Paragraph("Two."), new Paragraph("Three."), new Paragraph("Four."), Table(["Item", "2025"], ["Sales", "7"]));
        Assert.Equal("?", Scales(document));
        Assert.Null(Assert.Single(document.LocateNumber(7)).Scale);
        Assert.Equal(QuoteMatchKind.Uncertain, Assert.Single(document.LocateNumber(7_000)).Kind);
    }

    [Theory]
    [InlineData("TEUR 1.25", "1")] // an amount, and no date
    [InlineData("Amounts are NOT (in millions of euros)", "1")]
    [InlineData("Not audited (in millions of euros)", "1000000")]
    public void A_line_that_says_something_else_is_no_heading(string line, string scale) => Assert.Equal(scale, Scales(With(new Paragraph(line), Table(["Item", "Value"], ["Sales", "1,234"]))));

    [Fact]
    public void The_year_of_a_founding_is_no_amount()
    {
        var document = With(Table(["in TEUR", "Founded", "Capital"], ["Firm A", "1999", "1,234"], ["Firm B", "1899", "5,678"]));
        var scales = document.ScalesOf((Table)document.Blocks[0]);
        Assert.Equal([1m, 1000m, 1m, 1000m], [scales[4], scales[5], scales[7], scales[8]]);
    }

    [Fact]
    public void A_table_of_another_document_is_refused() => Assert.Throws<ArgumentException>(() => With().ScalesOf(Table(["a"], ["1"])));

    [Fact]
    public void Hostile_tables_take_their_time()
    {
        const int Many = 60_000;
        Document[] documents =
        [
            With(new Table(Many, 2, [.. Enumerable.Range(0, Many).Select(i => new TableCell(i, 0, "TEUR"))]) { HeaderRows = Many }),
            With(new Table(1_001, 2_000, [.. Enumerable.Range(0, 1_000).Select(i => new TableCell(i, 1, "TEUR") { ColumnSpan = 1_999 }), .. Enumerable.Range(0, 2_000).Select(i => new TableCell(1_000, i, "5"))]) { HeaderRows = 1_000 }),
            With([.. Enumerable.Range(0, 20).Select(_ => new Paragraph(string.Concat(Enumerable.Repeat("w mln zł ", 20_000))))]),
            With([.. Enumerable.Range(0, Many).Select(i => i % 2 == 0 ? (Block)new Paragraph("TEUR TEUR") : new Table(1, 2, [new(0, 0, "1"), new(0, 1, "2")]))]),
            With(Table([new string('(', 390)], [string.Concat(Enumerable.Repeat("'000", 100))])),
            With(new Table(2, Many, [.. Enumerable.Range(0, Many).Select(i => new TableCell(0, i, "EUR")), .. Enumerable.Range(0, Many).Select(i => new TableCell(1, i, "1"))]) { HeaderRows = 1 }),
            With([new Table(1, Many, [.. Enumerable.Range(0, Many).Select(i => new TableCell(0, i, "EUR"))]), .. Enumerable.Range(0, Many).Select(_ => new Table(1, 2, [new(0, 0, "One"), new(0, 1, "Two")]))]),
        ];
        var watch = Stopwatch.StartNew();
        foreach (var document in documents)
        {
            document.LocateNumber(5000);
            foreach (var table in document.Blocks.OfType<Table>()) document.ScalesOf(table);
        }
        Assert.True(watch.Elapsed < Patience.Seconds(20), watch.Elapsed.ToString());
    }
}
