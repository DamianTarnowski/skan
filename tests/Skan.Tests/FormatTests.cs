using System.Text;

namespace Skan.Tests;

public class FormatTests
{
    [Fact]
    public void An_empty_file_is_an_answer() => Assert.Equal(ReadRejection.Empty, Assert.IsType<ReadResult.Rejected>(Document.Read(default)).Reason);

    [Theory]
    [InlineData("%PDF-1.7\n", null, DocumentFormat.Pdf)]
    [InlineData("From: a@example.com\nSubject: x\n\nhello", null, DocumentFormat.Eml)]
    [InlineData("<!DOCTYPE html><p>x", null, DocumentFormat.Html)]
    [InlineData("a;b\n1;2", "prices.csv", DocumentFormat.Csv)]
    [InlineData("just text", null, DocumentFormat.Text)]
    public void Formats_are_recognised(string start, string? name, DocumentFormat format) => Assert.Equal(format, Document.DetectFormat(Encoding.UTF8.GetBytes(start), name));

    [Fact]
    public void Bytes_that_mean_nothing_are_turned_away() =>
        Assert.Equal(ReadRejection.UnknownFormat, Assert.IsType<ReadResult.Rejected>(Document.Read(new byte[] { 1, 2, 3, 0, 255 })).Reason);
}
