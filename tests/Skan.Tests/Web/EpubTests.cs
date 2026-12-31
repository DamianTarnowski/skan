using System.Diagnostics;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Web;

public class EpubTests
{
    private const string Container = """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OPS/book.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""";

    private const string About = """<dc:title>Mała książka</dc:title><dc:creator>Jan Przykład</dc:creator><dc:creator>Anna Przykład</dc:creator><dc:language>pl</dc:language><dc:date>2024-05-06</dc:date><meta property="dcterms:modified">2024-06-07T08:09:10Z</meta>""";

    private static string Package(string items, string spine, string about = About) =>
        $"""<package xmlns="http://www.idpf.org/2007/opf" xmlns:dc="http://purl.org/dc/elements/1.1/" version="3.0"><metadata>{about}</metadata><manifest>{items}</manifest><spine toc="ncx">{spine}</spine></package>""";

    private static string Item(string id, string path, string type = "application/xhtml+xml", string more = "") => $"<item id=\"{id}\" href=\"{path}\" media-type=\"{type}\" {more}/>";

    private static string Page(string body, string head = "") => $"""<?xml version="1.0" encoding="utf-8"?><html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>t</title>{head}</head><body>{body}</body></html>""";

    private static byte[] Book(string package, params (string Name, string Text)[] parts) => Zip([("mimetype", "application/epub+zip"), ("META-INF/container.xml", Container), ("OPS/book.opf", package), .. parts]);

    private static Document Read(byte[] book, ReadOptions? options = null) => Assert.IsType<ReadResult.Done>(Document.Read(book, options ?? new())).Document;

    private static byte[] Sample() => Book(
        Package(Item("nav", "nav.xhtml", more: "properties=\"nav\"") + Item("a", "text/a%20b.xhtml") + Item("b", "text/b.xhtml") + Item("css", "s.css", "text/css") + Item("p", "p.png", "image/png"), "<itemref idref=\"nav\"/><itemref idref=\"b\"/><itemref idref=\"a\"/>"),
        ("OPS/nav.xhtml", Page("<nav epub:type=\"toc\"><h1>Contents</h1><ol><li><a href=\"text/b.xhtml#x\">Pierwszy <b>rozdział</b></a></li><li><a href=\"text/a%20b.xhtml\">Drugi</a></li></ol></nav>")),
        ("OPS/s.css", ".gone { display: none } .big { font-weight: bold }"),
        ("OPS/text/b.xhtml", Page("<h1>Jeden</h1><p>Zażółć<a epub:type=\"noteref\" href=\"#n\">1</a> <span class=\"big\">gęślą</span><span class=\"gone\">secret</span> <a href=\"a%20b.xhtml\">dalej</a></p><script src=\"x.js\"/><p><img src=\"../p.png\" alt=\"obraz\"/></p><aside epub:type=\"footnote\" id=\"n\"><p>1. Przypis</p></aside>",
            "<link rel=\"stylesheet\" href=\"../s.css\"/>")),
        ("OPS/text/a b.xhtml", Page("<h1>Dwa</h1><a id=\"x\"/><p>Koniec <![CDATA[<książki>]]></p>")),
        ("OPS/p.png", "not a picture"));

    [Fact]
    public void Parts_are_pages_in_the_order_of_reading()
    {
        var book = Read(Sample());
        Assert.Equal((DocumentFormat.Epub, 3), (book.Format, book.PageCount));
        Assert.Equal([null, "Pierwszy rozdział", "Drugi"], book.Pages.Select(p => p.Name));
        Assert.Equal(["Jeden", "Dwa"], book.Blocks.OfType<Heading>().Select(h => h.Text));
        Assert.Equal([2, 3], book.Blocks.OfType<Heading>().Select(h => h.Page!.Value));
        Assert.Contains("Koniec <książki>", book.ToText());
        Assert.DoesNotContain("Contents", book.ToText());
        Assert.Equal(("Mała książka", "Jan Przykład, Anna Przykład", "pl", 2024, 6), (book.Info.Title, book.Info.Author, book.Info.Language, book.Info.Created!.Value.Year, book.Info.Modified!.Value.Month));
    }

    [Fact]
    public void Notes_styles_and_pictures()
    {
        var book = Read(Sample(), new() { PictureData = true });
        Assert.Equal("1. Przypis", string.Join(" ", book.Blocks.Where(b => b.Role == BlockRole.Footnote).Cast<TextBlock>().Select(b => b is ListItem item ? item.Marker + " " + item.Text : b.Text)));
        Assert.Equal("secret", Assert.Single(book.Hidden).Text);
        Assert.Contains("**gęślą**", book.ToMarkdown());
        var picture = Assert.Single(book.Blocks.OfType<Picture>());
        Assert.Equal(("obraz", 13, "image/png"), (picture.Description, picture.Data.Length, picture.ContentType));
        Assert.Equal(0, Assert.Single(Read(Sample()).Blocks.OfType<Picture>()).Data.Length);
    }

    [Theory]
    [InlineData("<script src=\"x.js\"/><style>.x { display: none }</style>", true)]
    [InlineData("<title/><style>.x { display: none }</style>", true)]
    [InlineData("<style/><p/><style>.x { display: none }</style>", true)]
    [InlineData("<style><![CDATA[.x { display: none }]]></style>", true)]
    [InlineData("<style media=\"print\">.x { display: none }</style>", false)]
    [InlineData("<link rel=\"stylesheet\" href=\"media/x.css\"/>", true)]
    [InlineData("<link rel=\"stylesheet\" media=\"print\" href=\"media/x.css\"/>", false)]
    public void Styles_hold_where_they_are_meant_to(string head, bool hides)
    {
        var book = Read(Book(Package(Item("a", "a.html"), "<itemref idref=\"a\"/>"), ("OPS/a.html", Page("<p>seen</p><p class=\"x\">other</p>", head)), ("OPS/media/x.css", ".x { display: none }")));
        Assert.Equal(hides ? "seen" : "seen other", string.Join(' ', book.Blocks.OfType<Paragraph>().Select(p => p.Text)));
        Assert.Equal(hides ? ["other"] : [], book.Hidden.Select(h => h.Text));
    }

    [Fact]
    public void Characters_in_a_section_stand_for_themselves_and_short_names_name_pictures()
    {
        var book = Read(Book(Package(Item("a", "a.html"), "<itemref idref=\"a\"/>"), ("OPS/a.html", Page("<p>x &lt; <![CDATA[&lt; y]]></p><img src=\"1.png\"/>")), ("OPS/1.png", "not a picture")), new() { PictureData = true });
        Assert.Equal("x < &lt; y", Assert.Single(book.Blocks.OfType<Paragraph>()).Text);
        Assert.Equal(13, Assert.Single(book.Blocks.OfType<Picture>()).Data.Length);
    }

    [Fact]
    public void Styles_after_an_element_that_ends_itself_are_read()
    {
        var book = Read(Book(Package(Item("a", "a.xhtml"), "<itemref idref=\"a\"/>"),
            ("OPS/a.xhtml", Page("<p>seen</p><p class=\"x\">secret</p>", "<script src=\"a.js\"/><style/><style>.x{display:none}</style>"))));
        Assert.Equal("secret", Assert.Single(book.Hidden).Text);
        Assert.DoesNotContain("secret", book.ToText());
    }

    [Fact]
    public void Only_the_pages_asked_for()
    {
        var book = Read(Sample(), new() { FirstPage = 3 });
        Assert.Equal((3, 1), (book.PageCount, book.Pages.Count));
        Assert.DoesNotContain("Jeden", book.ToText());
    }

    [Fact]
    public void Names_from_the_older_table_of_contents()
    {
        var book = Read(Book(Package(Item("ncx", "toc.ncx", "application/x-dtbncx+xml") + Item("a", "a.html"), "<itemref idref=\"a\"/>"), ("OPS/a.html", Page("<p>x</p>")),
            ("OPS/toc.ncx", "<ncx><navMap><navPoint><navLabel><text>Rozdział I</text></navLabel><content src=\"a.html\"/><navPoint><navLabel><text>Inner</text></navLabel><content src=\"a.html#i\"/></navPoint></navPoint></navMap></ncx>")));
        Assert.Equal("Rozdział I", Assert.Single(book.Pages).Name);
    }

    [Fact]
    public void An_encrypted_book_says_so_and_a_veiled_font_does_not_matter()
    {
        static string Lock(string way, string path) => $"<encryption><EncryptedData><EncryptionMethod Algorithm=\"{way}\"/><CipherData><CipherReference URI=\"{path}\"/></CipherData></EncryptedData></encryption>";
        var package = Package(Item("a", "a.html"), "<itemref idref=\"a\"/>");
        var refused = Assert.IsType<ReadResult.Rejected>(Document.Read(Book(package, ("OPS/a.html", "xxxx"), ("META-INF/encryption.xml", Lock("http://www.w3.org/2001/04/xmlenc#aes256-cbc", "OPS/a.html")))));
        Assert.Equal(ReadRejection.Password, refused.Reason);
        Assert.Contains("x", Read(Book(package, ("OPS/a.html", Page("<p>x</p>")), ("META-INF/encryption.xml", Lock("http://www.idpf.org/2008/embedding", "OPS/f.otf")))).ToText());
    }

    [Fact]
    public void Text_that_stands_for_many_pictures_is_read_once()
    {
        var book = Read(Book(Package(Item("t", "t.html") + Item("p1", "1.png", "image/png", "fallback=\"t\"") + Item("p2", "2.png", "image/png", "fallback=\"t\"") + Item("loop", "l.bin", "x/y", "fallback=\"loop\""),
            "<itemref idref=\"p1\"/><itemref idref=\"p2\"/><itemref idref=\"loop\"/><itemref idref=\"none\"/>"), ("OPS/t.html", Page("<p>once</p>"))));
        Assert.Equal(1, book.Blocks.OfType<Paragraph>().Count(p => p.Text == "once"));
        Assert.Contains(book.Warnings, w => w.Kind == WarningKind.LeftOut);
        Assert.Contains(book.Warnings, w => w.Kind == WarningKind.Damaged);
    }

    [Fact]
    public void What_a_book_uses_again_is_paid_for_again()
    {
        static string Many(string piece, int count) => string.Concat(Enumerable.Repeat(piece, count));
        var one = Item("a", "a.html");
        var deep = Many("a/", 30_000);
        var letters = string.Concat(Enumerable.Range(0, 900_000).Select(i => $".{i:x},")) + "b{color:red}";
        (string Name, byte[] Book)[] books =
        [
            // A picture made of nothing but the starts of its parts.
            ("one picture a hundred thousand times", With(Book(Package(one, "<itemref idref=\"a\"/>"), ("OPS/a.html", Page(Many("<img src=\"shown.jpg\"/>", 100_000)))), "OPS/shown.jpg", [0xFF, 0xD8, 0xFF, 0xE1, 0, 4], [.. Enumerable.Repeat((byte[])[0, 0, 0xFF, 0xE1, 0, 4], 1_000).SelectMany(p => p)], 1_000)),
            ("a bomb", With(Book(Package(one, "<itemref idref=\"a\"/>")), "OPS/a.html", [], [.. Enumerable.Repeat((byte)' ', 1_000_000)], 600)),
            ("sheets named in a hundred ways", Book(Package(string.Concat(Enumerable.Range(0, 100).Select(i => Item("a" + i, i + ".html"))), string.Concat(Enumerable.Range(0, 100).Select(i => $"<itemref idref=\"a{i}\"/>"))),
                [("OPS/s.css", letters), .. Enumerable.Range(0, 100).Select(i => ($"OPS/{i}.html", Page("<p>x</p>", $"<link rel=\"stylesheet\" href=\"s.css\"/><link rel=\"stylesheet\" href=\"{i}.css\"/>")))])),
            ("a long folder before every part", Zip(("mimetype", "application/epub+zip"), ("META-INF/container.xml", Container.Replace("OPS/", deep)), (deep + "book.opf", Package(string.Concat(Enumerable.Range(0, 30_000).Select(i => Item("a" + i, i + ".html"))), "")))),
        ];
        foreach (var (name, book) in books)
        {
            var clock = Stopwatch.StartNew();
            var result = Document.Read(book, new() { PictureData = true });
            TestContext.Current.SendDiagnosticMessage($"{name}: {clock.ElapsedMilliseconds} ms, {result}");
            Assert.True(clock.Elapsed < Patience.Seconds(30), $"{name} took {clock.Elapsed}");
            Assert.True(result is ReadResult.Done { Document.Blocks.Count: 100_000 } or ReadResult.Rejected { Reason: ReadRejection.TooLarge }, $"{name}: {result}");
        }

        // A part so large that it is written in pieces, for the test must not need the memory itself.
        static byte[] With(byte[] book, string name, byte[] start, byte[] piece, int count)
        {
            var parts = new System.IO.Compression.ZipArchive(new MemoryStream(book));
            var stream = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, true))
            {
                foreach (var entry in parts.Entries)
                {
                    using var from = entry.Open();
                    using var to = zip.CreateEntry(entry.FullName).Open();
                    from.CopyTo(to);
                }
                using var part = zip.CreateEntry(name).Open();
                part.Write(start);
                for (var i = 0; i < count; i++) part.Write(piece);
            }
            return stream.ToArray();
        }
    }

    [Fact]
    public void Hostile_books_end_quickly()
    {
        static string Many(string piece, int count) => string.Concat(Enumerable.Repeat(piece, count));
        var one = Item("a", "a.html");
        var page = ("OPS/a.html", Page("<p>x</p>"));
        (string Name, byte[] Book)[] books =
        [
            ("the same part a hundred thousand times", Book(Package(one, Many("<itemref idref=\"a\"/>", 100_000)), page)),
            ("one part under many names", Book(Package(string.Concat(Enumerable.Range(0, 100_000).Select(i => Item("a" + i, "a.html"))), string.Concat(Enumerable.Range(0, 100_000).Select(i => $"<itemref idref=\"a{i}\"/>"))), page)),
            ("many parts that are not there", Book(Package(string.Concat(Enumerable.Range(0, 100_000).Select(i => Item("a" + i, i + ".html"))), string.Concat(Enumerable.Range(0, 100_000).Select(i => $"<itemref idref=\"a{i}\"/>"))), page)),
            ("deep contents", Book(Package(one + Item("ncx", "n.ncx", "application/x-dtbncx+xml"), "<itemref idref=\"a\"/>"), page, ("OPS/n.ncx", "<ncx><navMap>" + Many("<navPoint>", 1_000_000)))),
            ("wide contents", Book(Package(one + Item("nav", "n.html", more: "properties=\"nav\""), "<itemref idref=\"a\"/>"), page, ("OPS/n.html", Page("<nav epub:type=\"toc\">" + Many("<a href=\"a.html\">x</a>", 1_000_000))))),
            ("a sheet for every page", Book(Package(string.Concat(Enumerable.Range(0, 1_000).Select(i => Item("a" + i, i + ".html"))), string.Concat(Enumerable.Range(0, 1_000).Select(i => $"<itemref idref=\"a{i}\"/>"))),
                [("OPS/s.css", Many("p.a b{color:red}", 100_000)), .. Enumerable.Range(0, 1_000).Select(i => ($"OPS/{i}.html", Page("<p>x</p>", "<link rel=\"stylesheet\" href=\"s.css\"/>")))])),
            ("many sheets on a page", Book(Package(one, "<itemref idref=\"a\"/>"), ("OPS/a.html", Page("<p>x</p>", Many("<link rel=\"stylesheet\" href=\"s.css\"/>", 100_000))), ("OPS/s.css", Many("p{color:red}", 10_000)))),
            ("deep notes", Book(Package(one, "<itemref idref=\"a\"/>"), ("OPS/a.html", Page(Many("<aside epub:type=\"footnote\">x", 1_000_000))))),
            ("notes in notes", Book(Package(one, "<itemref idref=\"a\"/>"), ("OPS/a.html", Page(Many(Many("<aside epub:type=\"footnote\">x", 400) + Many("</aside>", 400), 1_000))))),
            ("many authors", Book(Package(one, "<itemref idref=\"a\"/>", Many("<dc:creator>a</dc:creator><dc:subject>b</dc:subject>", 1_000_000)), page)),
        ];
        foreach (var (name, book) in books)
        {
            var clock = Stopwatch.StartNew();
            var result = Document.Read(book);
            TestContext.Current.SendDiagnosticMessage($"{name}: {clock.ElapsedMilliseconds} ms, {result}");
            Assert.True(clock.Elapsed < Patience.Seconds(30), $"{name} took {clock.Elapsed}");
            Assert.True(result is ReadResult.Done or ReadResult.Rejected { Reason: ReadRejection.TooLarge or ReadRejection.Damaged }, $"{name}: {result}");
        }
    }

    [Fact]
    public void Broken_books_never_throw()
    {
        var good = Sample();
        for (var seed = 0; seed < 5_000; seed++) if (Document.Read(Damage.Do(good, seed), new() { PictureData = true }) is ReadResult.Done { Document: var document }) _ = document.ToMarkdown();
        // The same with the parts damaged and the package whole, for a change in packed bytes seldom gets further than the checksum.
        string[] parts = ["META-INF/container.xml", "OPS/book.opf", "OPS/nav.xhtml", "OPS/text/b.xhtml", "OPS/s.css"];
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(good));
        var texts = zip.Entries.Select(e => { using var reader = new StreamReader(e.Open()); return (e.FullName, Text: reader.ReadToEnd()); }).ToArray();
        for (var seed = 0; seed < 5_000; seed++)
        {
            var bad = texts.ToArray();
            var at = Array.FindIndex(bad, t => t.FullName == parts[seed % parts.Length]);
            bad[at].Text = System.Text.Encoding.UTF8.GetString(Damage.Do(System.Text.Encoding.UTF8.GetBytes(bad[at].Text), seed));
            if (Document.Read(Zip(bad)) is ReadResult.Done { Document: var document }) _ = document.ToMarkdown();
        }
    }
}
