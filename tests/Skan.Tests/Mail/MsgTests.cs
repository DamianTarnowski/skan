using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Skan.Reading;
using static Skan.Tests.Mail.MsgFile;

namespace Skan.Tests.Mail;

public class MsgTests
{
    static MsgTests() => Readers.Strict = true;

    private static Document Read(Folder root) => Assert.IsType<ReadResult.Done>(Document.Read(Build(root.Close(32)))).Document;
    private static string Markdown(Folder root) => Read(root).ToMarkdown().TrimEnd('\n');

    private static Folder Person(int kind, string name, string address) => new Folder().Text(0x3001, name).Text(0x39FE, address).Number(0x0C15, kind).Close(8);

    private static byte[] Rtf(string rtf)
    {
        var text = Encoding.Latin1.GetBytes(rtf);
        var packed = new byte[16 + text.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(8), 0x414C454D);
        text.CopyTo(packed, 16);
        return packed;
    }

    [Fact]
    public void Envelope_recipients_and_attachments()
    {
        var date = new DateTimeOffset(2026, 12, 30, 14, 5, 0, TimeSpan.Zero);
        var mail = Read(new Folder().Text(0x0037, "Zamówienie").Text(0x0C1A, "Anna Żuk").Text(0x5D01, "anna@example.com").Time(0x0039, date).Text(0x1000, "Dzień dobry.\r\n\r\nProszę o wycenę.")
            .Add("__recip_version1.0_#00000000", Person(1, "Jan", "jan@example.com"))
            .Add("__recip_version1.0_#00000001", Person(2, "Ewa", "ewa@example.com"))
            .Add("__recip_version1.0_#00000002", Person(3, "Secret", "secret@example.com"))
            .Add("__attach_version1.0_#00000000", new Folder().Text(0x3707, "a.bin").Bytes(0x3701, new byte[9_000]).Text(0x370E, "application/x-a").Close(8)));

        Assert.Equal(DocumentFormat.Msg, mail.Format);
        Assert.Equal("Zamówienie", mail.Mail!.Subject);
        Assert.Contains("anna@example.com", mail.Mail.From);
        Assert.Contains("jan@example.com", mail.Mail.To);
        Assert.Contains("ewa@example.com", mail.Mail.Cc);
        Assert.DoesNotContain("secret", mail.Mail.To + mail.Mail.Cc);
        Assert.Equal(date, mail.Mail.Date);
        Assert.Equal("Dzień dobry.\n\nProszę o wycenę.", mail.ToMarkdown().TrimEnd('\n'));
        var attachment = Assert.Single(mail.Attachments);
        Assert.Equal(("a.bin", "application/x-a", 9_000), (attachment.Name, attachment.ContentType, attachment.Data.Length));
    }

    [Fact]
    public void Page_in_its_own_encoding() =>
        Assert.Equal("**zażółć**", Markdown(new Folder().Number(0x3FDE, 28592).Bytes(0x1013, [.. "<p><b>za"u8, 0xBF, 0xF3, 0xB3, 0xE6, .. "</b></p>"u8]).Text(0x1000, "other")));

    [Fact]
    public void Old_text_in_the_code_page_of_the_mail() =>
        Assert.Equal("żółw", Markdown(new Folder().Number(0x3FFD, 1250).Old(0x1000, [0xBF, 0xF3, 0xB3, (byte)'w'])));

    [Fact]
    public void Page_wrapped_in_rtf()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1250\fromhtml1 {\fonttbl{\f0\fcharset238 Arial;}}{\*\htmltag64 <table><tr><td>}\htmlrtf {\b\htmlrtf0 Cena \'bf{\*\htmltag <td>}\u322?5\htmlrtf\par}\htmlrtf0{\*\htmltag </table>}}";
        var table = Assert.IsType<Table>(Assert.Single(Read(new Folder().Bytes(0x1009, Rtf(rtf))).Blocks));
        Assert.Equal(["Cena ż", "ł5"], table.Cells.Select(c => c.Text));
    }

    [Fact]
    public void Rtf_without_a_page_gives_paragraphs_and_tables()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1250{\stylesheet{\s0 Normal;}}{\*\generator X;}One {\b two}\par\pard\intbl a\cell b\cell\row\intbl c\cell d\cell\row\pard Last{\v gone}\par}";
        var mail = Read(new Folder().Bytes(0x1009, Rtf(rtf)));
        Assert.Equal("One **two**\n\n| a | b |\n|---|---|\n| c | d |\n\nLast", mail.ToMarkdown().TrimEnd('\n'));
        Assert.Equal("gone", Assert.Single(mail.Hidden).Text);
    }

    [Fact]
    public void Packed_rtf_from_the_specification()
    {
        // The example of [MS-OXRTFCP] 3.1.
        byte[] packed = [0x2D, 0, 0, 0, 0x2B, 0, 0, 0, 0x4C, 0x5A, 0x46, 0x75, 0xF1, 0xC5, 0xC7, 0xA7, 0x03, 0, 0x0A, 0, 0x72, 0x63, 0x70, 0x67, 0x31, 0x32, 0x35, 0x42, 0x32, 0x0A, 0xF3, 0x20, 0x68, 0x65, 0x6C, 0x09, 0, 0x20, 0x62, 0x77, 0x05, 0xB0, 0x6C, 0x64, 0x7D, 0x0A, 0x80, 0x0F, 0xA0];
        Assert.Equal("hello world", Markdown(new Folder().Bytes(0x1009, packed)));
    }

    [Fact]
    public void Mail_in_a_mail()
    {
        var inner = new Folder().Text(0x0037, "Inner").Bytes(0x1013, "<p>inside</p><p style='display:none'>unseen</p>"u8.ToArray()).Close(24);
        var mail = Read(new Folder().Text(0x1000, "outer").Add("__attach_version1.0_#00000000", new Folder().Number(0x3705, 5).Add("__substg1.0_3701000D", inner).Close(8)));
        var attached = Assert.Single(mail.Attachments).Inner!;
        Assert.Equal(("Inner", "inside"), (attached.Mail!.Subject, attached.ToMarkdown().TrimEnd('\n')));
        Assert.Equal("unseen", Assert.Single(attached.Hidden).Text);
        Assert.Empty(mail.Hidden);
        Assert.Contains(attached.Warnings, w => w.Kind == WarningKind.HiddenText);
    }

    [Fact]
    public void Mails_in_mails_have_a_bottom()
    {
        var folder = new Folder().Text(0x1000, "last").Close(24);
        for (var i = 0; i < 40; i++) folder = new Folder().Text(0x1000, "x").Add("__attach_version1.0_#00000000", new Folder().Text(0x3707, "m").Number(0x3705, 5).Add("__substg1.0_3701000D", folder).Close(8)).Close(24);
        Assert.Contains(Read(folder).Warnings, w => w.Kind == WarningKind.LeftOut);
    }

    [Fact]
    public void Chains_and_folders_that_run_in_circles_end()
    {
        var bytes = Build(new Folder().Text(0x1000, new string('x', 9_000)).Text(0x0037, "s").Close(32));
        var clock = Stopwatch.StartNew();
        for (var at = 512; at + 4 <= bytes.Length; at += 4)
        {
            // Every number of the file that may lead somewhere leads back to the start instead, or to itself.
            var value = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at));
            if (value > 200 && value < 0xFFFFFFF0) continue;
            foreach (var bad in (ReadOnlySpan<uint>)[0, 1, (uint)(at % 512 / 4), 0x7FFFFFFF])
            {
                var copy = bytes.ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(at), bad);
                Document.Read(copy);
            }
        }
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"{clock.Elapsed}");
    }

    [Theory]
    [InlineData("{")]
    [InlineData("}")]
    [InlineData(@"\par ")]
    [InlineData(@"\'b1")]
    [InlineData(@"\u322?")]
    [InlineData(@"\b ")]
    [InlineData(@"\intbl a\cell ")]
    [InlineData(@"\row ")]
    [InlineData(@"\bin9 ")]
    [InlineData(@"{\*\htmltag <b>}")]
    [InlineData(@"\f1 a")]
    public void A_million_of_anything_ends_quickly(string piece)
    {
        foreach (var start in (ReadOnlySpan<string>)[@"{\rtf1 ", @"{\rtf1\fromhtml1 "])
        {
            var bytes = Build(new Folder().Bytes(0x1009, Rtf(start + string.Concat(Enumerable.Repeat(piece, 1_000_000)))).Close(32));
            var clock = Stopwatch.StartNew();
            var result = Document.Read(bytes);
            TestContext.Current.SendDiagnosticMessage($"{start}{piece}: {clock.ElapsedMilliseconds} ms, {result}");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"{piece} took {clock.Elapsed}");
        }
    }

    [Fact]
    public void Broken_mails_never_throw()
    {
        var file = Build(new Folder().Text(0x0037, "s").Number(0x3FFD, 1250).Bytes(0x1009, Rtf(@"{\rtf1\fromhtml1 {\*\htmltag <p>}a\'bf\u322?{\b b}\par}"))
            .Add("__recip_version1.0_#00000000", Person(1, "Jan", "jan@example.com"))
            .Add("__attach_version1.0_#00000000", new Folder().Text(0x3707, "a").Bytes(0x3701, new byte[70]).Close(8)).Close(32));
        var random = new Random(5);
        for (var i = 0; i < 30_000; i++)
        {
            var copy = file.ToArray();
            for (var j = random.Next(1, 12); j > 0; j--) copy[random.Next(24, copy.Length)] = (byte)random.Next(256);
            if (Document.Read(copy.AsMemory(0, i % 4 == 0 ? random.Next(1, copy.Length) : copy.Length)) is ReadResult.Done done) done.Document.ToMarkdown();
        }
    }
}
