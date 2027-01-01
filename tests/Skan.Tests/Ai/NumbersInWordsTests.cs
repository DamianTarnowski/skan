using System.Globalization;
using System.Text;

namespace Skan.Tests.Ai;

public class NumbersInWordsTests
{
    private static Document Read(string text) => Assert.IsType<ReadResult.Done>(Document.Read(Encoding.UTF8.GetBytes(text))).Document;

    private static NumberInWords One(string text) => Assert.Single(Read(text).NumbersInWords());

    // The words were written by num2words, which owes us nothing; 20,589 of them were held against the reader, and all agreed.
    [Theory]
    [InlineData("0.50", "zero złotych, pięćdziesiąt groszy")]
    [InlineData("1.00", "jeden złoty, zero groszy")]
    [InlineData("71.43", "siedemdziesiąt jeden złotych, czterdzieści trzy grosze")]
    [InlineData("1387463.79", "milion trzysta osiemdziesiąt siedem tysięcy czterysta sześćdziesiąt trzy złote, siedemdziesiąt dziewięć groszy")]
    [InlineData("100840.34", "sto tysięcy osiemset czterdzieści złotych, trzydzieści cztery grosze")]
    [InlineData("85712.28", "eighty-five thousand, seven hundred and twelve euro, twenty-eight cents")]
    [InlineData("176081.60", "one hundred and seventy-six thousand and eighty-one euro, sixty cents")]
    [InlineData("2833072.45", "two million, eight hundred and thirty-three thousand and seventy-two euro, forty-five cents")]
    [InlineData("99657.37", "neunundneunzigtausendsechshundertsiebenundfünfzig Euro und siebenunddreißig Cent")]
    [InlineData("3467357.94", "drei Millionen vierhundertsiebenundsechzigtausenddreihundertsiebenundfünfzig Euro und vierundneunzig Cent")]
    [InlineData("1.91", "ein Euro und einundneunzig Cent")]
    public void Amounts_in_words_are_read_as_an_independent_program_writes_them(string value, string words)
    {
        var number = One($"Razem: {words}.");
        Assert.Equal(decimal.Parse(value, CultureInfo.InvariantCulture), number.Value);
        Assert.Equal(words, number.Words.Text);
    }

    [Theory]
    [InlineData("within thirty (30) days", "30", "thirty", "30")]
    [InlineData("for thirty-six (36) months", "36", "thirty-six", "36")]
    [InlineData("the sum of One Hundred Twenty-Five Thousand and No/100 Dollars ($125,000.00)", "125000", "One Hundred Twenty-Five Thousand and No/100 Dollars", "$125,000.00")]
    [InlineData("a fee of ninety-nine and seven tenths percent (99.7%)", "99.7", "ninety-nine and seven tenths percent", "99.7%")]
    [InlineData("a fee of Four and One-Half Million Dollars ($4,500,000)", "4500000", "Four and One-Half Million Dollars", "$4,500,000")]
    [InlineData("sixteen and one-half      cents ($0.165) per Card", "0.165", "sixteen and one-half      cents", "0.165")]
    [InlineData("$0.01 (one cent) per access", "0.01", "one cent", "$0.01")]
    [InlineData("50 cents (fifty cents) each", "0.5", "fifty cents", "50")]
    [InlineData("w terminie 14 (czternastu) dni", "14", "czternastu", "14")]
    [InlineData("kwota 1 230,00 zł (słownie: jeden tysiąc dwieście trzydzieści złotych 00/100)", "1230", "jeden tysiąc dwieście trzydzieści złotych 00/100", "1 230,00")]
    [InlineData("kwota 1 230,50 zł, słownie złotych: tysiąc dwieście trzydzieści 50/100", "1230.5", "tysiąc dwieście trzydzieści 50/100", "1 230,50")]
    [InlineData("kwota 2 500 000 PLN (dwa i pół miliona złotych)", "2500000", "dwa i pół miliona złotych", "2 500 000")]
    [InlineData("kwota 200 zl (slownie: dwiescie zlotych)", "200", "dwiescie zlotych", "200")]
    [InlineData("EUR 12.000.000,00 (in Worten: Euro zwölf Millionen)", "12000000", "zwölf Millionen", "12.000.000,00")]
    [InlineData("111.510.656,00 EUR (in Worten: Einhundert elf Millionen fünfhundertzehntausendsechshundertsechsundfünfzig Euro)", "111510656", "Einhundert elf Millionen fünfhundertzehntausendsechshundertsechsundfünfzig Euro", "111.510.656,00")]
    [InlineData("besteht aus zwölf (12) Mitgliedern", "12", "zwölf", "12")]
    public void Words_and_the_digits_beside_them_are_put_together(string text, string value, string words, string digits)
    {
        var number = One(text);
        Assert.Equal(decimal.Parse(value, CultureInfo.InvariantCulture), number.Value);
        Assert.Equal(words, number.Words.Text);
        Assert.True(number.Agrees);
        Assert.Equal(number.Value, number.Digits);
        Assert.Contains(digits.Trim('$', '%'), number.DigitsPlace!.Text);
    }

    [Theory]
    [InlineData("within fifty-five (45) days after the end", 55, 45)]
    [InlineData("around six [4] months of development", 6, 4)]
    [InlineData("by sixty ( 90 )  day letter of credit", 60, 90)]
    [InlineData("b) twenty-percent (25%) of the Net Proceeds", 20, 25)]
    [InlineData("nie więcej niż 16.756.258 (szesnaście milionów siedemset pięćdziesiąt sześć tysięcy dwieście trzydzieści osiem) akcji", 16756238, 16756258)]
    [InlineData("1 230,00 zł (słownie: jeden tysiąc dwieście złotych)", 1200, 1230)]
    [InlineData("30 (dreizehn) Tage", 13, 30)]
    public void A_difference_between_words_and_digits_is_told(string text, int words, int digits)
    {
        var number = One(text);
        Assert.False(number.Agrees);
        Assert.Equal((words, digits), (number.Value, number.Digits!.Value));
    }

    [Theory]
    [InlineData("three to ten (3-10) business days")]
    [InlineData("for two reasons (1) the price and (2) the time")]
    [InlineData("rounded to the nearest one-thousandth of one percent (0.001%)")]
    [InlineData("less than one half of one percent (0.5%) of the weight")]
    [InlineData("the lesser of one and one-half percent (1 1/2%) per month")]
    [InlineData("the lesser of one and one-half percent (1 ½%) per month")]
    [InlineData("installments: Year One (1998): a part")]
    [InlineData("$4,000,000 (Two Years) in all")]
    [InlineData("Every Two Hours (24x7) on call")]
    [InlineData("on the thirtieth (30th) day, the twenty-first (21) time")]
    [InlineData("dnia 26 (dwudziestego szóstego) roku dwa tysiące dwudziestego szóstego")]
    public void What_only_looks_like_a_difference_is_none(string text) => Assert.DoesNotContain(Read(text).NumbersInWords(), n => n.Agrees == false);

    [Fact]
    public void A_sum_in_words_on_its_own_line_finds_its_digits_elsewhere()
    {
        var number = One("Netto 1000,00 zł\n\nRazem do zapłaty: 1230,00 zł\n\nPozostało: 0,00 zł\n\nSłownie: jeden tysiąc dwieście trzydzieści złotych 00/100");
        Assert.True(number.Agrees);
        Assert.Equal(1, number.DigitsPlace!.Ranges[0].Block);
        var alone = One("Razem do zapłaty: 1230,00 zł\n\nSłownie: jeden tysiąc trzysta złotych");
        Assert.Equal((1300m, (decimal?)null, (bool?)null), (alone.Value, alone.Digits, alone.Agrees));
    }

    [Theory]
    [InlineData("The notice period is thirty days.", 30, "thirty")]
    [InlineData("Termin wynosi czternaście dni.", 14, "czternaście")]
    [InlineData("Die Frist beträgt einundzwanzig Tage.", 21, "einundzwanzig")]
    [InlineData("It costs the buyer ten dollars.", 10, "ten dollars")]
    public void A_number_is_found_in_words(string text, int value, string words)
    {
        var match = Assert.Single(Read(text).LocateNumber(value));
        Assert.Equal((QuoteMatchKind.Normalized, words), (match.Kind, match.Text));
    }

    [Theory]
    [InlineData("within thirty (30) days", 30, 1)] // once, in digits
    [InlineData("Dokument ten jest ważny, a ten drugi nie.", 10, 0)]
    [InlineData("The elf and the other one went home.", 11, 0)]
    [InlineData("The elf and the other one went home.", 1, 0)]
    [InlineData("pół miliona złotych", 1000000, 0)]
    [InlineData("rok dwa tysiące dwudziesty szósty", 2000, 0)]
    [InlineData("one two three", 2, 0)]
    public void Words_that_are_no_number_are_not_found(string text, int value, int count) => Assert.Equal(count, Read(text).LocateNumber(value).Count);

    [Fact]
    public void Percentages_are_found_in_words()
    {
        var document = Read("Interest of five percent a year and seven per cent after that.");
        Assert.Equal("five percent", Assert.Single(document.LocatePercentage(5)).Text);
        Assert.Equal("seven per cent", Assert.Single(document.LocatePercentage(7)).Text);
    }

    [Theory]
    [InlineData("hundred ")]
    [InlineData("one thousand ")]
    [InlineData("one thousand and ")]
    [InlineData("tausendundein")]
    [InlineData("sto (")]
    [InlineData("słownie ")]
    [InlineData("one and ")]
    [InlineData("five of ")]
    [InlineData("one (1")]
    public void Long_runs_of_number_words_take_no_time(string again)
    {
        var text = new StringBuilder();
        while (text.Length < 3_000_000) text.Append(again);
        var document = Read(text.ToString());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _ = document.NumbersInWords().Count;
        Assert.True(watch.Elapsed < Patience.Seconds(20), $"{watch.Elapsed} for {again}");
    }

    // What a review by another program found.
    [Theory]
    [InlineData("hunderttausend Billionen Komma fuenf Billionen")]
    [InlineData("neunhundertneunundneunzigtausendneunhundertneunundneunzig Billionen und neun Billionen")]
    [InlineData("nine hundred ninety-nine trillion point nine nine nine nine nine nine nine trillion")]
    public void No_number_is_too_large(string text)
    {
        _ = Read(text).NumbersInWords();
        Assert.Empty(Read(text).LocateNumber(-5));
    }

    [Theory]
    [InlineData("three years (Article 5)")]
    [InlineData("beyond one-hundred-and-eighty (180) days")]
    [InlineData("up to cero Point five percent (0.5%) of it")]
    [InlineData("the receipt of Six (6,000,000) Million shares")]
    [InlineData("- 500.000,00 (słownie: pięćset tysięcy) akcji serii A")]
    [InlineData("five days (see clause 7)")]
    [InlineData("one year (12 months)")]
    [InlineData("five percent (500 basis points)")]
    [InlineData("1.234 million (one point two three four million)")]
    [InlineData("three point twenty-five percent (3.25%)")]
    [InlineData("USD 1 000 000 (one point zero million dollars)")]
    [InlineData("Kwota 1230,00 zł, w tym VAT 230,00 zł, słownie: jeden tysiąc dwieście trzydzieści złotych")]
    public void No_difference_is_made_up(string text) => Assert.DoesNotContain(Read(text).NumbersInWords(), n => n.Agrees == false);

    [Theory]
    [InlineData("minus five dollars (5 USD)", "-5", "5")]
    [InlineData("50 USD (fifty cents)", "0.5", "50")]
    [InlineData("fifty cents ($50)", "0.5", "50")]
    [InlineData("USD 600. USD 500, in words: six hundred dollars", "600", "500")]
    [InlineData("EUR 2000 (in Worten: tausend Euro)", "1000", "2000")]
    [InlineData("USD 600 deposit, balance USD 500 (in words: six hundred dollars)", "600", "500")]
    [InlineData("two (3) million dollars", "2", "3")]
    [InlineData("one thousand dollars ($2000)", "1000", "2000")]
    [InlineData("0.50 cents (fifty cents)", "0.5", "0.005")]
    [InlineData("60 cents (fifty cents)", "0.5", "0.60")]
    [InlineData("wartość nominalna 0,80 gr (osiemdziesiąt groszy)", "0.8", "0.008")]
    [InlineData("fifty cents (60)", "0.5", "0.60")]
    public void No_difference_is_kept_quiet(string text, string words, string digits)
    {
        var number = One(text);
        Assert.Equal((decimal.Parse(words, CultureInfo.InvariantCulture), (decimal?)decimal.Parse(digits, CultureInfo.InvariantCulture), (bool?)false), (number.Value, number.Digits, number.Agrees));
    }

    [Theory]
    [InlineData("5% (five dollars)")]
    [InlineData("five days (5 years)")]
    [InlineData("100 USD (one hundred euros)")]
    [InlineData("one hundred dollars (\u20AC100)")]
    [InlineData("Price: 100 USD\n\nIn words: one hundred euros")]
    public void The_same_number_of_something_else_is_not_the_same(string text) => Assert.DoesNotContain(Read(text).NumbersInWords(), n => n.Agrees == true);

    [Theory]
    [InlineData("ten dollars a month ($10 per month)")]
    [InlineData("one dollar (100 cents)")]
    [InlineData("one hundred US dollars (US$100)")]
    [InlineData("one hundred Canadian dollars (CAD 100)")]
    [InlineData("Kwota 1230,00 zł, w tym VAT 230,00 zł (słownie: jeden tysiąc dwieście trzydzieści złotych)")]
    [InlineData("Price: 100 EUR\n\nPrice: 100 USD\n\nIn words: one hundred euros")]
    public void The_same_in_another_writing_is_the_same(string text) => Assert.True(One(text).Agrees);

    [Fact]
    public void Words_that_say_more_than_the_digits_beside_them_are_found()
    {
        Assert.Equal("five percent", Assert.Single(Read("five percent").LocateNumber(0.05m)).Text);
        Assert.Equal("five percent", Assert.Single(Read("five percent (5)").LocatePercentage(5)).Text);
        Assert.Equal("fifty cents", Assert.Single(Read("fifty cents (50 cents)").LocateNumber(0.5m)).Text);
        Assert.Equal(10, One("Ten dollars.").Value);
        Assert.Equal("minus five", Assert.Single(Read("It was minus five at night.").LocateNumber(-5)).Text);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Many_pairs_take_time_by_their_number_only(int times)
    {
        // Long paragraphs with a bold word are put together anew each time they are asked for, and equal amounts stand in one long list.
        var bold = new Paragraph(string.Concat(Enumerable.Repeat("thirty (30) days. ", 25_000 * times))) { Spans = [new(0, 6, TextStyle.Bold)] };
        var equal = new Paragraph(string.Concat(Enumerable.Repeat("100; ", 25_000 * times)) + string.Concat(Enumerable.Repeat("one hundred dollars; ", 25_000 * times)));
        var document = new Document { Format = DocumentFormat.Docx, Blocks = [bold, equal] };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(50_000 * times, document.NumbersInWords().Count);
        Assert.True(watch.Elapsed < Patience.Seconds(5 * times), $"{watch.Elapsed}");
    }
}
