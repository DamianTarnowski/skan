namespace Skan.Tests.Ai;

/// <summary>What is worked out of a text holds whatever the text is: a reader may give any, and programs build documents of their own.</summary>
public sealed class DamagedTextTests
{
    private static readonly string[] Odd =
    [
        "\"", "“", "”", "„", "(", ")", "'", "’", ".", ";", ":", " ", "\n", "\u00a0", "§ ", "Art. ", "Section ", "1.", "(a)", "%", "-", "–", ",", "\ud83d", "\udca1", "\u0301", "\u202e",
        "999999999999999999999999999999", "0", "1", "zwany dalej ", "means ", "the ", "as defined in ", "ust. 1–", " i ", " do ", "\t", "\0", "      ",
    ];

    private static readonly Block[] Blocks =
    [
        new Heading("AGREEMENT", 1),
        new Paragraph("between Lighthouse Ltd. (the \"Keeper\") and the Port of Gdynia, zwanym dalej „Portem”, im Folgenden „Auftraggeber“ genannt."),
        new Heading("Section 1. Definitions", 2),
        new Paragraph("1.1 \"Lamp\" means any of the following: (a) the one on the quay; (b) those under Section 2.1(a)."),
        new Paragraph("1.2 Business Day – any day other than Sunday, as defined in Article 3 of the Act."),
        new Heading("Section 2. The price", 2),
        new Paragraph("2.1 The Keeper pays for each Lamp subject to Sections 1.1, 1.2 and 2.2 to 2.4."),
        new Paragraph("2.2 O ile § 3 ust. 1 pkt 2 lit. a nie stanowi inaczej, przez dzień roboczy rozumie się dzień od poniedziałku do piątku."),
        new Table(5, 3, [.. new[] { "Lamp", "2026", "2025", "Quay", "1 200,50", "900", "Mole", "(300)", "12 %", "Port", "1.000,00", "1,000", "Razem", "1 900,50", "1 900" }.Select((t, i) => new TableCell(i / 3, i % 3, t))]),
        new Heading("§ 3. Zapłata", 2),
        new ListItem("Zapłata następuje w terminie 14 dni, zgodnie z art. 455 Kodeksu cywilnego i § 2 ust. 1–3.") { Marker = "1." },
        new ListItem("Spory rozstrzyga sąd, o którym mowa w ust. 1 pkt 4a niniejszego paragrafu.") { Marker = "2." },
        new Heading("Annex A. Lamps", 1),
        new Paragraph("The Lamps listed in Annex B, Exhibit C-1 and Schedule 2.1 are red."),
    ];

    [Fact]
    public void Nothing_is_thrown_and_places_are_in_the_text()
    {
        for (var seed = 0; seed < 3_000; seed++)
        {
            var chance = new Random(seed);
            var blocks = new List<Block>();
            foreach (var block in Blocks)
            {
                if (chance.Next(20) == 0) continue;
                blocks.Add(block switch
                {
                    Table table => new Table(table.RowCount, table.ColumnCount, [.. table.Cells.Where(_ => chance.Next(15) != 0).Select(c => chance.Next(3) == 0 ? c with { Text = Damaged(c.Text, chance) } : c)]),
                    TextBlock text when chance.Next(2) == 0 => text with { Text = Damaged(text.Text, chance) },
                    _ => block,
                });
                if (chance.Next(20) == 0) blocks.Add(blocks[chance.Next(blocks.Count)]);
            }
            var document = new Document { Format = DocumentFormat.Docx, Blocks = [.. blocks] };
            try
            {
                foreach (var place in document.References().Select(r => r.Place).Concat(document.Terms().Select(t => t.Place)))
                    foreach (var range in place.Ranges) Assert.InRange(range.Start + range.Length, 1, Text(blocks[range.Block], range.Cell).Length);
                foreach (var provision in document.Provisions().All)
                {
                    _ = document.TermsIn(provision);
                    _ = document.Provisions().Find(provision.Address);
                }
                foreach (var table in blocks.OfType<Table>())
                    foreach (var sum in document.SumsOf(table)) Assert.InRange(sum.Cell, 0, table.Cells.Count - 1);
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException) { Assert.Fail($"seed {seed}: {e}"); }
        }
    }

    [Theory]
    [InlineData("   Section 2. The price")]
    [InlineData("\n\n  § 2. Cena")]
    public void Spaces_may_stand_before_a_provision(string text)
    {
        var document = new Document { Format = DocumentFormat.Docx, Blocks = [new Paragraph(text), new Paragraph("  Section 9 holds.")] };
        Assert.True(document.References().Count <= 2);
    }

    private static string Text(Block block, int? cell) => block is Table table ? table.Cells[cell ?? 0].Text : ((TextBlock)block).Text;

    private static string Damaged(string text, Random chance)
    {
        for (var n = 1 + chance.Next(4); n > 0 && text.Length > 0; n--)
        {
            int at = chance.Next(text.Length), length = Math.Min(text.Length - at, 1 + chance.Next(12));
            text = chance.Next(6) switch
            {
                0 => text.Remove(at, length),
                1 => text.Insert(at, Odd[chance.Next(Odd.Length)]),
                2 => text.Insert(chance.Next(text.Length), text.Substring(at, length)),
                3 => text[..at],
                4 => text[at..],
                _ => text.Insert(at, string.Concat(Enumerable.Repeat(Odd[chance.Next(Odd.Length)], 1 + chance.Next(5)))),
            };
        }
        return text;
    }
}
