using System.Text;
using System.Text.Json;
using Skan.Output;
using Skan.Quotes;
using Skan.Values;

namespace Skan;

public sealed partial record Document
{
    /// <summary>
    /// The document cut into its pages (slides, sheets): one document for each of <see cref="Pages"/>, in their order, for programs that keep or show text by the page. Each has the blocks, hidden texts,
    /// warnings, changes, comments and shown signatures of its page, and everything else can be done with it as with the whole one.
    /// <para>A paragraph or a note that goes on over a page is cut where the page ends, and stands on the next one under its head, or before its foot. Of a table each page has its own rows, with the header repeated when
    /// it is not longer than they are; the cells of the header keep the page on which they are printed. Attachments, and warnings and signatures that belong to no page, stay with the whole document.</para>
    /// </summary>
    /// <returns>The document itself, alone, when its format has no pages, such as Word.</returns>
    public IReadOnlyList<Document> ByPage() => Pages.Count == 0 ? [this] : new PageSplit(this).Split();

    /// <summary>
    /// The document as Markdown, meant for a language model: headings, lists and tables as such, without what is printed on every page. Letters that Markdown would take for
    /// its own marks are only guarded where they would change the structure, so it is not meant to be turned back into the same document.
    /// </summary>
    public string ToMarkdown(MarkdownOptions? options = null) => MarkdownWriter.Write(Blocks, options ?? MarkdownOptions.Default, options is { Changes: true } && Changes.Count + Comments.Count > 0 ? new(this, options) : null);

    /// <summary>The document as plain text: a line for each block and each row of a table, with tabs between its columns.</summary>
    public string ToText(TextOptions? options = null)
    {
        options ??= TextOptions.Default;
        return MarkdownWriter.Plain(Blocks, new() { PageHeadersAndFooters = options.PageHeadersAndFooters, QuotedMails = options.QuotedMails, Signatures = options.Signatures });
    }

    /// <summary>The text a comment is about, with a line break between paragraphs and rows, and a tab between cells; empty when it is about a place and not about a text.</summary>
    /// <param name="comment">One of <see cref="Comments"/>.</param>
    public string TextOf(Comment comment)
    {
        ArgumentNullException.ThrowIfNull(comment);
        return TextOf(comment, int.MaxValue);
    }

    /// <summary>The same, but no more than so many characters. A hundred thousand comments may be about the whole document.</summary>
    internal string TextOf(Comment comment, int most)
    {
        if (comment is not { From: { Block: >= 0 } from, To: { } to } || to.Block < from.Block) return "";
        var text = new StringBuilder();
        var tries = most == int.MaxValue ? int.MaxValue : 1_000;
        for (var i = from.Block; i <= to.Block && i < Blocks.Count && text.Length <= most && tries-- > 0; i++)
        {
            if (Blocks[i] is TextBlock block) Add(block.Text, i == from.Block ? from.Offset : 0, i == to.Block ? to.Offset : int.MaxValue, '\n');
            if (Blocks[i] is not Table { Cells: var cells }) continue;
            (int, int) first = i == from.Block ? At(from) : (0, -1), last = i == to.Block ? At(to) : (int.MaxValue, 0);
            int low = 0, high = cells.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if ((cells[middle].Row, cells[middle].Column).CompareTo(first) < 0) low = middle + 1; else high = middle;
            }
            for (var row = -1; low < cells.Count && text.Length <= most && cells[low] is var cell && (cell.Row, cell.Column) is var place && place.CompareTo(last) <= 0; row = cell.Row, low++)
                Add(cell.Text, place == first ? from.Offset : 0, place == last ? to.Offset : int.MaxValue, cell.Row == row ? '\t' : '\n');
        }
        return text.Length <= most ? text.ToString() : text.ToString(0, most) + "…";

        // Without a cell, a place is before the table or, with an offset, after it.
        static (int, int) At(TextPosition place) => place.Row is { } row ? (row, place.Column ?? -1) : (place.Offset > 0 ? int.MaxValue : 0, -1);

        void Add(string all, int start, int end, char between)
        {
            (start, end) = (Math.Clamp(start, 0, all.Length), Math.Clamp(end, 0, all.Length));
            if (end <= start) return;
            if (text.Length > 0) text.Append(between);
            text.Append(all, start, most == int.MaxValue ? end - start : Math.Min(end - start, most + 1));
        }
    }

    /// <summary>
    /// The units by which a law or a contract is cited, as a tree: articles, sections, paragraphs, points and letters, in chapters and annexes, each with its address such as
    /// "art. 7 ust. 2 pkt 3" or "Section 4.2(b)", its place, and its text. It is told from the numbers the text starts with, in every format, and knows Polish, English and German acts and contracts.
    /// Empty when the document is not built that way: a list or the numbered headings of a paper are no provisions.
    /// <para>The first call goes through the document; the tree is then kept together with it.</para>
    /// </summary>
    public ProvisionTree Provisions() => ProvisionTree.Of(this);

    /// <summary>
    /// Cuts the document into parts for search and for a model that cannot take all of it (RAG). The cuts follow the structure: a heading stays with the text under it, a table is cut
    /// between rows with its header repeated, a list is not torn without need, a long paragraph is cut between sentences and a long sentence between words.
    /// What the sender of a mail wrote, what is quoted or forwarded in it and the signature never share a chunk; <see cref="Chunk.Role"/> tells them apart.
    /// Together the chunks hold the whole text, and nothing twice except headings, headers of tables and the overlap that was asked for.
    /// </summary>
    public IReadOnlyList<Chunk> Chunks(ChunkOptions? options = null)
    {
        options ??= ChunkOptions.Default;
        options.Validate();
        return new Chunker(this, options).Cut();
    }

    /// <summary>
    /// Finds where a quotation stands in the document, so that a program can check whether what a model quotes is really there, and show it on the page. An empty list means
    /// that it does not stand in the text that was read: a text that is only similar is never given. It may still be on a page that is only a picture: <see cref="DocumentPage.NeedsOcr"/>. Differences that come from typesetting and not from the author are forgiven, and
    /// <see cref="QuoteMatch.Kind"/> says so. The best matches come first, equal ones in the order of the document.
    /// <para>It searches <see cref="Blocks"/>, so text people would not see (<see cref="Hidden"/>) does not confirm anything. A quotation with a part left out ("first … last")
    /// is two quotations. The first call prepares an index, kept in memory together with the document; the next ones are fast.</para>
    /// </summary>
    /// <param name="quote">The quotation, as plain text or as a part of what <see cref="ToMarkdown"/> gave.</param>
    /// <param name="options">How to search.</param>
    public QuoteMatches Locate(string quote, LocateOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(quote);
        options ??= LocateOptions.Default;
        options.Validate();
        return QuoteIndex.Of(this).Locate(quote, options);
    }

    /// <summary>
    /// Finds where a number stands in the document, however it is written there: 1234.5 is found in "1 234,50 zł", "1.234,50", "$1,234.50" and "1'234.5", and -5 also in "(5,00)" and "5,00-".
    /// It is never found in a part of a longer number, of a date or of the number of an account, nor where the sign is another. An empty list means that the number is not there.
    /// "1.2 million", "1,2 mln" and "1,2 Mrd." are found by their full value, and by 1.2 only as <see cref="QuoteMatchKind.Uncertain"/>. So are an amount in
    /// parts, "1 mln 200 tys.", and letters beside a currency, "$1.2M" and "300k zł". In "1.2–1.5 million" both are millions.
    /// <para>A table "in thousands" or "w mln zł" is understood: its 1 234 is found both as printed and as 1234000, and <see cref="QuoteMatch.Scale"/> says 1000 each time.</para>
    /// <para>Numbers in words are found as <see cref="QuoteMatchKind.Normalized"/>, in Polish, English and German: 30 in "within thirty days". Not when the same number stands in digits beside them, for that one
    /// is found already, and not a lone "one", which is a number too seldom. <see cref="NumbersInWords"/> lists those that are written both ways.</para>
    /// <para><see cref="QuoteMatchKind.Exact"/> says this value and no other. A percentage is found by both of its values, 12 and 0.12. <see cref="QuoteMatchKind.Normalized"/> is a cell
    /// that holds the value and shows it rounded or in thousands, or one whose heading leaves out the noughts. <see cref="QuoteMatchKind.Uncertain"/> can be read in two ways, and neither the table nor the
    /// rest of the document tells in which, or only a sentence for the whole document says that its amounts are in thousands. <see cref="QuoteMatch.Text"/> is the number as printed, with its sign, its
    /// percent mark and a word such as "million", but without a currency.</para>
    /// </summary>
    /// <param name="value">The number.</param>
    /// <param name="maxMatches">Most places to give, the sure ones first.</param>
    public QuoteMatches LocateNumber(decimal value, int maxMatches = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMatches);
        return ValueIndex.Of(this).Locate(value, maxMatches);
    }

    /// <summary>
    /// Gives the numbers that are written in words and in digits, as contracts, invoices and resolutions do: "thirty (30) days", "1 230,00 zł (słownie: jeden tysiąc dwieście trzydzieści złotych 00/100)",
    /// "EUR 50.000 (in Worten: fünfzigtausend)". <see cref="NumberInWords.Agrees"/> is false where the two differ, which is a mistake that somebody will have to settle; in many laws the words win.
    /// Words are read in Polish, English and German. Numbers in words without digits beside them are given too when a currency follows or "in words" stands before them; all others, such as
    /// "within three years", are found by <see cref="LocateNumber"/>.
    /// </summary>
    public IReadOnlyList<NumberInWords> NumbersInWords() => ValueIndex.Of(this).InWords();

    /// <summary>
    /// Gives the numbers that stand for companies, people, accounts and papers, with their places: bank accounts (IBAN), Polish NIP, REGON, PESEL, KRS, land registers and invoices in KSeF, VAT numbers of
    /// the European Union, LEI and ISIN. Each one's check digits are worked out, so that a mistyped account is seen before money goes there. A number that is wrong is given where the document says what it is meant
    /// to be, "NIP: 123-456-78-90", or where its form leaves no doubt, such as an account in groups of four. Useful too for hiding personal data before a text goes elsewhere, but not as the only means: a number that is misspelt and not named is not recognized.
    /// </summary>
    public IReadOnlyList<DocumentIdentifier> Identifiers() => ValueIndex.Of(this).Identifiers();

    /// <summary>
    /// Gives the places where the document refers to a provision, of its own or of another act, and where each of them leads: "art. 5 ust. 2 pkt 3", "ust. 1 i 2", "§ 7 umowy", "art. 415 k.c.", "Section 5.2(b) hereof",
    /// "§ 5 Abs. 2 BGB". What a reference leaves out is filled in from where it stands, so "ust. 2" in art. 5 is "art. 5 ust. 2". One that leads to nothing (<see cref="ReferenceState.Missing"/>) is often a mistake that came
    /// with a later change of a contract. Read in Polish, English and German. Empty when there are none; in a document without provisions of its own, such as a judgment, those to named acts are of use. The first call does the
    /// work, and the answer is kept together with the document.
    /// </summary>
    public IReadOnlyList<ProvisionReference> References() => Units.ReferenceIndex.Of(this).All;

    /// <summary>
    /// The words and names that a contract or an act gives a meaning of its own, in the order of the text: <c>"Affiliate" means any entity that …</c>, <c>Lighthouse Inc. (the "Keeper")</c>, <c>zwanym dalej „Wykonawcą”</c>,
    /// <c>ilekroć w ustawie jest mowa o produkcie – należy przez to rozumieć …</c>. One that is defined twice is given twice. Read in Polish, English and German, in any kind of document; what is set in bold alone, without quotation
    /// marks and without such words, is not taken for a term. The first call does the work, and the answer is kept together with the document.
    /// </summary>
    public IReadOnlyList<DefinedTerm> Terms() => Units.TermIndex.Of(this).All;

    /// <summary>
    /// The <see cref="Terms"/> that a provision uses and that are defined elsewhere in the document, in the order of its text: what has to be read with it. Words may have other endings ("Wykonawcy" for a term given as
    /// "Wykonawcą", "Affiliates" for "Affiliate"), and a term with a capital letter is only found with one. Of several with the same name the nearest one above is given, or the first one below when there is none
    /// above. What an annex defines that is a contract of its own is not given for the provisions outside of it. In a text that repeats thousands of names of several words that start alike, some of those may be missing.
    /// </summary>
    /// <param name="provision">A provision of this document, from <see cref="Provisions"/>.</param>
    public IReadOnlyList<DefinedTerm> TermsIn(Provision provision)
    {
        ArgumentNullException.ThrowIfNull(provision);
        return Units.TermIndex.Of(this).UsedIn(provision);
    }

    /// <summary>
    /// The numbers of a table that are the sum of others in the same column or row: totals, subtotals, net and tax that give the gross. Where one does not add up although others in its line do,
    /// <see cref="TableSum.AddsUp"/> is false: a mistake of the document, or of the reading.
    /// <para>It goes by the numbers and not by the word "Total", so it finds sums that are not named, over and under their parts, and a total of totals. A line counts only when enough digits agree that it is no accident;
    /// when nothing else in the line adds up, nothing is said. Differences that come from rounding are none. Differences such as revenue less costs are not looked for, and columns with a percent sign are left out. In a table of more than a million cells
    /// not all may be found.</para>
    /// <para>The number in the last corner can be there twice: once as the sum of its column and once as that of its row (<see cref="TableSum.IsAcross"/>).</para>
    /// </summary>
    /// <param name="table">A table of this document.</param>
    public IReadOnlyList<TableSum> SumsOf(Table table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return Values.TableSums.Of(table, FindDecimalMark());
    }

    /// <summary>
    /// What the numbers of a table are to be multiplied by, one for each of its <see cref="Table.Cells"/>: 1000 under "w tys. zł", "in thousands of euros", "TEUR" or "$'000", 1000000 under "in millions". It may be
    /// said in the heading of the column, in the corner or the name of the table, in the name of the row, in a line right over the table or at the top of the page. <see cref="Table.Values"/> gives the
    /// numbers as they are printed, so the full amount is one times the other. 1 where nothing says so, where there is no number, and where a sheet holds the full amount and only shows it in thousands; null where it is likely but not sure, as when only a sentence somewhere
    /// in the document says that its amounts are in thousands.
    /// </summary>
    /// <param name="table">A table of this document.</param>
    /// <param name="asPrinted">Whether the numbers as the cells show them are meant, which is what <see cref="ToMarkdown"/> and a <see cref="Chunk"/> hold. It matters only for a sheet that shows its full amounts in thousands.</param>
    /// <exception cref="ArgumentException">The table is not one of the <see cref="Blocks"/>.</exception>
    public IReadOnlyList<decimal?> ScalesOf(Table table, bool asPrinted = false)
    {
        ArgumentNullException.ThrowIfNull(table);
        var values = ValueIndex.Of(this);
        return values.IndexOf(table) is >= 0 and var block ? values.ScalesOfValues(block, asPrinted) : throw new ArgumentException("The table does not belong to this document.", nameof(table));
    }

    /// <summary>
    /// Finds where a percentage stands in the document: 12.5 is found in "12,5%" and "12.50 %", and not in "12.5" or "1250%". That is stricter than <see cref="LocateNumber"/>, which finds 12% by 12 and by
    /// 0.12 and so cannot tell whether "0.12%" is there.
    /// </summary>
    /// <param name="value">The number in front of the percent mark.</param>
    /// <param name="maxMatches">Most places to give, the sure ones first.</param>
    public QuoteMatches LocatePercentage(decimal value, int maxMatches = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMatches);
        return ValueIndex.Of(this).LocatePercentage(value, maxMatches);
    }

    /// <summary>
    /// Finds where a date stands in the document, in digits (31.12.2026, 2026-12-31, 12/31/2026) or with the name of the month in Polish, English, German, French, Spanish, Italian or Czech.
    /// <see cref="QuoteMatchKind.Uncertain"/> marks years of two digits, and dates such as 03/04/2026 when no other date in the document tells whether the day or the month comes first.
    /// </summary>
    /// <param name="value">The date.</param>
    /// <param name="maxMatches">Most places to give, the sure ones first.</param>
    public QuoteMatches LocateDate(DateOnly value, int maxMatches = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMatches);
        return ValueIndex.Of(this).Locate(value, maxMatches);
    }

    /// <summary>
    /// How the numbers of the document are written, as those tell that can be read in one way only. It is what <see cref="Table.Values"/> and <see cref="Table.Records"/> take for a table
    /// that does not tell itself. The country of the computer has no say in it.
    /// </summary>
    public DecimalMark FindDecimalMark() => ValueIndex.Of(this).Mark;

    /// <summary>
    /// The document as JSON, to be kept or sent to another program: text, structure and places, without the bytes of pictures and attachments. The shape is described in docs/json.md
    /// and changes only together with its version.
    /// </summary>
    /// <param name="options">What to write, and whether in lines with indents.</param>
    public string ToJson(JsonOptions? options = null) => JsonOut.Write(this, options ?? JsonOptions.Default);

    /// <summary>Reads what <see cref="ToJson"/> wrote. The JSON may come from a stranger: its size, its places and its order are checked.</summary>
    /// <param name="json">The JSON.</param>
    /// <param name="limits">
    /// How long the JSON may be in UTF-8 (<see cref="ReadLimits.MaxBytes"/>), how many pages a document in it may have, and how many characters of text it may hold, the words of the pages apart. The other
    /// limits are about files.
    /// </param>
    /// <exception cref="JsonException">It is not JSON, not a document, or goes over a limit. The message says what is wrong and where, and holds nothing from the document.</exception>
    public static Document FromJson(string json, ReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonIn.Read(json, Checked(limits));
    }
}
