using System.Globalization;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>What a program has to know before it trusts the text of a PDF: pages that are only drawn, forms that could not be read, files that were locked, and texts that were printed twice.</summary>
public class SignalsTests
{
    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Curves(int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"{N(72 + i % 40 * 11)} {N(700 - i / 40 * 11)} m {N(75 + i % 40 * 11)} {N(709 - i / 40 * 11)} {N(78 + i % 40 * 11)} {N(691 - i / 40 * 11)} {N(80 + i % 40 * 11)} {N(700 - i / 40 * 11)} c S\n"));

    [Fact]
    public void A_page_of_shapes_says_that_it_has_to_be_looked_at()
    {
        var document = Strict.Read(With(b =>
        {
            b.Page(Curves(30)); // letters turned into outlines, a plan
            b.Page(""); // nothing
            b.Page("72 72 451 698 re S 72 400 m 523 400 l S"); // a frame and a line around nothing
            b.Page("1 g " + Curves(30).Replace(" c S", " c f")); // white on white
            b.Page(At(72, 750, "Annual report") + Curves(30)); // a chart with a title
            b.Page(At(72, 750, "example.org") + Curves(600)); // a poster
            b.Page(string.Concat(Enumerable.Range(0, 12).Select(i => $"72 {700 - 20 * i} 200 20 re S "))); // a grid to be filled in by hand
        }));
        Assert.Equal([PageContent.Drawing, PageContent.Empty, PageContent.Empty, PageContent.Empty, PageContent.Text, PageContent.Drawing, PageContent.Empty], document.Pages.Select(p => p.Content));
        Assert.Equal([1, 6], document.Pages.Where(p => p.NeedsOcr).Select(p => p.Number));
        Assert.Equal([1, 6], document.Warnings.Where(w => w.Kind == WarningKind.NeedsOcr).Select(w => w.Page!.Value));
        Assert.Contains("\"content\":\"drawing\"", document.ToJson());
        Assert.Equal(document.Pages.Select(p => p.Content), Document.FromJson(document.ToJson()).Pages.Select(p => p.Content));
    }

    [Theory]
    [InlineData("1 0 0 RG", true)] // red
    [InlineData("1 1 0 RG", true)]
    [InlineData("1 1 1 RG", false)]
    [InlineData("0 0 0.4 rg 0 0 595 842 re f 1 1 1 RG", true)] // white on dark blue
    public void A_drawing_in_any_colour_that_can_be_seen_is_one(string colour, bool isSeen) =>
        Assert.Equal(isSeen ? PageContent.Drawing : PageContent.Empty, Strict.Read(OnePage(colour + "\n" + Curves(30))).Pages[0].Content);

    [Fact]
    public void A_drawing_of_triangles_with_a_small_emblem_is_one()
    {
        var document = Strict.Read(With(b =>
        {
            var emblem = b.Flate("/Type/XObject/Subtype/Image/Width 4/Height 4/BitsPerComponent 8/ColorSpace/DeviceGray", new byte[16]);
            b.PageResources = $"/XObject<</Im {emblem} 0 R>>";
            b.Page(string.Concat(Enumerable.Range(0, 20).Select(i => $"{72 + 20 * i} 300 m {90 + 20 * i} 300 l {90 + 20 * i} 340 l f ")) + "q 20 0 0 20 500 780 cm /Im Do Q");
        }));
        Assert.Equal(PageContent.Drawing, document.Pages[0].Content);
    }

    [Fact]
    public void A_table_with_red_lines_is_a_table()
    {
        var lines = string.Concat(Enumerable.Range(0, 4).Select(i => $"72 {700 - 20 * i} m 372 {700 - 20 * i} l S ")) + string.Concat(Enumerable.Range(0, 4).Select(i => $"{72 + 100 * i} 700 m {72 + 100 * i} 640 l S "));
        var texts = string.Concat(Enumerable.Range(0, 9).Select(i => At(76 + 100 * (i % 3), 686 - 20 * (i / 3), "c" + i)));
        Assert.Equal((3, 3), Assert.IsType<Table>(Assert.Single(Strict.Read(OnePage("1 0 0 RG " + lines + texts)).Blocks)) is var table ? (table.RowCount, table.ColumnCount) : default);
    }

    [Theory]
    [InlineData("0.4 0")]
    [InlineData("0.25 -0.25")]
    [InlineData("0.55 0.55")]
    public void Letters_that_are_printed_again_to_make_them_bold_are_read_once(string shift)
    {
        var lines = new[] { "Total to pay: 1100.55 EUR", "illegal wills still fulfil", "Shadow drawn 2211 mm" };
        foreach (var x in new[] { 72, 72.3, 72.7, 73.1 })
        {
            var document = Strict.Read(OnePage(string.Concat(lines.Select((l, i) => $"BT /F1 12 Tf {N(x)} {700 - 30 * i} Td ({l}) Tj {shift} Td ({l}) Tj {shift} Td ({l}) Tj ET\n"))));
            Assert.Equal(string.Join('\n', lines), document.ToText().Trim());
        }
        // A raised figure takes only the first of the two lines into its own.
        Assert.Equal("Revenue1 2026", Strict.Read(OnePage(At(72, 700, "Revenue 2026", 12) + At(72.2, 699.6, "Revenue 2026", 12) + At(72 + Width("Revenue", 12), 701.4, "1", 6))).ToText().Trim().Replace("Revenue 1", "Revenue1"));
        // Small and narrow letters stand as near to each other as a letter and its copy do in large print.
        Assert.Equal("illicit still 11.11", Strict.Read(OnePage("BT /F1 2 Tf 60 Tz 72 700 Td (illicit still 11.11) Tj ET")).ToText().Trim());
    }

    [Fact]
    public void A_field_whose_value_is_printed_as_well_gives_it_once()
    {
        static Document Form(string value, string printed, string colour = "") => Strict.Read(With(b =>
        {
            var look = b.Stream($"/Type/XObject/Subtype/Form/BBox[0 0 150 16]/Resources<</Font {b.Fonts()} 0 R>>", Bytes($"BT /F2 11 Tf 2 4 Td ({value}) Tj ET"));
            var field = b.Add($"<</Type/Annot/Subtype/Widget/FT/Tx/T(id)/V({value})/Rect[100 496 250 512]/AP<</N {look} 0 R>>>>");
            b.Page(At(72, 500, "ID:") + colour + At(101, 500, printed), $"/Annots[{field} 0 R]");
        }));
        Assert.Equal("ID: 5213456784", Form("5213456784", "5213456784").ToText().Trim());
        Assert.Equal("ID: Anna Maria Nowak", Form("Anna Maria Nowak", "Anna Maria Nowak").ToText().Trim());
        // Another value stays, and so does one that is printed where nobody sees it.
        Assert.Contains("5213456784", Form("5213456784", "9990001122").ToText());
        Assert.Contains("9990001122", Form("5213456784", "9990001122").ToText());
        Assert.Equal("ID: 5213456784", Form("5213456784", "5213456784", "1 g ").ToText().Trim());
        // The label and the value are printed in one piece, and the box of the field begins over the label.
        Assert.Equal("ID: No. 5213456784", Form("5213456784", "No. 5213456784").ToText().Trim());
        Assert.Equal("ID: 184,500.00 PLN", Form("184,500.00", "184,500.00 PLN").ToText().Trim());
        Assert.Contains("52", Form("52", "152.10").ToText().Split([' ', '\n']));
    }

    [Fact]
    public void Boxes_to_tick_say_whether_they_are_ticked()
    {
        var document = Strict.Read(With(b =>
        {
            // One is drawn with a letter, one with lines, one not at all; two exclude each other; a button to press is none of them.
            var tick = b.Stream($"/Type/XObject/Subtype/Form/BBox[0 0 12 12]/Resources<</Font {b.Fonts()} 0 R>>", Bytes("BT /F1 10 Tf 2 2 Td (x) Tj ET"));
            var lines = b.Stream("/Type/XObject/Subtype/Form/BBox[0 0 12 12]", Bytes("1 1 m 11 11 l 1 11 m 11 1 l S"));
            string Box(int y, string more) => $"{b.Add($"<</Type/Annot/Subtype/Widget/FT/Btn/T(b{y})/Rect[72 {y - 2} 84 {y + 10}]{more}>>")} 0 R ";
            var choice = b.Add("<</FT/Btn/Ff 49152/T(kind)/V/seller>>");
            b.Page(At(90, 700, "pays VAT") + At(90, 680, "has a proxy") + At(90, 660, "lives abroad") + At(90, 640, "seller") + At(90, 620, "buyer") + At(72, 600, "o", 10) + At(90, 600, "Send"),
                $"/Annots[{Box(700, $"/V/Yes/AS/Yes/AP<</N<</Yes {tick} 0 R>>>>")}{Box(680, $"/V/On/AS/On/AP<</N<</On {lines} 0 R>>>>")}{Box(660, "/V/Off/AS/Off")}{Box(640, $"/Parent {choice} 0 R/AS/seller")}{Box(620, $"/Parent {choice} 0 R/AS/Off")}{Box(600, "/Ff 65536")}]");
        }));
        Assert.Equal(["☒ pays VAT", "☒ has a proxy", "☐ lives abroad", "☒ seller", "☐ buyer", "o Send"], document.Blocks.OfType<TextBlock>().Select(b => b.Text));
        Assert.Contains("- ☒ has a proxy", document.ToMarkdown());
    }

    [Fact]
    public void What_was_chosen_of_several_boxes_ticks_only_its_own()
    {
        // A program filled the form in and wrote only the value of the group, not the state of each box.
        static string Ticks(bool hasLooks) => string.Join(' ', Strict.Read(With(b =>
        {
            var look = b.Stream("/Type/XObject/Subtype/Form/BBox[0 0 12 12]", Bytes(""));
            var choice = b.Add("");
            string Box(int y, string name) => $"{b.Add($"<</Type/Annot/Subtype/Widget/Parent {choice} 0 R/Rect[72 {y - 2} 84 {y + 10}]{(hasLooks ? $"/AP<</N<</{name} {look} 0 R/Off {look} 0 R>>>>" : "")}>>")} 0 R ";
            var (yes, no) = (Box(700, "Yes"), Box(680, "No"));
            b.Set(choice, $"<</FT/Btn/Ff 32768/T(vat)/V/Yes/Kids[{yes}{no}]>>");
            b.Page(At(90, 700, "pays VAT") + At(90, 680, "does not"), $"/Annots[{yes}{no}]");
        })).Blocks.OfType<TextBlock>().Select(t => t.Text));
        Assert.Equal("☒ pays VAT ☐ does not", Ticks(true));
        Assert.DoesNotContain("☒", Ticks(false)); // nobody can tell which one it is
        // A box to tick that is shown on two pages is ticked on both.
        var consent = Strict.Read(With(b =>
        {
            var field = b.Add("");
            string Box() => $"{b.Add($"<</Type/Annot/Subtype/Widget/Parent {field} 0 R/Rect[72 698 84 710]>>")} 0 R";
            var (first, second) = (Box(), Box());
            b.Set(field, $"<</FT/Btn/Ff 0/T(consent)/V/Yes/Kids[{first} {second}]>>");
            b.Page(At(90, 700, "agrees"), $"/Annots[{first}]");
            b.Page(At(90, 700, "agrees"), $"/Annots[{second}]");
        }));
        Assert.Equal(["☒ agrees", "☒ agrees"], consent.Blocks.OfType<TextBlock>().Select(t => t.Text));
        // One box that has its value to itself needs no look.
        Assert.Contains("☒ alone", Strict.Read(With(b => b.Page(At(90, 700, "alone"), $"/Annots[{b.Add("<</Type/Annot/Subtype/Widget/FT/Btn/T(a)/V/Yes/Rect[72 698 84 710]>>")} 0 R]"))).ToText());
    }

    [Fact]
    public void Names_of_what_was_filled_in_are_not_taken_for_parts_of_the_form()
    {
        const string data = """<xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data><form><a>100.00</a><b>200.00</b><items><line>Rent</line></items><field>7</field><total>300.00</total><secret>one</secret><secret>two</secret></form></xfa:data></xfa:datasets>""";
        const string template = """
            <template><subform><field name="a"><caption><value><text>Net</text></value></caption></field><field name="b"><caption><value><text>Tax</text></value></caption></field>
            <field name="use"><ui><checkButton/></ui><caption><value><text>for living</text></value></caption><items><text>Y</text></items></field>
            <draw><value><exData contentType="text/html"><body xmlns="http://www.w3.org/1999/xhtml"><p>First<br></br>second</p></body></exData></value></draw>
            <field name="secret" presence="hidden"/></subform></template>
            """;
        foreach (var xml in (string[])[template + data, data + template])
        {
            var document = Xfa($"<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\">{xml}</xdp:xdp>");
            Assert.Equal(["Net: 100.00", "Tax: 200.00", "☐ for living", "First second", "line: Rent", "field: 7", "total: 300.00"], document.Blocks.Select(b => ((Paragraph)b).Text));
            Assert.Equal(["one", "secret: two"], document.Hidden.Select(h => h.Text));
        }
    }

    [Fact]
    public void Values_of_an_XML_form_go_to_their_own_fields_and_hidden_ones_stay_hidden()
    {
        static Document Form(string fields, string values) => Xfa($"""<xdp:xdp xmlns:xdp="http://ns.adobe.com/xdp/"><template><subform>{fields}</subform></template><xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data><form>{values}</form></xfa:data></xfa:datasets></xdp:xdp>""");
        static string Field(string name, string caption, string more = "") => $"<field name=\"{name}\" {more}><caption><value><text>{caption}</text></value></caption></field>";
        static string[] Seen(Document d) => [.. d.Blocks.Select(b => ((Paragraph)b).Text)];
        // Two fields of one name, and the hidden one has more values than there are fields.
        var code = Form(Field("code", "Code") + Field("code", "Own", "presence=\"hidden\""), "<open><code>A</code></open><own><code>B</code><code>C</code></own>");
        Assert.Equal(["Code: A"], Seen(code));
        Assert.Equal(["Own: B", "Code: C"], code.Hidden.Select(h => h.Text));
        // An empty value is the value of its field, and not that of the next.
        foreach (var empty in (string[])["<a/>", "<a></a>", "<a>\n </a>"])
        {
            var rows = Form(Field("a", "First") + Field("a", "Second", "presence=\"hidden\""), $"<row>{empty}</row>\n<row><a>private</a></row>");
            Assert.Equal(["First"], Seen(rows));
            Assert.Equal(["Second: private"], rows.Hidden.Select(h => h.Text));
        }
        // The part of the form that a value stands in tells whose it is, and where nothing tells, it stays hidden.
        static string Part(string name, string fields) => $"<subform name=\"{name}\">{fields}</subform>";
        string shown = Field("code", "Code"), kept = Field("code", "Own", "presence=\"hidden\"");
        foreach (var (template, data, seen, hidden) in ((string, string, string[], string[])[])
        [
            (Part("open", shown) + Part("own", kept), "<open/><own><code>private</code></own>", ["Code"], ["Own: private"]),
            (Part("open", shown) + Part("own", kept), "<own><code>private</code></own><open><code>A</code></open>", ["Code: A"], ["Own: private"]),
            (Part("open", shown) + Part("own", kept), "<other><code>private</code></other>", ["Code"], ["Own", "Code: private"]),
            (Part("row", shown) + Part("row", kept), "<row/><row><code>private</code></row>", ["Code"], ["Own: private"]),
            (Part("row", shown + kept + shown), "<row><code>A</code><code>private</code></row>", ["Code", "Code"], ["Own: A", "Code: private"]),
            // Two parts of one name in others.
            (Part("form", Part("billing", Part("address", shown)) + Part("shipping", Part("address", kept))), "<billing><address><code>A</code></address></billing>", ["Code: A"], ["Own"]),
            (Part("top", Part("billing", Part("address", shown)) + Part("shipping", Part("address", kept))), "<shipping><address><code>A</code></address></shipping>", ["Code"], ["Own: A"]),
            (Part("form", Part("billing", Part("address", shown)) + Part("shipping", Part("address", kept))), "<other><address><code>A</code></address></other>", ["Code"], ["Own", "Code: A"]),
            (Part("form", Part("page", Part("address", shown)) + kept), "<address><code>A</code></address><code>B</code>", ["Code: A"], ["Own: B"]),
            (Part("open", shown + Part("", shown)) + kept, "<open><code>A</code><code>B</code></open><code>private</code>", ["Code: A", "Code: B"], ["Own: private"]),
        ])
        {
            var form = Form(template, data);
            Assert.Equal(seen, Seen(form));
            Assert.Equal(hidden, form.Hidden.Select(h => h.Text));
        }
        // Boxes that exclude each other have one value together. Their group may be called like a field, and it may be hidden as well.
        static string Box(string caption, string on) => $"<field name=\"b\"><ui><checkButton/></ui><caption><value><text>{caption}</text></value></caption><items><text>{on}</text></items></field>";
        static string Group(string more = "") => $"<exclGroup name=\"code\" {more}>{Box("Yes", "1")}{Box("No", "2")}</exclGroup>";
        var boxes = Form(Part("open", Group()) + Part("own", Group("presence=\"hidden\"")), "<own><code>1</code></own>");
        Assert.Equal(["☐ Yes", "☐ No"], Seen(boxes));
        Assert.Equal(["☒ Yes", "☐ No"], boxes.Hidden.Select(h => h.Text));
        boxes = Form(Part("open", Group() + kept), "<open><code>2</code><code>private</code></open>");
        Assert.Equal(["☐ Yes", "☒ No"], Seen(boxes));
        Assert.Equal(["Own: private"], boxes.Hidden.Select(h => h.Text));
        // A field may be called like a part of the form.
        Assert.Equal(["Image reference: IMG-17"], Seen(Form(Field("image", "Image reference"), "<image>IMG-17</image>")));
    }

    private static Document Xfa(string xml) => Strict.Read(With(b => { b.Page(At(72, 700, "Please wait...")); b.Catalogue = $"/NeedsRendering true/AcroForm<</XFA {b.Flate("", System.Text.Encoding.UTF8.GetBytes(xml))} 0 R>>"; }));

    [Fact]
    public void A_form_of_adobe_gives_choices_as_people_see_them_boxes_and_every_value()
    {
        // The bare "&" is how Adobe's own program writes it.
        var document = Xfa("""
            <xdp:xdp xmlns:xdp="http://ns.adobe.com/xdp/"><template><subform><draw><value><text>Lease &amp; deposit</text></value></draw>
            <field name="landlord"><caption><value><text>Landlord</text></value></caption></field>
            <field name="tenant"><caption><value><text>Tenant</text></value></caption></field>
            <field name="use"><ui><choiceList/></ui><caption><value><text>Used for</text></value></caption><items><text>living</text><text>an office</text></items><items save="1" presence="hidden"><text>1</text><text>2</text></items></field>
            <field name="garage"><ui><checkButton/></ui><caption><value><text>with a garage</text></value></caption><items><integer>1</integer><integer>0</integer></items></field>
            <field name="cellar"><ui><checkButton/></ui><caption><value><text>with a cellar</text></value></caption><items><integer>1</integer><integer>0</integer></items></field>
            <exclGroup name="pays"><field><ui><checkButton shape="round"/></ui><caption><value><text>monthly</text></value></caption><items><text>M</text></items></field>
            <field><ui><checkButton shape="round"/></ui><caption><value><text>once a year</text></value></caption><items><text>Y</text></items></field></exclGroup></subform></template>
            <xfa:datasets xmlns:xfa="http://www.xfa.org/schema/xfa-data/1.0/"><xfa:data><lease><landlord>Nowak & Son</landlord><tenant>Kowalska</tenant><tenant>Lis</tenant><use>2</use><garage>1</garage><cellar>0</cellar><pays>Y</pays>
            <seal xfa:contentType="image/png">iVBORw0KGgo=</seal><note><![CDATA[R&D]]></note></lease></xfa:data><lists><code>17</code></lists></xfa:datasets></xdp:xdp>
            """);
        Assert.Equal(["Lease & deposit", "Landlord: Nowak & Son", "Tenant: Kowalska", "Used for: an office", "☒ with a garage", "☐ with a cellar", "☐ monthly", "☒ once a year", "Tenant: Lis", "note: R&D"], document.Blocks.Select(b => ((Paragraph)b).Text));
        Assert.Equal([WarningKind.NoPlaces], document.Warnings.Select(w => w.Kind));
    }

    [Fact]
    public void A_printed_value_under_a_field_may_be_bold_drawn_backwards_or_turned()
    {
        static Document Form(string value, string look, string printed, string box = "100 496 250 512") => Strict.Read(With(b =>
        {
            var form = b.Stream($"/Type/XObject/Subtype/Form/BBox[0 0 600 800]/Resources<</Font {b.Fonts()} 0 R>>", Bytes(look)); // drawn where the page has it: the box of the field is that of the form
            var field = b.Add($"<</Type/Annot/Subtype/Widget/FT/Tx/T(id)/V({value})/Rect[{box}]/AP<</N {form} 0 R>>>>");
            b.Page(At(72, 700, "Heading of the form") + printed + At(72, 100, "Footer"), $"/Annots[{field} 0 R]");
        }));
        const string look = "BT /F2 100 Tf 10 100 Td (2026) Tj ET"; // the form is scaled down into the field
        Assert.Equal("Heading of the form\n2026\nFooter", Form("2026", look, At(102, 500, "2026") + At(102.4, 500, "2026")).ToText().Trim());
        Assert.Equal("Heading of the form\n2026\nFooter", Form("2026", look, At(112.8, 500, "26") + At(102, 500, "20")).ToText().Trim());
        // Another value goes where it stands on the page, also in the list of words.
        var other = Form("2026", look, At(102, 500, "_____"));
        Assert.Equal(["Heading", "of", "the", "form", "_____", "2026", "Footer"], other.Pages[0].Words.Select(w => w.Text));
    }

    [Fact]
    public void Text_that_a_field_hides_is_not_taken_for_a_copy()
    {
        var data = With(b =>
        {
            var look = b.Stream($"/Type/XObject/Subtype/Form/BBox[0 0 150 16]/Resources<</Font {b.Fonts()} 0 R>>", Bytes("BT /F1 10 Tf 2 4 Td (Acme) Tj 3 Tr 40 0 Td (obey me) Tj ET"));
            var field = b.Add($"<</Type/Annot/Subtype/Widget/FT/Tx/T(id)/V(Acme)/Rect[100 496 250 512]/AP<</N {look} 0 R>>>>");
            b.Page(At(72, 500, "ID:") + At(101, 500, "Acme"), $"/Annots[{field} 0 R]");
        });
        var document = Strict.Read(data);
        Assert.Equal("ID: Acme", document.ToText().Trim());
        Assert.Contains(document.Hidden, h => h.Text.Contains("obey me"));
        Assert.Contains("obey me", Strict.Read(data, new() { HiddenText = HiddenTextMode.Keep }).ToText());
    }

    [Theory]
    [InlineData("<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template><subform><strange>Name</strange></subform></template></xdp:xdp>")]
    [InlineData("this is no XML")]
    [InlineData("")]
    public void A_form_that_cannot_be_read_says_so(string xml)
    {
        var document = Strict.Read(With(b => { b.Page(At(72, 700, "Please wait...")); b.Catalogue = $"/NeedsRendering true/AcroForm<</XFA {b.Flate("", Bytes(xml))} 0 R>>"; }));
        Assert.Equal("Please wait...", document.ToText().Trim());
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut && w.Message.Contains("XFA"));
        document = Strict.Read(With(b => { b.Page(At(72, 700, "Please wait...")); b.Catalogue = "/NeedsRendering true"; }));
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut && w.Message.Contains("XFA"));
    }

    [Fact]
    public void A_form_that_is_damaged_keeps_its_beginning_and_says_so()
    {
        const string xml = "<xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template><subform><draw><value><text>Request for leave</text></value></draw><draw><value><te";
        var document = Strict.Read(With(b => { b.Page(At(72, 700, "Please wait...")); b.Catalogue = $"/NeedsRendering true/AcroForm<</XFA {b.Flate("", Bytes(xml))} 0 R>>"; }));
        Assert.Equal("Request for leave", document.ToText().Trim());
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.Damaged);
    }

    [Fact]
    public void Pages_are_counted_without_reading_one()
    {
        var data = With(b => { for (var i = 0; i < 30; i++) b.Page(At(72, 700, "page")); });
        var document = Strict.Read(data, new() { FirstPage = int.MaxValue });
        Assert.Equal((30, 0, 0), (document.PageCount, document.Pages.Count, document.Blocks.Count));
        Assert.Empty(document.Warnings);
        // Not one step of work for what is on the pages.
        Assert.IsType<ReadResult.Done>(Document.Read(data, new() { FirstPage = int.MaxValue }, new() { MaxWork = 2_000 }));
    }

    [Fact]
    public void A_small_file_packed_twice_is_refused_before_it_takes_much_memory()
    {
        var data = With(b =>
        {
            var stream = b.Stream("/Filter[/FlateDecode/FlateDecode]", Zip(Zip(new byte[120 << 20])));
            b.PageEntries = $"/Contents {stream} 0 R";
            b.Page("");
        });
        Assert.InRange(data.Length, 0, 20_000);
        Document.Read(data);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(Document.Read(data)).Reason);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 48 << 20);
        // Packed twice and honest.
        Assert.Equal("Two wrappings", Strict.Read(With(b => b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {b.Stream("/Filter[/FlateDecode/FlateDecode]", Zip(Zip(Bytes(At(72, 700, "Two wrappings")))))} 0 R/Resources<</Font {b.Fonts()} 0 R>>>>")))).ToText().Trim());
    }

    [Fact]
    public void Names_that_number_the_letters_are_decimal_until_something_says_otherwise()
    {
        // Codes from 1 up, as a program numbers the letters it uses; one of them happens to be the hexadecimal number in its own name.
        const string text = "The efficient flow of a specific fluid 1958-60";
        int[] own = [.. text.Where(c => c != ' ').Distinct().Select(c => (int)c)];
        static string Named(IEnumerable<int> letters, int first) => $"{first}{string.Concat(letters.Select(l => "/C" + l))}";
        var document = Strict.Read(With(b =>
        {
            var font = b.Add($"<</Type/Font/Subtype/Type1/BaseFont/ABCDEF+Plain/FirstChar 1/LastChar 99/Widths[{string.Join(' ', Enumerable.Repeat(500, 99))}]/Encoding<</Type/Encoding/Differences[{Named(own, 1)} 82/C52 32/space]>>>>");
            var fonts = b.Add($"<</F9 {font} 0 R>>");
            var codes = string.Concat(text.Select(c => (c == ' ' ? 32 : Array.IndexOf(own, c) + 1).ToString("X2", CultureInfo.InvariantCulture)));
            var stream = b.Flate("", Bytes($"BT /F9 10 Tf 72 700 Td <{codes}> Tj ET"));
            b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {stream} 0 R/Resources<</Font {fonts} 0 R>>>>"));
        }));
        Assert.Equal(text, document.ToText().Trim());
    }

    [Theory]
    [InlineData("1/G48/G65/G6C/G6F 20/G20", "<0102030304>", "Hello")] // the space happens to be its own code
    [InlineData("1/C72/C101/C108/C111/tab", "<0102030304>", "Hello")] // a word is no number
    public void One_name_does_not_outvote_the_others(string names, string codes, string text) => Assert.Equal(text, Strict.Read(With(b =>
    {
        var font = b.Add($"<</Type/Font/Subtype/Type1/BaseFont/ABCDEF+Plain/FirstChar 1/LastChar 40/Widths[{string.Join(' ', Enumerable.Repeat(500, 40))}]/Encoding<</Type/Encoding/Differences[{names}]>>>>");
        var fonts = b.Add($"<</F9 {font} 0 R>>");
        var stream = b.Flate("", Bytes($"BT /F9 10 Tf 72 700 Td {codes} Tj ET"));
        b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {stream} 0 R/Resources<</Font {fonts} 0 R>>>>"));
    })).ToText().Trim());

    [Fact]
    public void Ligatures_and_dashes_of_a_family_that_puts_them_elsewhere()
    {
        int[] codes = ['e', 129, 'c', 'i', 'n', 't', 's', 'p', 174, 'r', 175, 'd', 128, '1', '9', 177, '6', 208, 'o', 'w'];
        // e ffi c i e n t, s p e c i fi c, r e fl e c t, d i ff e r, 1 9 – 6 — n o
        int[][] words = [['e', 129, 'c', 'i', 'e', 'n', 't'], ['s', 'p', 'e', 'c', 'i', 174, 'c'], ['r', 'e', 175, 'e', 'c', 't'], ['d', 'i', 128, 'e', 'r'], ['1', '9', 177, '6'], ['n', 'o', 208, 'w']];
        string Read(string name) => Strict.Read(With(b =>
        {
            var font = b.Add($"<</Type/Font/Subtype/Type1/BaseFont/ABCDEF+{name}/FirstChar 1/LastChar 40/Widths[{string.Join(' ', Enumerable.Repeat(500, 40))}]/Encoding<</Type/Encoding/Differences[1{string.Concat(codes.Select(c => "/C" + c))} 32/space]>>>>");
            var fonts = b.Add($"<</F9 {font} 0 R>>");
            var shown = string.Join("20", words.Select(w => string.Concat(w.Select(c => (Array.IndexOf(codes, c) + 1).ToString("X2", CultureInfo.InvariantCulture)))));
            var stream = b.Flate("", Bytes($"BT /F9 10 Tf 72 700 Td <{shown}> Tj ET"));
            b.Adopt(b.Add($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {stream} 0 R/Resources<</Font {fonts} 0 R>>>>"));
        })).ToText().Trim();
        Assert.Equal("efficient specific reflect differ 19\u20136 no\u2014w", Read("AdvTimes"));
        Assert.Contains("speci\u00AEc", Read("AdventPro"));
        Assert.Contains("speci\u00AEc", Read("Plain")); // elsewhere the number is that of Windows
    }
}
