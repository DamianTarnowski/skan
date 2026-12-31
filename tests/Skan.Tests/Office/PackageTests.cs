using System.Buffers.Binary;
using System.Text;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

/// <summary>The ZIP around Office files, when it says things that are not so.</summary>
public class PackageTests
{
    /// <summary>One stored part, named in the list with sizes of 64 bits.</summary>
    private static byte[] Large(string name, long unpacked, long packed)
    {
        var letters = Encoding.ASCII.GetBytes(name);
        byte[] local = [.. "PK\x03\x04"u8, .. new byte[22], (byte)letters.Length, 0, 0, 0, .. letters];
        byte[] entry = [.. "PK\x01\x02"u8, .. new byte[16], .. BitConverter.GetBytes(uint.MaxValue), .. BitConverter.GetBytes(uint.MaxValue), (byte)letters.Length, 0, 20, 0, .. new byte[14], .. letters,
            1, 0, 16, 0, .. BitConverter.GetBytes(unpacked), .. BitConverter.GetBytes(packed)];
        return [.. local, .. entry, .. "PK\x05\x06"u8, .. new byte[4], 1, 0, 1, 0, .. BitConverter.GetBytes(entry.Length), .. BitConverter.GetBytes(local.Length), 0, 0];
    }

    /// <summary>The file with another size said for a part.</summary>
    private static byte[] Claim(byte[] file, string part, uint size)
    {
        var at = file.AsSpan().LastIndexOf(Encoding.ASCII.GetBytes(part)) - 46; // the list of the parts comes last
        Assert.True(file.AsSpan(at).StartsWith("PK\x01\x02"u8));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 24), size);
        return file;
    }

    [Theory]
    [InlineData("mimetype")]
    [InlineData("xl/workbook.xml")]
    public void A_part_as_long_as_a_number_can_say_is_damage(string name)
    {
        Assert.IsType<ReadResult.Rejected>(Document.Read(Large(name, 10, long.MaxValue)));
        Assert.IsType<ReadResult.Rejected>(Document.Read(Large(name, long.MaxValue, 0)));
        Assert.IsType<ReadResult.Rejected>(Document.Read(Large(name, long.MaxValue, 0), null, new() { MaxUnpackedBytes = long.MaxValue }));
    }

    [Fact]
    public void A_size_that_is_only_said_takes_no_memory()
    {
        var file = Large("mimetype", 500 << 20, 0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsType<ReadResult.Rejected>(Document.Read(file));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10 << 20);
    }

    [Fact]
    public void A_part_that_says_it_is_too_large_is_turned_away_before_it_is_unpacked()
    {
        // Broken XML would end the reading with a warning, so the refusal shows that nothing was unpacked.
        var file = Claim(Docx("<w:p><w:r><w:t>x</w:t></w:r></w:p>" + new string(' ', 100_000)), "word/document.xml", 2_000_000_000);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(ReadRejection.TooLarge, Refused(file).Reason);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10 << 20);
    }

    [Fact]
    public void A_picture_over_the_limit_for_one_part_is_a_refusal()
    {
        var file = Pptx([Shape(A("x")) + "<p:pic><p:nvPicPr><p:cNvPr id=\"3\" name=\"y\"/><p:cNvPicPr/><p:nvPr/></p:nvPicPr><p:blipFill><a:blip r:embed=\"p\"/></p:blipFill><p:spPr/></p:pic>"],
            ("ppt/slides/_rels/slide1.xml.rels", Relations("p image ../media/a.png")), ("ppt/media/a.png", new string('x', 100_000)));
        Assert.Equal(100_000, Read(file, new() { PictureData = true }).Blocks.OfType<Picture>().Single().Data.Length);
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(file, new() { PictureData = true }, new() { MaxUnpackedBytes = 300_000 }));
    }

    [Fact]
    public void The_format_is_checked_again_when_the_main_part_is_known()
    {
        var file = Xlsx([Cells(("A1", "x"))], ("word/document.xml", "<x/>"));
        Assert.Equal(DocumentFormat.Docx, Document.DetectFormat(file)); // so it seems from the names
        Assert.Equal(DocumentFormat.Xlsx, Read(file).Format);
        Assert.Equal(ReadRejection.FormatNotAllowed, Strict.Refusal(file, null, new() { Formats = new HashSet<DocumentFormat> { DocumentFormat.Docx } }));
    }

    [Fact]
    public void Millions_of_spaces_cost_what_they_cost()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var spaces = new string(' ', 9_000_000);
        Assert.Equal("ab", ((Paragraph)Assert.Single(Read(Docx(P(spaces) + "<w:p><w:r><w:t xml:space=\"preserve\">" + spaces + "ab" + spaces[..1_000_000] + "</w:t></w:r></w:p>")).Blocks)).Text);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"took {clock.Elapsed}");
    }
}
