using System.Diagnostics;
using System.Text;
using Skan.Tests.Mail;
using static Skan.Tests.Office.Deck;

namespace Skan.Tests.Office;

/// <summary>Old presentations. The reader was held against 109 files that PowerPoint saved both ways; these are made by hand, so that each thing is seen by itself.</summary>
public class PptTests
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 7, 0, 0, 0, 5, 8, 2, 0, 0, 0];

    private static byte[] BodyLevels => Levels(1, true, null, false);

    private static byte[] Printed(int instance, int flags, string? date = null, string? header = null, string? footer = null) =>
        Group(0x0FD9, instance, Record(0x0FDA, 0, U16(0), U16(flags)), date is null ? [] : String(date), header is null ? [] : String(header, 1), footer is null ? [] : String(footer, 2));

    [Fact]
    public void A_slide_gives_its_title_first_and_then_its_list()
    {
        var body = Text("Łódź\rdeeper still\rno bullet\rtwo\vlines", 1, Styles([Paragraph(5), Paragraph(13, 1), Paragraph(10, 2), Paragraph(10)], Run(5, 1), Run(7), Run(6, 2), Run(20, raised: 30)));
        var document = Strict.Read(new Deck { Master = BodyLevels }.Slide([.. Shape(body, 14, top: 150, bottom: 400), .. Shape(Text("Plan for\v2026", 0), 13)]).Build());
        Assert.Equal(["Heading Plan for 2026", "ListItem Łódź", "ListItem deeper still", "Paragraph no bullet", "ListItem two\nlines"], document.Blocks.Select(b => $"{b.GetType().Name} {((TextBlock)b).Text}"));
        Assert.Equal([0, 1, 0], document.Blocks.OfType<ListItem>().Select(i => i.Level));
        Assert.Equal([new(0, 4, TextStyle.Bold)], ((TextBlock)document.Blocks[1]).Spans);
        Assert.Equal([new(7, 5, TextStyle.Italic)], ((TextBlock)document.Blocks[2]).Spans);
        Assert.Equal([new(0, 9, TextStyle.Superscript)], ((TextBlock)document.Blocks[4]).Spans);
        Assert.Equal((DocumentFormat.Ppt, 1, "Plan for 2026", 720d, 540d), (document.Format, document.PageCount, document.Pages[0].Name, document.Pages[0].Width, document.Pages[0].Height));
        Assert.Equal(new Bounds(50, 150, 300, 400), document.Blocks[1].Bounds);
        Assert.All(document.Blocks, b => Assert.Equal(1, b.Page));
        Assert.Empty(document.Warnings);
        Assert.Equal(document.ToJson(), Document.FromJson(document.ToJson()).ToJson());
    }

    [Fact]
    public void Text_may_stand_in_the_list_of_slides_and_its_numbers_somewhere_else()
    {
        var texts = Text("one\rtwo\rother\rthree", 1, Styles([Paragraph(20, bullet: true)], Run(4, 0, more: 1), Run(4, 0, more: 1), Run(6, 0, 18), Run(6, 0, more: 1)));
        // The group of the letters says which entry is theirs: the second, then the third is for those of group 2 and is passed over.
        var numbers = Tag("9", Group(0x0FAE, 0, Record(0x0FAF, 0, U32(256), U32(1)), Record(0x0FAC, 0, [.. Numbered(null), .. Numbered(7, 4)])));
        var document = Strict.Read(new Deck { Document = Group(0x07D0, 0, numbers) }.Slide(Shape(Record(0x0F9E, 0, U32(0)), 14), texts: texts).Build());
        Assert.Equal(["IV. one", "V. two", " other", " three"], document.Blocks.Cast<ListItem>().Select(i => $"{i.Marker} {i.Text}"));
    }

    [Fact]
    public void Links_signs_footers_notes_and_comments_come_through()
    {
        var links = Group(0x0409, 0, Group(0x0FD7, 0, Record(0x0FD3, 0, U32(5)), String("x"), String("https://example.com/a", 1), String("part", 3)), Group(0x0FD7, 0, Record(0x0FD3, 0, U32(6)), String("javascript:alert(1)", 1)));
        byte[] Link(uint id, int from, int to) => [.. Group(0x0FF2, 0, Record(0x0FF3, 0, U32(0), U32(id), [4, 0, 0, 0, 8, 0, 0, 0])), .. Record(0x0FDF, 0, U32((uint)from), U32((uint)to))];
        var comment = Tag("10", Group(0x2EE0, 0, String("Ann"), String("Check this", 1), String("A", 2), Record(0x2EE1, 0, U32(1), U16(2026), U16(3), U16(1), U16(9), U16(14), U16(5), U16(0), U16(0), U32(0), U32(0))));
        var places = (byte[])[.. Shape(Text("*"), 7), .. Shape(Text("*"), 8), .. Shape(Text("*"), 9)];
        var deck = new Deck { Document = [.. links, .. Printed(3, 1 | 4 | 8 | 32, "May 2026", footer: "Printed below"), .. Printed(4, 16, header: "DRAFT")], MasterShapes = places }
            .Slide(Shape(Text("See here and there, slide *", 4, null, Link(5, 4, 8), Link(6, 13, 18), Record(0x0FD8, 0, U32(26)))), comment, notes: Shape(Text("Say this slowly", 2), 12));
        var document = Strict.Read(deck.Build());
        Assert.Equal(["Body See here and there, slide 1", "PageFooter May 2026", "PageFooter Printed below", "PageFooter 1", "Comment Check this", "SpeakerNotes Say this slowly", "PageHeader DRAFT"],
            document.Blocks.Select(b => $"{b.Role} {((TextBlock)b).Text}"));
        Assert.Equal([new(4, 4, TextStyle.None) { Link = "https://example.com/a#part" }], ((TextBlock)document.Blocks[0]).Spans);
        var said = Assert.Single(document.Comments);
        Assert.Equal(("Ann", new DateTimeOffset(2026, 3, 9, 14, 5, 0, TimeSpan.Zero)), (said.Author, said.Date));
    }

    [Fact]
    public void What_people_do_not_see_is_told_apart()
    {
        byte[] White(string text) => Text(text, 4, Styles([Paragraph(text.Length + 1)], Run(text.Length + 1, colour: 0xFFFFFF)));
        byte[] shapes = [.. Shape(Text("seen")), .. Shape(White("white on white"), top: 110, bottom: 150), .. Shape(White("white on blue"), top: 160, bottom: 200, set: Set((0x0181, 0xFF0000), (0x01BF, 0x100010))),
            .. Shape(Text("off the slide"), left: 800, right: 900), .. Shape(Text("tiny", 4, Styles([Paragraph(5)], Run(5, size: 1)))), .. Shape(Text("switched off"), set: Set((0x01BF, 0x100000), (0x03BF, 0x20002)))];
        var file = new Deck().Slide(shapes).Slide(Shape(Text("not shown")), Record(0x03F9, 0, new byte[10], U16(4), new byte[4])).Build();
        var document = Strict.Read(file);
        Assert.Equal(["seen", "white on blue"], document.Blocks.Select(b => ((TextBlock)b).Text));
        Assert.Equal([("white on white", HiddenReason.SameColour), ("off the slide", HiddenReason.OutsidePage), ("tiny", HiddenReason.TooSmall), ("switched off", HiddenReason.Marked), ("not shown", HiddenReason.Marked)],
            document.Hidden.Select(h => (h.Text, h.Reason)));
        Assert.Equal(7, Strict.Read(file, new() { HiddenText = HiddenTextMode.Keep }).Blocks.Count);
    }

    [Fact]
    public void A_group_of_cells_is_a_table()
    {
        byte[] Cell(string text, int left, int top, int right, int bottom) => Shape(Text(text), 0, left, top, right, bottom, isChild: true);
        var table = Group(0xF003, 0, Group(0xF004, 0, Record(0xF009, 1, U32(0), U32(0), U32(3200), U32(800)), Record(0xF00A, 2, U32(3), U32(0x201)), Record(0xF122, 1 << 4 | 3, U16(0x039F), U32(1)), Record(0xF010, 0, U16(800), U16(400), U16(3600), U16(1600))),
            Cell("both", 0, 0, 200, 30), Cell("right", 200, 0, 400, 30), Cell("a", 0, 30, 100, 100), Cell("b", 100, 30, 200, 100), Cell("c\rd", 200, 30, 400, 100), Cell("on top", 0, 0, 200, 30), Shape(kind: 20, left: 0, top: 30, right: 400, bottom: 30, isChild: true));
        var document = Strict.Read(new Deck().Slide(table).Build());
        var made = Assert.IsType<Table>(Assert.Single(document.Blocks));
        Assert.Equal([(0, 0, 2, "both\non top"), (0, 2, 1, "right"), (1, 0, 1, "a"), (1, 1, 1, "b"), (1, 2, 1, "c\nd")], made.Cells.Select(c => (c.Row, c.Column, c.ColumnSpan, c.Text)));
        Assert.Equal(new Bounds(50, 100, 450, 200), made.Bounds);
    }

    [Fact]
    public void Cells_that_lie_on_others_are_not_lost()
    {
        byte[] Cell(string text, int left, int top, int right, int bottom) => Shape(Text(text), 0, left, top, right, bottom, isChild: true);
        var table = Group(0xF003, 0, Group(0xF004, 0, Record(0xF009, 1, U32(0), U32(0), U32(3200), U32(800)), Record(0xF00A, 2, U32(3), U32(0x201)), Record(0xF122, 1 << 4 | 3, U16(0x039F), U32(1)), Record(0xF010, 0, U16(800), U16(400), U16(3600), U16(1600))),
            Cell("big", 0, 0, 200, 100), Cell("inside of it", 100, 50, 200, 100), Cell("beside", 200, 0, 400, 50));
        Assert.Contains("inside of it", Strict.Read(new Deck().Slide(table).Build()).ToMarkdown());
    }

    [Fact]
    public void Pictures_have_their_description_and_their_bytes_when_asked_for()
    {
        byte[] picture = Record(0xF01E, 0x6E0 << 4, new byte[17], Png);
        var store = Group(0x040B, 0, Group(0xF000, 0, Group(0xF001, 2, Record(0xF007, 2, new byte[36]), Record(0xF007, 6 << 4 | 2, new byte[20], U32((uint)picture.Length), U32(1), U32(0), U32(0)))));
        var set = Record(0xF00B, 2 << 4 | 3, U16(0x4104), U32(2), U16(0x8381), U32(12), Encoding.Unicode.GetBytes("A logo"));
        var file = new Deck { Document = store, Pictures = picture }.Slide(Shape(kind: 75, set: set)).Build();
        var plain = Assert.IsType<Picture>(Assert.Single(Strict.Read(file).Blocks));
        Assert.Equal(("A logo", null), (plain.Description, plain.ContentType));
        var full = Assert.IsType<Picture>(Assert.Single(Strict.Read(file, new() { PictureData = true }).Blocks));
        Assert.Equal(("image/png", 7, 5, Png.Length), (full.ContentType, full.PixelWidth, full.PixelHeight, full.Data.Length));
    }

    [Fact]
    public void A_shape_that_is_only_a_picture_here_is_read_as_newer_versions_keep_it()
    {
        const string names = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";
        var title = OfficeFiles.Zip(("drs/shapexml.xml", $"<p:sp {names}><p:nvSpPr><p:cNvPr id=\"2\" name=\"T\"/><p:cNvSpPr/><p:nvPr><p:ph type=\"title\"/></p:nvPr></p:nvSpPr><p:txBody><a:p><a:r><a:t>Glowing title</a:t></a:r></a:p></p:txBody></p:sp>"));
        var table = OfficeFiles.Zip(("drs/e2oDoc.xml", $"<p:E2oFrame {names}><p:nvGraphicFramePr><p:cNvPr id=\"2\" name=\"T\"/></p:nvGraphicFramePr><a:graphic><a:graphicData><a:tbl><a:tr><a:tc><a:txBody><a:p><a:r><a:t>x</a:t></a:r></a:p></a:txBody></a:tc><a:tc><a:txBody><a:p><a:r><a:t>y</a:t></a:r></a:p></a:txBody></a:tc></a:tr></a:tbl></a:graphicData></a:graphic></p:E2oFrame>"));
        var document = Strict.Read(new Deck().Slide([.. Shape(kind: 75, set: Set(0x03A9, table)), .. Shape(kind: 75, set: Set(0x03A9, title)), .. Shape(kind: 75, set: Set(0x03A9, [1, 2, 3]))]).Build());
        Assert.Equal("Glowing title", Assert.IsType<Heading>(document.Blocks[0]).Text);
        Assert.Equal(["x", "y"], Assert.IsType<Table>(document.Blocks[1]).Cells.Select(c => c.Text));
        Assert.Equal(WarningKind.Damaged, Assert.Single(document.Warnings).Kind);
    }

    [Fact]
    public void The_newest_version_of_a_slide_counts()
    {
        var (old, first) = new Deck().Slide(Shape(Text("before"))).Stream();
        var (stream, second) = new Deck().Slide(Shape(Text("after"))).Stream(old, (uint)first);
        Assert.Equal("after", ((TextBlock)Assert.Single(Strict.Read(Wrap(stream, second)).Blocks)).Text);
        Assert.Equal("before", ((TextBlock)Assert.Single(Strict.Read(Wrap(stream, first)).Blocks)).Text);
        Assert.Equal("after", ((TextBlock)Assert.Single(Strict.Read(Wrap(stream, 7)).Blocks)).Text); // it does not say where; the last one is looked for
    }

    [Fact]
    public void A_locked_file_opens_with_its_password()
    {
        var file = new Deck { Password = "kot" }.Slide(Shape(Text("secret"))).Slide(Shape(Text("more"))).Build();
        Assert.Equal(ReadRejection.Password, Strict.Refusal(file));
        Assert.Equal(ReadRejection.Password, Strict.Refusal(file, new() { Password = "pies" }));
        var document = Strict.Read(file, new() { Password = "kot" });
        Assert.Equal(["secret", "more"], document.Blocks.Select(b => ((TextBlock)b).Text));
    }

    [Fact]
    public void PowerPoint_95_is_refused_with_a_reason()
    {
        var root = new MsgFile.Folder();
        root.Items["Current User"] = (byte[])[11, 0, 0, 0, .. "A User"u8];
        root.Items["PowerPoint Document"] = new byte[200];
        Assert.Equal(ReadRejection.Unsupported, Strict.Refusal(MsgFile.Build(root)));
    }

    [Fact]
    public void Hostile_files_end_soon()
    {
        var watch = Stopwatch.StartNew();
        // Groups in groups.
        var deep = Shape(Text("inside"));
        for (var i = 0; i < 5_000; i++) deep = Group(0xF003, 0, deep);
        Assert.Contains(Strict.Read(new Deck().Slide(deep).Build()).Warnings, w => w.Kind == WarningKind.LeftOut);

        // A long text that many shapes point to.
        var many = Shape(Record(0x0F9E, 0, U32(0)));
        byte[] shapes = [.. Enumerable.Repeat(many, 20_000).SelectMany(s => s)];
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(new Deck().Slide(shapes, texts: Text(new string('a', 50_000))).Build()));

        // Many shapes painted on each other, each of which might hide the text of the next.
        byte[] painted = [.. Enumerable.Repeat(Shape(Text("x"), set: Set((0x01BF, 0x100000))), 1).Concat(Enumerable.Repeat(Shape(set: Set((0x0181, 0xFF))), 30_000)).Concat(Enumerable.Repeat(Shape(Text("x"), left: 400, right: 500), 30_000)).SelectMany(s => s)];
        _ = Document.Read(new Deck().Slide(painted).Build());

        // A table of thin cells on a diagonal: as many rows as columns.
        byte[] cells = [.. Enumerable.Range(0, 8_000).SelectMany(i => Shape(Text("x"), 0, i, i, i + 1, i + 1, isChild: true))];
        _ = Document.Read(new Deck().Slide(Group(0xF003, 0, Group(0xF004, 0, Record(0xF00A, 2, U32(3), U32(0x201)), Record(0xF122, 1 << 4 | 3, U16(0x039F), U32(1))), cells)).Build());
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 30);
    }

    // Everything below was found by two reviews of the code.
    private static byte[] White(string text) => Text(text, 4, Styles([Paragraph(text.Length + 1)], Run(text.Length + 1, colour: 0xFFFFFF)));

    private static byte[] TableOf(uint kind, params byte[][] inside) => Group(0xF003, 0, Group(0xF004, 0, Record(0xF009, 1, U32(0), U32(0), U32(3200), U32(800)), Record(0xF00A, 2, U32(3), U32(0x201)),
        Record(0xF122, 1 << 4 | 3, U16(0x039F), U32(kind)), Record(0xF010, 0, U16(800), U16(400), U16(3600), U16(1600))), [.. inside.SelectMany(i => i)]);

    private static byte[] Cell(string text, int left, int top, int right, int bottom, byte[]? set = null) => Shape(Text(text), 0, left, top, right, bottom, set: set, isChild: true);

    [Fact]
    public void White_letters_on_something_that_may_be_dark_are_seen()
    {
        var bar = Shape(place: 1, set: Set((0x0181, 0x800000), (0x01BF, 0x100010)));
        Assert.Equal("On the bar", ((TextBlock)Assert.Single(Strict.Read(new Deck { MasterShapes = bar }.Slide(Shape(White("On the bar"), 13, set: Set((0x0080, 0)))).Build()).Blocks)).Text);
        // A veil through which a photograph shows.
        var veil = Strict.Read(new Deck().Slide(Shape(White("On a veil"), set: Set((0x0181, 0xFFFFFF), (0x0182, 0x4000), (0x01BF, 0x100010)))).Build());
        Assert.Equal("On a veil", ((TextBlock)Assert.Single(veil.Blocks)).Text);
        // Filled like the slide itself, which is white.
        Assert.Equal(HiddenReason.SameColour, Assert.Single(Strict.Read(new Deck().Slide(Shape(White("gone"), set: Set((0x0180, 9), (0x01BF, 0x100010)))).Build()).Hidden).Reason);
    }

    [Fact]
    public void What_is_no_cell_of_a_table_comes_after_it()
    {
        var logo = Record(0xF00B, 1 << 4 | 3, U16(0x8381), U32(12), Encoding.Unicode.GetBytes("A logo"));
        var document = Strict.Read(new Deck().Slide(TableOf(1, Cell("a", 0, 0, 200, 50), Cell("upside down", 400, 50, 200, 0), Cell("flat", 0, 60, 200, 60), Group(0xF003, 0, Group(0xF004, 0, Record(0xF00A, 2, U32(9), U32(0x201))), Cell("grouped", 0, 50, 50, 60)),
            Shape(kind: 75, set: logo, isChild: true), Cell("switched off", 0, 50, 200, 100, Set((0x03BF, 0x20002))))).Build());
        Assert.Equal(["a", "upside down"], Assert.IsType<Table>(document.Blocks[0]).Cells.Select(c => c.Text));
        Assert.Equal(["flat", "grouped"], document.Blocks.OfType<Paragraph>().Select(p => p.Text));
        Assert.Equal("A logo", Assert.Single(document.Blocks.OfType<Picture>()).Description);
        Assert.Equal(("switched off", HiddenReason.Marked), (Assert.Single(document.Hidden).Text, document.Hidden[0].Reason));
    }

    [Fact]
    public void A_table_from_right_to_left_begins_on_the_right() =>
        Assert.Equal(["first", "second"], Assert.IsType<Table>(Assert.Single(Strict.Read(new Deck().Slide(TableOf(5, Cell("second", 0, 0, 200, 100), Cell("first", 200, 0, 400, 100))).Build()).Blocks)).Cells.Select(c => c.Text));

    [Fact]
    public void Shapes_in_one_cell_stay_in_their_order()
    {
        var document = Strict.Read(new Deck().Slide(TableOf(1, [.. Enumerable.Range(0, 40).Select(i => Cell($"{i}", 0, 0, 400, 100))])).Build());
        Assert.Equal(string.Join('\n', Enumerable.Range(0, 40)), Assert.Single(Assert.IsType<Table>(Assert.Single(document.Blocks)).Cells).Text);
    }

    [Fact]
    public void What_is_missing_is_told()
    {
        // A shape that shows a text which is not there, and a text that no shape shows.
        var document = Strict.Read(new Deck().Slide([.. Shape(Text("here")), .. Shape(Record(0x0F9E, 0, U32(9)))], texts: Text("nobody shows me")).Build());
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.Damaged);
        Assert.Equal("nobody shows me", Assert.Single(document.Hidden).Text);
        // A shape that says it is longer than the group it is in.
        var wrong = Shape(Text("long"));
        wrong.AsSpan(4, 4).Fill(0x7F);
        Assert.Contains(Strict.Read(new Deck().Slide([.. Shape(Text("here")), .. wrong, .. Shape(Text("after"))]).Build()).Warnings, w => w.Kind == WarningKind.Damaged);
        // A package beside a shape that cannot be opened takes nothing from the rest.
        var locked = OfficeFiles.Zip(("drs/shapexml.xml", "<a/>"));
        locked[6] |= 1;
        locked[locked.AsSpan().IndexOf("PK\x01\x02"u8) + 8] |= 1;
        var rest = Strict.Read(new Deck().Slide([.. Shape(Text("here")), .. Shape(kind: 75, set: Set(0x03A9, locked))]).Build());
        Assert.Equal(("here", 1), (((TextBlock)rest.Blocks[0]).Text, rest.Warnings.Count));
    }

    [Fact]
    public void What_is_switched_off_or_is_the_date_of_today_is_not_given()
    {
        var signs = Text("a * b * c", 4, null, Record(0x0FFA, 0, U32(2)), Record(0x0FF8, 0, U32(6)));
        string Read(int flags) => ((TextBlock)Strict.Read(new Deck { Document = Printed(3, flags, "May 2001", footer: "below\vit") }.Slide(Shape(signs)).Build()).Blocks[0]).Text;
        Assert.Equal("a below\nit b May 2001 c", Read(1 | 4 | 32));
        Assert.Equal("a  b  c", Read(1 | 2));
    }

    [Fact]
    public void A_file_locked_only_against_changes_opens_without_asking() =>
        Assert.Equal("open", ((TextBlock)Assert.Single(Strict.Read(new Deck { Password = "/01Hannes Ruescher/01" }.Slide(Shape(Text("open"))).Build()).Blocks)).Text);

    [Fact]
    public void One_slide_under_two_numbers_is_given_once()
    {
        var (stream, edit) = new Deck().Slide(Shape(Text("one"))).Slide(Shape(Text("two"))).Stream();
        var places = edit - 4 * 6; // six things are named right before the edit
        stream.AsSpan(places + 4 * 2, 4).CopyTo(stream.AsSpan(places + 4 * 4));
        var document = Strict.Read(Wrap(stream, edit));
        Assert.Equal("one", ((TextBlock)Assert.Single(document.Blocks)).Text);
        Assert.Equal(WarningKind.LeftOut, Assert.Single(document.Warnings).Kind);
    }

    [Fact]
    public void Nothing_small_stands_for_something_large()
    {
        var watch = Stopwatch.StartNew();
        // A long footer, and thousands of signs for it.
        var signs = Text(new string('*', 3_000), 4, null, [.. Enumerable.Range(0, 3_000).Select(i => Record(0x0FFA, 0, U32((uint)i)))]);
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(new Deck { Document = Printed(3, 32, footer: new string('f', 50_000)) }.Slide(Shape(signs)).Build()));

        // Many edits that name one directory full of nothing.
        var stream = new List<byte>(new Deck().Slide(Shape(Text("x"))).Stream().Stream);
        var directory = (uint)stream.Count;
        stream.AddRange(Record(0x1772, 0, new byte[1_000_000]));
        var edit = 0;
        for (var i = 0; i < 60_000; i++)
        {
            var at = stream.Count;
            stream.AddRange(Record(0x0FF5, 0, U32(0), U32(0x03000000), U32((uint)edit), U32(directory), U32(1), U32(9), U32(0)));
            edit = at;
        }
        _ = Document.Read(Wrap([.. stream], edit));

        // One text of many short runs, shown by many shapes.
        var runs = Text(new string('a', 50_000), 4, Styles([Paragraph(50_001)], [.. Enumerable.Range(0, 50_001).Select(i => Run(1, 1 + i % 2))]));
        byte[] shapes = [.. Enumerable.Repeat(Shape(Record(0x0F9E, 0, U32(0))), 300).SelectMany(s => s)];
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(new Deck().Slide(shapes, texts: runs).Build()));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 15);
    }

    [Fact]
    public void Broken_files_never_throw()
    {
        var table = Group(0xF003, 0, Group(0xF004, 0, Record(0xF009, 1, U32(0), U32(0), U32(3200), U32(800)), Record(0xF00A, 2, U32(3), U32(0x201)), Record(0xF122, 1 << 4 | 3, U16(0x039F), U32(1)), Record(0xF010, 0, new byte[8])),
            Shape(Text("a"), 0, 0, 0, 100, 50, isChild: true), Shape(Text("b"), 0, 100, 0, 200, 50, isChild: true));
        var numbers = Tag("9", Record(0x0FAC, 0, [.. Numbered(null), .. Numbered(7, 4)]));
        var deck = new Deck { Master = BodyLevels, MasterShapes = Shape(Text("*"), 8), Document = Printed(3, 45, "May", footer: "f") }
            .Slide([.. Shape(Text("Title", 0), 13), .. Shape(Text("one\rtwo", 1, Styles([Paragraph(8, 1, true)], Run(4, 1, more: 1), Run(4, 2, 20, 0xFF, 5, 1))), 14, data: numbers), .. table], notes: Shape(Text("n", 2), 12));
        var (good, edit) = deck.Stream();
        var random = new Random(7);
        for (var i = 0; i < 4_000; i++)
        {
            var bytes = (byte[])good.Clone();
            for (var j = 0; j <= i % 5; j++) bytes[random.Next(bytes.Length)] = (byte)(random.Next(3) == 0 ? 255 : random.Next(256));
            if (i % 50 == 0) bytes = bytes[..random.Next(bytes.Length)];
            if (Document.Read(Wrap(bytes, i % 7 == 0 ? random.Next(bytes.Length + 1) : edit), new() { PictureData = true }, new() { MaxWork = 20_000_000 }) is ReadResult.Done { Document: var document }) _ = document.ToMarkdown();
        }
    }
}
