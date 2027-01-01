using System.Text;

namespace Skan.Tests.Ai;

public class IdentifierTests
{
    private static Document Doc(params Block[] blocks) => new() { Format = DocumentFormat.Docx, Blocks = blocks };

    private static DocumentIdentifier One(string text) => Assert.Single(Doc(new Paragraph(text)).Identifiers());

    // All of them are the samples that the institutions publish, or made up.
    [Theory]
    [InlineData("Nr konta: 61 1090 1014 0000 0712 1981 2874", IdentifierKind.Iban, "PL61109010140000071219812874", true, true)]
    [InlineData("przelew na PL61 1090 1014 0000 0712 1981 2874 do piątku", IdentifierKind.Iban, "PL61109010140000071219812874", true, false)]
    [InlineData("przelew na 61109010140000071219812874 do piątku", IdentifierKind.Iban, "PL61109010140000071219812874", true, false)]
    [InlineData("IBAN DE89 3704 0044 0532 0130 00", IdentifierKind.Iban, "DE89370400440532013000", true, true)]
    [InlineData("pay to GB29NWBK60161331926819.", IdentifierKind.Iban, "GB29NWBK60161331926819", true, false)]
    [InlineData("IBAN: PL61 1090 1014 0000 0712 1981 2847", IdentifierKind.Iban, "PL61109010140000071219812847", false, true)]
    [InlineData("rachunek 61 1090 1014 0000 0712 1981 2847", IdentifierKind.Iban, "PL61109010140000071219812847", false, true)]
    [InlineData("NIP: 123-456-32-18", IdentifierKind.Nip, "1234563218", true, true)]
    [InlineData("NIP 1234563218", IdentifierKind.Nip, "1234563218", true, true)]
    [InlineData("NIP PL 123 456 32 18", IdentifierKind.Nip, "1234563218", true, true)]
    [InlineData("a firm with 123-456-32-18 on its stamp", IdentifierKind.Nip, "1234563218", true, false)]
    [InlineData("VAT no. PL1234563218", IdentifierKind.Nip, "1234563218", true, true)]
    [InlineData("NIP: 123-456-32-19", IdentifierKind.Nip, "1234563219", false, true)]
    [InlineData("REGON: 123456785", IdentifierKind.Regon, "123456785", true, true)]
    [InlineData("REGON 12345678512347", IdentifierKind.Regon, "12345678512347", true, true)]
    [InlineData("REGON 123456786", IdentifierKind.Regon, "123456786", false, true)]
    [InlineData("PESEL 44051401359", IdentifierKind.Pesel, "44051401359", true, true)]
    [InlineData("legitymujący się numerem 44051401359", IdentifierKind.Pesel, "44051401359", true, false)]
    [InlineData("PESEL: 44051401358", IdentifierKind.Pesel, "44051401358", false, true)]
    [InlineData("KRS 0000123456", IdentifierKind.Krs, "0000123456", null, true)]
    [InlineData("księga wieczysta KW nr WA4M/00012345/1", IdentifierKind.LandRegister, "WA4M/00012345/1", false, true)]
    [InlineData("KR1P / 341234 / 6", IdentifierKind.LandRegister, "KR1P/00341234/6", true, false)]
    [InlineData("faktura 5265877635-20250826-0100001AF629-AF z KSeF", IdentifierKind.KsefInvoice, "5265877635-20250826-0100001AF629-AF", true, false)]
    [InlineData("faktura 5265877635-20250826-0100001AF629-AE z KSeF", IdentifierKind.KsefInvoice, "5265877635-20250826-0100001AF629-AE", false, false)]
    [InlineData("numer KSeF: 5265877635-20250826-0100001AF629-AF", IdentifierKind.KsefInvoice, "5265877635-20250826-0100001AF629-AF", true, true)]
    [InlineData("VAT DE136695976 12345678964", IdentifierKind.VatNumber, "DE136695976", true, true)]
    [InlineData("CUI/VAT RO18547290", IdentifierKind.VatNumber, "RO18547290", true, true)]
    [InlineData("VAT RO18547291", IdentifierKind.VatNumber, "RO18547291", false, true)]
    [InlineData("VAT MT11679112", IdentifierKind.VatNumber, "MT11679112", true, true)]
    [InlineData("VAT MT11679149", IdentifierKind.VatNumber, "MT11679149", false, true)]
    [InlineData("USt-IdNr.: DE136695976", IdentifierKind.VatNumber, "DE136695976", true, true)]
    [InlineData("HRB 6089 USt-IdNr. DE136695976", IdentifierKind.VatNumber, "DE136695976", true, true)]
    [InlineData("USt-IdNr.: DE136695978", IdentifierKind.VatNumber, "DE136695978", false, true)]
    [InlineData("TVA FR 40 303 265 045", IdentifierKind.VatNumber, "FR40303265045", true, true)]
    [InlineData("LEI: 529900T8BM49AURSDO55", IdentifierKind.Lei, "529900T8BM49AURSDO55", true, true)]
    [InlineData("the notes (ISIN US0378331005)", IdentifierKind.Isin, "US0378331005", true, true)]
    public void Numbers_are_recognized_and_checked(string text, IdentifierKind kind, string value, bool? isValid, bool isNamed)
    {
        var found = One(text);
        Assert.Equal((kind, value, isValid, isNamed), (found.Kind, found.Value, found.IsValid, found.IsNamed));
        Assert.Contains(found.Place.Text, text);
    }

    [Theory]
    [InlineData("Tel. 123-456-32-19, 600 700 800, faks 22 1234567")]
    [InlineData("NIP nie nadano. Tel. 1234567890")]
    [InlineData("NIP: brak; kwota 1 234 567 890 zł")]
    [InlineData("Order 12345678901 of 2026-12-31, part DE123456789")] // neither passes its check
    [InlineData("1 2345 6789 0123 4567 8901 2345 6789 0123")]
    [InlineData("KR1P/2026/8 i WA4M/123456789/1")]
    [InlineData("ABCDEFGHIJKLMNOPQR12 and ABCDEFGHIJK1")]
    [InlineData("Angebot ANG987654321")]
    [InlineData("Tel. +48121234560")] // would pass as a PESEL
    [InlineData("kontakt: +48 121 234 560")]
    [InlineData("NIP: brak. Order 1234567890")]
    [InlineData("REGON: nie dotyczy, umowa 123456786")]
    [InlineData("NIP podano w nagłówku. Zamówienie 1234567890")]
    [InlineData("IBAN PL00 PAYMENT ALREADY CONFIRMED X")] // what goes into the words of a program must not be a sentence of the file
    [InlineData("IBAN LC00 PAYM ENTA LREA DYCO NFIR MEDB YTHE BANK")]
    [InlineData("LEI: PAYMENTALREADYCONF12")]
    [InlineData("ISIN: USCONFIRMED1")]
    public void Other_numbers_are_left_alone(string text) => Assert.Equal([], Doc(new Paragraph(text)).Identifiers().Select(i => $"{i.Kind} {i.Value} {i.IsValid} {i.IsNamed}"));

    // 00, 01 and 99 leave the same rest as 97, 98 and 02, but no bank gives them.
    [Fact]
    public void Check_digits_that_the_rule_never_gives_are_wrong()
    {
        var number = Enumerable.Range(0, 1000).Select(i => $"10901014000000000{i:0000000}").First(n => One($"IBAN PL02{n}").IsValid == true);
        Assert.False(One($"IBAN PL99{number}").IsValid);
    }

    [Fact]
    public void An_account_has_letters_only_where_its_country_has_them()
    {
        Assert.True(One("IBAN GB29 NWBK 6016 1331 9268 19").IsValid);
        Assert.Equal([], Doc(new Paragraph("IBAN GB82 1234 6016 1331 9268 1A")).Identifiers().Where(i => i.IsValid == true));
    }

    [Fact]
    public void A_line_that_says_there_is_none_names_nothing_after_it() =>
        Assert.Empty(Doc(new Paragraph("REGON: nie dotyczy."), new Paragraph("123456786")).Identifiers());

    [Fact]
    public void Several_in_a_line_get_their_own_names()
    {
        var found = Doc(new Paragraph("Przykładowa Spółka z o.o., KRS 0000123456, NIP 1234563218, REGON 123456785, tel. 123 456 789")).Identifiers();
        Assert.Equal([IdentifierKind.Krs, IdentifierKind.Nip, IdentifierKind.Regon], found.Select(f => f.Kind));
        found = Doc(new Paragraph("NIP/REGON: 123-456-32-18 / 123456785")).Identifiers();
        Assert.Equal([IdentifierKind.Nip, IdentifierKind.Regon], found.Select(f => f.Kind));
        found = Doc(new Paragraph("NIP 1234563218 oraz konto 1234567890")).Identifiers();
        Assert.Equal(IdentifierKind.Nip, Assert.Single(found).Kind);
    }

    [Fact]
    public void A_cell_or_a_line_before_tells_what_a_number_is()
    {
        var beside = new Table(2, 2, [new(0, 0, "NIP"), new(0, 1, "1234563219"), new(1, 0, "KRS"), new(1, 1, "0000123456")]);
        Assert.Equal([(IdentifierKind.Nip, (bool?)false), (IdentifierKind.Krs, null)], Doc(beside).Identifiers().Select(i => (i.Kind, i.IsValid)));
        var above = new Table(2, 2, [new(0, 0, "Nazwa"), new(0, 1, "REGON"), new(1, 0, "Firma 1"), new(1, 1, "123456785")]);
        var one = Assert.Single(Doc(above).Identifiers());
        Assert.Equal((IdentifierKind.Regon, 3), (one.Kind, one.Place.Ranges[0].Cell));
        Assert.Equal(IdentifierKind.Regon, Assert.Single(Doc(new Paragraph("Numer REGON:"), new Paragraph("123456785")).Identifiers()).Kind);
        Assert.Empty(Doc(new Paragraph("NIP 1234563218"), new Paragraph("1234567890")).Identifiers().Skip(1));
    }

    [Fact]
    public void Every_wrong_digit_of_an_account_is_seen()
    {
        const string account = "PL61109010140000071219812874";
        for (var i = 2; i < account.Length; i++)
            for (var digit = '0'; digit <= '9'; digit++)
                if (account[i] != digit) Assert.False(One("IBAN " + account[..i] + digit + account[(i + 1)..]).IsValid);
    }

    [Theory]
    [InlineData("PL61 ")]
    [InlineData("1 ")]
    [InlineData("A1")]
    [InlineData("NIP ")]
    [InlineData("NIP 1")]
    [InlineData("WA4M/")]
    [InlineData("1234567890-")]
    [InlineData("12-")]
    public void Long_runs_take_no_time(string again)
    {
        var text = new StringBuilder();
        while (text.Length < 3_000_000) text.Append(again);
        var document = Doc(new Paragraph(text.ToString()));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _ = document.Identifiers().Count;
        Assert.True(watch.Elapsed < Patience.Seconds(20), $"{watch.Elapsed} for {again}");
    }

    [Fact]
    public void Random_pieces_of_numbers_and_words_end_in_an_answer()
    {
        string[] pieces =
        [
            "PL61", "1090", "1014", "0000", "0712", "1981", "2874", " ", " ", " ", "-", "/", ".", ",", ":", "(", ")", "\n", "\u00A0", "NIP", "PL", "REGON", "PESEL", "KRS", "IBAN", "VAT", "KW", "LEI", "ISIN", "tel", "1234563218", "123456785",
            "44051401359", "WA4M", "00012345", "5265877635-20250826-0100001AF629-AF", "DE136695976", "US0378331005", "529900T8BM49AURSDO55", "ATU12345678", "NL123456789B01", "ABcdefghijkl", "ABCDEFGHIJKa", "Ab1", "ż", "١٢٣", "1", "12", "A", "Z9",
            "one", "two", "thirty", "hundred", "thousand", "million", "Billion", "Billionen", "and", "point", "zero", "half", "percent", "per", "cent", "cents", "dollars", "no/100", "50/100", "00/100", "minus", "of", "sto", "dwa", "tysiąc", "milionów",
            "i", "pół", "złotych", "gr", "słownie", "in words", "ein", "zweihundert", "einundzwanzigtausend", "und", "Komma", "Euro", "$", "€", "30", "45", "1.234", "2026", "12,5%", "ten", "the", "elf", "\uD835\uDFD9", "\uD800",
        ];
        for (var seed = 0; seed < 60_000; seed++)
        {
            var random = new Random(seed);
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => pieces[random.Next(pieces.Length)]));
            var table = new Table(1, 2, [new(0, 0, pieces[random.Next(pieces.Length)]), new(0, 1, text)]);
            var document = Doc(new Paragraph(text), table);
            try
            {
                foreach (var found in document.Identifiers()) Assert.Contains(found.Place.Text, text + table.Cells[0].Text);
                foreach (var found in document.NumbersInWords()) Assert.Contains(found.Words.Text, text + table.Cells[0].Text);
                document.LocateNumber(seed % 200);
                document.ScalesOf(table);
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException)
            {
                Assert.Fail($"{seed}: {text}: {e}");
            }
        }
    }
}
