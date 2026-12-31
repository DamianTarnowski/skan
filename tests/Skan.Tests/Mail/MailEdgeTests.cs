using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using static Skan.Tests.Mail.MsgFile;

namespace Skan.Tests.Mail;

/// <summary>Mails that are allowed but rare, and some that nobody should send.</summary>
public class MailEdgeTests
{
    private static readonly ReadOptions Named = new() { FileName = "mail.eml" };

    private static Document Read(string mail) => Strict.Read(Encoding.UTF8.GetBytes(mail.ReplaceLineEndings("\r\n")), Named);
    private static Document Read(Folder root) => Strict.Read(Build(root.Close(32)));
    private static string Repeat(string piece, int times) => new StringBuilder(piece.Length * times).Insert(0, piece, times).ToString();

    private static byte[] Rtf(string rtf, uint kind = 0x414C454D)
    {
        byte[] packed = [.. new byte[16], .. Encoding.Latin1.GetBytes(rtf)];
        BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(8), kind);
        return packed;
    }

    [Theory]
    [InlineData("<>", null)]
    [InlineData("\"\" < >, a@example.com", "a@example.com")]
    public void A_mail_that_must_not_be_answered_has_no_sender(string from, string? read) => Assert.Equal(read, Read($"From: {from}\nSubject: failed\n\nx").Mail!.From);

    [Theory]
    [InlineData("_A")]
    [InlineData("#A\n#A")]
    [InlineData("#86)C\n#")]
    public void A_line_of_uuencode_may_promise_more_than_it_holds(string body) =>
        Assert.InRange(Assert.Single(Read($"Subject: x\nContent-Type: application/x-a\nContent-Transfer-Encoding: x-uuencode\n\n{body}").Attachments).Data.Length, 3, 6);

    [Theory]
    [InlineData("----------")]
    [InlineData("-")]
    [InlineData("a-")]
    public void A_boundary_may_be_made_of_hyphens(string boundary)
    {
        var mail = Read($"Subject: x\nContent-Type: multipart/mixed; boundary=\"{boundary}\"\n\n--{boundary}\n\none\n--{boundary}\nContent-Type: application/x-a; name=a.bin\n\ntwo\n--{boundary}--\n");
        Assert.Equal(("one\n", "a.bin"), (mail.ToMarkdown(), Assert.Single(mail.Attachments).Name));
    }

    public static TheoryData<string> Slow => ["enriched", "words without an end", "words of no kind", "folded header", "endless boundary"];

    [Theory, MemberData(nameof(Slow))]
    public void Looking_for_what_is_not_there_ends_quickly(string name)
    {
        var mail = name switch
        {
            "enriched" => "Subject: x\nContent-Type: text/enriched\n\n" + Repeat("<a", 5_000_000),
            "words without an end" => "Subject: " + Repeat("=?a?Q?", 170_000) + "\n\nx",
            "words of no kind" => "Subject: " + Repeat("=?a?X?", 170_000) + "?=\n\nx",
            "folded header" => "Subject: a\n " + Repeat("=?a?Q?", 5_000_000) + "\n\nx",
            _ => $"Subject: x\nContent-Type: multipart/mixed; boundary=\"{Repeat("a", 400_000)}b{Repeat("a", 400_000)}\"\n\n" + Repeat("a", 20_000_000),
        };
        var clock = Stopwatch.StartNew();
        _ = Document.Read(Encoding.ASCII.GetBytes(mail), Named);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{name} took {clock.Elapsed}");
    }

    [Fact]
    public void A_folded_header_is_cut_where_a_long_one_is() =>
        Assert.InRange(Read("Subject: a\n " + new string('b', 5_000_000) + "\n\nx").Mail!.Subject!.Length, 1_000_000, 1_100_000);

    [Fact]
    public void Words_that_are_whole_are_read_beside_those_that_are_not() =>
        Assert.Equal("ą =?x?Z?q?= b =?utf-8?Q?c", Read("Subject: =?utf-8?Q?=C4=85?= =?x?Z?q?= b =?utf-8?Q?c\n\nx").Mail!.Subject);

    [Fact]
    public void Packed_rtf_takes_only_the_memory_of_what_comes_out()
    {
        // The first reference points at its own place, which is how the text ends.
        var ends = Rtf("\u0001\u000C\u00F0" + new string(' ', 3_000_000), 0x75465A4C);
        var file = Build(new Folder().Text(0x1000, "plain").Bytes(0x1009, ends).Close(32));
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal("plain\n", Strict.Read(file).ToMarkdown());
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 16 << 20);
        // Every pair of bytes gives seventeen: more than one part may take.
        var pairs = new StringBuilder();
        for (int i = 0, write = 207; i < 400_000; i++, write = (write + 17) % 4096) pairs.Append(i % 8 == 0 ? "\u00FF" : "").Append('\0').Append(write == 0 ? '\u001F' : '\u000F'); // never at the place it writes to
        var grows = Rtf(pairs.ToString(), 0x75465A4C);
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(Build(new Folder().Bytes(0x1009, grows).Close(32)), null, new() { MaxUnpackedBytes = 8_000_000 }));
    }

    [Fact]
    public void An_object_left_out_does_not_give_its_name_to_the_next_file()
    {
        var mail = Read(new Folder().Bytes(0x1013, "<p>x<img src=\"cid:ole1\"></p>"u8.ToArray())
            .Add("__attach_version1.0_#00000000", new Folder().Text(0x3712, "ole1").Number(0x3705, 6).Add("__substg1.0_3701000D", new Folder()).Close(8))
            .Add("__attach_version1.0_#00000001", new Folder().Text(0x3707, "invoice.pdf").Bytes(0x3701, [1]).Close(8)));
        Assert.Equal(("invoice.pdf", false), (Assert.Single(mail.Attachments).Name, mail.Attachments[0].IsInline));
    }

    [Fact]
    public void Braces_in_what_is_not_shown_are_not_shown()
    {
        Assert.Equal("Body Report\n", Read(new Folder().Bytes(0x1009, Rtf(@"{\rtf1{\info{\title \{Draft\}}}Body {\field{\*\fldinst HYPERLINK ""C:\\Docs\\Report.pdf""}{\fldrslt Report}}}"))).ToMarkdown());
        Assert.Equal("a{b}", ((Paragraph)Assert.Single(Read(new Folder().Bytes(0x1009, Rtf(@"{\rtf1 a\{b\}}"))).Blocks)).Text);
    }

    [Fact]
    public void Pictures_without_a_word_of_text_stay()
    {
        var picture = "<img src=\"cid:a\" alt=\"plan\">"u8.ToArray();
        Assert.IsType<Picture>(Assert.Single(Read(new Folder().Bytes(0x1013, picture)).Blocks));
        Assert.Equal(["Paragraph", "Picture"], Read(new Folder().Bytes(0x1013, picture).Text(0x1000, "text")).Blocks.Select(b => b.GetType().Name));
    }

    [Fact]
    public void What_a_contact_says_is_counted() =>
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(Build(new Folder().Text(0x001A, "IPM.Contact").Text(0x3001, new string('a', 5_000)).Close(32)), null, new() { MaxCharacters = 1_000 }));

    [Fact]
    public void Each_mail_in_a_mail_has_its_own_warnings()
    {
        Folder Hides(string text) => new Folder().Bytes(0x1013, Encoding.ASCII.GetBytes($"<p>seen<p style=\"display:none\">{text}</p>")).Close(24);
        var mail = Read(new Folder().Text(0x1000, "outer")
            .Add("__attach_version1.0_#00000000", new Folder().Add("__substg1.0_3701000D", Hides("one")).Close(8))
            .Add("__attach_version1.0_#00000001", new Folder().Add("__substg1.0_3701000D", Hides("two")).Close(8)));
        Assert.Equal(["one", "two"], mail.Attachments.Select(a => Assert.Single(a.Inner!.Hidden).Text));
        Assert.All(mail.Attachments, a => Assert.Equal(WarningKind.HiddenText, Assert.Single(a.Inner!.Warnings).Kind));
        Assert.Empty(mail.Hidden);
        Assert.Single(mail.Warnings); // said once of the whole file
    }

    [Fact]
    public void A_mail_that_holds_nothing_but_a_mail_gives_it_as_an_attachment()
    {
        var mail = Read("From: a@example.com\nSubject: forwarded\nContent-Type: Message/rfc822\n\nSubject: inner\n\ninner text");
        Assert.Empty(mail.Blocks);
        Assert.Equal("inner text\n", Assert.IsType<ReadResult.Done>(Assert.Single(mail.Attachments).Read()).Document.ToMarkdown());
    }

    [Fact]
    public void Names_in_a_compound_file_may_be_in_any_letters()
    {
        var file = Build(new Folder().Text(0x1000, "text").Close(32));
        for (var at = 512; at + 128 <= file.Length; at += 2) if (file.AsSpan(at).StartsWith("_\0"u8)) for (; file[at] != 0; at += 2) file[at] = (byte)char.ToUpperInvariant((char)file[at]);
        Assert.Contains("__PROPERTIES_VERSION1.0", Encoding.Unicode.GetString(file));
        Assert.Equal("text\n", Strict.Read(file).ToMarkdown());
    }

    [Fact]
    public void A_small_file_that_runs_in_a_circle_is_mentioned()
    {
        var file = Build(new Folder().Text(0x1000, new string('a', 32) + new string('b', 32) + new string('c', 32) + new string('d', 32)).Close(32));
        // The table of small files: four pieces in a row and their end. The first is made to follow itself.
        for (var at = 512; at + 16 <= file.Length; at += 4)
            if (BitConverter.ToUInt32(file, at) is var next and < 100 && BitConverter.ToUInt32(file, at + 4) == next + 1 && BitConverter.ToUInt32(file, at + 8) == next + 2 && BitConverter.ToUInt32(file, at + 12) == 0xFFFFFFFE)
                BitConverter.GetBytes(next - 1).CopyTo(file, at);
        var mail = Strict.Read(file);
        Assert.Equal(new string('a', 32) + "\n", mail.ToMarkdown());
        Assert.Contains(mail.Warnings, w => w.Kind == WarningKind.Damaged);
    }
}
