using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

public class OdtTests
{
    [Fact]
    public void Headings_paragraphs_and_white_space()
    {
        var document = Read(Odt("<text:h text:outline-level=\"2\">A  head</text:h><text:p>one\n  two<text:s text:c=\"3\"/>three<text:tab/>four <text:span text:style-name=\"B\"> five</text:span></text:p>",
            "<style:style style:name=\"B\" style:family=\"text\"><style:text-properties fo:font-weight=\"bold\"/></style:style>"));
        Assert.Equal(("A head", 2), (((Heading)document.Blocks[0]).Text, ((Heading)document.Blocks[0]).Level));
        var text = (Paragraph)document.Blocks[1];
        Assert.Equal("one two   three\tfour five", text.Text);
        Assert.Equal(new TextSpan(21, 4, TextStyle.Bold), Assert.Single(text.Spans));
    }

    [Fact]
    public void Lists_are_numbered_and_go_on_when_told_to()
    {
        const string style = "<text:list-style style:name=\"L\"><text:list-level-style-number text:level=\"1\" style:num-format=\"1\" style:num-suffix=\".\"/><text:list-level-style-number text:level=\"2\" style:num-format=\"a\" style:num-suffix=\")\" text:display-levels=\"2\"/></text:list-style>";
        static string Item(string inner) => $"<text:list-item>{inner}</text:list-item>";
        var document = Read(Odt("<text:list text:style-name=\"L\">" + Item("<text:p>a</text:p><text:p>more</text:p><text:list>" + Item("<text:p>b</text:p>") + "</text:list>") + Item("<text:p>c</text:p>") + "</text:list>"
            + "<text:list text:style-name=\"L\" text:continue-numbering=\"true\">" + Item("<text:p>d</text:p>") + "</text:list><text:list text:style-name=\"L\">" + Item("<text:p>e</text:p>") + "</text:list>", style));
        Assert.Equal(["1.", "", "1.a)", "2.", "3.", "1."], document.Blocks.Select(b => (b as ListItem)?.Marker ?? ""));
    }

    [Fact]
    public void Notes_comments_links_and_hidden_text()
    {
        var document = Read(Odt("<text:p>x<text:note text:note-class=\"footnote\"><text:note-citation>1</text:note-citation><text:note-body><text:p>a note</text:p></text:note-body></text:note> <text:a xlink:href=\"https://example.com/\">site</text:a>"
            + "<office:annotation><dc:creator>B</dc:creator><text:p>a remark</text:p></office:annotation><text:span text:style-name=\"H\">secret</text:span></text:p>",
            "<style:style style:name=\"H\" style:family=\"text\"><style:text-properties text:display=\"none\"/></style:style>"));
        Assert.Equal([(BlockRole.Body, "x1 site"), (BlockRole.Footnote, "1 a note"), (BlockRole.Comment, "a remark")], document.Blocks.Select(b => (b.Role, ((Paragraph)b).Text)));
        Assert.Equal("https://example.com/", ((Paragraph)document.Blocks[0]).Spans[^1].Link);
        Assert.Equal("secret", document.Hidden[0].Text);
    }

    [Fact]
    public void Tables_keep_merged_cells_and_repeats_cost_what_they_cost()
    {
        const string cell = "<table:table-cell><text:p>x</text:p></table:table-cell>";
        var table = Assert.IsType<Table>(Assert.Single(Read(Odt("<table:table><table:table-header-rows><table:table-row><table:table-cell table:number-columns-spanned=\"2\"><text:p>wide</text:p></table:table-cell><table:covered-table-cell/></table:table-row></table:table-header-rows><table:table-row>"
            + cell + cell + "</table:table-row></table:table>")).Blocks));
        Assert.Equal((2, 2, 1, 2), (table.RowCount, table.ColumnCount, table.HeaderRows, table.Cells[0].ColumnSpan));
        Assert.Equal(ReadRejection.TooLarge, Refused(Odt("<table:table><table:table-row table:number-rows-repeated=\"1000000\"><table:table-cell table:number-columns-repeated=\"16000\"><text:p>swell</text:p></table:table-cell></table:table-row></table:table>")).Reason);
    }

    [Fact]
    public void An_encrypted_file_is_told_apart() => Assert.Equal(ReadRejection.Password, Refused(Odt("", "", ("META-INF/manifest.xml",
        "<manifest:manifest xmlns:manifest=\"m\"><manifest:file-entry manifest:full-path=\"content.xml\"><manifest:encryption-data/></manifest:file-entry></manifest:manifest>"))).Reason);

    [Fact]
    public void What_hangs_in_hidden_text_is_hidden_with_it()
    {
        const string note = "<text:note><text:note-citation>1</text:note-citation><text:note-body><text:p>quiet note</text:p></text:note-body></text:note>";
        var document = Read(Odt($"<text:p>seen<text:span text:style-name=\"H\">secret{note}<draw:frame><draw:text-box><text:p>quiet box</text:p></draw:text-box></draw:frame></text:span></text:p>",
            "<style:style style:name=\"H\" style:family=\"text\"><style:text-properties text:display=\"none\"/></style:style>"));
        Assert.Equal("seen", ((Paragraph)Assert.Single(document.Blocks)).Text);
        Assert.Equal(["quiet box", "quiet note", "secret"], document.Hidden.Select(h => h.Text.Replace("1 ", "")).Order());
    }

    [Fact]
    public void Fields_say_whether_they_hide_something()
    {
        var document = Read(Odt("<text:p>a <text:hidden-text text:is-hidden=\"false\" text:string-value=\"shown\">shown</text:hidden-text></text:p><text:p>b<text:hidden-text text:is-hidden=\"true\" text:string-value=\"one\"/></text:p>"
            + "<text:p>two<text:hidden-paragraph text:is-hidden=\"true\"/> words</text:p><text:p>c<text:hidden-paragraph text:is-hidden=\"false\"/></text:p><text:p>d<text:variable-set text:display=\"none\">three</text:variable-set></text:p>"
            + "<text:section text:display=\"condition\" text:is-hidden=\"true\"><text:p>four</text:p></text:section>"));
        Assert.Equal(["a shown", "b", "c", "d"], document.Blocks.Select(b => ((Paragraph)b).Text));
        Assert.Equal(["one", "two words", "three", "four"], document.Hidden.Select(h => h.Text));
    }

    [Fact]
    public void A_very_long_paragraph_is_read_in_one_go()
    {
        var text = ((Paragraph)Assert.Single(Read(Odt("<text:p>" + string.Concat(Enumerable.Repeat("word  \n", 1_000_000)) + "</text:p>")).Blocks)).Text;
        Assert.Equal(5_000_000 - 1, text.Length);
    }
}
