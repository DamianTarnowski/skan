using System.Diagnostics;
using System.Text;
using Skan.Reading;

namespace Skan.Tests.Mail;

public class EmlTests
{
    static EmlTests() => Readers.Strict = true;

    private static readonly ReadOptions Named = new() { FileName = "mail.eml" };

    private static Document Read(byte[] mail) => Assert.IsType<ReadResult.Done>(Document.Read(mail, Named)).Document;
    private static Document Read(string mail) => Read(Encoding.UTF8.GetBytes(mail.ReplaceLineEndings("\r\n")));
    private static string Markdown(string mail) => Read(mail).ToMarkdown().TrimEnd('\n');

    [Fact]
    public void Envelope_text_and_attachments()
    {
        var mail = Read("""
            From: =?utf-8?B?QW5uYSBadcWC?= =?utf-8?Q?awa?= <anna@example.com>
            To: "Nowak, Jan" <jan@example.com>, ewa@example.com,
             =?iso-8859-2?Q?Micha=B3?= <michal@example.com>
            Cc: <x@example.com>
            Date: Wed, 30 Dec 2026 14:05:00 +0100 (CET)
            Subject: =?windows-1250?Q?Zam=F3wienie_?=
             =?windows-1250?Q?nr_7?=
            Content-Type: multipart/mixed; boundary="b 1"

            preamble
            --b 1
            Content-Type: multipart/alternative; boundary=b 1x

            --b 1x
            Content-Type: text/plain; charset=utf-8
            Content-Transfer-Encoding: quoted-printable

            Cena: 5 z=C5=82 za=
             sztuk=C4=99
            --b 1x
            Content-Type: text/html; charset=iso-8859-2
            Content-Transfer-Encoding: base64

            PHA+Q2VuYTo8L3A+PHRhYmxlPjx0cj48dGQ+c3p0dWthPHRkPjUgerM8dHI+PHRkPmthcnRvbjx0ZD45IHqzPC90YWJsZT4=
            --b 1x--
            --b 1
            Content-Type: application/pdf; name="=?utf-8?Q?plik=C4=85.pdf?="
            Content-Disposition: attachment;
             filename*0*=UTF-8''za%C5%82;
             filename*1*=%C4%85cznik;
             filename*2=".pdf"
            Content-Transfer-Encoding: base64

            JVBE
            Rg==
            --b 1
            Content-Type: message/rfc822

            Subject: inner
            From: b@example.com

            inner text
            --b 1--
            epilogue
            """);
        Assert.Equal(new MailInfo
        {
            Subject = "Zamówienie nr 7", From = "Anna Zuława <anna@example.com>", To = "\"Nowak, Jan\" <jan@example.com>, ewa@example.com, Michał <michal@example.com>", Cc = "x@example.com",
            Date = new(2026, 12, 30, 14, 5, 0, TimeSpan.FromHours(1)),
        }, mail.Mail);
        Assert.Equal("Cena:\n\n| sztuka | 5 zł |\n|---|---|\n| karton | 9 zł |\n", mail.ToMarkdown());
        Assert.Equal(["załącznik.pdf", "inner.eml"], mail.Attachments.Select(a => a.Name));
        Assert.Equal("%PDF"u8.ToArray(), mail.Attachments[0].Data.ToArray());
        var inner = Assert.IsType<ReadResult.Done>(mail.Attachments[1].Read()).Document;
        Assert.Equal(("inner", "inner text\n"), (inner.Mail!.Subject, inner.ToMarkdown()));
        Assert.Empty(mail.Warnings);
    }

    [Fact]
    public void Quoted_history_stands_apart_from_new_text() =>
        Assert.Equal("Thanks!\n\nOn Tue, 29 Dec 2026 at 10:00, Jan Nowak  \n&lt;jan@example.com> wrote:\n\n\\> When will it be?  \n> Today?\n\n\\> > Old.\n\nTomorrow.\n\n\\--  \nAnna", Markdown("""
            Subject: x

            Thanks!

            On Tue, 29 Dec 2026 at 10:00, Jan Nowak
            <jan@example.com> wrote:
            > When will it be?
            > Today?
            >> Old.
            Tomorrow.
            -- 
            Anna
            """));

    [Fact]
    public void A_flowed_paragraph_is_one_line() =>
        Assert.Equal("one two three\n\n\\> quoted text\n\nfour", Markdown("Subject: x\nContent-Type: text/plain; format=flowed\n\none \ntwo \nthree\n> quoted \n> text\n four"));

    [Theory]
    [InlineData("Content-Type: multipart/mixed; boundary=x\n\n--x\n\nfirst\n--x\n\nsecond", "first\n\nsecond")] // no end
    [InlineData("Content-Type: multipart/mixed\n\n--y\n\nfirst\n--y--", "first")] // no name of the boundary
    [InlineData("Content-Type: multipart/related; boundary=x\n\n--x\nContent-Type: text/html\n\n<p>a<img src=\"cid:p@1\" alt=\"logo\"></p>\n--x\nContent-Type: image/png\nContent-ID: <p@1>\n\nPNG\n--x--", "a\n\n![logo]()")]
    [InlineData("Content-Type: multipart/alternative; boundary=x\n\n--x\n\nreal text\n--x\nContent-Type: text/html\n\n<html><body></body></html>\n--x--", "real text")]
    [InlineData("Content-Type: text/html\n\n<div style='display:none'>preview</div>Hello", "Hello")]
    [InlineData("Content-Type: text/plain; charset=nonsense\n\nzażółć", "zażółć")]
    [InlineData("\nplain", "plain")]
    public void Texts(string rest, string markdown) => Assert.Equal(markdown, Markdown("Subject: x\nFrom: a@example.com\n" + rest));

    [Fact]
    public void A_picture_in_the_text_is_inline_and_comes_with_its_bytes_when_asked_for()
    {
        const string mail = "From: a@example.com\nContent-Type: multipart/related; boundary=x\n\n--x\nContent-Type: text/html\n\n<img src=\"cid:p%401\">\n--x\nContent-Type: image/png\nContent-ID: <p@1>\n\nPNG\n--x--";
        var document = Assert.IsType<ReadResult.Done>(Document.Read(Encoding.ASCII.GetBytes(mail), Named with { PictureData = true })).Document;
        Assert.Equal("PNG"u8.ToArray(), Assert.IsType<Picture>(Assert.Single(document.Blocks)).Data.ToArray());
        Assert.True(Assert.Single(document.Attachments).IsInline);
    }

    [Fact]
    public void A_file_written_into_the_text_becomes_an_attachment()
    {
        var mail = Read("Subject: x\nFrom: a@example.com\n\nbefore\nbegin 644 cat.txt\n#0V%T\n`\nend\nafter");
        Assert.Equal("before\n\nafter\n", mail.ToMarkdown().Replace("  \n", "\n\n"));
        Assert.Equal(("cat.txt", "Cat"), (Assert.Single(mail.Attachments).Name, Encoding.ASCII.GetString(mail.Attachments[0].Data.Span)));
    }

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:\\temp\\a.txt", "a.txt")]
    [InlineData("a\u202Etxt.exe", "atxt.exe")]
    [InlineData("..", "attachment-1.bin")]
    public void A_name_of_an_attachment_is_only_a_name(string name, string clean) =>
        Assert.Equal(clean, Assert.Single(Read($"Subject: x\nFrom: a@example.com\nContent-Type: application/octet-stream\nContent-Disposition: attachment; filename=\"{name}\"\n\nx").Attachments).Name);

    [Theory]
    [InlineData("30 Dec 2026 14:05 GMT", "2026-12-30T14:05:00+00:00")]
    [InlineData("Wed, 30-Dec-26 14:05:01 EST", "2026-12-30T14:05:01-05:00")]
    [InlineData("Wed Dec 30 14:05:01 2026", "2026-12-30T14:05:01+00:00")]
    [InlineData("2026-12-30T14:05:01+02:00", "2026-12-30T14:05:01+02:00")]
    [InlineData("Wed, 31 Feb 2026 14:05:01 +0100", null)]
    [InlineData("yesterday", null)]
    public void Dates(string date, string? expected) => Assert.Equal(expected is null ? null : DateTimeOffset.Parse(expected), Read($"Subject: x\nDate: {date}\n\nx").Mail!.Date);

    public static TheoryData<string, string, string> Hostile => new()
    {
        { "empty parts", "Content-Type: multipart/mixed; boundary=x\n\n", "--x\n\n" }, { "parts", "Content-Type: multipart/mixed; boundary=x\n\n", "--x\n\nx\n" }, { "nested", "", "Content-Type: multipart/mixed; boundary=x\n\n--x\n" },
        { "headers", "", "Subject: x\n" }, { "folded", "Subject: x\n", " =?utf-8?Q?a?=\n" }, { "to", "", "To: a@example.com\n" }, { "words", "Subject: ", "=?" }, { "words 2", "Subject: ", "=?a?b?" }, { "parameters", "Content-Type: a/b", ";a*1*=''" },
        { "quotes", "To: ", "\"" }, { "brackets", "To: ", "<(" }, { "quoted-printable", "Content-Transfer-Encoding: quoted-printable\n\n", "= " }, { "spaces", "Content-Transfer-Encoding: quoted-printable\n\n", " " },
        { "base64", "Content-Transfer-Encoding: base64\n\n", "A=" }, { "begin", "Subject: x\n\n", "\nbegin 644 a" }, { "begin end", "Subject: x\n\n", "\nbegin 644 a\nend\n" }, { "boundary-like", "Content-Type: multipart/mixed; boundary=x\n\n", "\n--xx" },
        { "quotation", "Subject: x\n\n", "> " }, { "attribution", "Subject: x\n\n", "On x wrote:\n" }, { "long line", "Subject: x\n\n", "word " }, { "cr", "Subject: x\n\n", "\r" },
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public void A_million_of_anything_ends_quickly(string name, string before, string piece)
    {
        var bytes = Encoding.UTF8.GetBytes(before + string.Concat(Enumerable.Repeat(piece, 1_000_000)));
        var clock = Stopwatch.StartNew();
        var result = Document.Read(bytes, Named);
        TestContext.Current.SendDiagnosticMessage($"{name}: {clock.ElapsedMilliseconds} ms, {result}");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{name} took {clock.Elapsed}");
    }

    [Fact]
    public void Spaces_at_the_end_of_a_line_stay_only_when_they_are_encoded()
    {
        var mail = Read("Content-Type: application/x-a\nContent-Transfer-Encoding: quoted-printable\n\na=20 \nb \t\nc=09\n=0D\nd =\ne =\n\n");
        Assert.Equal("a \r\nb\r\nc\t\r\n\r\r\nd e \r\n", Encoding.ASCII.GetString(Assert.Single(mail.Attachments).Data.Span));
        Assert.Equal("one two", Markdown("Content-Type: text/plain; format=flowed\nContent-Transfer-Encoding: quoted-printable\n\none=20\ntwo"));
    }

    [Fact]
    public void Broken_mails_never_throw()
    {
        var mail = Encoding.Latin1.GetBytes("From: =?utf-8?B?QW5uYQ==?= <a@b>\r\nTo: \"x, y\" <c@d>\r\nDate: Wed, 30 Dec 2026 14:05:00 +0100\r\nContent-Type: multipart/mixed; boundary=\"q\"\r\n\r\n--q\r\nContent-Type: text/plain; charset=iso-8859-2; format=flowed\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n=B1 a \r\n> b=\r\n--q\r\nContent-Disposition: attachment; filename*0*=utf-8''a%20; filename*1=b\r\nContent-Transfer-Encoding: base64\r\n\r\nAAAA\r\n--q--");
        var random = new Random(11);
        for (var i = 0; i < 30_000; i++)
        {
            var copy = mail.ToArray();
            for (var j = random.Next(1, 10); j > 0; j--)
            {
                if ((j & 1) == 0) copy[random.Next(copy.Length)] = (byte)random.Next(256);
                else copy.AsSpan(random.Next(copy.Length - 12), 12).CopyTo(copy.AsSpan(random.Next(copy.Length - 12)));
            }
            if (Document.Read(copy.AsMemory(0, random.Next(1, copy.Length)), Named) is ReadResult.Done done) done.Document.ToMarkdown();
        }
    }
}
