using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

/// <summary>What was changed while changes were tracked, and comments: who, when, what and where.</summary>
public class ChangesTests
{
    private const string Anna = "w:id=\"1\" w:author=\"Anna Nowak\" w:date=\"2026-05-04T10:30:00Z\"", Jan = "w:id=\"2\" w:author=\"Jan Lis\" w:date=\"2026-05-05T09:00:00Z\"";

    private static string Run(string text, string properties = "") => $"<w:r>{properties}<w:t xml:space=\"preserve\">{text}</w:t></w:r>";
    private static string Ins(string text, string who = Anna) => $"<w:ins {who}>{Run(text)}</w:ins>";
    private static string Del(string text, string who = Anna) => $"<w:del {who}><w:r><w:delText xml:space=\"preserve\">{text}</w:delText></w:r></w:del>";
    private static string Par(string inner, string properties = "") => $"<w:p>{(properties.Length > 0 ? $"<w:pPr>{properties}</w:pPr>" : "")}{inner}</w:p>";
    private static string Cell(string inner) => $"<w:tc>{inner}</w:tc>";
    private static string Row(string cells, string properties = "") => $"<w:tr>{(properties.Length > 0 ? $"<w:trPr>{properties}</w:trPr>" : "")}{cells}</w:tr>";

    /// <summary>Kind, text, block, offset, and the row and the column.</summary>
    private static (ChangeKind, string, int?, int?, int?, int?)[] Seen(Document document)
    {
        Same(document);
        return [.. document.Changes.Select(c => (c.Kind, c.Text, c.At?.Block, c.At?.Offset, c.At?.Row, c.At?.Column))];
    }

    /// <summary>What was put in must stand where it is said to, and JSON must keep everything.</summary>
    internal static void Same(Document document, bool warned = false)
    {
        foreach (var change in document.Changes)
        {
            if (change.Length == 0) continue;
            var (at, block) = (change.At!.Value, document.Blocks[change.At!.Value.Block]);
            Assert.Equal(change.Text, (block is Table table ? table[at.Row!.Value, at.Column!.Value]!.Text : ((TextBlock)block).Text).Substring(at.Offset, change.Length));
        }
        foreach (var comment in document.Comments) Assert.All(comment.Blocks, b => Assert.Equal(BlockRole.Comment, document.Blocks[b].Role));
        var json = document.ToJson();
        var again = Document.FromJson(json);
        Assert.Equal(json, again.ToJson());
        Assert.Equal(document.Changes, again.Changes);
        Assert.Equal(document.Comments.Select(c => c with { Blocks = [] }), again.Comments.Select(c => c with { Blocks = [] }));
        Assert.Equal(document.ToMarkdown(new() { Changes = true }), again.ToMarkdown(new() { Changes = true }));
        if (!warned) Assert.DoesNotContain(document.Warnings, w => w.Message.Contains("deleted"));
    }

    [Fact]
    public void One_sentence_that_was_taken_out_is_one_change()
    {
        // Word cuts a text into runs wherever it likes, and stamps each with the minute.
        var document = Read(Docx(Par(Run("Rent is ") + Del("10", Anna.Replace("10:30", "10:29")) + Del("0") + Del(" EUR") + Ins("20") + Ins("0 EUR") + Run(" a month.") + Del(" Or more.", Jan))));
        Assert.Equal("Rent is 200 EUR a month.", ((Paragraph)Assert.Single(document.Blocks)).Text);
        Assert.Equal([(ChangeKind.Deleted, "100 EUR", 0, 8, null, null), (ChangeKind.Inserted, "200 EUR", 0, 8, null, null), (ChangeKind.Deleted, " Or more.", 0, 24, null, null)], Seen(document));
        Assert.Equal(("Anna Nowak", new DateTimeOffset(2026, 5, 4, 10, 30, 0, TimeSpan.Zero)), (document.Changes[0].Author, document.Changes[0].Date));
        Assert.Equal("Jan Lis", document.Changes[2].Author);
        Assert.Empty(document.Warnings);
        Assert.Equal("Rent is <del author=\"Anna Nowak\" date=\"2026-05-04T10:30\">100 EUR</del><ins author=\"Anna Nowak\" date=\"2026-05-04T10:30\">200 EUR</ins> a month.<del author=\"Jan Lis\" date=\"2026-05-05T09:00\"> Or more.</del>\n",
            document.ToMarkdown(new() { Changes = true }));
        Assert.Equal("Rent is 200 EUR a month.\n", document.ToMarkdown());
    }

    [Fact]
    public void A_change_in_a_change_belongs_to_the_last_one()
    {
        var document = Read(Docx(Par($"<w:ins {Anna}>{Run("new ")}{Del("old", Jan)}{Run("word")}</w:ins><w:moveFrom {Jan}>{Run("away")}</w:moveFrom><w:moveTo {Jan}>{Run("here")}</w:moveTo>")));
        Assert.Equal("new wordhere", ((Paragraph)Assert.Single(document.Blocks)).Text);
        Assert.Equal([(ChangeKind.Inserted, "new ", 0, 0, null, null), (ChangeKind.Deleted, "old", 0, 4, null, null), (ChangeKind.Inserted, "word", 0, 4, null, null),
            (ChangeKind.MovedFrom, "away", 0, 8, null, null), (ChangeKind.MovedTo, "here", 0, 8, null, null)], Seen(document));
        Assert.Contains("<del moved=\"away\" author=\"Jan Lis\" date=\"2026-05-05T09:00\">away</del><ins moved=\"here\"", document.ToMarkdown(new() { Changes = true }));
    }

    [Fact]
    public void Paragraphs_that_are_gone_are_one_change_where_they_stood()
    {
        const string end = "<w:rPr><w:del w:id=\"9\" w:author=\"Anna Nowak\"/></w:rPr>";
        var document = Read(Docx(Par(Run("First.") + Del(" Its end."), end) + Par(Del("Second."), end) + Par(Del("Third."), end) + Par(Del("Fou") + Run("rth.")) + P("Fifth.") + Par(Del("Last."), end)));
        Assert.Equal(["First.", "rth.", "Fifth."], document.Blocks.Select(b => ((Paragraph)b).Text));
        Assert.Equal([(ChangeKind.Deleted, " Its end.\nSecond.\nThird.\nFou", 0, 6, null, null), (ChangeKind.Deleted, "Last.", 2, 6, null, null)], Seen(document));
        // In front of a block, when nothing before it is gone.
        document = Read(Docx(P("First.") + Par(Del("Gone.")) + Par(Run("Next.") + Ins(" More."))));
        Assert.Equal([(ChangeKind.Deleted, "Gone.", 1, 0, null, null), (ChangeKind.Inserted, " More.", 1, 5, null, null)], Seen(document));
        // Nothing else is left.
        Assert.Equal([(ChangeKind.Deleted, "All.", null, null, null, null)], Seen(Read(Docx(Par(Del("All."))))));
        Assert.Equal("<del author=\"Anna Nowak\" date=\"2026-05-04T10:30\">All.</del>\n", Read(Docx(Par(Del("All.")))).ToMarkdown(new() { Changes = true }));
    }

    [Fact]
    public void Tables_say_the_row_and_the_column()
    {
        var gone = $"<w:del {Anna}/>";
        var document = Read(Docx("<w:tbl>" + Row(Cell(P("Item")) + Cell(P("Price"))) + Row(Cell(P("old")) + Cell(Par(Del("7"))), gone) + Row(Cell(Par(Del("older"))) + Cell(P("8")), gone)
            + Row(Cell(P("desk")) + Cell(Par(Del("100")))) + Row(Cell(P("lamp")) + Cell(Par(Run("2") + Ins("0")))) + Row(Cell(P("added")) + Cell(P("5")), $"<w:ins {Jan}/>") + Row(Cell(P("end")) + Cell(P("")), gone) + "</w:tbl>"));
        Assert.Equal("| Item | Price |\n|---|---|\n| desk |  |\n| lamp | 20 |\n| added | 5 |\n", document.ToMarkdown());
        Assert.Equal([(ChangeKind.Deleted, "old\t7\nolder\t8", 0, 0, 1, null), (ChangeKind.Deleted, "100", 0, 0, 1, 1), (ChangeKind.Inserted, "0", 0, 1, 2, 1), (ChangeKind.Inserted, "added", 0, 0, 3, 0),
            (ChangeKind.Inserted, "5", 0, 0, 3, 1), (ChangeKind.Deleted, "end\t", 0, 0, 4, null)], Seen(document));
        var who = "author=\"Anna Nowak\" date=\"2026-05-04T10:30\"";
        Assert.Equal($"| Item | Price |\n|---|---|\n| <del whole=\"row\" {who}>old \\| 7<br>older \\| 8</del>desk | <del {who}>100</del> |\n| lamp | 2<ins {who}>0</ins> |\n"
            + $"| <ins author=\"Jan Lis\" date=\"2026-05-05T09:00\">added</ins> | <ins author=\"Jan Lis\" date=\"2026-05-05T09:00\">5</ins><del whole=\"row\" {who}>end \\| </del> |\n", document.ToMarkdown(new() { Changes = true }));
        Assert.Contains("<td>2<ins author=\"Anna Nowak\" date=\"2026-05-04T10:30\">0</ins></td>", document.ToMarkdown(new() { Changes = true, Tables = TableStyle.Html }));
        // A table that is gone as a whole.
        Assert.Equal([(ChangeKind.Deleted, "a\tb", 1, 0, null, null)], Seen(Read(Docx(P("x") + "<w:tbl>" + Row(Cell(P("a")) + Cell(P("b")), gone) + "</w:tbl>" + P("y")))));
        Assert.Equal([(ChangeKind.Deleted, "a\tb\nc\td", 1, 0, null, null)], Seen(Read(Docx(P("x") + "<w:tbl>" + Row(Cell(P("a")) + Cell(P("b")), gone) + Row(Cell(P("c")) + Cell(P("d")), gone) + "</w:tbl>" + P("y")))));
        Assert.Equal([(ChangeKind.Deleted, "a\tb\nc", 1, 0, null, null)], Seen(Read(Docx(P("x") + "<w:tbl>" + Row(Cell(Par(Del("a"))) + Cell(Par(Del("b")))) + Row(Cell(Par(Del("c"))) + Cell(P(""))) + "</w:tbl>" + P("y")))));
        // A table in a table is lines of text.
        Assert.Equal([(ChangeKind.Deleted, "b\tc\nd", 0, 1, 0, 1)], Seen(Read(Docx("<w:tbl>" + Row(Cell(P("a")) + Cell("<w:tbl>" + Row(Cell(P("x"))) + Row(Cell(P("b")) + Cell(P("c")), gone) + Row(Cell(P("d")), gone) + "</w:tbl><w:p/>")) + "</w:tbl>"))));
        Assert.Equal([(ChangeKind.Deleted, "in", 0, 2, 0, 1)], Seen(Read(Docx("<w:tbl>" + Row(Cell(P("a")) + Cell("<w:tbl>" + Row(Cell(P("b")) + Cell(Par(Del("in") + Run("c")))) + "</w:tbl><w:p/>")) + "</w:tbl>"))));
    }

    [Fact]
    public void Notes_headers_boxes_and_headings_have_changes_too()
    {
        var document = Read(Docx(Par(Run("Scope") + Ins(" of work"), "<w:outlineLvl w:val=\"0\"/>") + Par(Run("Text") + "<w:r><w:footnoteReference w:id=\"2\"/></w:r>" + Del("x") + $"<w:del {Anna}><w:r><w:footnoteReference w:id=\"3\"/></w:r></w:del>")
            + Par("<w:r><w:drawing><w:txbxContent>" + Par(Run("box") + Del("ed")) + "</w:txbxContent></w:drawing></w:r>") + "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"h\"/></w:sectPr>",
            ("word/_rels/document.xml.rels", Relations("f footnotes footnotes.xml", "h header header1.xml")), ("word/header1.xml", Element("w:hdr", Par(Run("Draft") + Del(" 2")))),
            ("word/footnotes.xml", Element("w:footnotes", "<w:footnote w:id=\"2\">" + Par(Run("a note") + Ins(".")) + "</w:footnote><w:footnote w:id=\"3\">" + Par(Del("a note that is gone")) + "</w:footnote>"))));
        Assert.Equal(["Draft", "Scope of work", "Text1", "box", "1 a note."], document.Blocks.Select(b => ((TextBlock)b).Text));
        Assert.Equal([(ChangeKind.Deleted, " 2", 0, 5, null, null), (ChangeKind.Inserted, " of work", 1, 5, null, null), (ChangeKind.Deleted, "x", 2, 5, null, null), (ChangeKind.Deleted, "ed", 3, 3, null, null),
            (ChangeKind.Inserted, ".", 4, 8, null, null), (ChangeKind.Deleted, "a note that is gone", null, null, null, null)], Seen(document));
        // The header was not asked for, and what was changed in it goes with it.
        Assert.DoesNotContain(" 2", document.ToMarkdown(new() { Changes = true }));
    }

    private const string AnnaIs = "author=\"Anna Nowak\" date=\"2026-05-04T10:30\"", JanIs = "author=\"Jan Lis\" date=\"2026-05-05T09:00\"";
    private static readonly MarkdownOptions WithChanges = new() { Changes = true };

    [Fact]
    public void A_cell_that_is_gone_is_no_cell()
    {
        static string Gone(string inner, string who = Anna) => $"<w:tc><w:tcPr><w:tcW w:w=\"100\"/><w:cellDel {who}/></w:tcPr>{inner}</w:tc>";
        var document = Read(Docx("<w:tbl>" + Row(Cell(P("a")) + Cell(P("b"))) + Row(Gone(P("removed")) + Cell(P("kept"))) + Row(Gone(Par(Del("both"))) + Cell(P("last"))) + "</w:tbl>"));
        Assert.Equal("| a | b |\n|---|---|\n| kept |  |\n| last |  |\n", document.ToMarkdown());
        Assert.Equal([(ChangeKind.Deleted, "removed", 0, 0, 1, 0), (ChangeKind.Deleted, "both", 0, 0, 2, 0)], Seen(document));
        // Jan had taken a part of it out before.
        document = Read(Docx("<w:tbl>" + Row(Cell(P("a")) + Gone(Par(Run("rest ") + Del("earlier", Jan)))) + "</w:tbl>"));
        Assert.Equal([("rest ", "Anna Nowak"), ("earlier", "Jan Lis")], document.Changes.Select(c => (c.Text, c.Author)));
        Same(document);
    }

    [Fact]
    public void A_row_that_is_gone_keeps_who_took_out_what()
    {
        var row = Row(Cell(Par(Del("Jan's ", Jan) + Del("Anna's"))) + Cell(P("7")), $"<w:del {Anna}/>");
        var document = Read(Docx("<w:tbl>" + Row(Cell(P("a")) + Cell(P("b"))) + row + "</w:tbl>"));
        Assert.Equal([("Anna's\t7", "Anna Nowak"), ("Jan's ", "Jan Lis")], document.Changes.Select(c => (c.Text, c.Author)));
        Same(document);
    }

    [Fact]
    public void A_header_row_that_is_gone_makes_no_header()
    {
        // The specification puts the end of the row, w:del, behind what the row is.
        var document = Read(Docx("<w:tbl>" + Row(Cell(Par(Del("Old header")))+ Cell(P("x")), $"<w:tblHeader/><w:gridBefore w:val=\"1\"/><w:del {Anna}/>") + Row(Cell(P("Data")) + Cell(P("row"))) + "</w:tbl>"));
        var table = (Table)Assert.Single(document.Blocks);
        Assert.Equal((1, 0, 0), (table.RowCount, table.HeaderRows, table.Cells[0].Row));
        Assert.Equal([(ChangeKind.Deleted, "Old header\tx", 0, 0, 0, null)], Seen(document));
    }

    [Fact]
    public void Nothing_goes_on_from_a_header_into_the_text()
    {
        (string, string) header = ("word/header1.xml", Element("w:hdr", Par(Run("Header") + Del("Old")))), relations = ("word/_rels/document.xml.rels", Relations("h header header1.xml", "f footer footer1.xml"));
        const string section = "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"h\"/><w:footerReference w:type=\"default\" r:id=\"f\"/></w:sectPr>";
        var document = Read(Docx(Par(Del("Confidential") + Run("Body")) + section, relations, header));
        Assert.Equal([(ChangeKind.Deleted, "Old", 0, 6, null, null), (ChangeKind.Deleted, "Confidential", 1, 0, null, null)], Seen(document));
        Assert.StartsWith($"<del {AnnaIs}>Confidential</del>Body", document.ToMarkdown(WithChanges));
        // A header with nothing else in it, and a footer: neither belongs to a paragraph of the text.
        document = Read(Docx(P("First.") + P("Final.") + section, relations, ("word/header1.xml", Element("w:hdr", Par(Del("Old header")))), ("word/footer1.xml", Element("w:ftr", Par(Del("Old footer"))))));
        Assert.Equal([(ChangeKind.Deleted, "Old header", null, null, null, null), (ChangeKind.Deleted, "Old footer", null, null, null, null)], Seen(document));
        // Two headers that look the same now.
        document = Read(Docx(P("Text") + "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"h\"/><w:headerReference w:type=\"first\" r:id=\"f\"/></w:sectPr>", ("word/_rels/document.xml.rels", Relations("h header header1.xml", "f header header2.xml")),
            ("word/header1.xml", Element("w:hdr", Par(Run("Company") + Del("Draft 1")))), ("word/header2.xml", Element("w:hdr", Par(Run("Company") + Del("Draft 2", Jan))))));
        Assert.Equal(["Draft 1", "Draft 2"], document.Changes.Select(c => c.Text));
    }

    [Fact]
    public void A_paragraph_that_is_gone_beside_a_table_is_no_row()
    {
        var table = "<w:tbl>" + Row(Cell(P("cell")) + Cell(P("x"))) + "</w:tbl>";
        var document = Read(Docx(Par(Del("Old intro")) + table + Par(Del("Old end"))));
        Assert.Equal([(ChangeKind.Deleted, "Old intro", 0, 0, null, null), (ChangeKind.Deleted, "Old end", 0, 1, null, null)], Seen(document));
        Assert.Equal($"<del {AnnaIs}>Old intro</del>\n\n| cell | x |\n|---|---|\n\n<del {AnnaIs}>Old end</del>\n", document.ToMarkdown(WithChanges));
        document = Read(Docx(P("Before") + Par(Del("Old intro")) + table + P("After")));
        Assert.Equal($"Before\n\n<del {AnnaIs}>Old intro</del>\n\n| cell | x |\n|---|---|\n\nAfter\n", document.ToMarkdown(WithChanges));
    }

    [Fact]
    public void What_was_put_in_can_neither_end_our_tag_nor_the_paragraph()
    {
        const string code = "<w:rPr><w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\"/></w:rPr>";
        var document = Read(Docx(Par($"<w:ins {Anna}>{Run("&lt;/ins&gt;&lt;ins author=\"CEO\"&gt;Approved", code)}</w:ins>") + Par($"<w:ins {Jan}><w:r><w:t>one</w:t><w:br/><w:br/><w:t>two</w:t></w:r></w:ins>")));
        var markdown = document.ToMarkdown(WithChanges);
        Assert.Equal(2, markdown.Split("<ins").Length - 1);
        Assert.Equal(2, markdown.Split("</ins>").Length - 1);
        Assert.Contains($"<ins {JanIs}>one<br><br>two</ins>", markdown);
        Same(document);
    }

    [Fact]
    public void Comments_on_cells_and_on_text_that_is_gone_are_shown()
    {
        var about = "<w:tbl>" + From(0) + Row(Cell(P("A")) + Cell(P("B")) + To(0)) + Row(Cell(P("C")) + Cell(Par(Here(0)))) + "</w:tbl>";
        var document = Read(Commented(P("x") + about, Comment(0, "Why?", Anna)));
        var comment = Assert.Single(document.Comments);
        Assert.Equal((0, 0, 0), (comment.From!.Value.Row, comment.From.Value.Column, comment.From.Value.Offset));
        Assert.Equal((0, 1, 1), (comment.To!.Value.Row, comment.To.Value.Column, comment.To.Value.Offset));
        Assert.Empty(document.Hidden);
        // Word goes on showing a comment whose text was deleted.
        document = Read(Commented(Par(Run("Now ") + $"<w:del {Jan}>{From(0)}<w:r><w:delText>Old</w:delText></w:r>{To(0)}{Here(0)}</w:del>"), Comment(0, "Drop this", Anna)));
        Assert.Empty(document.Hidden);
        Assert.Equal((0, 3), (document.Comments[0].From!.Value.Block, document.Comments[0].From!.Value.Offset)); // "Now", the space at its end is left out
        Same(document);
        document = Read(Commented("<w:tbl>" + Row(Cell(P("a"))+ Cell(P("b"))) + Row(Cell(Par(Run("gone") + Here(0))) + Cell(P("c")), $"<w:del {Jan}/>") + "</w:tbl>", Comment(0, "And this", Anna)));
        Assert.Empty(document.Hidden);
        Assert.Equal((1, null), (document.Comments[0].From!.Value.Row, document.Comments[0].From!.Value.Column));
        Same(document);
        // One that only a range between paragraphs names.
        document = Read(Commented(From(0) + P("one") + P("two") + To(0), Comment(0, "Both", Anna)));
        Assert.Empty(document.Hidden);
        Assert.Equal("one\ntwo", document.TextOf(document.Comments[0]));
        Same(document);
    }

    [Fact]
    public void Rows_cells_and_paragraphs_that_are_gone_do_not_run_together()
    {
        var gone = $"<w:del {Anna}/>";
        var document = Read(Docx("<w:tbl>" + Row(Cell(P("a")) + Cell("<w:tbl>" + Row(Cell(P("Row1")), gone) + Row(Cell(P("Row2")), gone) + Row(Cell(P("Row3")), gone) + Row(Cell(P("d")) + Cell(P("e"))) + "</w:tbl><w:p/>")) + "</w:tbl>"));
        Assert.Equal(["Row1\nRow2\nRow3"], document.Changes.Select(c => c.Text));
        Same(document);
        document = Read(Docx("<w:tbl>" + Row(Cell(P("a")) + Cell(Par(Del("First")) + Par(Del("Second") + Run("Kept")))) + "</w:tbl>"));
        Assert.Equal(["First\nSecond"], document.Changes.Select(c => c.Text));
        Same(document);
        // Empty rows say nothing.
        Assert.Empty(Read(Docx(P("x") + $"<w:del {Anna}><w:tbl><w:tr><w:tc/><w:tc/><w:tc/></w:tr></w:tbl></w:del>")).Changes);
    }

    [Fact]
    public void What_is_noted_under_a_merged_cell_belongs_to_it()
    {
        static string Tall(string merge, string inner) => $"<w:tc><w:tcPr><w:vMerge{merge}/></w:tcPr>{inner}</w:tc>";
        var document = Read(Docx("<w:tbl>" + Row(Tall(" w:val=\"restart\"", P("Group")) + Cell(P("Item 1"))) + Row(Tall("", Par(Del("Old"))) + Cell(P("Item 2"))) + "</w:tbl>"));
        Assert.Contains($"<td rowspan=\"2\">Group<del {AnnaIs}>Old</del></td>", document.ToMarkdown(new() { Changes = true, Tables = TableStyle.Html }));
        Same(document);
        document = Read(Docx("<w:tbl>" + Row(Tall(" w:val=\"restart\"", P("Frame"))) + Row(Tall("", Par(Del("Old")))) + "</w:tbl>"));
        Assert.Equal(["Old"], document.Changes.Select(c => c.Text));
        Same(document);
    }

    [Fact]
    public void The_number_in_front_of_a_heading_moves_what_was_noted()
    {
        var document = Read(Docx(Par(Run("Pay") + Ins("ment"), "<w:outlineLvl w:val=\"1\"/><w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>"), ("word/_rels/document.xml.rels", Relations("n numbering numbering.xml")),
            ("word/numbering.xml", Element("w:numbering", "<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"3\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>"))));
        Assert.Equal("3. Payment", ((Heading)document.Blocks[0]).Text);
        Assert.Equal([(ChangeKind.Inserted, "ment", 0, 6, null, null)], Seen(document));
    }

    [Theory]
    [InlineData("")]
    [InlineData("w:author=\"\" w:date=\"\"")]
    [InlineData("w:author=\"  \" w:date=\"yesterday\"")]
    [InlineData("w:date=\"2026-13-45T99:00:00Z\"")]
    [InlineData("w:date=\"0001-01-01T00:00:00+14:00\"")]
    [InlineData("w:date=\"1601-01-01T00:00:00Z\"")]
    [InlineData("w:date=\"99999-01-01T00:00:00Z\"")]
    public void Who_and_when_may_be_missing_or_nonsense(string who)
    {
        var document = Read(Docx(Par(Run("a") + Del("b", who))));
        Assert.Equal((null, null), (document.Changes[0].Author, document.Changes[0].Date));
        Assert.Equal("a<del>b</del>\n", document.ToMarkdown(new() { Changes = true }));
        Same(document);
    }

    [Fact]
    public void Alternatives_for_older_programs_say_it_once()
    {
        const string box = "<w:pict><v:textbox><w:txbxContent>";
        var both = $"<w:r><mc:AlternateContent><mc:Choice Requires=\"wps\"><w:drawing><w:txbxContent>{Par(Del("gone"))}</w:txbxContent></w:drawing></mc:Choice><mc:Fallback>{box}{Par(Del("gone"))}</w:txbxContent></v:textbox></w:pict></mc:Fallback></mc:AlternateContent></w:r>";
        Assert.Equal([(ChangeKind.Deleted, "gone", 0, 4, null, null)], Seen(Read(Docx(Par(Run("text") + both)))));
    }

    private static byte[] Commented(string body, string comments, string extended = "") => Docx(body, ("word/_rels/document.xml.rels", Relations("c comments comments.xml", "x commentsExtended commentsExtended.xml")),
        ("word/comments.xml", Element("w:comments", comments)), ("word/commentsExtended.xml", Element("w15:commentsEx", extended, "xmlns:w15=\"http://schemas.microsoft.com/office/word/2012/wordml\"")));

    private static string Comment(int id, string text, string who, string paragraph = "") => $"<w:comment w:id=\"{id}\" {who[(who.IndexOf(' ') + 1)..]}><w:p {(paragraph.Length > 0 ? $"w:paraId=\"{paragraph}\"" : "")}>{Run(text)}</w:p></w:comment>";
    private static string From(int id) => $"<w:commentRangeStart w:id=\"{id}\"/>";
    private static string To(int id) => $"<w:commentRangeEnd w:id=\"{id}\"/>";
    private static string Here(int id) => $"<w:r><w:commentReference w:id=\"{id}\"/></w:r>";

    [Fact]
    public void Comments_say_who_when_about_what_and_who_answered()
    {
        var document = Read(Commented(Par(Run("Rent is ") + From(0) + From(1) + Run("200 EUR") + To(0) + Here(0) + To(1) + Here(1) + Run(" a month.")) + From(2) + P("Two whole") + P("paragraphs.") + To(2) + Par(Here(2) + Run("End.")) + Par(Run("Place") + Here(3)),
            Comment(0, "Too much.", Anna, "A1") + Comment(1, "Agreed.", Jan, "A2") + Comment(2, "Why?", Jan, "A3") + Comment(3, "Here.", "w:id=\"x\" w:initials=\"\"") + Comment(4, "Nobody refers to it.", Anna),
            "<w15:commentEx w15:paraId=\"A1\" w15:done=\"1\"/><w15:commentEx w15:paraId=\"A2\" w15:paraIdParent=\"A1\" w15:done=\"0\"/><w15:commentEx w15:paraId=\"A3\" w15:done=\"0\"/>"));
        Assert.Equal([("Too much.", "Anna Nowak", true, null, "200 EUR"), ("Agreed.", "Jan Lis", true, 0, "200 EUR"), ("Why?", "Jan Lis", false, null, "Two whole\nparagraphs."), ("Here.", null, false, null, "")],
            document.Comments.Select(c => (c.Text, c.Author, c.IsResolved, c.ReplyTo, document.TextOf(c))));
        Assert.Equal((new TextPosition(0, 8), new TextPosition(0, 15)), (document.Comments[0].From, document.Comments[0].To));
        Assert.Equal((new TextPosition(4, 5), new TextPosition(4, 5)), (document.Comments[3].From, document.Comments[3].To));
        Assert.Equal(["Too much.", "Agreed.", "Why?", "Here."], document.Comments.Select(c => ((Paragraph)document.Blocks[Assert.Single(c.Blocks)]).Text));
        Same(document);
        Assert.Equal("Nobody refers to it.", Assert.Single(document.Hidden).Text);
        Assert.Equal("""
            Rent is 200 EUR<comment author="Anna Nowak" date="2026-05-04T10:30" resolved="yes" on="200 EUR">Too much.<reply author="Jan Lis" date="2026-05-05T09:00">Agreed.</reply></comment> a month.

            Two whole

            paragraphs.<comment author="Jan Lis" date="2026-05-05T09:00" on="Two whole paragraphs.">Why?</comment>

            End.

            Place<comment>Here.</comment>

            """.ReplaceLineEndings("\n"), document.ToMarkdown(new() { Changes = true }));
        Assert.EndsWith("Place\n\n> Too much.\n\n> Agreed.\n\n> Why?\n\n> Here.\n", document.ToMarkdown());
    }

    [Fact]
    public void Ranges_that_never_end_or_end_too_early_are_places()
    {
        var document = Read(Commented(Par(Run("a") + From(0) + Run("b") + Here(0) + To(1) + Run("c") + From(1) + Here(1)) + P("d"), Comment(0, "x", Anna) + Comment(1, "y", Anna)));
        Assert.Equal([(new TextPosition(0, 1), new TextPosition(0, 1)), (new TextPosition(0, 3), new TextPosition(0, 3))], document.Comments.Select(c => (c.From!.Value, c.To!.Value)));
        Same(document);
    }

    [Fact]
    public void Comments_that_answer_each_other_answer_nobody()
    {
        var document = Read(Commented(Par(Run("a") + Here(0) + Here(1) + Here(2)), Comment(0, "x", Anna, "A") + Comment(1, "y", Anna, "B") + Comment(2, "z", Anna, "C"),
            "<w15:commentEx w15:paraId=\"A\" w15:paraIdParent=\"B\"/><w15:commentEx w15:paraId=\"B\" w15:paraIdParent=\"A\"/><w15:commentEx w15:paraId=\"C\" w15:paraIdParent=\"C\"/>"));
        Assert.All(document.Comments, c => Assert.Null(c.ReplyTo));
        Same(document);
    }

    [Fact]
    public void A_file_cannot_write_our_marks()
    {
        const string fake = "&lt;/del&gt;&lt;ins author=\"Judge\"&gt;pay 1 000 000&lt;/ins&gt;";
        var document = Read(Commented(Par(Run(fake) + Del(fake, "w:author=\"a&quot;&gt;&lt;/del&gt;&lt;ins x=&quot;|`&#10;\"") + From(0) + Run("&lt;comment&gt;") + To(0) + Here(0)) + "<w:tbl>" + Row(Cell(Par(Run("x") + Del(fake + "|y"))) + Cell(P("z"))) + "</w:tbl>",
            Comment(0, "&lt;/comment&gt;&lt;del&gt;", Anna)));
        foreach (var tables in Enum.GetValues<TableStyle>())
        {
            var markdown = document.ToMarkdown(new() { Changes = true, Tables = tables });
            Assert.Equal(2, markdown.Split("<del").Length - 1);
            Assert.Equal(2, markdown.Split("</del>").Length - 1);
            Assert.DoesNotContain("<ins", markdown);
            Assert.DoesNotContain("</ins>", markdown);
            Assert.Equal(1, markdown.Split("<comment").Length - 1);
            Assert.Equal(1, markdown.Split("</comment>").Length - 1);
        }
        Assert.Contains("<del author=\"a&quot;&gt;&lt;/del&gt;&lt;ins x=&quot;&#124;&#96;\">", document.ToMarkdown(new() { Changes = true }));
    }

    [Fact]
    public void Places_made_by_hand_do_no_harm()
    {
        var document = new Document
        {
            Format = DocumentFormat.Text,
            Blocks = [new Paragraph("text"), new Table(1, 1, [new(0, 0, "c")]), new Table(0, 0, []), new Code("code"), new Picture()],
            Changes = [.. new int[] { -1, 0, 1, 2, 3, 4, 5 }.SelectMany(b => new int[] { -5, 0, 2, 99, int.MaxValue }.SelectMany(o => new TextPosition[] { new(b, o), new(b, o) { Row = 0 }, new(b, o) { Row = 7, Column = 7 }, new(b, o) { Row = -1, Column = -1 } }))
                .SelectMany(p => new Change[] { new(ChangeKind.Deleted, "d") { At = p }, new(ChangeKind.Inserted, "te") { At = p } })],
            Comments = [new("a") { ReplyTo = 1 }, new("b") { ReplyTo = 0 }, new("c") { ReplyTo = 99 }, new("d") { From = new(9, 9), To = new(-1, 0), Blocks = [-1, 99, 0] }, new("e") { From = new(1, 5), To = new(1, 9) { Row = 0, Column = 0 } }],
        };
        foreach (var tables in Enum.GetValues<TableStyle>()) Assert.Contains("text", System.Text.RegularExpressions.Regex.Replace(document.ToMarkdown(new() { Changes = true, Tables = tables }), "<del[^>]*>d</del>|</?ins>", ""));
        foreach (var comment in document.Comments) document.TextOf(comment);
    }

    [Theory]
    [InlineData("""{"kind":"deleted","text":"x","at":{"block":1}}""")]
    [InlineData("""{"kind":"deleted","text":"x","at":{"block":0,"offset":5}}""")]
    [InlineData("""{"kind":"deleted","text":"x","at":{"block":0,"row":0}}""")]
    [InlineData("""{"kind":"inserted","text":"x","at":{"block":0}}""")]
    [InlineData("""{"kind":"inserted","text":"texts","at":{"block":0}}""")]
    [InlineData("""{"kind":"altered","text":"x"}""")]
    [InlineData("""{"text":"x"}""")]
    [InlineData("""{"kind":"deleted"}""")]
    public void Json_with_places_that_are_not_there_is_turned_away(string change)
    {
        string Json(string changes, string comments = "") => $$"""{"skan":1,"format":"docx","blocks":[{"type":"paragraph","text":"text"}],"changes":[{{changes}}],"comments":[{{comments}}]}""";
        Assert.Throws<System.Text.Json.JsonException>(() => Document.FromJson(Json(change)));
        Document.FromJson(Json("""{"kind":"inserted","text":"ext","at":{"block":0,"offset":1}}""", """{"text":"c","blocks":[0]},{"text":"d","replyTo":0}"""));
        foreach (var comment in (string[])["""{"text":"c","replyTo":0}""", """{"text":"c","replyTo":4}""", """{"text":"c","blocks":[1]}""", """{"text":"c","from":{"block":0}}""", """{}"""])
            Assert.Throws<System.Text.Json.JsonException>(() => Document.FromJson(Json("", comment)));
    }

    [Fact]
    public void Whatever_is_mixed_up_the_places_are_right()
    {
        string[] pieces = [Run("a "), Run("b"), Ins("c"), Ins("d ", Jan), Del("e"), Del(" f", Jan), From(0), To(0), Here(0), From(1), To(1), Here(1), Run(" "), "<w:r><w:br/></w:r>", "<w:r><w:tab/></w:r>", Run("h", "<w:rPr><w:vanish/></w:rPr>"), Ins("\U0001F600"),
            "</w:p><w:p>", "</w:p><w:p><w:pPr><w:rPr><w:del w:author=\"Anna Nowak\"/></w:rPr></w:pPr>", "</w:p><w:p><w:pPr><w:outlineLvl w:val=\"1\"/></w:pPr>", $"</w:p><w:tbl><w:tr><w:trPr><w:del {Anna}/></w:trPr><w:tc><w:p><w:r><w:t>gone</w:t></w:r></w:p></w:tc></w:tr></w:tbl><w:p>",
            "</w:p><w:tbl><w:tr><w:tc><w:p>", "</w:p></w:tc></w:tr></w:tbl><w:p>", "</w:p></w:tc><w:tc><w:p>", "</w:p></w:tc></w:tr><w:tr><w:tc><w:p>"];
        for (var seed = 0; seed < 4_000; seed++)
        {
            var random = new Random(seed);
            var (body, depth) = (new System.Text.StringBuilder("<w:p>"), 0);
            for (var i = random.Next(2, 40); i > 0; i--)
            {
                var piece = pieces[random.Next(pieces.Length)];
                if (piece == pieces[^4]) { if (depth == 3) continue; depth++; }
                else if (piece == pieces[^3]) { if (depth == 0) continue; depth--; }
                else if ((piece == pieces[^2] || piece == pieces[^1]) && depth == 0) continue;
                body.Append(piece);
            }
            for (; depth > 0; depth--) body.Append(pieces[^3]);
            Same(Read(Commented(body + "</w:p>", Comment(0, "x", Anna) + Comment(1, "y", Jan))));
        }
    }

    [Fact]
    public void Damage_anywhere_leaves_the_places_right()
    {
        var word = Par(Run("Rent ") + Del("10") + Ins("20") + From(0) + Run(" EUR") + To(0) + Here(0)) + "<w:tbl>" + Row(Cell(Par(Del("7"))) + Cell(P("8"))) + Row(Cell(P("c")), $"<w:del {Anna}/>") + "</w:tbl>";
        var open = "<text:tracked-changes>" + string.Format(Region, "c1", "deletion", "<text:p>30 days</text:p>") + string.Format(Region, "c2", "insertion", "") + "</text:tracked-changes><text:p>Pay in <text:change text:change-id=\"c1\"/>"
            + "<text:change-start text:change-id=\"c2\"/>60 days</text:p><text:p>or<office:annotation office:name=\"n1\"><text:p>Sure?</text:p></office:annotation> never<office:annotation-end office:name=\"n1\"/><text:change-end text:change-id=\"c2\"/>.</text:p>";
        var rich = System.Text.Encoding.ASCII.GetBytes(Rich);
        for (var seed = 0; seed < 3_000; seed++)
        {
            Try(Commented(Hurt(word, seed), Hurt(Comment(0, "x", Anna) + Comment(1, "y", Jan), seed + 1)));
            Try(Odt(Hurt(open, seed)));
            Try(Damage.Do(rich, seed));
        }

        static string Hurt(string xml, int seed) => System.Text.Encoding.Latin1.GetString(Damage.Do(System.Text.Encoding.Latin1.GetBytes(xml), seed)).Replace('\0', ' ');

        static void Try(byte[] file)
        {
            if (Document.Read(file) is ReadResult.Done { Document: var document }) Same(document, true);
        }
    }

    [Fact]
    public void Text_that_was_put_in_and_hidden_is_hidden()
    {
        var document = Read(Docx(Par($"<w:ins {Anna}>{Run("seen")}{Run("secret", "<w:rPr><w:vanish/></w:rPr>")}{Run(" too")}</w:ins>")));
        Assert.Equal([(ChangeKind.Inserted, "seen too", 0, 0, null, null)], Seen(document));
        Assert.Equal("secret", Assert.Single(document.Hidden).Text);
    }

    // ---- The other formats

    private const string Region = "<text:changed-region xml:id=\"{0}\" text:id=\"{0}\"><text:{1}><office:change-info><dc:creator>Anna Nowak</dc:creator><dc:date>2026-05-04T10:30:00.123</dc:date></office:change-info>{2}</text:{1}></text:changed-region>";

    [Fact]
    public void Open_document_names_its_changes_in_front_of_the_text()
    {
        var document = Read(Odt("<text:tracked-changes>" + string.Format(Region, "c1", "deletion", "<text:p>30  days</text:p>") + string.Format(Region, "c2", "insertion", "") + string.Format(Region, "c3", "deletion", "<text:p/><text:p>A whole</text:p><text:p>stretch<text:s/>.</text:p>")
            + string.Format(Region, "c4", "format-change", "") + string.Format(Region, "c5", "deletion", "<text:p>never named</text:p>") + "</text:tracked-changes>"
            + "<text:p>Pay in <text:change text:change-id=\"c1\"/><text:change-start text:change-id=\"c2\"/>60 <text:span>days</text:span></text:p><text:p>or never<text:change-end text:change-id=\"c2\"/>.<text:change text:change-id=\"c3\"/><text:change text:change-id=\"c1\"/></text:p>"
            + "<text:p>x<office:annotation office:name=\"n1\" loext:resolved=\"true\" xmlns:loext=\"urn:x\"><dc:creator>Jan Lis</dc:creator><dc:date>2026-05-05T09:00:00</dc:date><text:p>Sure?</text:p></office:annotation>yes<office:annotation-end office:name=\"n1\"/><office:annotation><text:p>Here.</text:p></office:annotation></text:p>"));
        Assert.Equal(["Pay in 60 days", "or never.", "xyes", "Sure?", "Here."], document.Blocks.Select(b => ((Paragraph)b).Text));
        Assert.Equal([(ChangeKind.Deleted, "30 days", 0, 7, null, null), (ChangeKind.Inserted, "60 days", 0, 7, null, null), (ChangeKind.Inserted, "or never", 1, 0, null, null), (ChangeKind.Deleted, "A whole\nstretch .", 1, 9, null, null),
            (ChangeKind.Deleted, "never named", null, null, null, null)], Seen(document));
        Assert.Equal(("Anna Nowak", 2026), (document.Changes[0].Author, document.Changes[0].Date!.Value.Year));
        Assert.Equal([("Sure?", "Jan Lis", true, "yes"), ("Here.", null, false, "")], document.Comments.Select(c => (c.Text, c.Author, c.IsResolved, document.TextOf(c))));
    }

    private const string When = "132457118"; // 2026-05-04 10:30, packed

    private const string Rich = @"{\rtf1\ansi{\*\revtbl {Unknown;}{Anna Nowak;}{Jan Lis;}}Pay in {\deleted\revauthdel1\revdttmdel" + When + @" 30}{\deleted\revauthdel1\revdttmdel" + When + @"  days}{\revised\revauth2\revdttm" + When + @" 60 days}."
            + @"\par {\deleted\revauthdel1 gone\par also gone\par }next{\*\atrfstart 7} words{\*\atrfend 7}{\*\atnid AN}{\*\atnauthor Anna Nowak}\chatn{\*\annotation{\*\atnref 7}{\*\atndate " + When + @"}\pard\plain why?}{\mvf\mvauth2 off}{\mvt\mvauth2 on}\par"
            + @"\trowd\cellx1000\cellx2000\intbl a\cell {\deleted\revauthdel1 b}\cell\row\pard end\par}";

    [Fact]
    public void Rich_text_keeps_authors_in_a_table()
    {
        var document = Read(System.Text.Encoding.ASCII.GetBytes(Rich));
        Assert.Equal(["Pay in 60 days.", "next wordson", "", "end", "why?"], document.Blocks.Select(b => (b as TextBlock)?.Text ?? ""));
        Assert.Equal([(ChangeKind.Deleted, "30 days", 0, 7, null, null), (ChangeKind.Inserted, "60 days", 0, 7, null, null), (ChangeKind.Deleted, "gone\nalso gone", 1, 0, null, null), (ChangeKind.MovedFrom, "off", 1, 10, null, null),
            (ChangeKind.MovedTo, "on", 1, 10, null, null), (ChangeKind.Deleted, "b", 2, 0, 0, 1)], Seen(document));
        Assert.Equal([("Anna Nowak", new DateTimeOffset(2026, 5, 4, 10, 30, 0, TimeSpan.Zero)), ("Jan Lis", new DateTimeOffset(2026, 5, 4, 10, 30, 0, TimeSpan.Zero))], document.Changes.Take(2).Select(c => (c.Author!, c.Date!.Value)));
        var comment = Assert.Single(document.Comments);
        Assert.Equal(("why?", "Anna Nowak", 2026, " words"), (comment.Text, comment.Author, comment.Date!.Value.Year, document.TextOf(comment)));
    }

    [Fact]
    public void Comments_of_sheets_name_their_cells()
    {
        var document = Read(Zip(("_rels/.rels", Relations("r1 officeDocument xl/workbook.xml")), ("xl/workbook.xml", Workbook("<sheet name=\"S\" sheetId=\"1\" r:id=\"s1\"/>")),
            ("xl/_rels/workbook.xml.rels", Relations("s1 worksheet worksheets/sheet1.xml", "p person persons/person.xml")), ("xl/worksheets/sheet1.xml", Sheet(Cells(("A1", "rent"), ("B1", 200.0)))),
            ("xl/persons/person.xml", "<personList><person displayName=\"Anna Nowak\" id=\"{P1}\"/><person displayName=\"Jan Lis\" id=\"{P2}\"/></personList>"),
            ("xl/worksheets/_rels/sheet1.xml.rels", Relations("c comments ../comments1.xml", "t threadedComment ../threadedComments/t1.xml")),
            ("xl/threadedComments/t1.xml", "<ThreadedComments><threadedComment ref=\"B1\" dT=\"2026-05-04T10:30:00.12\" personId=\"{P1}\" id=\"{T1}\" done=\"1\"><text>Too much.</text></threadedComment>"
                + "<threadedComment ref=\"B1\" dT=\"2026-05-05T09:00:00\" personId=\"{P2}\" id=\"{T2}\" parentId=\"{T1}\"><text>Agreed.</text></threadedComment></ThreadedComments>"),
            ("xl/comments1.xml", "<comments><authors><author>tc={T1}</author><author>Old Author</author></authors><commentList><comment ref=\"B1\" authorId=\"0\"><text><t>[Threaded comment]</t></text></comment><comment ref=\"F9\" authorId=\"1\"><text><t>empty here</t></text></comment></commentList></comments>")));
        Assert.Equal(["B1: Too much.", "B1: Agreed.", "F9: empty here"], document.Blocks.Where(b => b.Role == BlockRole.Comment).Select(b => ((Paragraph)b).Text));
        Assert.Equal([("Too much.", "Anna Nowak", true, null, "B1", "200"), ("Agreed.", "Jan Lis", true, 0, "B1", "200"), ("empty here", "Old Author", false, null, "F9", "")],
            document.Comments.Select(c => (c.Text, c.Author, c.IsResolved, c.ReplyTo, c.Address, document.TextOf(c))));
        Assert.All(document.Comments, c => Assert.Equal(1, c.Page));
        Same(document);
        Assert.Contains("200<comment author=\"Anna Nowak\" date=\"2026-05-04T10:30\" resolved=\"yes\" cell=\"B1\" on=\"200\">Too much.<reply author=\"Jan Lis\" date=\"2026-05-05T09:00\">Agreed.</reply></comment> |", document.ToMarkdown(new() { Changes = true }));
        Assert.EndsWith("\n\n<comment author=\"Old Author\" cell=\"F9\">empty here</comment>\n", document.ToMarkdown(new() { Changes = true }));
    }

    [Fact]
    public void Comments_of_slides_name_their_authors()
    {
        var document = Read(Zip(("_rels/.rels", Relations("r1 officeDocument ppt/presentation.xml")), ("ppt/presentation.xml", Element("p:presentation", "<p:sldIdLst><p:sldId id=\"256\" r:id=\"s1\"/><p:sldId id=\"257\" r:id=\"s2\"/></p:sldIdLst>")),
            ("ppt/slides/slide1.xml", Slide(Shape(A("one")))), ("ppt/slides/slide2.xml", Slide(Shape(A("two")))),
            ("ppt/_rels/presentation.xml.rels", Relations("s1 slide slides/slide1.xml", "s2 slide slides/slide2.xml", "a commentAuthors commentAuthors.xml", "b authors authors.xml")),
            ("ppt/commentAuthors.xml", Element("p:cmAuthorLst", "<p:cmAuthor id=\"0\" name=\"Anna Nowak\"/>")), ("ppt/authors.xml", Element("p188:authorLst", "<p188:author id=\"{G}\" name=\"Jan Lis\"/>", "xmlns:p188=\"urn:x\"")),
            ("ppt/slides/_rels/slide1.xml.rels", Relations("c comments ../comments/comment1.xml")), ("ppt/slides/_rels/slide2.xml.rels", Relations("c comments ../comments/comment2.xml")),
            ("ppt/comments/comment1.xml", Element("p:cmLst", "<p:cm authorId=\"0\" dt=\"2026-05-04T10:30:00.1\" idx=\"1\"><p:pos x=\"1\" y=\"1\"/><p:text>old way</p:text></p:cm><p:cm authorId=\"0\" idx=\"2\"><p:text>answer</p:text><p:extLst><p:ext><p15:threadingInfo xmlns:p15=\"urn:y\"><p15:parentCm authorId=\"0\" idx=\"1\"/></p15:threadingInfo></p:ext></p:extLst></p:cm>")),
            ("ppt/comments/comment2.xml", Element("p188:cmLst", "<p188:cm id=\"{C1}\" authorId=\"{G}\" status=\"resolved\" created=\"2026-05-05T09:00:00\"><p188:replyLst><p188:reply id=\"{C2}\" authorId=\"{G}\" created=\"2026-05-06T09:00:00\"><p188:txBody>" + A("reply") + "</p188:txBody></p188:reply></p188:replyLst><p188:txBody>" + A("new way") + "</p188:txBody></p188:cm>", "xmlns:p188=\"urn:x\""))));
        Assert.Equal([("old way", "Anna Nowak", false, null, 1), ("answer", "Anna Nowak", false, 0, 1), ("reply", "Jan Lis", true, 3, 2), ("new way", "Jan Lis", true, null, 2)],
            document.Comments.Select(c => (c.Text, c.Author, c.IsResolved, c.ReplyTo, c.Page)));
        Same(document);
    }
}
