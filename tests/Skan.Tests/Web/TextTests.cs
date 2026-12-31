using System.Diagnostics;
using System.Text;
using Skan.Reading;

namespace Skan.Tests.Web;

public class TextTests
{
    static TextTests() => Readers.Strict = true;

    private static IReadOnlyList<Block> Read(string text, string name = "a.md") => Assert.IsType<ReadResult.Done>(Document.Read(Encoding.UTF8.GetBytes(text), new() { FileName = name })).Document.Blocks;

    [Fact]
    public void Plain_text_gives_paragraphs() => Assert.Equal(["# one\ntwo", "three"], Read("# one\r\ntwo\r\n\r\n \r\nthree\r\n", "a.txt").Select(b => ((Paragraph)b).Text));

    [Fact]
    public void Headings()
    {
        Assert.Equal([("One", 1), ("Two", 2), ("Three", 3), ("Four", 2)], Read("One\n===\nTwo\n---\n### Three ###\n## Four").Cast<Heading>().Select(h => (h.Text, h.Level)));
        Assert.IsType<Paragraph>(Read("#tag")[0]);
    }

    [Fact]
    public void Lists()
    {
        var items = Read("- a\n  - b\n    more\n- c\n\n1. d\n2) e\n\nText").ToArray();
        Assert.Equal([("a", 0, null), ("b more", 1, null), ("c", 0, null), ("d", 0, "1."), ("e", 0, "2)")], items[..5].Cast<ListItem>().Select(i => (i.Text, i.Level, i.Marker)));
        Assert.Equal("Text", Assert.IsType<Paragraph>(items[5]).Text);
    }

    [Fact]
    public void Code_keeps_its_lines()
    {
        Assert.Equal("# a\n\n  b", Assert.IsType<Code>(Read("```sh\n# a\n\n  b\n```\n")[0]).Text);
        Assert.Equal("x\n\ny", Assert.IsType<Code>(Read("    x\n\n    y\n\nz")[0]).Text);
        Assert.Equal("open", Assert.IsType<Code>(Read("~~~\nopen")[0]).Text);
    }

    [Fact]
    public void Tables()
    {
        var table = Assert.IsType<Table>(Read("| a | **b** |\n|---|:-:|\n| 1 \\| 2 | |\n| 3 | 4 |\n")[0]);
        Assert.Equal((3, 2, 1), (table.RowCount, table.ColumnCount, table.HeaderRows));
        Assert.Equal(["a", "b", "1 | 2", "3", "4"], table.Cells.Select(c => c.Text));
        Assert.All(Read("| not | a table |\n| at | all |"), b => Assert.IsType<Paragraph>(b));
    }

    [Theory]
    [InlineData("**bold** and *it* `co*de` ~~no~~", "bold and it co*de no", 4)]
    [InlineData("snake_case_name and 2 * 3 * 4", "snake_case_name and 2 * 3 * 4", 0)]
    [InlineData("**open and \\*star\\*", "**open and *star*", 0)]
    [InlineData("a [link **b**](https://example.com \"t\") c", "a link b c", 2)]
    [InlineData("![alt](x.png) [x] [y](z", "alt [x] [y](z", 0)]
    [InlineData("a &amp; b", "a & b", 0)]
    public void Inline_marks(string text, string plain, int spans)
    {
        var paragraph = Assert.IsType<Paragraph>(Read(text)[0]);
        Assert.Equal((plain, spans), (paragraph.Text, paragraph.Spans.Count));
    }

    [Fact]
    public void Only_links_that_are_safe() => Assert.All(Read("[a](javascript:alert)[b](https://example.com)"), b => Assert.Equal(["https://example.com"], ((Paragraph)b).Spans.Select(s => s.Link)));

    [Theory]
    [InlineData("*")]
    [InlineData("**a")]
    [InlineData("[")]
    [InlineData("[a](")]
    [InlineData("](")]
    [InlineData("`")]
    [InlineData("`a``")]
    [InlineData("|")]
    [InlineData("|a\n")]
    [InlineData("- a\n")]
    [InlineData("> ")]
    [InlineData("#")]
    [InlineData("    a\n")]
    [InlineData("a\n")]
    [InlineData("a\n\n")]
    [InlineData("\\")]
    [InlineData("&")]
    public void A_million_of_anything_ends_quickly(string piece)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(piece, 1_000_000)));
        foreach (var name in (ReadOnlySpan<string>)["a.md", "a.txt"])
        {
            var clock = Stopwatch.StartNew();
            var result = Document.Read(bytes, new() { FileName = name });
            TestContext.Current.SendDiagnosticMessage($"{name} {piece.ReplaceLineEndings("^")}: {clock.ElapsedMilliseconds} ms, {result}");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{piece} took {clock.Elapsed}");
        }
    }

    [Fact]
    public void Random_marks_never_throw()
    {
        var random = new Random(4);
        const string letters = "ab *_~`[]()!\\|#>-=1.\n\n\t &<";
        for (var i = 0; i < 100_000; i++) Document.Read(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, random.Next(1, 60)).Select(_ => letters[random.Next(letters.Length)]))), new() { FileName = "a.md" });
    }
}
