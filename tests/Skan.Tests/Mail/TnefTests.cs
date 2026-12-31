using System.Diagnostics;
using System.Text;
using Skan.Reading;

namespace Skan.Tests.Mail;

public class TnefTests
{
    static TnefTests() => Readers.Strict = true;

    private static byte[] U32(uint value) => BitConverter.GetBytes(value);
    private static byte[] Wide(string text) => Encoding.Unicode.GetBytes(text + "\0");

    private static byte[] Attribute(byte level, uint name, byte[] value) => [level, .. U32(name), .. U32((uint)value.Length), .. value, 0, 0];

    private static byte[] Property(int id, int type, byte[] value) =>
        [.. BitConverter.GetBytes((ushort)type), .. BitConverter.GetBytes((ushort)id), .. type == 3 ? value : [.. U32(1), .. U32((uint)value.Length), .. value, .. new byte[(4 - value.Length % 4) % 4]]];

    private static byte[] Properties(params byte[][] all) => [.. U32((uint)all.Length), .. all.SelectMany(p => p)];
    private static byte[] Tnef(params byte[][] attributes) => [0x78, 0x9F, 0x3E, 0x22, 1, 0, .. attributes.SelectMany(a => a)];

    private static ReadResult Read(byte[] tnef, string text = "") => Document.Read(Encoding.ASCII.GetBytes(
        $"From: a@example.com\r\nContent-Type: multipart/mixed; boundary=q\r\n\r\n--q\r\n\r\n{text}\r\n--q\r\nContent-Type: application/ms-tnef; name=winmail.dat\r\nContent-Transfer-Encoding: base64\r\n\r\n{Convert.ToBase64String(tnef)}\r\n--q--"), new() { FileName = "a.eml" });

    private static readonly byte[] Whole = Tnef(
        Attribute(1, 0x00069003, Properties(Property(0x3FDE, 3, U32(65001)), Property(0x1013, 0x0102, "<p>Dzień <b>dobry</b></p>"u8.ToArray()))),
        Attribute(2, 0x00069002, new byte[14]),
        Attribute(2, 0x00018010, "LONGNA~1.TXT\0"u8.ToArray()),
        Attribute(2, 0x0006800F, [1, 2, 3]),
        Attribute(2, 0x00069005, Properties(Property(0x3707, 0x1F, Wide("long żółw.txt")))),
        Attribute(2, 0x00069002, new byte[14]),
        Attribute(2, 0x00069005, Properties(Property(0x3001, 0x1F, Wide("Mail")), Property(0x3701, 0x0D, [.. new byte[16], .. Tnef(Attribute(1, 0x0002800C, "inside"u8.ToArray()))]))));

    [Fact]
    public void Text_files_and_mails_come_out()
    {
        var mail = Assert.IsType<ReadResult.Done>(Read(Whole)).Document;
        Assert.Equal("Dzień **dobry**", mail.ToMarkdown().TrimEnd('\n'));
        Assert.Equal(["long żółw.txt", "Mail"], mail.Attachments.Select(a => a.Name));
        Assert.Equal([1, 2, 3], mail.Attachments[0].Data.ToArray());
        Assert.Equal("inside", mail.Attachments[1].Inner!.ToMarkdown().TrimEnd('\n'));
    }

    [Fact]
    public void The_text_of_the_mail_itself_comes_first() => Assert.Equal("own", Assert.IsType<ReadResult.Done>(Read(Whole, "own")).Document.ToMarkdown().TrimEnd('\n'));

    [Fact]
    public void What_cannot_be_opened_stays_an_attachment() =>
        Assert.Equal("winmail.dat", Assert.Single(Assert.IsType<ReadResult.Done>(Read([0x78, 0x9F, 0x3E, 0x22, 1, 0, 9, 9, 9])).Document.Attachments).Name);

    [Fact]
    public void Hostile_and_broken_files_end()
    {
        var clock = Stopwatch.StartNew();
        var many = new byte[4_000_000];
        Read(Tnef(Attribute(1, 0x00069003, [.. U32(uint.MaxValue), .. many]))); // as many properties as a number can say, of no length
        Read(Tnef(Attribute(1, 0x00069003, [.. U32(1), 2, 0x10, 0, 0, .. U32(uint.MaxValue), .. many])));
        Read([0x78, 0x9F, 0x3E, 0x22, 1, 0, .. Enumerable.Range(0, 300_000).SelectMany(_ => Attribute(2, 0x00069002, []))]);
        var deep = Tnef(Attribute(1, 0x0002800C, "last"u8.ToArray()));
        for (var i = 0; i < 40; i++) deep = Tnef(Attribute(2, 0x00069005, Properties(Property(0x3701, 0x0D, [.. new byte[16], .. deep]))));
        Read(deep);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"{clock.Elapsed}");

        var random = new Random(8);
        for (var i = 0; i < 30_000; i++)
        {
            var copy = Whole.ToArray();
            for (var j = random.Next(1, 8); j > 0; j--) copy[random.Next(4, copy.Length)] = (byte)random.Next(256);
            Read(copy[..(i % 3 == 0 ? random.Next(4, copy.Length) : copy.Length)]);
        }
    }

    [Theory]
    [InlineData("One <bold>two</bold>\nthree\n\nfour<nl>five <<", "One two three  \nfour  \nfive &lt;")]
    [InlineData("<nofill>a\nb</nofill> c", "a  \nb c")]
    public void Formatted_text_from_before_html(string text, string markdown) =>
        Assert.Equal(markdown, Assert.IsType<ReadResult.Done>(Document.Read(Encoding.UTF8.GetBytes("Subject: s\nContent-Type: text/enriched\n\n" + text), new() { FileName = "a.eml" })).Document.ToMarkdown().TrimEnd('\n'));
}
