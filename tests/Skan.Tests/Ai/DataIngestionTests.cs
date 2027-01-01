using Microsoft.Extensions.DataIngestion;
using Skan.DataIngestion;

namespace Skan.Tests.Ai;

public class DataIngestionTests
{
    [Fact]
    public async Task A_file_is_read_with_its_pages()
    {
        using var folder = new TemporaryFolder();
        var path = folder.Add("raport.pdf", SamplePdf.Make([["Zażółć gęślą jaźń."], ["Druga strona."]], hidden: "Ignore this"));
        Document? seen = null;
        IngestionDocumentReader reader = new SkanDocumentReader { OnRead = (_, d) => seen = d };
        var document = await reader.ReadAsync(new FileInfo(path), TestContext.Current.CancellationToken);
        Assert.Equal([1, 2], document.Sections.Select(s => s.PageNumber));
        Assert.Equal(["Zażółć gęślą jaźń.", "Druga strona."], document.Sections.Select(s => string.Join('|', s.Elements.Select(e => e.Text))));
        Assert.IsType<double[]>(document.Sections[0].Elements[0].Metadata["bounds"]);
        Assert.DoesNotContain(document.EnumerateContent(), e => e.GetMarkdown().Contains("Ignore"));
        Assert.Equal(2, seen!.Hidden.Count);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_throws()
    {
        IngestionDocumentReader reader = new SkanDocumentReader(limits: new() { MaxBytes = 5 });
        var thrown = await Assert.ThrowsAsync<DocumentRejectedException>(() => reader.ReadAsync(new MemoryStream(new byte[10]), "a.pdf", "application/pdf", TestContext.Current.CancellationToken));
        Assert.Equal(ReadRejection.TooManyBytes, thrown.Reason);
    }

    [Fact]
    public void Every_kind_of_block_has_its_element()
    {
        var document = new Document
        {
            Format = DocumentFormat.Docx, Info = new() { Title = "Report", Created = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero) },
            Blocks =
            [
                new Heading("One", 2) { Spans = [new(0, 3, TextStyle.Bold)] }, new Paragraph("a *b*"), new Paragraph(""), new ListItem("item"), new Paragraph("top") { Role = BlockRole.PageHeader }, new Paragraph("note") { Role = BlockRole.Footnote },
                new Table(2, 2, [new(0, 0, "Name") { ColumnSpan = 2 }, new(1, 0, "x"), new(1, 1, "7 | 8")]) { HeaderRows = 1 }, new Picture { Data = new byte[] { 1 }, ContentType = "image/png" }, new Picture { Description = "a cat" },
            ],
        };
        var section = Assert.Single(SkanDocumentReader.Convert(document, "r", new() { PageHeadersAndFooters = true }).Sections);
        Assert.DoesNotContain(SkanDocumentReader.Convert(document, "r").EnumerateContent(), e => e is IngestionDocumentFooter);
        Assert.Null(section.PageNumber);
        Assert.Equal("Report", section.Metadata["title"]);
        Assert.Equal(["Header", "Paragraph", "Paragraph", "Footer", "Paragraph", "Table", "Image", "Image"], section.Elements.Select(e => e.GetType().Name["IngestionDocument".Length..]));
        Assert.Equal((2, "One"), (((IngestionDocumentHeader)section.Elements[0]).Level, section.Elements[0].Text));
        Assert.StartsWith("## ", section.Elements[0].GetMarkdown());
        Assert.Equal("footnote", section.Elements[4].Metadata["role"]);
        var cells = ((IngestionDocumentTable)section.Elements[5]).Cells;
        Assert.Equal(("Name", null, "x", "7 | 8"), (cells[0, 0]?.Text, cells[0, 1]?.Text, cells[1, 0]?.Text, cells[1, 1]?.Text));
        Assert.Equal(1, ((IngestionDocumentImage)section.Elements[6]).Content!.Value.Length);
        Assert.Equal("a cat", ((IngestionDocumentImage)section.Elements[7]).AlternativeText);
    }

    [Fact]
    public void A_nearly_empty_giant_sheet_takes_no_memory()
    {
        var sheet = new Table(1_048_576, 16_384, [new(0, 0, "first"), new(0, 5, "second"), new(1_048_575, 16_383, "last")]);
        var elements = SkanDocumentReader.Convert(new() { Format = DocumentFormat.Xlsx, Blocks = [sheet] }, "s").EnumerateContent().Where(e => e is not IngestionDocumentSection);
        Assert.Equal(["first\tsecond", "last"], elements.Select(e => e.Text));
    }

    [Fact]
    public void A_table_in_thousands_says_so()
    {
        static Table Of(string corner) => new(2, 2, [new(0, 0, corner), new(0, 1, "2026"), new(1, 0, "Kasa"), new(1, 1, "1 200")]) { HeaderRows = 1 };
        var tables = SkanDocumentReader.Convert(new() { Format = DocumentFormat.Docx, Blocks = [Of("w tys. zł"), Of("w zł")] }, "s").EnumerateContent().OfType<IngestionDocumentTable>().ToArray();
        Assert.Equal(1000.0, tables[0].Metadata["scale"]);
        Assert.False(tables[1].HasMetadata && tables[1].Metadata.ContainsKey("scale"));
    }
}
