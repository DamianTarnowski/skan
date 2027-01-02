using System.Diagnostics;
using System.Text;
using static Skan.Tests.Office.OfficeFiles;
using static Skan.Tests.Office.XlsFile;

namespace Skan.Tests.Office;

public class XlsTests
{
    private static Table One(Document document) => Assert.IsType<Table>(Assert.Single(document.Blocks));

    private static byte[] Styles => [.. Font(), .. Font(weight: 700), .. Font(colour: 9), .. Format(170, "#,##0.00\\ \"zł\""), .. Format(171, ";;;"),
        .. Style(), .. Style(format: 14), .. Style(format: 170), .. Style(format: 9), .. Style(format: 171), .. Style(font: 2)];

    private static readonly byte[] Link =
    [
        .. U16(0), .. U16(0), .. U16(0), .. U16(0), .. new byte[16], .. U32(2), .. U32(3), 0xE0, 0xC9, 0xEA, 0x79, 0xF9, 0xBA, 0xCE, 0x11, 0x8C, 0x82, 0x00, 0xAA, 0x00, 0x4B, 0xA9, 0x0B,
        .. U32(42), .. Encoding.Unicode.GetBytes("https://example.com/\0"),
    ];

    [Fact]
    public void Cells_have_the_text_people_see_and_the_number_behind_it()
    {
        var document = Read(new XlsFile { Globals = [.. Styles, .. Texts("Price", "Łódź")] }.Sheet("Prices", Shared(1, 1, 0), Number(1, 2, 45417, 1), Number(1, 3, 1234.5, 2), Record(0x27E, Place(1, 4, 3), U32(50 << 2 | 3)), Record(0x205, Place(1, 5), [1, 0]),
            Record(0x205, Place(1, 6), [7, 1]), Record(0xBD, U16(1), U16(7), U16(0), U32(3 << 2 | 2), U16(0), U32(0x3FF80000), U16(8)), Shared(1, 9, 1), Label(1, 10, "old way")).Build());
        var table = One(document);
        Assert.Equal(["Price", "2024-05-05", "1,234.50 zł", "50%", "TRUE", "#DIV/0!", "3", "1.5", "Łódź", "old way"], table.Cells.Select(c => c.Text));
        Assert.Equal([null, 45417, 1234.5, 0.5, null, null, 3, 1.5, null, null], table.Cells.Select(c => c.Number));
        Assert.Equal(["B2", "C2", "D2", "E2", "F2", "G2", "H2", "I2", "J2", "K2"], table.Cells.Select(c => c.Address));
        Assert.Equal((DocumentFormat.Xls, "Prices", "Prices", 1), (document.Format, table.Name, document.Pages[0].Name, document.PageCount));
        Assert.Empty(document.Warnings);
    }

    [Fact]
    public void Days_are_counted_from_1904_when_the_file_says_so() =>
        Assert.Equal("2024-05-05", One(Read(new XlsFile { Globals = [.. Record(0x22, U16(1)), .. Styles] }.Sheet("s", Number(0, 0, 45417 - 1462, 1)).Build())).Cells[0].Text);

    [Fact]
    public void A_text_goes_on_in_the_next_record_with_letters_of_another_width()
    {
        // "abc" in one byte each, then "dżż" in two; the second text starts in the record after.
        byte[] cut = [.. Record(0xFC, U32(2), U32(2), U16(6), [0], "abc"u8.ToArray()), .. Record(0x3C, [1], Encoding.Unicode.GetBytes("dżż")), .. Record(0x3C, Text("next"))];
        var table = One(Read(new XlsFile { Globals = cut }.Sheet("s", Shared(0, 0, 0), Shared(0, 1, 1)).Build()));
        Assert.Equal(["abcdżż", "next"], table.Cells.Select(c => c.Text));
    }

    [Fact]
    public void Parts_of_a_text_keep_their_style()
    {
        byte[] rich = Record(0xFC, U32(1), U32(1), U16(5), [8], U16(1), "Price"u8.ToArray(), U16(3), U16(1));
        var cell = One(Read(new XlsFile { Globals = [.. Styles, .. rich] }.Sheet("s", Shared(0, 0, 0)).Build())).Cells[0];
        Assert.Equal(("Price", new TextSpan(3, 2, TextStyle.Bold)), (cell.Text, Assert.Single(cell.Spans)));
    }

    [Fact]
    public void Formulas_are_written_as_people_write_them()
    {
        byte[] a1 = [0x44, 0, 0, 0, 0xC0], b2 = [0x44, 1, 0, 1, 0], area = [0x25, 0, 0, 1, 0, 0, 0xC0, 1, 0xC0], one = [0x1E, 1, 0], two = [0x1E, 2, 0];
        byte[] names = [.. Record(0x1AE, U16(2), U16(0x401)), .. Record(0x17, U16(1), U16(0), U16(1), U16(1)), .. Record(0x18, U16(0), [0, 4], U16(0), U16(0), U16(0), new byte[4], [0], "Rate"u8.ToArray())];
        (byte[] Steps, string? Text)[] expected =
        [
            ([.. a1, .. b2, 3, .. two, 5], "=A1+$B$2*2"),
            ([.. a1, .. b2, 3, 0x15, .. two, 5], "=(A1+$B$2)*2"),
            ([.. area, 0x19, 0x10, 0, 0], "=SUM(A1:B2)"),
            ([.. a1, .. one, 0x0D, 0x17, 2, 0, (byte)'"', (byte)'x', 0x16, 0x22, 3, 1, 0], "=IF(A1>1,\"\"\"x\",)"),
            ([0x1F, .. F64(0.25), 0x14, 0x13], "=-0.25%"),
            ([0x3A, 0, 0, 0, 0, 0, 0xC0], "='My data'!A1"),
            ([0x23, 1, 0, 0, 0], "=Rate"),
            ([0x1C, 0x1D], "=#NAME?"),
            ([0x23, 1, 0, 0, 0, .. one, .. two, 0x22, 3, 255, 0], "=Rate(1,2)"),
            ([0x42, 0, 19, 0], "=PI()"),
            ([.. a1, 0x7F], null), // a step nobody knows
            ([3], null), // a plus of nothing
        ];
        var document = Read(new XlsFile { Globals = names }.Sheet("s", [.. expected.Select((e, i) => Formula(i, 0, i, e.Steps))]).Sheet("My data").Build());
        Assert.Equal(expected.Select(e => e.Text), One(document).Cells.Select(c => c.Formula));
        Assert.Equal(expected.Select((_, i) => (double?)i), One(document).Cells.Select(c => c.Number));
    }

    [Fact]
    public void Formulas_with_a_text_a_truth_or_steps_they_share()
    {
        // The shared steps are A(row above) & "!", told from the cell they stand in.
        byte[] shared = [0x4C, 0xFF, 0xFF, 0xFF, 0xC0, 0x17, 1, 0, (byte)'!', 8];
        var table = One(Read(new XlsFile().Sheet("s", Formula(1, 1, 0, 0, [1, 1, 0, 1, 0]), Record(0x4BC, U16(1), U16(2), [1, 1, 0, 2], U16(shared.Length), shared), Record(0x207, Text("héllo")),
            Formula(2, 1, 0, 0, [1, 1, 0, 1, 0]), Record(0x207, Text("ż")), Formula(3, 1, 1, 1, [0x1D, 1]), Formula(4, 1, 2, 42, [0x1C, 42])).Build()));
        Assert.Equal([("héllo", "=A1&\"!\""), ("ż", "=A2&\"!\""), ("TRUE", "=TRUE"), ("#N/A", "=#N/A")], table.Cells.Select(c => (c.Text, c.Formula)));
    }

    [Fact]
    public void Merged_cells_links_and_rows_that_stay_in_view()
    {
        var table = One(Read(new XlsFile().Sheet("s", Label(0, 0, "wide"), Label(0, 2, "z"), Number(1, 0, 1), Number(1, 1, 2), Number(1, 2, 3), Merged((0, 0, 0, 1)), Record(0x1B8, Link),
            Record(0x23E, U16(0x08 | 0x6B6), new byte[16]), Record(0x41, U16(0), U16(1), U16(1), U16(0), [2, 0])).Build()));
        Assert.Equal((1, 2, 1, 2), (table.HeaderRows, table.Cells[0].ColumnSpan, table.Cells[0].RowSpan, table.Cells[1].Column));
        Assert.Equal("https://example.com/", Assert.Single(table.Cells[0].Spans).Link);
    }

    [Fact]
    public void Hidden_cells_and_sheets_are_set_apart()
    {
        var file = new XlsFile { Globals = Styles }.Sheet("s", Record(0x7D, U16(2), U16(2), U16(100), U16(0), U16(1), U16(0)), Record(0x208, U16(1), U16(0), U16(1), U16(300), U16(0), U16(0), U32(0x20)),
            Number(0, 0, 1), Number(0, 2, 7), Label(0, 3, "white", 5), Number(0, 4, 13, 4), Number(1, 0, 8)).Sheet("Sheet2", 1, 0, Label(0, 0, "secret")).Build();
        var document = Read(file);
        Assert.Equal(["1"], One(document).Cells.Select(c => c.Text));
        Assert.Equal([(HiddenReason.Invisible, "13"), (HiddenReason.Marked, "7"), (HiddenReason.SameColour, "white"), (HiddenReason.Marked, "8"), (HiddenReason.Marked, "Sheet2\nsecret")], document.Hidden.Select(h => (h.Reason, h.Text.Replace("\r", ""))));
        Assert.Equal(5, ((Table)Read(file, new() { HiddenText = HiddenTextMode.Keep }).Blocks[0]).Cells.Count);
    }

    [Fact]
    public void Comments_boxes_and_charts()
    {
        byte[] Box(int kind, int id, string text) => [.. Record(0x5D, U16(0x15), U16(18), U16(kind), U16(id), new byte[14], U32(0)), .. Record(0x1B6, new byte[10], U16(text.Length), U16(16), U32(0)), .. Record(0x3C, [0], Encoding.Latin1.GetBytes(text)), .. Record(0x3C, new byte[16])];
        var document = Read(new XlsFile().Sheet("s", Label(0, 0, "x"), Box(0x19, 7, "look here"), Box(6, 8, "in a box"), Record(0x1C, U16(4), U16(1), U16(0), U16(7), [1, 0, 0, (byte)'A', 0]),
            Record(0x809, U16(0x600), U16(0x20), new byte[12]), Number(9, 9, 9), Record(0x0A), Record(0x14, Text("&CPage &P of &N"))).Sheet("c", 0, 2).Build());
        Assert.Equal([BlockRole.Body, BlockRole.Body, BlockRole.Comment], document.Blocks.Where(b => b.Role != BlockRole.PageHeader).Select(b => b.Role));
        Assert.Equal(["in a box", "B5: look here"], document.Blocks.OfType<Paragraph>().Where(b => b.Role != BlockRole.PageHeader).Select(p => p.Text));
        Assert.Single(((Table)document.Blocks.First(b => b is Table)).Cells); // the 9 is a number of the chart
        Assert.Equal([1, 2], document.Warnings.Where(w => w.Kind == WarningKind.LeftOut).Select(w => w.Page ?? 0));
    }

    [Fact]
    public void A_graph_that_says_it_is_a_sheet_is_named_as_left_out()
    {
        var stream = new XlsFile().Sheet("s", Number(0, 0, 1)).Stream();
        var begin = stream.AsSpan().LastIndexOf([.. U16(0x809), .. U16(16)]);
        U16(0x8000).CopyTo(stream, begin + 6);
        var document = Read(Wrap(stream));
        Assert.Equal((0, WarningKind.LeftOut), (document.Blocks.Count, Assert.Single(document.Warnings).Kind));
    }

    [Fact]
    public void Excel_95_and_files_without_a_container()
    {
        byte[] Old(int row, int column, byte[] text) => Record(0x204, Place(row, column), U16(text.Length), text);
        // Without a code page the letters must not be those of the computer the file is read on.
        Assert.Equal("a\u00B9", Read(new XlsFile { Version = 0x500, Globals = Record(0x42, U16(0)) }.Sheet("s", Old(0, 0, [0x61, 0xB9])).Build()).Blocks.OfType<Table>().Single().Cells[0].Text);
        var old = new XlsFile { Version = 0x500, Globals = Record(0x42, U16(1250)) }.Sheet("Dane", Old(0, 0, [0xA3, 0xF3, 0x64, 0x9F]), Number(0, 1, 2.5));
        foreach (var file in (byte[][])[old.Build(), old.Stream()])
        {
            var document = Read(file);
            Assert.Equal((DocumentFormat.Xls, "Łódź", "2.5"), (document.Format, One(document).Cells[0].Text, One(document).Cells[1].Text));
        }
        // A long comment is cut into records, and only the first says which cell it belongs to.
        var pieces = Read(new XlsFile { Version = 0x500 }.Sheet("s", Record(0x1C, U16(4), U16(1), U16(6), "look "u8.ToArray()), Record(0x1C, U16(0xFFFF), U16(0), U16(4), "here"u8.ToArray())).Build());
        Assert.Equal("B5: look here", Assert.IsType<Paragraph>(Assert.Single(pieces.Blocks)).Text);
        Assert.Equal("x", One(Read(Wrap(new XlsFile().Sheet("s", Label(0, 0, "x")).Stream(), "WORKBOOK"))).Cells[0].Text);
    }

    [Fact]
    public void Files_that_cannot_be_read_say_why()
    {
        Assert.Equal(ReadRejection.Password, Refused(new XlsFile { Globals = Record(0x2F, U16(1), U16(1), U16(1), new byte[48]) }.Sheet("s").Build()).Reason);
        Assert.Equal(ReadRejection.Unsupported, Refused([.. Record(0x409, U16(0x400), U16(0x10), U16(0)), .. Record(0x0A)]).Reason);
        Assert.Equal(ReadRejection.Damaged, Refused(Wrap([.. Record(0x809, U16(0x600), U16(5), new byte[12]), .. Record(0x0A)])).Reason);
        Assert.Equal(ReadRejection.Damaged, Refused(Wrap(new byte[600])).Reason);
    }

    [Fact]
    public void Only_the_sheets_asked_for_are_read()
    {
        var document = Read(new XlsFile().Sheet("a", Label(0, 0, "one")).Sheet("b", Label(0, 0, "two")).Sheet("c", Label(0, 0, "three")).Build(), new() { FirstPage = 2, LastPage = 2 });
        Assert.Equal(("two", 3, 2), (One(document).Cells[0].Text, document.PageCount, Assert.Single(document.Pages).Number));
    }

    [Fact]
    public void White_words_inside_a_cell_are_set_apart()
    {
        // The fonts: 0 as usual, 1 bold, 2 white.
        byte[] Mixed(int row, params (int Place, int Font)[] runs) => Record(0xD6, Place(row, 0), Text("Pay 100 or 900 now"), U16(runs.Length), [.. runs.SelectMany(r => (byte[])[.. U16(r.Place), .. U16(r.Font)])]);
        var document = Strict.Read(new XlsFile { Globals = Styles }.Sheet("A", Mixed(0, (4, 1), (8, 2), (15, 0)), Mixed(1, (4, 1), (7, 0)), Mixed(2, (0, 2))).Build());
        var texts = document.Blocks.SelectMany(b => b is Table t ? t.Cells.Select(c => c.Text) : [((Paragraph)b).Text]).ToList();
        Assert.Contains(texts, t => t.Contains("Pay 100", StringComparison.Ordinal) && !t.Contains("900", StringComparison.Ordinal));
        Assert.Contains(texts, t => t.Contains("Pay 100 or 900 now", StringComparison.Ordinal));
        Assert.Equal(["or 900", "Pay 100 or 900 now"], document.Hidden.Select(h => h.Text));
        Assert.All(document.Hidden, h => Assert.Equal(HiddenReason.SameColour, h.Reason));
    }

    /// <summary>One file for each loop whose length the file decides, made to run as long as it can.</summary>
    public static TheoryData<string> Traps => ["record past the end", "texts by the billion", "text without letters", "reading by the billion", "empty continuations", "fonts of one text", "one text a million times", "merged by the million", "merged whole sheets",
        "sheets in one place", "sheets by the thousand", "a sheet that starts itself", "deep formula", "swelling formula", "shared formula of many", "arguments of nothing", "hidden rows and columns", "link of four billion", "drawing in itself", "charts without end",
        "comments of one text", "comment in pieces", "headers of every table", "links of whole columns", "merged beside the cells", "long format of every style", "long format of every cell", "text in many colours"];

    [Theory, MemberData(nameof(Traps))]
    public void A_file_made_to_hurt_ends_soon(string trap)
    {
        byte[] Many(int count, Func<int, byte[]> make) => [.. Enumerable.Range(0, count).SelectMany(make)];
        byte[] a1 = [0x44, 0, 0, 0, 0xC0];
        byte[] body = Label(0, 0, "x");
        var file = trap switch
        {
            "record past the end" => new XlsFile().Sheet("s", body, [.. U16(0x204), .. U16(0xFFFF), 0, 0]),
            "texts by the billion" => new XlsFile { Globals = Record(0xFC, U32(uint.MaxValue), U32(uint.MaxValue), Text("a")) }.Sheet("s", body),
            "text without letters" => new XlsFile { Globals = [.. Record(0xFC, U32(1), U32(1), U16(0xFFFF), [1]), .. Many(50_000, _ => Record(0x3C, [1]))] }.Sheet("s", body, Shared(1, 0, 0)),
            "reading by the billion" => new XlsFile { Globals = Record(0xFC, U32(2), U32(2), U16(1), [12], U16(0xFFFF), U32(uint.MaxValue), [65]) }.Sheet("s", body),
            "empty continuations" => new XlsFile { Globals = [.. Texts("a"), .. Many(300_000, _ => Record(0x3C))] }.Sheet("s", body),
            "fonts of one text" => new XlsFile { Globals = Many(200, _ => Record(0xFC, U32(1), U32(1), U16(1), [8], U16(0xFFFF), [65], new byte[8_000])) }.Sheet("s", body),
            "one text a million times" => new XlsFile { Globals = Texts(new string('w', 8_000)) }.Sheet("s", Many(60_000, i => Shared(i, 0, 0))),
            "merged by the million" => new XlsFile().Sheet("s", body, Many(400, i => Merged([.. Enumerable.Range(0, 1_000).Select(j => (i * 100, i * 100 + 99, j % 256, j % 256))]))),
            "merged whole sheets" => new XlsFile().Sheet("s", Many(5_000, i => Number(i, i % 200, i)), Many(100, _ => Merged([.. Enumerable.Repeat((0, 0xFFFF, 0, 0xFF), 1_000)]))),
            "sheets in one place" => Aliased(4_900, Many(20_000, i => Number(i, 0, i))),
            "sheets by the thousand" => Aliased(60_000, body),
            "a sheet that starts itself" => new XlsFile().Sheet("s", body, Many(100_000, _ => Record(0x809, U16(0x600), U16(0x10), new byte[12]))),
            "deep formula" => new XlsFile().Sheet("s", Many(200, r => Formula(r, 0, 1, [.. a1, .. Enumerable.Repeat((byte)0x15, 8_000)]))),
            "swelling formula" => new XlsFile { Globals = Record(0x18, U16(0), [0, 255], U16(0), U16(0), U16(0), new byte[4], [0], [.. Enumerable.Repeat((byte)'n', 255)]) }
                .Sheet("s", Many(5_000, r => Formula(r, 0, 1, [.. Many(1_500, _ => [0x23, 1, 0, 0, 0])]))),
            "shared formula of many" => new XlsFile().Sheet("s", Formula(0, 0, 1, [1, 0, 0, 0, 0]), Record(0x4BC, U16(0), U16(60_000), [0, 0, 0, 1], U16(8_000), Many(1_600, _ => a1)), Many(60_000, r => Formula(r + 1, 0, 1, [1, 0, 0, 0, 0]))),
            "arguments of nothing" => new XlsFile().Sheet("s", Many(20_000, r => Formula(r, 0, 1, [0x22, 0x7F, 4, 0, 0x22, 0x7F, 4, 0]))),
            "hidden rows and columns" => new XlsFile().Sheet("s", body, Many(60_000, r => Record(0x208, U16(r), new byte[10], U32(0x20))), Many(60_000, _ => Record(0x7D, U16(0), U16(0xFFFF), U16(1), U16(0), U16(1), U16(0)))),
            "link of four billion" => new XlsFile().Sheet("s", body, Many(20_000, _ => Record(0x1B8, U16(0), U16(0xFFFF), U16(0), U16(0xFF), new byte[20], U32(0x91), U32(uint.MaxValue), U32(uint.MaxValue)))),
            "drawing in itself" => new XlsFile().Sheet("s", body, Many(1_000, _ => Record(0xEC, Many(1_000, _ => [0x0F, 0, 0x04, 0xF0, 0xFF, 0xFF, 0xFF, 0xFF])))),
            "comments of one text" => new XlsFile().Sheet("s", Record(0x5D, U16(0x15), U16(18), U16(0x19), U16(1)), Record(0x1B6, new byte[10], U16(60_000), new byte[6]), Many(8, _ => Record(0x3C, [0], [.. Enumerable.Repeat((byte)'n', 7_500)])),
                Many(100_000, i => Record(0x1C, U16(i % 4_096), U16(0), U16(0), U16(1)))),
            "comment in pieces" => new XlsFile { Version = 0x500 }.Sheet("s", Record(0x1C, U16(0), U16(0), U16(1), [65]), Many(200_000, _ => Record(0x1C, U16(0xFFFF), U16(0), U16(1), [65]))),
            "headers of every table" => Aliased(20, [.. Many(20_000, _ => Record(0x872, new byte[12], U16(5), new byte[5], U16(1), new byte[6], U16(65_000), U16(65_000), U16(0), U16(1), new byte[8], U32(1))), .. Many(21_000, i => Number(i * 3, 0, 1))]),
            "links of whole columns" => new XlsFile().Sheet("s", Many(60_000, i => Number(i, 0, 1)), Many(5_000, _ => Record(0x1B8, U16(0), U16(0xFFFF), U16(0), U16(5), Link[8..]))),
            "merged beside the cells" => new XlsFile().Sheet("s", Many(60_000, i => Number(i, 0, 1)), Many(100, _ => Merged([.. Enumerable.Repeat((0, 0xFFFF, 1, 5), 900)]))),
            "long format of every style" => new XlsFile { Globals = [.. Record(0x41E, U16(200), U16(65_000), [0], new byte[8_000]), .. Many(8, _ => Record(0x3C, [0], new byte[7_200])), .. Font(), .. Many(60_000, _ => Style(0, 200))] }.Sheet("s", Many(60_000, i => Number(i, 0, 1, i))),
            "long format of every cell" => Aliased(100, Many(60_000, i => Number(i, 0, 1)), [.. Format(200, "yy" + new string('@', 1_000)), .. Font(), .. Style(0, 200)]),
            "text in many colours" => new XlsFile
            {
                Globals = [.. Many(5, _ => Font(colour: 9)), .. Font(colour: 8), .. Style(), .. Record(0xFC, U32(1), U32(1), U16(64_000), [8], U16(60_000)), .. Many(8, _ => Record(0x3C, [0], [.. Enumerable.Repeat((byte)'a', 8_000)])),
                    .. Many(30, part => Record(0x3C, Many(2_000, i => [.. U16(part * 2_000 + i), .. U16(i % 2 == 0 ? 1 : 6)])))],
            }.Sheet("s", Many(5_000, i => Shared(i, 0, 0))),
            _ => new XlsFile().Sheet("s", body, Many(300_000, i => Record(i % 2 == 0 ? 0x809 : 0x0A, U16(0x600), U16(0x20)))),
        };
        var bytes = file.Build();
        var watch = Stopwatch.StartNew();
        var before = GC.GetAllocatedBytesForCurrentThread();
        if (Document.Read(bytes) is ReadResult.Done { Document: var document }) Assert.Equal(DocumentFormat.Xls, document.Format);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, Patience.Seconds(20));
        Assert.InRange((GC.GetAllocatedBytesForCurrentThread() - before) >> 20, 0, 3_000);
    }

    /// <summary>A list of many sheets that are all the same one.</summary>
    private static XlsFile Aliased(int count, byte[] records, byte[]? styles = null)
    {
        // The first place in the list is right for a list of its own length, so it is found by building the file twice.
        byte[] List(uint place) => [.. styles ?? [], .. Enumerable.Range(0, count).SelectMany(_ => Record(0x85, U32(place), [0, 0, 1, 0, 65]))];
        var length = new XlsFile { Globals = List(0) }.Sheet("s").Stream().Length - 20 - 4;
        return new XlsFile { Globals = List((uint)length) }.Sheet("s", records);
    }

    [Fact]
    public void Changed_bytes_end_in_an_answer()
    {
        byte[] a1 = [0x44, 0, 0, 0, 0xC0];
        byte[] rich = Record(0xFC, U32(2), U32(2), U16(5), [12], U16(1), U32(4), "Price"u8.ToArray(), U16(3), U16(1), [1, 2, 3, 4], Text("Łódź"));
        var stream = new XlsFile { Globals = [.. Styles, .. rich, .. Record(0x1AE, U16(2), U16(0x401)), .. Record(0x17, U16(1), U16(0), U16(1), U16(1)), .. Record(0x18, U16(0), [0, 4], U16(0), U16(0), U16(0), new byte[4], [0], "Rate"u8.ToArray())] }
            .Sheet("s", Shared(0, 0, 0), Number(0, 1, 45417.5, 1), Record(0xBD, U16(1), U16(0), U16(0), U32(3 << 2 | 2), U16(0), U32(0x3FF80000), U16(1)), Formula(2, 0, 1, [.. a1, 0x23, 1, 0, 0, 0, 3, 0x3A, 0, 0, 0, 0, 0, 0xC0, 0x22, 2, 4, 0]),
                Formula(3, 0, 0, 0, [1, 3, 0, 0, 0]), Record(0x4BC, U16(3), U16(4), [0, 0, 0, 2], U16(6), [0x4C, 0xFF, 0xFF, 0, 0xC0, 0x14]), Record(0x207, Text("text")), Merged((0, 0, 2, 3)), Record(0x1B8, Link),
                Record(0x5D, U16(0x15), U16(18), U16(0x19), U16(7), new byte[14], U32(0)), Record(0x1B6, new byte[10], U16(4), U16(16), U32(0)), Record(0x3C, [0], "note"u8.ToArray()), Record(0x1C, U16(4), U16(1), U16(0), U16(7), [1, 0, 0, 65, 0]))
            .Sheet("hidden", 1, 0, Label(0, 0, "secret")).Stream();
        var whole = Wrap(stream);
        Assert.NotEmpty(Read(whole).Blocks);
        var random = new Random(7);
        for (var i = 0; i < 20_000; i++)
        {
            // Half of the time the container stays whole, so that the damage reaches the records.
            var broken = (byte[])(i % 2 == 0 ? stream : whole).Clone();
            for (var j = 0; j <= i % 6; j++) broken[random.Next(broken.Length)] = random.Next(3) switch { 0 => 0xFF, 1 => 0, _ => (byte)random.Next(256) };
            if (Document.Read(i % 2 == 0 ? Wrap(broken) : broken) is ReadResult.Done { Document: var document }) _ = document.ToMarkdown();
            if (i % 4 == 0) _ = Document.Read(Wrap(stream[..random.Next(stream.Length)]));
        }
    }
}
