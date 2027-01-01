using System.Text;
using Skan.Tests.Office;
using Skan.Tests.Pdf;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests;

/// <summary>What the documentation of the public members promises, and a reader of the code found broken once.</summary>
public class PromiseTests
{
    private static Document Of(params Block[] blocks) => new() { Format = DocumentFormat.Text, Blocks = blocks };

    [Fact]
    public void A_password_does_not_get_into_a_log() => Assert.DoesNotContain("s3cret", $"{new ReadOptions { Password = "s3cret", FileName = "s3cret.pdf" }}");

    [Fact]
    public void Documents_with_the_same_contents_are_equal()
    {
        var file = With(b => b.Page(Lines(72, 700, 14, "Rent", "The rent is 1,200.00 EUR a month.")));
        var (one, other) = (Strict.Read(file), Strict.Read(file));
        Assert.Equal(one, other);
        Assert.Equal(one.GetHashCode(), other.GetHashCode());
        Assert.Equal(Document.FromJson(one.ToJson()), Document.FromJson(other.ToJson())); // places are rounded there
        Assert.NotEqual(one, other with { Blocks = [.. other.Blocks, new Paragraph("more")] });
        Assert.Single(one.Chunks().Concat(other.Chunks()).Distinct());
        Assert.Equal(new Attachment("a", new byte[] { 1, 2 }), new Attachment("a", new byte[] { 1, 2 }));
        Assert.NotEqual(new Attachment("a", new byte[] { 1, 2 }), new Attachment("a", new byte[] { 1, 3 }));
        Assert.NotEqual(Of(new Paragraph("12")), Of(new Heading("12", 1)));
    }

    [Fact]
    public void A_list_given_to_a_document_can_be_used_again()
    {
        List<Block> blocks = [new Paragraph("The first text")];
        List<TableCell> cells = [new(0, 0, "a")];
        var (document, table) = (new Document { Format = DocumentFormat.Text, Blocks = blocks }, new Table(1, 1, cells));
        Assert.Single(document.Locate("first text"));
        blocks[0] = new Paragraph("Another");
        cells.Clear();
        Assert.Single(document.Locate("first text"));
        Assert.Equal("a", Assert.Single(table.Cells).Text);
        Assert.Throws<NotSupportedException>(() => ((IList<Block>)document.Blocks).Add(new Paragraph("x")));
    }

    [Fact]
    public void A_word_that_nobody_filled_is_empty()
    {
        Assert.Equal("", default(Word).Text);
        Assert.Equal(new Word("", default), default);
        Assert.Equal(new Word("", default).GetHashCode(), default(Word).GetHashCode());
    }

    [Fact]
    public void A_size_is_that_of_the_bytes_when_they_are_there()
    {
        byte[] data = [1, 2, 3];
        Assert.Equal(new Picture { Data = data }, new Picture { Data = data, Size = 3 });
        Assert.Equal(new Attachment("a", data).GetHashCode(), (new Attachment("a", data) { Size = 99 }).GetHashCode());
        Assert.Equal(500, (new Picture { Size = 100 } with { Data = new byte[500] }).Size);
        Assert.NotEqual(new Picture { Size = 100 }, new Picture { Size = 101 });
        Assert.Equal(3, Assert.Single(Document.FromJson("""{"skan":1,"format":"pdf","blocks":[],"attachments":[{"name":"a.bin","data":"AQID","size":999999999}]}""").Attachments).Size);
    }

    [Fact]
    public void The_words_of_the_pages_are_counted_apart_in_JSON()
    {
        var text = new string('a', 1_000);
        var document = new Document { Format = DocumentFormat.Pdf, PageCount = 1, Blocks = [new Paragraph(text) { Page = 1 }], Pages = [new(1) { Words = [new(text, default)] }] };
        Assert.Equal(document, Document.FromJson(document.ToJson(), new() { MaxCharacters = 1_000 }));
        Assert.Throws<System.Text.Json.JsonException>(() => Document.FromJson(document.ToJson(), new() { MaxCharacters = 400 }));
    }

    [Fact]
    public void A_search_says_whether_it_gave_all()
    {
        var document = Of([.. Enumerable.Repeat(new Paragraph("The rent is 100 EUR, due 2026-05-01."), 5)]);
        Assert.True(document.Locate("rent is") is { Count: 5, IsComplete: true });
        Assert.True(document.Locate("rent is", new() { MaxMatches = 5 }) is { Count: 5, IsComplete: true });
        Assert.True(document.Locate("rent is", new() { MaxMatches = 4 }) is { Count: 4, IsComplete: false });
        Assert.True(document.Locate("RENT is", new() { MaxMatches = 4, IgnoreCase = true }) is { Count: 4, IsComplete: false });
        Assert.True(document.Locate("nowhere") is { Count: 0, IsComplete: true });
        Assert.True(document.LocateNumber(100) is { Count: 5, IsComplete: true });
        Assert.True(document.LocateNumber(100, 4) is { Count: 4, IsComplete: false });
        Assert.True(document.LocateDate(new(2026, 5, 1), 5) is { Count: 5, IsComplete: true });
        Assert.True(document.LocateDate(new(2026, 5, 1), 1) is { Count: 1, IsComplete: false });
        // The last one that is wanted is also the last there is, whatever letters and ways to read the text it is found by.
        Assert.True(Of(new Paragraph("HELLO world")).Locate("hello", new() { MaxMatches = 1, IgnoreCase = true }) is { Count: 1, IsComplete: true });
        Assert.True(Of(new Paragraph("hello world")).Locate("**hello**", new() { MaxMatches = 1 }) is { Count: 1, IsComplete: true });
        // The most is a number for all kinds together, and the best come first.
        var mixed = Of(new Paragraph("the „thing”"), new Paragraph("the \"thing\""), new Paragraph("The \"Thing\""));
        Assert.Equal([QuoteMatchKind.Exact, QuoteMatchKind.Normalized], mixed.Locate("the \"thing\"", new() { MaxMatches = 2, IgnoreCase = true }).Select(m => m.Kind));
    }

    [Fact]
    public void A_star_between_numbers_is_no_mark_of_bold()
    {
        var document = Of(new Paragraph("Of 23 and of 2 3 there is enough, but the rent is due at once."));
        foreach (var quote in (string[])["2*3", "2**3", "2 * 3"]) Assert.Empty(document.Locate(quote));
        // What a model copies out of Markdown is still found, also when it was cut in the middle of the bold text.
        foreach (var quote in (string[])["the **rent** is due", "**rent is due", "rent* is due", "the [rent](https://example.com) is due"]) Assert.Single(document.Locate(quote));
        Assert.Single(Of(new Paragraph("See [1] and the lease")).Locate("See [1] and [the lease](https://example.com)"));
        Assert.Single(Of(new Paragraph("See Annex [A] and [1]")).Locate(@"See [Annex \[A\]](https://example.com) and [1]"));
        Assert.Single(Of(new Paragraph("See Annex [A] and [1]")).Locate("See [Annex [A]](https://example.com/[x]) and [1]"));
        Assert.Single(Of(new Paragraph("See Annex [A] and [1]")).Locate("See [Annex [A]](https://example.com/a_(b)) and [1]"));
        foreach (var title in (string[])["\"Draft (\"", "'Draft ('", "(Draft)", "\"a \\\" ) b\" "])
            Assert.Single(Of(new Paragraph("(See A for details) and more")).Locate($"(See [A](https://example.com {title}) for details) and more"));
        Assert.Single(Of(new Paragraph("See A and the rest")).Locate("See [A](https://example.com/it 's) and the rest"));
    }

    [Fact]
    public void A_number_read_off_a_picture_says_so()
    {
        var document = Of(new Paragraph("The sum is 100 on 2026-05-01") { IsRecognized = true }, new Paragraph("and 100 on 2026-05-01"));
        Assert.Equal([true, false], document.LocateNumber(100).Select(m => m.IsRecognized));
        Assert.Equal([true, false], document.LocateDate(new(2026, 5, 1)).Select(m => m.IsRecognized));
    }

    [Fact]
    public void A_text_in_UTF_32_is_read()
    {
        foreach (var encoding in (Encoding[])[Encoding.UTF32, new UTF32Encoding(true, true), Encoding.Unicode, Encoding.BigEndianUnicode])
            Assert.Equal("Zażółć 😀 gęślą", Assert.IsType<Paragraph>(Assert.Single(Strict.Read([.. encoding.GetPreamble(), .. encoding.GetBytes("Zażółć 😀 gęślą")], new() { FileName = "a.txt" }).Blocks)).Text);
    }

    [Fact]
    public void Every_row_of_CSV_has_all_the_columns()
    {
        Assert.Equal("Item,Amount,Currency\r\nRent,100,\r\n,,\r\n,,x", new Table(4, 3, [new(0, 0, "Item"), new(0, 1, "Amount"), new(0, 2, "Currency"), new(1, 0, "Rent"), new(1, 1, "100"), new(3, 2, "x")]).ToCsv());
        Assert.Equal(",\r\n,x", new Table(2, 2, [new(1, 1, "x")]).ToCsv());
        Assert.Equal("A,\r\n,\r\n,", new Table(3, 2, [new(0, 0, "A")]).ToCsv());
        Assert.Equal("A\r\n\"\"\r\nB\r\n\"\"", new Table(4, 1, [new(0, 0, "A"), new(2, 0, "B")]).ToCsv());
        Assert.Equal("", new Table(int.MaxValue, 0, []).ToCsv());
        Assert.Equal("A\r\n\"\"", new Table(1_000, 16_384, [new(0, 0, "A"), new(1, 0, "")]).ToCsv()); // only one column is left of so many
        // Mostly empty, and still small enough to be written as it is.
        var rows = new Table(150, 150, [new(0, 0, "a"), new(0, 1, "b"), .. Enumerable.Range(1, 149).Select(i => new TableCell(i, i, "x"))]).ToCsv().Split("\r\n");
        Assert.Equal(150, rows.Length);
        Assert.All(rows, row => Assert.Equal(149, row.Count(c => c == ',')));
        Assert.Equal(140, rows[140].IndexOf('x'));
        // A sheet with two values far apart is no table with a billion empty places.
        Assert.InRange(new Table(1_000_000, 16_000, [new(0, 0, "a"), new(999_999, 15_999, "b")]).ToCsv().Length, 2, 20);
        Assert.All(new Table(500_000, 500, [.. Enumerable.Range(0, 50_000).Select(i => new TableCell(i, i % 3, "x")), new(499_999, 499, "y")]).ToCsv().Split("\r\n"), row => Assert.Equal(3, row.Count(c => c == ',')));
        Assert.InRange(new Table(1, 100_000_000, []).ToCsv().Length, 0, 20);
    }

    [Theory]
    [InlineData("=1+1", 2.0, true)]
    [InlineData("=123", null, true)]
    [InlineData("@SUM(1)", 1.0, true)]
    [InlineData("-5,00 zł", -5.0, false)]
    [InlineData("-5.00", null, false)]
    [InlineData("+48 22 123", null, false)]
    [InlineData("-2+3+cmd|' /C calc'!A0", 1.0, true)]
    [InlineData("-cmd", null, true)]
    [InlineData("-5 EUR", -5.0, false)]
    [InlineData("-$1,234.50", -1234.5, false)]
    [InlineData("+A1", 1.0, true)]
    [InlineData("-1-A1", 1.0, true)]
    [InlineData("-1&$B$2", 1.0, true)]
    [InlineData("+1^9", 1.0, true)]
    [InlineData("-1.23E-05", -0.0000123, false)]
    [InlineData("-1,5E+10", null, false)]
    [InlineData("-E5", -5.0, true)]
    [InlineData("-1E5-A1", 1.0, true)]
    [InlineData("-1E", null, true)]
    public void A_cell_that_a_spreadsheet_would_run_is_disarmed_whatever_number_it_holds(string text, double? number, bool disarmed) =>
        Assert.Equal(disarmed ? "'" + text : text, new Table(1, 1, [new(0, 0, text) { Number = number }]).ToCsv(';'));

    [Fact]
    public void The_end_of_a_line_of_an_old_Mac_stays_one() => Assert.Contains("First<br>Second<br>Third", new Table(1, 1, [new(0, 0, "First\rSecond\r\nThird")]).ToHtml());

    [Fact]
    public void Limits_are_looked_at_first()
    {
        var document = Strict.Read(OnePage(At(72, 700, "x")));
        Assert.ThrowsAny<ArgumentException>(() => document.WithRecognized([], new() { MaxCharacters = 0 }));
        Assert.IsType<PagesResult.Done>(PdfPages.Take(OnePage(At(72, 700, "x")), [1], limits: new() { MaxPages = int.MaxValue }));
        Assert.Equal(ReadRejection.FormatNotAllowed, Assert.IsType<PagesResult.Rejected>(PdfPages.Take(OnePage(""), [1], limits: new() { Formats = new HashSet<DocumentFormat> { DocumentFormat.Docx } })).Reason);
    }

    [Fact]
    public void Only_the_accepted_formats_come_out()
    {
        // It says that it is a text, and holds a sheet.
        var file = OfficeFiles.Open("text", "<text:p>x</text:p>", more: []);
        Assert.Equal(DocumentFormat.Odt, Strict.Read(file, limits: new() { Formats = new HashSet<DocumentFormat> { DocumentFormat.Odt } }).Format);
        const string names = "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\"";
        var sheet = OfficeFiles.Zip([("mimetype", "application/vnd.oasis.opendocument.text"),
            ("content.xml", $"<office:document-content {names}><office:body><office:spreadsheet><table:table table:name=\"A\"><table:table-row><table:table-cell><text:p>x</text:p></table:table-cell></table:table-row></table:table></office:spreadsheet></office:body></office:document-content>")]);
        Assert.Equal(DocumentFormat.Ods, Strict.Read(sheet).Format);
        Assert.Equal(ReadRejection.FormatNotAllowed, Strict.Refusal(sheet, limits: new() { Formats = new HashSet<DocumentFormat> { DocumentFormat.Odt } }));
        // A mail inside an Outlook mail was read with it, and has to be accepted all the same.
        var inner = new Attachment("a.msg", default) { Inner = new() { Format = DocumentFormat.Msg } };
        Assert.IsType<ReadResult.Done>(inner.Read());
        Assert.Equal(ReadRejection.FormatNotAllowed, Assert.IsType<ReadResult.Rejected>(inner.Read(limits: new() { Formats = new HashSet<DocumentFormat> { DocumentFormat.Pdf } })).Reason);
        Assert.Throws<OperationCanceledException>(() => inner.Read(cancellationToken: new(true)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Places_are_in_points_also_when_the_units_of_the_page_are_larger(int turned)
    {
        static byte[] File(int turned, string unit) => With(b => b.Page(Lines(72, 700, 14, "The first line of it", "and the second line of it"), $"/Rotate {turned}{unit}"));
        var (plain, large) = (Strict.Read(File(turned, "")), Strict.Read(File(turned, "/UserUnit 2.5")));
        Assert.Equal(plain.ToText(), large.ToText());
        Assert.Equal(plain.Pages[0].Width * 2.5, large.Pages[0].Width, 6);
        Assert.Equal(plain.Pages[0].Height * 2.5, large.Pages[0].Height, 6);
        foreach (var (a, b) in plain.Pages[0].Words.Zip(large.Pages[0].Words))
        {
            Assert.Equal((a.Bounds.Left * 2.5, a.Bounds.Top * 2.5), (b.Bounds.Left, b.Bounds.Top), (x, y) => Math.Abs(x.Item1 - y.Item1) + Math.Abs(x.Item2 - y.Item2) < 1e-6);
            Assert.Equal(a.Bounds.Height * 2.5, b.Bounds.Height, 6);
        }
        foreach (var nonsense in (string[])["0", "-3", "1e99", "/x", "null"]) Assert.Equal(plain.Pages[0].Width, Strict.Read(File(turned, "/UserUnit " + nonsense)).Pages[0].Width);
    }

    [Fact]
    public void A_whole_number_that_no_double_holds_stays_as_it_is()
    {
        var json = Of(new Table(1, 1, [new(0, 0, "9007199254740993") { Number = 1 }])).ToJson().Replace("\"number\":1", "\"number\":9007199254740993", StringComparison.Ordinal);
        var back = Document.FromJson(json);
        Assert.Equal(9007199254740993m, Assert.IsType<Table>(back.Blocks[0]).Values()[0]);
        Assert.Equal(json, back.ToJson());
        Assert.Equal(9007199254740993m, Assert.IsType<Table>(Document.FromJson(json.Replace("9007199254740993", "9007199254740993.0", StringComparison.Ordinal)).Blocks[0]).Values()[0]);
        // The last digits of a fraction are what the program made of 0.3, and not anybody's number.
        Assert.Equal(0.3m, Assert.IsType<Table>(Document.FromJson(json.Replace("9007199254740993", "0.29999999999999999", StringComparison.Ordinal)).Blocks[0]).Values()[0]);
    }

    [Fact]
    public void Sizes_survive_JSON_without_the_files()
    {
        var mail = new Document { Format = DocumentFormat.Eml, Blocks = [new Picture { ContentType = "image/png", Data = new byte[7] }], Attachments = [new("a.pdf", new byte[1_234])] };
        var back = Document.FromJson(mail.ToJson());
        Assert.Equal((7, 0), (Assert.IsType<Picture>(back.Blocks[0]).Size, Assert.IsType<Picture>(back.Blocks[0]).Data.Length));
        Assert.Equal((1_234, 0), (back.Attachments[0].Size, back.Attachments[0].Data.Length));
        Assert.Equal(mail.ToJson(), back.ToJson());
        Assert.Equal(mail, Document.FromJson(mail.ToJson(new() { Data = true })));
    }

    [Fact]
    public void Mails_in_mails_come_back_from_JSON_as_deep_as_they_are_read()
    {
        var mail = new Document { Format = DocumentFormat.Msg, Blocks = [new Paragraph("the innermost")] };
        for (var i = 0; i < 16; i++) mail = new() { Format = DocumentFormat.Msg, Blocks = [new Paragraph($"level {i}")], Attachments = [new("m.msg", default) { Inner = mail }] };
        var back = Document.FromJson(mail.ToJson(new() { Data = true }));
        Assert.Equal(mail, back);
        while (back.Attachments is [var next]) back = Assert.IsType<ReadResult.Done>(next.Read()).Document;
        Assert.Equal("the innermost", back.ToText().Trim());
    }

    [Theory]
    [InlineData("""{"skan":1,"format":"pdf"}""", "blocks")]
    [InlineData("""{"skan":1,"format":"pdf","blocks":[],"pages":[{"number":2},{"number":2}]}""", "twice")]
    [InlineData("""{"skan":1,"format":"pdf","blocks":[{"type":"paragraph","text":"a","spans":[{"start":0,"length":1,"link":"https://"}]}]}""", "link")]
    [InlineData("""{"skan":1,"format":"pdf","blocks":[],"attachments":[{"name":"a","size":-1}]}""", "negative")]
    public void JSON_that_breaks_the_shape_is_refused(string json, string about) => Assert.Contains(about, Assert.Throws<System.Text.Json.JsonException>(() => Document.FromJson(json)).Message);

    [Fact]
    public void The_limit_of_characters_counts_characters_however_they_are_written()
    {
        var text = new string('ł', 200);
        string plain = Of(new Paragraph(text)).ToJson(), escaped = plain.Replace("ł", "\\u0142", StringComparison.Ordinal);
        foreach (var json in (string[])[plain, escaped])
        {
            Assert.Equal(text, Document.FromJson(json, new() { MaxCharacters = 110 }).ToText().Trim());
            Assert.Throws<System.Text.Json.JsonException>(() => Document.FromJson(json, new() { MaxCharacters = 90 }));
        }
    }

    [Fact]
    public void A_page_keeps_the_places_of_changes_and_comments_in_its_tables()
    {
        var document = new Document
        {
            Format = DocumentFormat.Pptx, PageCount = 2, Pages = [new(1), new(2)],
            Blocks = [new Paragraph("before") { Page = 1 }, new Table(1, 1, [new(0, 0, "the old and the new")]) { Page = 1 }, new Paragraph("on the next page") { Page = 2 }],
            Changes = [new(ChangeKind.Inserted, "the new") { At = new(1, 12) { Row = 0, Column = 0 } }],
            Comments =
            [
                new("one") { From = new(1, 4) { Row = 0, Column = 0 }, To = new(1, 7) { Row = 0, Column = 0 } },
                new("over the page") { From = new(0, 3), To = new(2, 2) },
            ],
        };
        var page = document.ByPage()[0];
        Assert.Equal(document.Changes[0], Assert.Single(page.Changes));
        Assert.Equal(["old", "ore\nthe old and the new"], page.Comments.Select(c => page.TextOf(c)));
        Assert.Equal(page, Document.FromJson(page.ToJson()));
    }

    [Fact]
    public void A_comment_may_begin_before_a_table_and_end_after_it()
    {
        var document = new Document { Format = DocumentFormat.Docx, Blocks = [new Table(2, 1, [new(0, 0, "a"), new(1, 0, "b")]), new Paragraph("after")] };
        Assert.Equal("a\nb", document.TextOf(new("x") { From = new(0, 0), To = new(0, 1) }));
        Assert.Equal("af", document.TextOf(new("x") { From = new(0, 1), To = new(1, 2) }));
        Assert.Equal("a\nb\naf", document.TextOf(new("x") { From = new(0, 0), To = new(1, 2) }));
        Assert.Equal("b", document.TextOf(new("x") { From = new(0, 0) { Row = 1 }, To = new(0, 1) }));
    }

    [Fact]
    public void A_short_account_of_the_differences_keeps_to_its_room()
    {
        static Document Version(string word) => new()
        {
            Format = DocumentFormat.Pdf, Blocks = [.. Enumerable.Range(1, 400).Select(i => new Paragraph($"Paragraph {i} speaks of {word} {i * (word.Length + 1)} and of other things that stay."))],
            Warnings = [.. Enumerable.Range(1, 300).Select(i => new Warning(WarningKind.LeftOut, $"Something of the kind {i % 30} was left out, which takes a long sentence to explain as it should be explained.") { Page = i })],
        };
        var comparison = DocumentComparison.Compare(Version("apples"), Version("pears"));
        foreach (var most in (int[])[1_000, 1_500, 5_000, 40_000])
        {
            var text = comparison.ToMarkdown(new() { MaxCharacters = most });
            Assert.True(text.Length <= most, $"{text.Length} over {most}: {text}");
            Assert.Contains("older document", text);
            Assert.Contains("could be compared", text);
            Assert.Contains("Not shown here", text);
        }
    }
}
