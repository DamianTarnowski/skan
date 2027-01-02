using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Skan.Tests.Ai;

public class ValueTests(ITestOutputHelper log)
{
    private static Document Doc(params Block[] blocks) => new() { Format = DocumentFormat.Docx, Blocks = blocks };

    private static Document Text(string text) => Doc(new Paragraph(text));

    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    private static Table Column(params string[] texts) => new(texts.Length, 1, [.. texts.Select((t, i) => new TableCell(i, 0, t))]);

    private static Table Rows(int headers, params string[][] rows) =>
        new(rows.Length, rows.Max(r => r.Length), [.. rows.SelectMany((r, y) => r.Select((t, x) => new TableCell(y, x, t)).Where(c => c.Text.Length > 0))]) { HeaderRows = headers };

    [Theory]
    [InlineData("Do zapłaty 1 234,56 zł brutto", "1234.56", "1 234,56")]
    [InlineData("Do zapłaty 1\u00A0234,56 zł", "1234.56", "1\u00A0234,56")]
    [InlineData("Do zapłaty 1\u202F234,56\u00A0zł", "1234.56", "1\u202F234,56")]
    [InlineData("Do zapłaty 1.234,56 EUR", "1234.56", "1.234,56")]
    [InlineData("Total $1,234.56 due", "1234.56", "1,234.56")]
    [InlineData("Total CHF 1'234.56", "1234.56", "1'234.56")]
    [InlineData("Total CHF 1’234’567.–", "1234567", "1’234’567.–")]
    [InlineData("Kwota 1 234,50 zł", "1234.5", "1 234,50")]
    [InlineData("Kwota 1234,5zł", "1234.50", "1234,5")]
    [InlineData("Kwota PLN1234,50.", "1234.50", "1234,50")]
    [InlineData("Kwota 1 234,- zł", "1234", "1 234,-")]
    [InlineData("Kwota 1234,00", "1234", "1234,00")]
    [InlineData("Kwota 1234.", "1234", "1234")]
    [InlineData("Razem 12 345 678 zł", "12345678", "12 345 678")]
    [InlineData("Razem 12.345.678 zł", "12345678", "12.345.678")]
    [InlineData("temperature of -5 degrees", "-5", "-5")]
    [InlineData("wynik −5,2 mln", "-5200000", "−5,2 mln")]
    [InlineData("wynik –5,2 mln zł", "-5200000", "–5,2 mln")]
    [InlineData("obrót 1,2 mln zł w roku", "1200000", "1,2 mln")]
    [InlineData("obrót 1 250,5 tys. zł w roku", "1250500", "1 250,5 tys.")]
    [InlineData("obrót 12 tys zł", "12000", "12 tys")]
    [InlineData("revenue of $1.2 million in", "1200000", "1.2 million")]
    [InlineData("revenue of $1.2bn in", "1200000000", "1.2bn")]
    [InlineData("Umsatz von 3,45 Mrd. Euro", "3450000000", "3,45 Mrd.")]
    [InlineData("dług 2 biliony zł", "2000000000000", "2 biliony")]
    [InlineData("strata -$1.2 million was", "-1200000", "-$1.2 million")]
    [InlineData("saldo: -$1,234.56", "-1234.56", "-$1,234.56")]
    [InlineData("saldo: 1 234,56- PLN", "-1234.56", "1 234,56-")]
    [InlineData("saldo: PLN -20,00", "-20", "-20,00")]
    [InlineData("wzrost o 12% rok do roku", "12", "12%")]
    [InlineData("wzrost o 12,5 % rok do roku", "0.125", "12,5 %")]
    [InlineData("a rate of .5 is", "0.5", ".5")]
    [InlineData("pays 10-20 zł", "20", "20")]
    [InlineData("pays 10–20 zł", "10", "10")]
    [InlineData("pays 1 200-1 500 zł", "1500", "1 500")]
    [InlineData("kwota (1 234,56 zł) zostanie", "1234.56", "1 234,56")]
    [InlineData("about 1.2E+05 units", "120000", "1.2E+05")]
    [InlineData("w 2025 123 osoby", "123", "123")]
    [InlineData("poz. 12 1 234,56", "1234.56", "1 234,56")]
    [InlineData("0,125 udziału", "0.125", "0,125")]
    [InlineData("dnia 31.12.2025 123,45 zł", "123.45", "123,45")]
    public void A_number_is_found_as_it_is_printed(string text, string value, string printed)
    {
        var match = Assert.Single(Text(text).LocateNumber(D(value)));
        Assert.Equal((QuoteMatchKind.Exact, printed), (match.Kind, match.Text));
        Assert.Equal([new QuoteRange(0, text.IndexOf(printed, StringComparison.Ordinal), printed.Length)], match.Ranges);
    }

    [Theory]
    [InlineData("wzrost o 12,5 % rok do roku", "12.5", "12,5 %")]
    [InlineData("wzrost o 12,5 % rok do roku", "0.125", null)]
    [InlineData("a fall of -3% since", "-3", "-3%")]
    [InlineData("a fall of -3% since", "3", null)]
    [InlineData("12.5 points", "12.5", null)]
    [InlineData("1250% of it", "12.5", null)]
    [InlineData("5‰ of it", "5", null)]
    [InlineData("0% of it", "0", "0%")]
    public void A_percentage_is_found_by_the_number_in_front_of_its_mark(string text, string value, string? printed) =>
        Assert.Equal(printed is null ? [] : [(QuoteMatchKind.Exact, printed)], Text(text).LocatePercentage(D(value)).Select(m => (m.Kind, m.Text)));

    [Fact]
    public void A_percentage_of_a_sheet_is_found_by_what_it_shows_and_by_what_it_holds()
    {
        var document = new Document { Format = DocumentFormat.Xlsx, Blocks = [new Table(1, 1, [new(0, 0, "12%") { Number = 0.1234 }])] };
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(document.LocatePercentage(12)).Kind);
        Assert.Equal(QuoteMatchKind.Normalized, Assert.Single(document.LocatePercentage(12.34m)).Kind);
        Assert.Empty(document.LocatePercentage(0.12m));
        Assert.Empty(document.LocatePercentage(decimal.MaxValue));
        Assert.Empty(new Document { Format = DocumentFormat.Xlsx, Blocks = [new Table(1, 1, [new(0, 0, "0%") { Number = 0 }])] }.LocatePercentage(0.0000000000000000000000000001m));
    }

    /// <summary>Who asks for 1.2 where "1.2 million" is printed has left something out, and whoever asks for one part of an amount too.</summary>
    [Theory]
    [InlineData("obrót 1,2 mln zł", "1.2", "1,2 mln")]
    [InlineData("a fine of 5 million", "5", "5 million")]
    [InlineData("kwota 1 mln 200 tys. zł", "1000000", "1 mln 200 tys.")]
    [InlineData("kwota 1 mln 200 tys. zł", "200000", "1 mln 200 tys.")]
    [InlineData("kwota 5 tys. 300 zł", "300", "5 tys. 300")]
    [InlineData("1,234 mln zł", "1234000", "1,234 mln")]
    [InlineData("1,234 mln zł", "1234000000", "1,234 mln")]
    [InlineData("1,234 mln zł", "1.234", "1,234 mln")]
    public void A_part_of_an_amount_in_words_is_not_sure(string text, string value, string printed)
    {
        var match = Assert.Single(Text(text).LocateNumber(D(value)));
        Assert.Equal((QuoteMatchKind.Uncertain, printed), (match.Kind, match.Text));
    }

    [Theory]
    [InlineData("a film of 5 minutes", "5")]
    [InlineData("5 m of cloth", "5")]
    [InlineData("5 k", "5")]
    [InlineData("5 millionaires", "5")]
    [InlineData("5 Billion", "5")] // another number in German than in English
    [InlineData("do 5 tysiąclecia", "5")]
    [InlineData("9999999999999999999999 mln", "9999999999999999999999")] // more than a decimal holds
    public void Other_words_after_a_number_change_nothing(string text, string value) => Assert.Equal(QuoteMatchKind.Exact, Assert.Single(Text(text).LocateNumber(D(value))).Kind);

    [Theory]
    [InlineData("kwota 1 mln 200 tys. zł", "1200000", "1 mln 200 tys.")]
    [InlineData("kwota 2 mld 1 mln 200 tys. 50 zł netto", "2001200050", "2 mld 1 mln 200 tys. 50")]
    [InlineData("partia miała 3 mln 092 tys. osób", "3092000", "3 mln 092 tys.")]
    [InlineData("kwota 5 tys. 050 zł", "5050", "5 tys. 050")]
    [InlineData("kwota 5 tys. 300,50 zł", "5300.50", "5 tys. 300,50")]
    [InlineData("strata -1 mln 200 tys. zł", "-1200000", "-1 mln 200 tys.")]
    [InlineData("a range of 1.2–1.5 million", "1200000", "1.2")]
    [InlineData("a range of 1.2–1.5 million", "1500000", "1.5 million")]
    [InlineData("from $5-$10 million", "5000000", "5")]
    [InlineData("from $5-$10 a day", "5", "5")]
    [InlineData("a fine of £5m.", "5000000", "5m")]
    [InlineData("revenue of $1.2M in", "1200000", "1.2M")]
    [InlineData("EUR 300k was paid", "300000", "300k")]
    [InlineData("raised $10MM", "10000000", "10MM")]
    [InlineData("worth £5-10bn", "5000000000", "5")]
    [InlineData("worth $5-10m", "5000000", "5")]
    [InlineData("zarabia 15k zł", "15000", "15k")]
    [InlineData("Saldo 1.234,56- EUR 99,00- EUR", "-1234.56", "1.234,56-")]
    [InlineData("Saldo 1.234,56- EUR 12.05.2026", "-1234.56", "1.234,56-")]
    [InlineData("Obciążenie 100,00- zł 50,00 zł", "-100", "100,00-")]
    [InlineData("Balance 1,234.56- USD 2,000.00", "-1234.56", "1,234.56-")]
    [InlineData("od EUR 5-EUR 10 za sztukę", "5", "5")]
    [InlineData("Wynik (-1 mln 200 tys. zł) był gorszy", "-1200000", "-1 mln 200 tys.")]
    public void Amounts_in_parts_ranges_and_letters_beside_a_currency(string text, string value, string printed)
    {
        var match = Assert.Single(Text(text).LocateNumber(D(value)));
        Assert.Equal((QuoteMatchKind.Exact, printed), (match.Kind, match.Text));
    }

    /// <summary>What is most often meant so, but not always.</summary>
    [Theory]
    [InlineData("kwota 1 mln 500 zł", "1000500", "1 mln 500")]
    [InlineData("od 1 do 5 mln zł", "1000000", "1")]
    [InlineData("od 1 do 5 mln zł", "1", "1")]
    [InlineData("from 10 - 20 million", "10000000", "10")]
    [InlineData("kredyt 5m EUR dla spółki", "5000000", "5m")]
    [InlineData("Kabel 10m zł netto 25,00", "10000000", "10m")]
    [InlineData("WIBOR PLN 3M wynosi 5,85%", "3000000", "3M")]
    [InlineData("USD 3M Term SOFR plus 2%", "3000000", "3M")]
    public void What_may_be_an_amount_in_parts_is_not_sure(string text, string value, string printed)
    {
        var match = Assert.Single(Text(text).LocateNumber(D(value)));
        Assert.Equal((QuoteMatchKind.Uncertain, printed), (match.Kind, match.Text));
    }

    [Theory]
    [InlineData("2 mln 500 osób", "2000500")]
    [InlineData("1,5 mln 200 tys. zł", "1700000")]
    [InlineData("1 mln 2000 tys. zł", "3000000")]
    [InlineData("200 tys. 1 mln zł", "1200000")]
    [InlineData("1 mln zł 200 tys. zł", "1200000")]
    [InlineData("1 mln, 200 tys. zł", "1200000")]
    [InlineData("10-5 million", "10000000")]
    [InlineData("kabel 10m EUR 25,00", "10000000")]
    [InlineData("EUR 5m² of cloth", "5000000")]
    [InlineData("a cable of 5m", "5000000")]
    [InlineData("artykuł 300k", "300000")]
    [InlineData("z 20 zł 5m", "5000000")]
    [InlineData("2018 $441 million 2019 $622 million", "441002019")]
    [InlineData("equal to USD 1M LIBOR", "1000000")]
    [InlineData("Styropian gr. 150mm na ścianach", "150000000")]
    [InlineData("Wełna mineralna gr. 10-15mm", "15000000")]
    [InlineData("Folia PE gr. 0,2mm", "200000")]
    [InlineData("Rura 110mm gr. ścianki 3,2mm", "110000000")]
    [InlineData("Dzieci z gr. 3b", "3000000000")]
    [InlineData("Śruba 10mm zł/szt. 2,50", "10000000")]
    [InlineData("plik CAD 10mm", "10000000")]
    [InlineData("Dom za 1,2 mln zł 300m od plaży", "300000000")]
    [InlineData("Działka za 250 tys. zł 100m od jeziora", "100000000")]
    [InlineData("2 million euro 300m from the beach", "300000000")]
    [InlineData("Saldo 1.234,56- EUR 99,00- EUR", "1234.56")]
    [InlineData("Wynik (-1 mln 200 tys. zł) był gorszy", "1200000")]
    [InlineData("10 tys. 50 gr", "10050")]
    [InlineData("Przychody 2019–2021 mln zł", "2019000000")]
    public void Two_amounts_and_metres_are_not_put_together(string text, string value) => Assert.Empty(Text(text).LocateNumber(D(value)));

    [Fact]
    public void Cells_with_a_word_for_the_noughts_have_their_full_value()
    {
        string[] texts = ["1,2 mln zł", "350 tys.", "(1,5 mln)", "12,5 mln", "2 osoby", "1 mln 200 tys.", "(1 mln 200 tys. zł)", "(-1 mln 200 tys. zł)", "gr. 150mm"];
        var table = new Table(texts.Length, 1, [.. texts.Select((t, i) => new TableCell(i, 0, t))]);
        Assert.Equal([1200000m, 350000m, -1500000m, 12500000m, null, 1200000m, -1200000m, -1200000m, null], table.Values());
    }

    [Theory]
    [InlineData("Kwota 1 234,56 zł", "234.56")]
    [InlineData("Kwota 1\u00A0234,56 zł", "234.56")]
    [InlineData("Kwota 1 234,56 zł", "1")]
    [InlineData("Kwota 1 234,56 zł", "1234")]
    [InlineData("Kwota 1 234,56 zł", "56")]
    [InlineData("Kwota 1.234,56 zł", "1.234")]
    [InlineData("dnia 12.05.2026", "12")]
    [InlineData("dnia 12.05.2026", "12.05")]
    [InlineData("dnia 12. 05. 2026", "12")]
    [InlineData("dnia 2026-05-12", "12")]
    [InlineData("dnia 2026-05-12", "-12")]
    [InlineData("dnia 12/05/2026", "2026")]
    [InlineData("konto 12 1234 5678 9012 3456 7890 1234", "1234")]
    [InlineData("konto PL12 1234 5678 9012 3456 7890 1234", "5678")]
    [InlineData("konto 12123456789012345678901234", "1234")]
    [InlineData("karta 1234 5678 9012 3456", "9012")]
    [InlineData("NIP 525-12-34-567", "525")]
    [InlineData("NIP 525-12-34-567", "567")]
    [InlineData("NIP 525 123 45 67", "525123")]
    [InlineData("NIP: 525 123 45 67", "45")]
    [InlineData("numer 525 123 45 67", "67")]
    [InlineData("PESEL 44051401359", "440514")]
    [InlineData("tel. +48 123 456 789", "123456789")]
    [InlineData("tel. 22 123 45 67", "22")]
    [InlineData("00-950 Warszawa", "950")]
    [InlineData("faktura FV/12/2026", "12")]
    [InlineData("faktura FV/12/2026", "2026")]
    [InlineData("na stronie A4", "4")]
    [InlineData("COVID-19", "19")]
    [InlineData("COVID-19", "-19")]
    [InlineData("o 12:30", "12")]
    [InlineData("o 12:30", "30")]
    [InlineData("wersja 1.2.3", "2")]
    [InlineData("sztuk 007", "7")]
    [InlineData("pays 10-20 zł", "-20")]
    [InlineData("pays 10 - 20 zł", "-20")]
    [InlineData("saldo -5,00", "5")]
    [InlineData("saldo 5,00", "-5")]
    [InlineData("saldo 5,00-", "5")]
    [InlineData("a 1½ litre", "1")]
    [InlineData("kwota 1234,56", "1234.5")]
    [InlineData("kwota 1234,56", "1234.57")]
    [InlineData("", "0")]
    public void What_only_contains_the_digits_is_not_the_number(string text, string value) => Assert.Empty(Text(text).LocateNumber(D(value)));

    [Theory]
    [InlineData("kwota 1,234", "1234")]
    [InlineData("kwota 1,234", "1.234")]
    [InlineData("kwota 1.234", "1234")]
    [InlineData("kwota 1.234", "1.234")]
    [InlineData("- 12 sztuk", "12")]
    [InlineData("- 12 sztuk", "-12")]
    [InlineData("(15.42)", "15.42")]
    [InlineData("(15.42)", "-15.42")]
    [InlineData("73 83 94 103 124", "103")]
    [InlineData("100 101 102 104 105", "102")]
    [InlineData("dodatek (12 zł) co", "-12")]
    [InlineData("art. 12g ustawy", "12")]
    [InlineData("art. 109² ustawy", "109")]
    [InlineData("dnia 31 grudnia 2026", "31")]
    [InlineData("kod 31-234", "234")]
    [InlineData("1\n234,56", "1234.56")]
    [InlineData("1\n234,56", "234.56")]
    public void What_can_be_read_in_two_ways_is_uncertain(string text, string value) => Assert.Equal(QuoteMatchKind.Uncertain, Assert.Single(Text(text).LocateNumber(D(value))).Kind);

    /// <summary>What a second reader of the code asked about: words that name an account as well as an amount, amounts in columns, short forms with a dot.</summary>
    [Theory]
    [InlineData("VAT: 1 500 zł", "1500", "1 500")]
    [InlineData("Podatek VAT do zapłaty 23 000 PLN", "23000", "23 000")]
    [InlineData("Rachunek na kwotę 10 000 zł", "10000", "10 000")]
    [InlineData("Saldo konta: 50 000", "50000", "50 000")]
    [InlineData("USt 1 900 EUR", "1900", "1 900")]
    [InlineData("Account balance: EUR 12 000", "12000", "12 000")]
    [InlineData("Account balance 1 234 567 890,50 EUR", "1234567890.50", "1 234 567 890,50")]
    [InlineData("NIP nabywcy, kwota 1 200 500 zł", "1200500", "1 200 500")]
    [InlineData("Discount: $.05 per unit", "0.05", ".05")]
    [InlineData("Rate: .05%", "0.05", ".05%")]
    [InlineData("Adjustment: -.01", "-0.01", "-.01")]
    [InlineData("Rate .5 100", "0.5", ".5")]
    [InlineData("Rate .5 100", "100", "100")]
    [InlineData("Kaufpreis: 12.500,- EUR", "12500", "12.500,-")]
    [InlineData("Do zapłaty: 1.250,- zł", "1250", "1.250,-")]
    [InlineData("Betrag: 1,250.- CHF", "1250", "1,250.-")]
    [InlineData("od 1 000-2 000 zł", "1000", "1 000")]
    [InlineData("od 1 000-2 000 zł", "2000", "2 000")]
    [InlineData("10 000–20 000 EUR", "10000", "10 000")]
    [InlineData("1'000-5'000 CHF", "5000", "5'000")]
    [InlineData("1’050–1’500 Fr.", "1050", "1’050")]
    [InlineData("saldo -Fr. 1'234.50", "-1234.50", "-Fr. 1'234.50")]
    [InlineData("razem 1 234,56 EUR- netto", "1234.56", "1 234,56")]
    [InlineData("razem 100,00 zł– brutto", "100", "100,00")]
    [InlineData("1500 2500 3500", "2500", "2500")]
    [InlineData("1200\n3400\n5600\n7800", "3400", "3400")]
    [InlineData("10 X 1200 PLN", "1200", "1200")]
    public void An_amount_is_not_taken_for_something_else(string text, string value, string printed) => A_number_is_found_as_it_is_printed(text, value, printed);

    [Theory]
    [InlineData("1 234\t567,89", "1234", "Exact")]
    [InlineData("1 234\t567,89", "567.89", "Exact")]
    [InlineData("1 234\n567,89", "1234", "Uncertain")]
    [InlineData("1 234\n567,89", "567.89", "Uncertain")]
    [InlineData("1 234\n567,89", "1234567.89", "Uncertain")]
    public void Lines_may_cut_a_number_and_columns_do_not(string text, string value, string kind) =>
        Assert.Equal(kind, Assert.Single(Text(text).LocateNumber(D(value))).Kind.ToString());

    [Theory]
    [InlineData("1 234\t567,89", "1234567.89")]
    [InlineData("VAT 123 456 789", "123456789")]
    [InlineData("REGON 123 456 789", "123456789")]
    [InlineData("nr konta 12 345 678", "12345678")]
    [InlineData("tel. 500 600", "500600")]
    [InlineData("12 3456 7890 1234 5678 9012 3456", "3456")]
    [InlineData("3456 7890 1234\n5678 9012 3456", "9012")]
    [InlineData("Kaufpreis: 12.500,- EUR", "12.5")]
    public void An_account_is_not_an_amount(string text, string value) => Assert.Empty(Text(text).LocateNumber(D(value)));

    [Theory]
    [InlineData("Fr. (1'234.50)", "-1234.50")]
    [InlineData("(1 234,56) zł.", "-1234.56")]
    [InlineData("$  (1,234.56)", "-1234.56")]
    [InlineData("( 1,234.56 )", "-1234.56")]
    [InlineData("1 234,56 zł.", "1234.56")]
    public void A_loss_is_a_loss_also_with_spaces_and_short_forms(string text, string value) => Assert.Equal(D(value), Assert.Single(Column(text).Values()));

    [Theory]
    [InlineData("1.234", 1234, "1234", "Comma")]
    [InlineData("1,234", 1234, "1234", "Point")]
    [InlineData("1,234", 1.234, "1.234", "Comma")]
    [InlineData("1,234", 1234000, "1234000", "Unknown")]
    [InlineData("1.234%", 12.34, "12.34", "Comma")]
    public void The_number_behind_a_cell_tells_what_its_mark_means(string text, double number, string value, string mark)
    {
        var document = Doc(new Table(1, 1, [new TableCell(0, 0, text) { Number = number }]));
        Assert.NotEmpty(document.LocateNumber(D(value)));
        Assert.Equal(mark, document.FindDecimalMark().ToString());
    }

    [Theory]
    [InlineData("1. 05. 03. 2026", "2026-03-05")]
    [InlineData("2026-03-05–2026-03-10", "2026-03-05")]
    [InlineData("2026-03-05–2026-03-10", "2026-03-10")]
    [InlineData("05.03.2026–10.03.2026", "2026-03-10")]
    [InlineData("5TH DAY OF MARCH, 2026", "2026-03-05")]
    [InlineData("1ER MARS 2026", "2026-03-01")]
    [InlineData("5 DE MARZO DE 2026", "2026-03-05")]
    [InlineData("5 III 2026 r.", "2026-03-05")]
    public void A_date_keeps_its_day(string text, string date) => Assert.Equal(QuoteMatchKind.Exact, Assert.Single(Text(text).LocateDate(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture))).Kind);

    [Theory]
    [InlineData("1. 05. 03. 2026", "2003-05-01")]
    [InlineData("10 X 1200 PLN", "1200-10-10")]
    [InlineData("5 X 2000 EUR", "2000-10-05")]
    [InlineData("12 V 2400", "2400-05-12")]
    [InlineData("Annex I 10, 2000", "2000-01-10")]
    public void A_size_is_not_a_date(string text, string date) => Assert.Empty(Text(text).LocateDate(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture)));

    [Fact]
    public void No_more_places_than_asked_for()
    {
        var document = Text("100 oraz 100.0 oraz (100) i 1,100 i 01/05/26, 2026-05-01");
        Assert.Single(document.LocateNumber(100, maxMatches: 1));
        Assert.Single(document.LocateDate(new(2026, 5, 1), maxMatches: 1));
    }

    [Fact]
    public void The_rest_of_the_document_tells_what_a_mark_means()
    {
        var english = Doc(new Paragraph("It cost 1,234 then."), new Paragraph("Later $2,500.50."));
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(english.LocateNumber(1234)).Kind);
        Assert.Empty(english.LocateNumber(1.234m));
        Assert.Equal(DecimalMark.Point, english.FindDecimalMark());
        var polish = Doc(new Paragraph("Kurs 1,234 wtedy."), new Paragraph("Potem 2 500,50 zł."));
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(polish.LocateNumber(1.234m)).Kind);
        Assert.Empty(polish.LocateNumber(1234));
        Assert.Equal(DecimalMark.Comma, polish.FindDecimalMark());
        // Both ways in one document decide nothing.
        Assert.Equal(DecimalMark.Unknown, Doc(new Paragraph("1.234,56 and 1,234.56")).FindDecimalMark());
        Assert.Equal(DecimalMark.Unknown, Doc(new Paragraph("Section 1.2")).FindDecimalMark());
        Assert.Equal(DecimalMark.Unknown, Doc(new Paragraph("round(x*24,60),2) + f(60,60) + g(10,20) + [1,2] [2,3] [3,4]")).FindDecimalMark());
        Assert.Equal(DecimalMark.Comma, Doc(new Paragraph("Od 1,5 do 2,5, potem 3,5.")).FindDecimalMark());
        // A table goes by its own habit.
        var mixed = Doc(new Paragraph("Kwota 1 234,56 zł, potem 3 456,78 zł"), Rows(1, ["Item", "USD"], ["Rent", "1,234"], ["Heat", "2,345.60"]));
        Assert.Equal(1, Assert.Single(mixed.LocateNumber(1234)).Ranges[0].Block);
    }

    [Theory]
    [InlineData("dnia 31.12.2026 r.", "31.12.2026")]
    [InlineData("dnia 31-12-2026", "31-12-2026")]
    [InlineData("dnia 2026-12-31T10:00", "2026-12-31")]
    [InlineData("dnia 31/12/2026", "31/12/2026")]
    [InlineData("on 12/31/2026", "12/31/2026")]
    [InlineData("31. 12. 2026", "31. 12. 2026")]
    [InlineData("dnia 31 grudnia 2026 r.", "31 grudnia 2026")]
    [InlineData("dnia 31 GRUDNIA 2026 r.", "31 GRUDNIA 2026")]
    [InlineData("dnia 31\ngrudnia\n2026 r.", "31\ngrudnia\n2026")]
    [InlineData("dnia 31 gru 2026", "31 gru 2026")]
    [InlineData("dnia 31 XII 2026", "31 XII 2026")]
    [InlineData("on December 31, 2026.", "December 31, 2026")]
    [InlineData("on Dec. 31st, 2026.", "Dec. 31st, 2026")]
    [InlineData("on 31 December 2026", "31 December 2026")]
    [InlineData("on the 31st of December, 2026", "31st of December, 2026")]
    [InlineData("31-Dec-2026", "31-Dec-2026")]
    [InlineData("am 31. Dezember 2026", "31. Dezember 2026")]
    [InlineData("le 31 décembre 2026", "31 décembre 2026")]
    [InlineData("el 31 de diciembre de 2026", "31 de diciembre de 2026")]
    [InlineData("il 31 dicembre 2026", "31 dicembre 2026")]
    [InlineData("dne 31. prosince 2026", "31. prosince 2026")]
    [InlineData("od 01.01.2026-31.12.2026", "31.12.2026")]
    public void A_date_is_found_as_it_is_printed(string text, string printed)
    {
        var match = Assert.Single(Text(text).LocateDate(new(2026, 12, 31)));
        Assert.Equal((QuoteMatchKind.Exact, printed), (match.Kind, match.Text));
        Assert.Equal(text.IndexOf(printed, StringComparison.Ordinal), match.Ranges[0].Start);
    }

    [Theory]
    [InlineData("5 października 2026", 10)]
    [InlineData("5 pazdziernika 2026", 10)]
    [InlineData("5 paz\u0301dziernika 2026", 10)]
    [InlineData("5. März 2026", 3)]
    [InlineData("5 août 2026", 8)]
    [InlineData("5 marzo 2026", 3)]
    [InlineData("5. září 2026", 9)]
    [InlineData("5. července 2026", 7)]
    [InlineData("5. června 2026", 6)]
    [InlineData("5 maja 2026", 5)]
    [InlineData("May 5, 2026", 5)]
    [InlineData("5 gennaio 2026", 1)]
    public void Months_have_names_in_seven_languages(string text, int month) => Assert.Equal(QuoteMatchKind.Exact, Assert.Single(Text(text).LocateDate(new(2026, month, 5))).Kind);

    [Theory]
    [InlineData("131.12.2026")]
    [InlineData("31.12.20261")]
    [InlineData("1.31.12.2026")]
    [InlineData("2026-12-31-5")]
    [InlineData("FV/31/12/2026")]
    [InlineData("31 grudnia")]
    [InlineData("31 grudnia 12:30")]
    [InlineData("30 grudnia 2026")]
    [InlineData("31.12.2025")]
    [InlineData("31 osób 2026")]
    [InlineData("5 grudnia 26 osób")]
    public void What_is_not_the_date_is_not_found(string text) => Assert.Empty(Text(text).LocateDate(new(2026, 12, 31)));

    [Fact]
    public void A_date_that_can_be_another_is_uncertain_until_the_document_tells()
    {
        Assert.Equal(QuoteMatchKind.Uncertain, Assert.Single(Text("31.12.26").LocateDate(new(2026, 12, 31))).Kind);
        Assert.Equal(QuoteMatchKind.Uncertain, Assert.Single(Text("31.12.26").LocateDate(new(1926, 12, 31))).Kind);
        Assert.Equal(QuoteMatchKind.Uncertain, Assert.Single(Text("03/04/2026").LocateDate(new(2026, 4, 3))).Kind);
        Assert.Equal(QuoteMatchKind.Uncertain, Assert.Single(Text("03/04/2026").LocateDate(new(2026, 3, 4))).Kind);
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(Text("04/04/2026").LocateDate(new(2026, 4, 4))).Kind);
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(Text("03.04.2026").LocateDate(new(2026, 4, 3))).Kind);
        Assert.Empty(Text("03.04.2026").LocateDate(new(2026, 3, 4)));
        var british = Text("From 03/04/2026 to 25/04/2026");
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(british.LocateDate(new(2026, 4, 3))).Kind);
        Assert.Empty(british.LocateDate(new(2026, 3, 4)));
        var american = Text("From 03/04/2026 to 04/25/2026");
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(american.LocateDate(new(2026, 3, 4))).Kind);
        Assert.Empty(american.LocateDate(new(2026, 4, 3)));
        // The day that the sheet holds decides for its cell.
        var sheet = Doc(new Table(1, 1, [new(0, 0, "3/4/2026") { Number = 46085 }]));
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(sheet.LocateDate(new(2026, 3, 4))).Kind);
        Assert.Empty(sheet.LocateDate(new(2026, 4, 3)));
    }

    [Fact]
    public void Places_on_the_page_are_given_also_when_the_end_of_a_line_cuts_the_value()
    {
        var pdf = SamplePdf.Make([["The rent is 1 234.50 EUR and the deposit of the tenant is 1", "234.75 EUR, both due on 31 December", "2026 at the latest, as agreed."]]);
        var document = Assert.IsType<ReadResult.Done>(Document.Read(pdf)).Document;
        var rent = Assert.Single(document.LocateNumber(1234.5m));
        Assert.Equal((1, 1), (rent.Page, rent.LastPage));
        Assert.Single(rent.Areas);
        var deposit = Assert.Single(document.LocateNumber(1234.75m));
        Assert.Equal((QuoteMatchKind.Exact, 2), (deposit.Kind, deposit.Areas.Count));
        Assert.True(deposit.Areas[1].Bounds.Top > deposit.Areas[0].Bounds.Top);
        Assert.Empty(document.LocateNumber(234.75m));
        Assert.Equal(2, Assert.Single(document.LocateDate(new(2026, 12, 31))).Areas.Count);
    }

    [Fact]
    public void A_cell_of_a_sheet_is_found_by_the_number_behind_it()
    {
        var document = Doc(new Table(4, 1,
        [
            new(0, 0, "1,235") { Number = 1234.5678 }, new(1, 0, "12%") { Number = 0.1234 }, new(2, 0, "2026-01-01") { Number = 46023 }, new(3, 0, "1,234") { Number = 1234 },
        ]));
        var match = Assert.Single(document.LocateNumber(1234.5678m));
        Assert.Equal((QuoteMatchKind.Normalized, "1,235", 0), (match.Kind, match.Text, match.Ranges[0].Cell));
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(document.LocateNumber(1235)).Kind);
        Assert.Equal(QuoteMatchKind.Normalized, Assert.Single(document.LocateNumber(0.1234m)).Kind);
        Assert.Empty(document.LocateNumber(46023));
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(document.LocateNumber(1234)).Kind);
        Assert.Empty(document.LocateNumber(1.234m));
    }

    [Theory]
    [InlineData("1 234,56", "1234.56")]
    [InlineData("1 234,56 zł", "1234.56")]
    [InlineData("€ 1.234,56", "1234.56")]
    [InlineData("-12", "-12")]
    [InlineData("- 12,00", "-12")]
    [InlineData("zł - 12,00", "-12")]
    [InlineData("(12,00)", "-12")]
    [InlineData("(12 zł)", "-12")]
    [InlineData("$(1,234.50)", "-1234.50")]
    [InlineData("(12) zł", "-12")]
    [InlineData("12,00-", "-12")]
    [InlineData("+3,5", "3.5")]
    [InlineData("5,2%", "0.052")]
    [InlineData("-5,2 %", "-0.052")]
    [InlineData("12,5*", "12.5")]
    [InlineData("12,5¹", "12.5")]
    [InlineData("12²", null)]
    [InlineData("1.234,56 TL", "1234.56")]
    [InlineData("0", "0")]
    [InlineData(" 7 ", "7")]
    [InlineData("0,125", "0.125")]
    [InlineData("0012", null)]
    [InlineData("(12)", null)]
    [InlineData("1,234", null)]
    [InlineData("1.234", null)]
    [InlineData("12.05.2026", null)]
    [InlineData("12:30", null)]
    [InlineData("12 kg", null)]
    [InlineData("10-20", null)]
    [InlineData("12 (5%)", null)]
    [InlineData("1 2", null)]
    [InlineData("100\n200", null)]
    [InlineData("§ 5", null)]
    [InlineData("-", null)]
    [InlineData("", null)]
    [InlineData("n/a", null)]
    [InlineData("99999999999999999999999999999999999999", null)]
    [InlineData("0.12345678901234567890123456789012345", null)]
    public void A_printed_cell_has_a_value(string text, string? value) => Assert.Equal(value is null ? null : D(value), Assert.Single(Column(text).Values()));

    [Fact]
    public void A_table_tells_how_its_numbers_are_written_and_otherwise_the_document_does()
    {
        Assert.Equal([1234m, 5.5m], Column("1,234", "$5.50").Values());
        Assert.Equal([1.234m, 5.5m], Column("1,234", "5,50").Values());
        Assert.Equal([1.234m, 5.5m], Column("1,234", "5,50").Values(DecimalMark.Point));
        Assert.Equal([1234m], Column("1,234").Values(DecimalMark.Point));
        Assert.Equal([1.234m], Column("1,234").Values(DecimalMark.Comma));
        // No number here proves anything alone, but a column with 987 among them has no three decimals.
        Assert.Equal([1234m, 987m, 12345m, 456m, 2345m], Column("1,234", "987", "12,345", "456", "2,345").Values());
        Assert.Equal([null, null, null], Column("1,234", "9,876", "12,345").Values());
        // One number with a digit left out does not turn thousands into decimals.
        Assert.Equal([null, null, null, 41.27m], Column("6,125", "79,500", "3,159", "41,27").Values());
        // Brackets are losses where one of them surely is.
        Assert.Equal([-1234.5m, -300m], Column("(1,234.50)", "(300)").Values());
        Assert.Equal(QuoteMatchKind.Exact, Assert.Single(Doc(Column("(1,234.50)", "(300)")).LocateNumber(-300)).Kind);
    }

    [Theory]
    [InlineData("0.1", 0.1, "0.1")]
    [InlineData("1,235", 1234.56, "1234.56")]
    [InlineData("0.3", 0.30000000000000004, "0.30000000000000004")]
    [InlineData("1 1/2", 1.5, "1.5")]
    [InlineData("5 kg", 5.0, "5")]
    [InlineData("1.23E+15", 1234567890123456.0, "1234567890123456")]
    [InlineData("1,235", 1234567.0, "1234567")]
    [InlineData("$ - ", 0.0, "0")]
    [InlineData("(5)", -5.0, "-5")]
    [InlineData("5.00", -5.0, "-5")]
    [InlineData("-5.00", 5.0, null)]
    [InlineData("0.000", 6.1257422745431E-17, "0.0000000000000000612574227454")]
    [InlineData("2024", 45292.0, null)]
    [InlineData("Jan-24", 45292.0, null)]
    [InlineData("1/2/2024", 45293.0, null)]
    [InlineData("1/2", 45293.0, null)]
    [InlineData("12:30", 0.520833, null)]
    [InlineData("1E+40", 1e40, null)]
    public void A_cell_of_a_sheet_gives_what_the_file_holds(string text, double number, string? value) =>
        Assert.Equal(value is null ? null : D(value), Assert.Single(new Table(1, 1, [new(0, 0, text) { Number = number }]).Values()));

    [Theory]
    [InlineData("0.1", "0.1")]
    [InlineData("0.10000000000000001", "0.1")]
    [InlineData("0.10000000000000000555", "0.1")]
    [InlineData("1234567.89", "1234567.89")]
    [InlineData("123456789012345678.12", "123456789012345678.12")]
    [InlineData("-12345678901234567891", "-12345678901234567891")]
    public void No_digit_of_a_workbook_is_lost(string written, string value)
    {
        var file = Office.OfficeFiles.Xlsx([$"<sheetData><row r=\"1\"><c r=\"A1\"><v>{written}</v></c></row></sheetData>"]);
        var document = Assert.IsType<ReadResult.Done>(Document.Read(file)).Document;
        foreach (var one in (Document[])[document, Document.FromJson(document.ToJson())])
        {
            var table = one.Blocks.OfType<Table>().Single();
            Assert.Equal(double.Parse(written, CultureInfo.InvariantCulture), table.Cells[0].Number);
        }
        Assert.Equal(document.ToJson(), Document.FromJson(document.ToJson()).ToJson());
        var cell = document.Blocks.OfType<Table>().Single().Cells[0];
        Assert.Equal(D(value), Skan.Values.ExactNumber.Of(cell));
        Assert.Equal(D(value), Skan.Values.ExactNumber.Of(Document.FromJson(document.ToJson()).Blocks.OfType<Table>().Single().Cells[0]));
        Assert.Equal(5m, Skan.Values.ExactNumber.Of(cell with { Number = 5 }));
    }

    [Fact]
    public void Rows_become_records_with_the_path_of_the_header()
    {
        var table = new Table(4, 4,
        [
            new(0, 0, "Pozycja") { RowSpan = 2 }, new(0, 1, "2025"), new(0, 2, "2026") { ColumnSpan = 2 },
            new(1, 1, "zł"), new(1, 2, "zł"), new(1, 3, "zmiana\n%"),
            new(2, 0, "Czynsz"), new(2, 1, "1 100,00"), new(2, 2, "1 234,50"), new(2, 3, "12,2%"),
            new(3, 0, "Prąd"), new(3, 2, "300 zł"),
        ]) { HeaderRows = 2 };
        var records = table.Records();
        Assert.Equal([2, 3], records.Select(r => r.Row));
        Assert.Equal(["Czynsz", "Prąd"], records.Select(r => r.Label));
        Assert.Equal(["Pozycja", "2025 / zł", "2026 / zł", "2026 / zmiana %"], records[0].Fields.Select(f => f.Name));
        Assert.Equal(["2026", "zmiana %"], records[0].Fields[3].Header);
        Assert.Equal(("12,2%", 0.122m, 9), (records[0].Fields[3].Text, records[0].Fields[3].Value, records[0].Fields[3].Cell));
        Assert.Equal(300, records[1]["2026 / zł"]?.Value);
        Assert.Null(records[1]["2025 / zł"]);
        Assert.Equal("""
            [
            {"Pozycja":"Czynsz","2025 / zł":1100.00,"2026 / zł":1234.50,"2026 / zmiana %":"12,2%"},
            {"Pozycja":"Prąd","2026 / zł":"300 zł"}
            ]
            """.ReplaceLineEndings("\n"), table.ToRecordsJson());
    }

    [Fact]
    public void Columns_without_a_name_or_with_the_same_one_can_be_told_apart()
    {
        Assert.Equal("[\n{\"1\":\"a\",\"2\":1},\n{\"1\":\"b\",\"2\":2}\n]", Rows(0, ["a", "1"], ["b", "2"]).ToRecordsJson());
        Assert.Equal(["x", "x (2)", "x (2) (2)", "x (3)", "5"], Rows(1, ["x", "x", "x (2)", "x"], ["1", "2", "3", "4", "5"]).Records()[0].Fields.Select(f => f.Name));
        Assert.Null(Rows(1, ["x", "y"], ["1", "2"]).Records()[0].Label);
        Assert.Equal("[]", new Table(0, 0, []).ToRecordsJson());
        Assert.Equal("[]", Rows(1, ["x", "y"]).ToRecordsJson());
        // A cell that covers several rows belongs to each of them.
        var merged = new Table(3, 2, [new(0, 0, "North") { RowSpan = 2 }, new(0, 1, "1"), new(1, 1, "2"), new(2, 0, "South"), new(2, 1, "3")]).Records();
        Assert.Equal(["North", "North", "South"], merged.Select(r => r.Label));
        Assert.Equal("say \"hi\" <b>", JsonDocument.Parse(Rows(1, ["a\"\n"], ["say \"hi\" <b>"]).ToRecordsJson()).RootElement[0].GetProperty("a\"").GetString());
    }

    public static TheoryData<string, string> Hostile => new()
    {
        { "a million digits", new('7', 1_000_000) },
        { "a million numbers", string.Join(' ', Enumerable.Range(0, 1_000_000).Select(i => i % 1000)) },
        { "a million groups", "1" + string.Concat(Enumerable.Repeat(" 234", 1_000_000)) },
        { "a million lines", "1" + string.Concat(Enumerable.Repeat("\n234", 1_000_000)) },
        { "a million fours", string.Concat(Enumerable.Repeat("3456 ", 1_000_000)) },
        { "marks", string.Concat(Enumerable.Repeat("1.", 1_000_000)) },
        { "commas", "1" + string.Concat(Enumerable.Repeat(",234", 1_000_000)) },
        { "dashes", string.Concat(Enumerable.Repeat("1-", 1_000_000)) },
        { "slashes", string.Concat(Enumerable.Repeat("12/", 1_000_000)) },
        { "months", string.Concat(Enumerable.Repeat("5 maja ", 500_000)) },
        { "dates", string.Concat(Enumerable.Repeat("5 maja 2026 ", 200_000)) },
        { "names", string.Concat(Enumerable.Repeat("NIP 5 NIP ", 500_000)) },
        { "letters", new string('a', 1_000_000) + "5" + new string('b', 1_000_000) },
        { "accents", string.Concat("5 ", new string('\u0301', 1_000_000), "5") },
        { "minuses", new string('-', 1_000_000) + "5" + new string('-', 1_000_000) },
        { "brackets", string.Concat(Enumerable.Repeat("(5)", 500_000)) },
        { "spaces", "5" + new string(' ', 1_000_000) + "5" },
        { "exponents", string.Concat(Enumerable.Repeat("1.5E+27 ", 300_000)) },
    };

    [Theory, MemberData(nameof(Hostile))]
    public void Whatever_stands_in_a_text_takes_no_long(string name, string text)
    {
        var clock = Stopwatch.StartNew();
        var document = Doc(new Paragraph(text), Column(text, "1,234"));
        document.LocateNumber(decimal.MaxValue);
        document.LocateNumber(decimal.MinValue);
        document.LocateNumber(234);
        document.LocateDate(DateOnly.MaxValue);
        document.LocateDate(DateOnly.MinValue);
        ((Table)document.Blocks[1]).ToRecordsJson();
        log.WriteLine($"{name}: {clock.Elapsed.TotalSeconds:F2} s");
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"{clock.Elapsed}");
    }

    [Fact]
    public void Numbers_at_the_edge_of_a_decimal_throw_nothing()
    {
        string[] texts = ["79228162514264337593543950335", "79228162514264337593543950336", "7,9E+28", "9.9E+99", "1E-28", "1.5E-28", "9999999999999999999999999999", "9 999 999 999 999 999 999 999 999 999", "0.0000000000000000000000000001%", "-79228162514264337593543950335"];
        var document = Doc([.. texts.Select(t => new Paragraph(t)), Column(texts), new Table(texts.Length, 1, [.. texts.Select((t, i) => new TableCell(i, 0, t) { Number = i % 2 == 0 ? double.MaxValue : double.Epsilon })]), new Table(3, 1, [new(0, 0, "1") { Number = double.NaN }, new(1, 0, "1") { Number = double.PositiveInfinity }, new(2, 0, "9999999999999999999999999999") { Number = 7.9e28 }])]);
        foreach (var value in (decimal[])[decimal.MaxValue, decimal.MinValue, 0, 0.0000000000000000000000000001m]) document.LocateNumber(value);
        foreach (var table in document.Blocks.OfType<Table>()) table.ToRecordsJson();
        Assert.Throws<ArgumentOutOfRangeException>(() => document.LocateNumber(1, 0));
        Assert.Equal(3, Doc([.. Enumerable.Repeat(new Paragraph("5"), 10)]).LocateNumber(5, 3).Count);
    }

    [Fact]
    public void Merged_cells_and_long_headers_do_not_multiply()
    {
        var clock = Stopwatch.StartNew();
        // A thousand cells that each cover a million rows, and rows with one cell each.
        var wide = new Table(200_000, 1_001, [.. Enumerable.Range(0, 1_000).Select(i => new TableCell(0, i, "x") { RowSpan = 200_000 }), .. Enumerable.Range(1, 199_999).Select(i => new TableCell(i, 1_000, "y"))]);
        Assert.InRange(wide.Records().Sum(r => (long)r.Fields.Count), 200_000, 2_000_000);
        var headers = new Table(1_001, 2_000, [.. Enumerable.Range(0, 1_000).Select(i => new TableCell(i, 0, $"h{i}") { ColumnSpan = 2_000 }), .. Enumerable.Range(0, 2_000).Select(i => new TableCell(1_000, i, "1"))]) { HeaderRows = 1_000 };
        Assert.Single(headers.Records());
        var name = new string('n', 1_000_000);
        var body = new Table(50_001, 1, [new(0, 0, name), .. Enumerable.Range(1, 50_000).Select(i => new TableCell(i, 0, "1"))]) { HeaderRows = 1 };
        Assert.True(body.ToRecordsJson().Length < 10_000_000);
        log.WriteLine($"{clock.Elapsed.TotalSeconds:F2} s");
        Assert.True(clock.Elapsed < Patience.Seconds(10), $"{clock.Elapsed}");
    }
}
