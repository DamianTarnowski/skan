using System.Diagnostics;
using System.Text;
using Skan.Reading;

namespace Skan.Tests.Web;

public class CsvTests
{
    static CsvTests() => Readers.Strict = true;

    private static Document Read(byte[] data) => Assert.IsType<ReadResult.Done>(Document.Read(data, new() { FileName = "a.csv" })).Document;
    private static Table Table(string data) => Assert.IsType<Table>(Assert.Single(Read(Encoding.UTF8.GetBytes(data)).Blocks));
    private static string Cells(Table table) => string.Join(' ', table.Cells.Select(c => $"{c.Row},{c.Column}={c.Text}"));

    [Theory]
    [InlineData("a;b\n1;2\n", "0,0=a 0,1=b 1,0=1 1,1=2")]
    [InlineData("a,b\r\n\"x, \"\"y\"\"\",2", "0,0=a 0,1=b 1,0=x, \"y\" 1,1=2")]
    [InlineData("a\tb\r1\t2", "0,0=a 0,1=b 1,0=1 1,1=2")]
    [InlineData("a|b\n1|2", "0,0=a 0,1=b 1,0=1 1,1=2")]
    [InlineData("sep=|\r\na,b|c", "0,0=a,b 0,1=c")]
    [InlineData("a;b\n\"two\nlines\";2", "0,0=a 0,1=b 1,0=two\nlines 1,1=2")]
    [InlineData("a;1,5\nb;2,5\n", "0,0=a 0,1=1,5 1,0=b 1,1=2,5")]
    [InlineData("a;;c;;\n\n;b\n", "0,0=a 0,2=c 1,1=b")]
    [InlineData("\"a\"b\";2\nc;3", "0,0=a\"b 0,1=2 1,0=c 1,1=3")]
    public void Separators_and_quotes(string data, string cells) => Assert.Equal(cells, Cells(Table(data)));

    [Fact]
    public void A_mark_never_closed_does_not_swallow_the_file()
    {
        var document = Read("a;b\n\"c;d\ne;f\n"u8.ToArray());
        Assert.Equal("0,0=a 0,1=b 1,0=\"c 1,1=d 2,0=e 2,1=f", Cells((Table)document.Blocks[0]));
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.Damaged);
    }

    [Theory]
    [InlineData("12", 12.0)]
    [InlineData("-3,25", -3.25)]
    [InlineData("1 234,50", 1234.5)]
    [InlineData("007", null)]
    [InlineData("0", 0.0)]
    [InlineData("600 123 456", null)]
    [InlineData("1.234,5", null)]
    [InlineData("12345678901234567", null)]
    [InlineData("2026-12-30", null)]
    [InlineData("+48", null)]
    [InlineData("1e5", null)]
    [InlineData("-", null)]
    public void Numbers_that_mean_one_thing(string text, double? number) => Assert.Equal(number, Table($"x;1,25\n{text};2,75\n").Cells.Single(c => c is { Row: 1, Column: 0 }).Number);

    [Fact]
    public void A_number_that_may_mean_two_things_stays_text() => Assert.Null(Table("a;1.234\nb;2.345").Cells[1].Number);

    [Theory]
    [InlineData("name;price\nx;1\ny;2", 1)]
    [InlineData("name;city\nx;Rome\ny;Oslo", 0)]
    [InlineData("x;1\ny;2", 0)]
    [InlineData("name;name\nx;1", 0)]
    public void Header_only_when_certain(string data, int rows) => Assert.Equal(rows, Table(data).HeaderRows);

    [Fact]
    public void Encodings()
    {
        Assert.Equal("0,0=ż 0,1=ó 1,0=1 1,1=2", Cells((Table)Read([0xBF, (byte)';', 0xF3, .. "\n1;2"u8]).Blocks[0]));
        Assert.Equal("0,0=ż 0,1=ó 1,0=1 1,1=2", Cells((Table)Read([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("ż;ó\n1;2")]).Blocks[0]));
    }

    [Theory]
    [InlineData(";")]
    [InlineData("\n")]
    [InlineData("\"")]
    [InlineData("\"\n")]
    [InlineData("\";\"")]
    [InlineData("\"a\"b")]
    [InlineData("a;1\n")]
    [InlineData(" ")]
    [InlineData("a")]
    public void A_million_of_anything_ends_quickly(string piece)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(piece, 1_000_000)));
        var clock = Stopwatch.StartNew();
        var result = Document.Read(bytes, new() { FileName = "a.csv" });
        TestContext.Current.SendDiagnosticMessage($"csv {piece.ReplaceLineEndings("^")}: {clock.ElapsedMilliseconds} ms, {result}");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{piece} took {clock.Elapsed}");
    }

    [Fact]
    public void Random_text_never_throws()
    {
        var random = new Random(3);
        const string letters = "a1;,\t|\"\"\n\r .-ż0";
        for (var i = 0; i < 50_000; i++) Document.Read(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, random.Next(1, 60)).Select(_ => letters[random.Next(letters.Length)]))), new() { FileName = "a.csv" });
    }

    [Fact]
    public void A_separator_that_is_not_named_is_looked_for()
    {
        Assert.Equal("0,0=sep= 1,0=1 1,1=2 2,0=3 2,1=4", Cells(Table("sep=\r\n1,2\r\n3,4\r\n")));
        Assert.Equal([1.25, 2.5], Table("Lp;Weight\n1.;1,25\n2.;2,5\n").Cells.Where(c => c.Column == 1 && c.Row > 0).Select(c => c.Number!.Value));
    }

    [Fact]
    public void Cells_of_one_letter_are_paid_for_as_memory() => Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(
        Document.Read(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("1,", 1_000_000))), new() { FileName = "a.csv" }, new() { MaxUnpackedBytes = 20_000_000 })).Reason);
}
