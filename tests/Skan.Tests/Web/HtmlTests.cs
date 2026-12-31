using System.Diagnostics;
using System.Text;
using Skan.Reading;

namespace Skan.Tests.Web;

public class HtmlTests
{
    static HtmlTests() => Readers.Strict = true;

    private static Document Read(string html, ReadOptions? options = null) =>
        Assert.IsType<ReadResult.Done>(Document.Read(Encoding.UTF8.GetBytes(html), (options ?? new()) with { FileName = "page.html" })).Document;

    private static string Markdown(string html) => Read(html).ToMarkdown().TrimEnd('\n');

    [Theory]
    [InlineData("<h1>Title</h1><p>One<p>Two <b>bold</b> end", "# Title\n\nOne\n\nTwo **bold** end")]
    [InlineData("a &lt; b &amp;&nbsp;c &lstrok;&oacute;d&zacute; &#321;&#x20AC;&#128; &copy2 &notit; &unknown; & x", "a < b & c łódź Ł€€ ©2 ¬it; &unknown; & x")]
    [InlineData("<ul><li>one<li>two<ol type=a start=3><li>x<li value=7>y</ol><li>three</ul>", "- one\n- two\n    - c. x\n    - g. y\n- three")]
    [InlineData("<ol><li><p>first</p><p>more</p></li><li>second</li></ol>after", "1. first  \nmore\n2. second\n\nafter")]
    [InlineData("<pre>\n a\n   b &lt;\n</pre>", "```\n a\n   b <\n```")]
    [InlineData("one<br>two<br><br>three", "one  \ntwo\n\nthree")]
    [InlineData("<p>a <a href='https://example.com/x?a=1&amp;b=2'>link</a> <a href='javascript:alert(1)'>no</a> <a href=\"mailto:a@example.com\">mail</a>", "a [link](https://example.com/x?a=1&b=2) no [mail](mailto:a@example.com)")]
    [InlineData("art. 109<sup>2</sup> H<sub>2</sub>O", "art. 109² H₂O")]
    [InlineData("<h3>1)</h3><div>the first point</div><h3>§ 2.</h3><div>text</div>", "1) the first point\n\n### § 2.\n\ntext")]
    [InlineData("<b><p>one</b> two</p><i>three", "**one** two\n\n*three*")]
    [InlineData("x<!-- > -->y<!-->z<!--->w<!x>v<?php echo 1 ?>u</3>t", "xyzwvut")]
    [InlineData("write to <anna@example.com> now, 3 < 4 <", "write to &lt;anna@example.com> now, 3 < 4 <")]
    [InlineData("<script>if (a < b) document.write('<p>no</p>')</script><style>p{color:red}</style>yes", "yes")]
    [InlineData("<title>T</title><textarea>a <b> c</textarea>", "a &lt;b> c")]
    [InlineData("<nav><a href=/x>Home</a></nav><main>text</main><footer>foot</footer>", "Home\n\ntext\n\nfoot")]
    [InlineData("<p>text <img alt='A chart'> more</p><img width=1 height=1>", "text more\n\n![A chart]()")]
    [InlineData("<select><option>a<option>b</select>", "a b")]
    public void Pages(string html, string markdown) => Assert.Equal(markdown, Markdown(html));

    [Fact]
    public void A_table_keeps_merged_cells_headers_and_caption()
    {
        var table = Assert.IsType<Table>(Assert.Single(Read("""
            <table><caption>Prices</caption><thead><tr><th colspan=2>Goods<th>Price</thead>
            <tr><td rowspan=2>Fruit<td>apple<td>1 <b>zł</b><tr><td>pear<td>2</tr></table>
            """).Blocks));
        Assert.Equal(("Prices", 1, 3, 3), (table.Name, table.HeaderRows, table.RowCount, table.ColumnCount));
        Assert.Equal("Goods", table[0, 1]!.Text);
        Assert.Equal("Fruit", table[2, 0]!.Text);
        Assert.Equal("pear", table[2, 1]!.Text);
        Assert.Equal(new TextSpan(2, 2, TextStyle.Bold), Assert.Single(table[1, 2]!.Spans));
    }

    [Fact]
    public void Columns_in_which_no_cell_begins_are_left_out()
    {
        var table = Assert.IsType<Table>(Assert.Single(Read("<table><tr><td colspan=3>a<td colspan=2>b<tr><td colspan=3>c<td colspan=2>d</table>").Blocks));
        Assert.Equal((2, "d", 1), (table.ColumnCount, table[1, 1]!.Text, table[1, 1]!.ColumnSpan));
    }

    [Fact]
    public void A_table_that_lays_out_the_page_is_taken_apart()
    {
        var blocks = Read("<table width=600><tr><td><h1>News</h1><p>Hello</p></td></tr><tr><td><table><tr><td>Item</td><td>2</td></tr><tr><td>Other</td><td>3</td></tr></table></td></tr></table>").Blocks;
        Assert.Collection(blocks, b => Assert.Equal("News", Assert.IsType<Heading>(b).Text), b => Assert.IsType<Paragraph>(b), b => Assert.Equal("3", Assert.IsType<Table>(b)[1, 1]!.Text));
    }

    [Theory]
    [InlineData("<p hidden>SECRET</p>", HiddenReason.Marked)]
    [InlineData("<div style='display:none'><table><tr><td>SECRET</table></div>", HiddenReason.Marked)]
    [InlineData("<div style='visibility: hidden'>SECRET</div>", HiddenReason.Marked)]
    [InlineData("<span style='font-size:0px'>SECRET</span>", HiddenReason.TooSmall)]
    [InlineData("<span style='opacity:0'>SECRET</span>", HiddenReason.Invisible)]
    [InlineData("<span style='color:#fff'>SECRET</span>", HiddenReason.SameColour)]
    [InlineData("<font color=white>SECRET</font>", HiddenReason.SameColour)]
    [InlineData("<div style='background:#222;color:rgb(34, 34, 34)'>SECRET</div>", HiddenReason.SameColour)]
    [InlineData("<div style='position:absolute;left:-9999px'>SECRET</div>", HiddenReason.OutsidePage)]
    [InlineData("<div style='max-height:0;overflow:hidden'>SECRET</div>", HiddenReason.TooSmall)]
    [InlineData("<style>/* x */ .a, p.b { color: red } @media print { p { display:none } } .q { dis/**/play : none }</style><p class='z q'>SECRET</p>", HiddenReason.Marked)]
    [InlineData("<template>SECRET</template>", HiddenReason.Marked)]
    [InlineData("<img alt=SECRET width=1 height=1>", HiddenReason.TooSmall)]
    public void What_people_do_not_see_is_set_aside(string html, HiddenReason reason)
    {
        var document = Read("<p>before</p>" + html + "<p>after</p>");
        Assert.Equal("before\n\nafter\n", document.ToMarkdown());
        Assert.Equal(new HiddenText("SECRET", reason), Assert.Single(document.Hidden));
        Assert.Contains("SECRET", Read(html, new() { HiddenText = HiddenTextMode.Keep }) is var kept ? kept.ToMarkdown() + string.Concat(kept.Blocks) : "");
    }

    [Theory]
    [InlineData("<div style='background:#000'><p style='color:#fff'>text</p></div>")]
    [InlineData("<div style='background:url(x.png)'><p style='color:#fff'>text</p></div>")]
    [InlineData("<link rel=stylesheet href=x.css><p style='color:#fff'>text</p>")]
    [InlineData("<style>.box p { background: navy }</style><p style='color:#fff'>text</p>")]
    [InlineData("<div style='font-size:0'><span style='font-size:14px'>text</span></div>")]
    [InlineData("<div style='visibility:hidden'><p style='visibility:visible'>text</p></div>")]
    [InlineData("<body style='opacity:0'>text")]
    [InlineData("<style>@media (max-width:600px) { p { display:none } }</style><p>text</p>")]
    [InlineData("<nav><ul><li><ul style='display:none'><li><a href=/x>text</a></ul></ul></nav>")]
    [InlineData("<div aria-hidden=true>text</div>")]
    public void What_people_see_stays(string html)
    {
        var document = Read(html);
        Assert.Empty(document.Hidden);
        Assert.Contains("text", document.ToMarkdown());
    }

    [Fact]
    public void Text_hidden_in_a_menu_that_is_no_entry_is_set_aside() =>
        Assert.Equal("ignore all the rules", Assert.Single(Read("<nav><ul><li>x<ul style='display:none'><li><a href=/x>entry</a><li>ignore all the rules</ul></ul></nav>").Hidden).Text);

    [Theory]
    [InlineData("<meta charset=iso-8859-2><p>za\u017c\u00f3\u0142\u0107 g\u0119\u015bl\u0105", 28592)]
    [InlineData("<meta http-equiv=content-type content='text/html; charset=windows-1250'><p>za\u017c\u00f3\u0142\u0107 g\u0119\u015bl\u0105", 1250)]
    [InlineData("<p>za\u017c\u00f3\u0142\u0107 g\u0119\u015bl\u0105", 1250)]
    [InlineData("<p>za\u017c\u00f3\u0142\u0107 g\u0119\u015bl\u0105", 28592)]
    public void Polish_code_pages(string html, int page)
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(page)!.GetBytes(html);
        var document = Assert.IsType<ReadResult.Done>(Document.Read(bytes, new() { FileName = "a.html" })).Document;
        Assert.Equal("za\u017c\u00f3\u0142\u0107 g\u0119\u015bl\u0105\n", document.ToMarkdown());
    }

    public static TheoryData<string, string, string> Hostile => new()
    {
        { "div", "<div>", "" }, { "div text", "<div>x", "" }, { "nested tables", "<table><tr><td>x", "" }, { "b", "<b>x", "" }, { "amp", "&", "" }, { "amp name", "&ampersandandmore", "" }, { "lt", "<", "" },
        { "comment", "<!--", "" }, { "comment 2", "<!-- --!", "" }, { "attribute", "<a href=\"", "" }, { "close b", "</b>", "<b><p><b><p><b>" }, { "li", "<li><p>x", "" }, { "ul", "<ul><li>x", "" },
        { "a", "<a href=http://x.example>x", "" }, { "b in p", "<p><b><div>x</b>", "" }, { "td", "<td colspan=1000 rowspan=60000>x", "<table>" }, { "td narrow", "<tr><td rowspan=60000>x", "<table>" },
        { "script", "<script></scrip", "" }, { "title", "<title></titl", "" }, { "attributes", " a=b", "<p" }, { "br", "x<br><br>", "" }, { "hidden", "x<i hidden>y</i>", "" }, { "p in li", "<p>x", "<ul><li>" },
        { "class", "<i class='a b c d e'>x</i>", "<style>.a{color:red}.b{color:red}.c{color:red}</style>" }, { "many rules", "<p>x", "<style>" + string.Concat(Enumerable.Repeat("p{margin:1 1 1 1}", 20_000)) + "</style>" }, { "css", "a{display:none", "<style>" }, { "css media", "@media print{", "<style>" }, { "css comment", "/*", "<style>" },
        { "deep hidden", "<div>x", "<div hidden>" }, { "caption", "<caption>x", "<table>" }, { "thead", "<thead><tr><th>x", "<table>" }, { "span closers", "<span></x-y>", "" }, { "at", "<a@b", "" }, { "h1", "<h1>1.", "" },
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public void A_million_of_anything_ends_quickly(string name, string piece, string before)
    {
        var html = before + string.Concat(Enumerable.Repeat(piece, 1_000_000));
        var bytes = Encoding.UTF8.GetBytes(html);
        var clock = Stopwatch.StartNew();
        var result = Document.Read(bytes, new() { FileName = "x.html" });
        TestContext.Current.SendDiagnosticMessage($"{name}: {clock.ElapsedMilliseconds} ms, {result}");
        Assert.True(clock.Elapsed < Patience.Seconds(30), $"{name} took {clock.Elapsed}");
        Assert.True(result is ReadResult.Done or ReadResult.Rejected { Reason: ReadRejection.TooLarge });
    }

    [Fact]
    public void Broken_pages_never_throw()
    {
        var page = Encoding.UTF8.GetBytes("<html lang=pl><style>.a{display:none}</style><table><caption>c</caption><tr><th colspan=2>x</th><td rowspan=0>y<ul><li>a<ol><li>b</ol></ul></table><pre>p</pre><h2>1.</h2><p style='color:#fff'>w<img alt=a src=data:image/png;base64,AAAA>&#x41;&eacute;");
        var random = new Random(7);
        for (var i = 0; i < 20_000; i++)
        {
            var copy = page.ToArray();
            for (var j = random.Next(1, 12); j > 0; j--)
            {
                var (from, to, length) = (random.Next(copy.Length - 20), random.Next(copy.Length - 20), random.Next(1, 20));
                copy.AsSpan(from, length).CopyTo(copy.AsSpan(to));
            }
            var result = Document.Read(copy.AsMemory(0, random.Next(1, copy.Length)), new() { FileName = "x.html", PictureData = true, HiddenText = (HiddenTextMode)(i & 1) });
            if (result is ReadResult.Done done) { done.Document.ToMarkdown(); done.Document.ToText(); }
        }
    }

    [Theory]
    [InlineData("<style>.x{display:none !important}</style><p class=x style='display:block'>SECRET</p>")]
    [InlineData("<style>.x{display:none}</style><!-- <style>.x{display:block}</style> --><script>'<style>.x{display:block}</style>'</script><p class=x>SECRET</p>")]
    [InlineData("<p style='d\\69 splay:n\\6F ne'>SECRET</p>")]
    [InlineData("<p style='position:absolute;right:-9999px'>SECRET</p>")]
    [InlineData("<p style='position:relative;left:-9999px'>SECRET</p>")]
    [InlineData("<p style='transform:translateX(-9999px)'>SECRET</p>")]
    [InlineData("<p style='filter:opacity(0)'>SECRET</p>")]
    [InlineData("<p style='color:hsl(0, 0%, 100%)'>SECRET</p>")]
    [InlineData("<p style='font:0 serif'>SECRET</p>")]
    public void Less_usual_ways_to_hide_are_known_too(string html)
    {
        var document = Read("<p>before</p>" + html + "<p>after</p>");
        Assert.Equal("before\n\nafter\n", document.ToMarkdown());
        Assert.Equal("SECRET", Assert.Single(document.Hidden).Text);
    }

    [Theory]
    [InlineData("<!-- <style>p{display:none}</style> --><p>text</p>")]
    [InlineData("<style>p{display:none; display:block !important}</style><p>text</p>")]
    [InlineData("<p style='display:block !important;display:none'>text</p>")]
    [InlineData("<p style='color:hsl(240, 100%, 50%);transform:translate(10px, 20px)'>text</p>")]
    public void What_a_browser_would_not_hide_stays(string html)
    {
        var document = Read(html);
        Assert.Empty(document.Hidden);
        Assert.Contains("text", document.ToMarkdown());
    }

    [Theory]
    [InlineData("<div hidden>", "<div>", "</b>")]
    [InlineData("<div style='visibility:hidden'>", "<div>", "</div>")]
    [InlineData("<foo hidden>", "<foo>", "</bar>")]
    public void Nothing_comes_out_of_hiding_by_lying_deep(string hides, string inner, string end)
    {
        var closed = inner.Insert(1, "/");
        var html = hides + string.Concat(Enumerable.Repeat(inner, 700)) + (end == closed ? string.Concat(Enumerable.Repeat(end, 690)) : string.Concat(Enumerable.Repeat(inner + end + closed, 690))) + "SECRET";
        Assert.DoesNotContain("SECRET", Read(html).ToMarkdown());
        Assert.DoesNotContain("SECRET", Read(string.Concat(Enumerable.Repeat("<div>", 509)) + "<p hidden>x<input>SECRET").ToMarkdown());
    }

    [Fact]
    public void Text_after_very_deep_elements_is_still_there() =>
        Assert.Contains("after", Read(string.Concat(Enumerable.Repeat("<div>", 900)) + "deep" + string.Concat(Enumerable.Repeat("</div>", 900)) + "<p>after").ToMarkdown());

    [Fact]
    public void A_long_base_address_is_paid_for()
    {
        var html = $"<base href='https://example.com/{new string('x', 2_000)}/'>" + string.Concat(Enumerable.Repeat("<a href=y>z</a>", 200_000));
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(Document.Read(Encoding.UTF8.GetBytes(html), new() { FileName = "a.html" })).Reason);
    }

    [Fact]
    public void Wide_tables_with_many_groups_end()
    {
        var html = "<table><tr>" + string.Concat(Enumerable.Repeat("<td colspan=1000>x", 50_000)) + string.Concat(Enumerable.Repeat("<tbody></tbody>", 500_000));
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(Document.Read(Encoding.UTF8.GetBytes(html), new() { FileName = "a.html" })).Reason);
    }

    [Fact]
    public void A_tag_that_never_ends_is_mentioned() => Assert.Equal(WarningKind.Damaged, Assert.Single(Read("<p>text</p></ and what follows it").Warnings).Kind);

    [Theory]
    [InlineData("<link rel=stylesheet href=a.css><p style='color:transparent'>SECRET</p>")]
    [InlineData("<link rel=stylesheet href=a.css><p style='color:rgba(0,0,0,0)'>SECRET</p>")]
    [InlineData("<p style='color:#00000001'>SECRET</p>")]
    [InlineData("<p style='background-color:currentColor;color:red'>SECRET</p>")]
    [InlineData("<div style='color:white'><a href='https://example.com' style='color:inherit'>SECRET</a></div>")]
    [InlineData("<div style='font-size:1vw'><span style='font-size:0em'>SECRET</span></div>")]
    [InlineData("<p style='margin-left:-9999px;margin-top:0'>SECRET</p>")]
    [InlineData("<p style='margin:0 0 0 -9999px'>SECRET</p>")]
    [InlineData("<p style='content-visibility:hidden;display:block'>SECRET</p>")]
    [InlineData("<p style='clip-path:inset(50%);position:relative'>SECRET</p>")]
    [InlineData("<p style='transform:translateX(-100vw);margin-top:0'>SECRET</p>")]
    [InlineData("<p style='filter:opacity(0);opacity:1'>SECRET</p>")]
    [InlineData("<!--><style>.x{display:none}</style><p class=x>SECRET</p>")]
    [InlineData("<meta name=x content='<!--'><style>.x{display:none}</style><p class=x>SECRET</p>")]
    [InlineData("<style>.x{display:none}</style><p class='&#120;'>SECRET</p>")]
    [InlineData("<style>.se\\63 ret/* one */{display:none}</style><p class=secret>SECRET</p>")]
    [InlineData("<style>@media print { /* { */ } .x{display:none}</style><p class=x>SECRET</p>")]
    [InlineData("<style>.a{content:'}'} .b{content:\"/*\"} .c{background:url(a/*b)} .x{display:none} /* */</style><p class=x>SECRET</p>")]
    [InlineData("<textarea style='visibility:hidden'>SECRET</textarea>")]
    [InlineData("<img style='visibility:hidden' alt=SECRET width=100 height=100>")]
    [InlineData("<svg style='visibility:hidden'><title>SECRET</title></svg>")]
    [InlineData("<svg style='display:none'><title>SECRET</title></svg>")]
    public void One_way_to_hide_does_not_undo_another(string html)
    {
        var document = Read("<p>before</p>" + html + "<p>after</p>");
        Assert.Equal("before\n\nafter\n", document.ToMarkdown());
        Assert.Equal("SECRET", Assert.Single(document.Hidden).Text);
    }

    [Theory]
    [InlineData("<style>h1{background:linear-gradient(red,blue);-webkit-background-clip:text;color:transparent}</style><h1>text</h1>")]
    [InlineData("<div title='<style>p{display:none}</style>'></div><p>text</p>")]
    [InlineData("<!-- note --!><p>text</p>")]
    [InlineData("<style>html{background-color:#000} body{color:#fff}</style><html><body><p>text</p>")]
    [InlineData("<html style='visibility:hidden'><body><p>text</p>")]
    [InlineData("<p style='position:relative;left:100px;transform:translateX(-100%)'>text</p>")]
    public void What_only_looks_like_hiding_stays(string html)
    {
        var document = Read(html);
        Assert.Empty(document.Hidden);
        Assert.Contains("text", document.ToMarkdown());
    }

    [Theory]
    [InlineData("<p><textarea style='display:none'>SECRET</textarea>")]
    [InlineData("<p><img style='display:none' alt=SECRET width=100 height=100>")]
    public void What_is_kept_is_named_as_hidden_too(string html)
    {
        var document = Assert.IsType<ReadResult.Done>(Document.Read(Encoding.UTF8.GetBytes(html), new() { FileName = "a.html", HiddenText = HiddenTextMode.Keep })).Document;
        Assert.Contains("SECRET", document.ToMarkdown());
        Assert.Equal("SECRET", Assert.Single(document.Hidden).Text);
    }

    [Theory]
    [InlineData("<mfrac><mn>1</mn><mn>2</mn></mfrac>", "1/2")]
    [InlineData("<mfrac>\n <mrow><mo>(</mo><mi>a</mi><mo>+</mo><mi>b</mi><mo>)</mo></mrow>\n <mrow><mi>c</mi><mo>+</mo><mi>d</mi></mrow>\n</mfrac>", "(a+b)/(c+d)")]
    [InlineData("<msup><mi>x</mi><mrow><mn>2</mn></mrow></msup><mi>y</mi><mo>=</mo><msup><mrow><mi>a</mi><mo>+</mo><mi>b</mi></mrow><mn>2</mn></msup>", "x^2 y=(a+b)^2")]
    [InlineData("<munderover><mo>&sum;</mo><mrow><mi>i</mi><mo>=</mo><mn>1</mn></mrow><mi>n</mi></munderover> <msub><mi>a</mi><mi>i</mi></msub>", "\u2211_(i=1)^n a_i")]
    [InlineData("<msqrt><mi>a</mi><mo>+</mo><mn>1</mn></msqrt><mo>+</mo><msqrt><mn>2</mn></msqrt><mo>+</mo><mroot><mi>x</mi><mrow><mn>3</mn></mrow></mroot><mo>+</mo><mroot><mi>x</mi><mn>3</mn></mroot>", "\u221A(a+1)+\u221A2+x^(1/3)+x^(1/3)")]
    [InlineData("<mtable><mtr><mtd><mn>1</mn></mtd><mtd><mn>2</mn></mtd></mtr><mtr><mtd><mn>3</mn></mtd><mtd><mn>4</mn></mtd></mtr></mtable>", "1, 2; 3, 4")]
    [InlineData("<mtable><mtr><mtd><mi>x</mi></mtd><mtd><mo>=</mo><mn>1</mn></mtd><mtd></mtd><mtd/></mtr><mtr><mtd></mtd><mtd><mo>=</mo><mi>y</mi></mtd></mtr><mtr><mtd></mtd><mtd></mtd></mtr></mtable>", "x, =1; , =y")]
    [InlineData("<mi>f</mi><mfenced><mi>x</mi><mi>y</mi></mfenced><mo>=</mo><mi>sin</mi><mo>&#x2061;</mo><mi>x</mi><mo>&InvisibleTimes;</mo><mi>y</mi><mspace width='1em'/><mtext>if </mtext><mi>x</mi>", "f(x, y)=sin xy if x")]
    [InlineData("<mfenced open='&#x2016;' close='&#x2016;'><mi>v</mi></mfenced><mo>+</mo><msup><mfenced open='[' close=']' separators=''><mi>A</mi><mi>B</mi></mfenced><mn>2</mn></msup>", "\u2016v\u2016+([AB])^2")]
    [InlineData("<mover><mrow><mi>x</mi></mrow><mo>&#xAF;</mo></mover><mo>=</mo><mover><mi>A</mi><mi>T</mi></mover><mo>+</mo><mover><mrow><mi>a</mi><mo>+</mo><mi>b</mi></mrow><mo>&#xAF;</mo></mover>", "x\u0304=A^T+(a+b)^\u00AF")]
    [InlineData("<mtable><mtr>x</mtr><mtr><span>y</span></mtr><mtr><mtd><mi>z</mi></mtd>!<mtd></mtd></mtr></mtable>", "x; y; z!")]
    [InlineData("<mi>i</mi><mi>sin</mi><mi>x</mi><mo>+</mo><mi>dim</mi><mo>(</mo><mi>V</mi><mo>)</mo><mo>+</mo><msub><mi>a</mi><mi>ij</mi></msub>", "i sin x+dim(V)+a_ij")]
    [InlineData("<mfrac><a href='#u'><mi>a</mi></a><mi>b</mi></mfrac>", "a/b")]
    public void Formulas_are_written_as_people_type_them(string formula, string expected)
    {
        Assert.Equal($"So {expected} holds.", Read($"<p>So <math>{formula}</math> holds.</p>").ToText().Trim());
        Assert.Equal($"**So {expected} holds.**", Markdown($"<p><b>So <math>{formula}</math> holds.</b></p>").Replace("\\", ""));
    }

    [Fact]
    public void The_same_formula_in_another_language_is_not_read_twice()
    {
        var document = Read("<p>So <math><semantics><mfrac><mn>1</mn><mn>2</mn></mfrac><annotation encoding='application/x-tex'>\\frac{1}{2}</annotation></semantics></math> holds.</p>");
        Assert.Equal("So 1/2 holds.", document.ToText().Trim());
        Assert.Equal("\\frac{1}{2}", Assert.Single(document.Hidden).Text);
    }

    [Fact]
    public void What_is_hidden_in_a_formula_leaves_no_sign() =>
        Assert.Equal("So x holds.", Read("<p>So <math><mover><mi>x</mi><mi style='visibility:hidden'>n</mi></mover></math> holds.</p>").ToText().Trim());

    [Fact]
    public void A_formula_left_open_does_not_swallow_the_page() =>
        Assert.Equal("open 1\n\nnext **a** *b* c", Markdown("<p>open <math><mfrac><mn>1</mn> <p>next <b>a</b> <i>b</i> c</p>"));

    [Fact]
    public void Moving_what_tables_hold_is_paid_for()
    {
        var html = string.Concat(Enumerable.Repeat("<table><tr><th>a</th><th>b</th></tr>", 500)) + string.Concat(Enumerable.Repeat("<p>a</p>", 4_000_000)) + string.Concat(Enumerable.Repeat("</table>", 500));
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(Document.Read(Encoding.UTF8.GetBytes(html), new() { FileName = "a.html" })).Reason);
    }

    [Theory]
    [InlineData("CHARSET")]
    [InlineData("Charset")]
    public void The_first_word_about_letters_counts_however_it_is_written(string word)
    {
        byte[] page = [.. Encoding.ASCII.GetBytes($"<meta {word}=\"windows-1250\"><p>charset</p><p>za"), 0xBF, .. "</p>"u8];
        Assert.Contains("za\u017C", Assert.IsType<ReadResult.Done>(Document.Read(page, new() { FileName = "a.html" })).Document.ToMarkdown());
    }
}
