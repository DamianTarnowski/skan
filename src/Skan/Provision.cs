using System.Diagnostics.CodeAnalysis;
using Skan.Units;

namespace Skan;

/// <summary>What a <see cref="Provision"/> is, from the largest to the smallest.</summary>
public enum ProvisionKind
{
    /// <summary>An annex: "Załącznik nr 1", "Schedule 1", "Annex A", "Anlage 1".</summary>
    Annex,
    /// <summary>"Część", "Part", "Teil".</summary>
    Part,
    /// <summary>"Księga", "Book", "Buch".</summary>
    Book,
    /// <summary>"Tytuł", "Title", "Titel".</summary>
    Title,
    /// <summary>"Dział", "Division", "Abschnitt".</summary>
    Division,
    /// <summary>"Rozdział", "Chapter", "Kapitel".</summary>
    Chapter,
    /// <summary>"Oddział", "Subchapter", a "Section" that holds articles, "Untertitel".</summary>
    Subchapter,
    /// <summary>"Art.", "Article", "Artikel".</summary>
    Article,
    /// <summary>"§", "Section".</summary>
    Section,
    /// <summary>A clause of a contract, known by its number alone or with the word "Clause": 4, 4.2, 4.2.1.</summary>
    Clause,
    /// <summary>A numbered paragraph of an article or a section: "ust. 2", "(2)", "Abs. 2".</summary>
    Paragraph,
    /// <summary>"pkt 3", "Nr. 3".</summary>
    Point,
    /// <summary>"lit. a", "(a)", "Buchst. a".</summary>
    Letter,
    /// <summary>What lies under a letter: (i), (A), "aa)".</summary>
    Item,
    /// <summary>A part that starts with a dash ("tiret"). It has no number of its own, so it is counted.</summary>
    Indent,
}

/// <summary>
/// A unit by which a law or a contract is cited, such as "art. 7 ust. 2 pkt 3 lit. a" or "Section 4.2(b)". It says which characters of which blocks it takes; the blocks themselves stay as they were.
/// </summary>
public sealed class Provision
{
    internal Provision(ProvisionTree tree, ProvisionKind kind, string number) => (Tree, Kind, Number) = (tree, kind, number);

    internal ProvisionTree Tree { get; }
    internal Mark Mark { get; init; }
    internal List<Provision> Inside { get; } = [];
    internal double? Left { get; init; }

    /// <summary>Which quotation it is in, counted from 1; 0 when in none. A quoted act may quote another.</summary>
    internal int Quote { get; init; }

    /// <summary>Of an annex: whether it holds the whole act that the text before it announces.</summary>
    internal bool AnnouncesAct { get; init; }

    /// <summary>Of an annex: whether the document is this annex and nothing else, as a contract with "Załącznik nr 10 do SWZ" or "Exhibit 10.1" over its title.</summary>
    internal bool IsWholeDocument { get; set; }

    /// <summary>The last part with a number such as 4.2, and which ways to write a number were used for the parts: asked for at every new one, so not looked for among them.</summary>
    internal Provision? LastDotted { get; private set; }

    /// <summary>The last part that is quoted no deeper than this one.</summary>
    internal Provision? LastOwn { get; private set; }

    /// <summary>The last item of a list inside its paragraph: another paragraph may go on with it, or with what stood before that list.</summary>
    internal Provision? LastInline { get; private set; }
    private long _forms;

    internal bool HasForm(Mark mark) => (_forms & Form(mark)) != 0;
    private static long Form(Mark mark) => 1L << ((int)mark.Digits * 4 + (int)mark.Around);

    internal void Add(Provision part)
    {
        Inside.Add(part);
        // What is quoted here has numbers of its own, which do not count among those of the provision.
        if (part.Quote != Quote) return;
        if (part.IsInline)
        {
            LastInline = part;
            return;
        }
        LastOwn = part;
        _forms |= Form(part.Mark);
        if (part.Mark.Digits == Digits.Dotted) LastDotted = part;
    }

    /// <summary>Whether it is an item of a list that runs on inside a paragraph.</summary>
    internal bool IsInline { get; init; }

    /// <summary>Forgets such items when the same numbers have paragraphs of their own after them: those are the ones that are cited.</summary>
    internal void DropInline(Mark mark)
    {
        if (LastInline is null || !mark.Order.IsFirst) return;
        while (Inside is [.., { IsInline: true } last] && last.Mark.SameForm(mark)) Inside.RemoveAt(Inside.Count - 1);
        LastInline = null;
    }

    /// <summary>What it is.</summary>
    public ProvisionKind Kind { get; internal set; }

    /// <summary>Its number or letter as printed, without what stands around it: "7a", "2", "IV", "109²", "4.2". Empty for an annex without a number. What is
    /// repealed or left out together has a range: "41–43".</summary>
    public string Number { get; }

    /// <summary>Its title, when it has one.</summary>
    public string? Title { get; internal set; }

    /// <summary>
    /// How it is cited, in the language of the document: "art. 7 ust. 2 pkt 3 lit. a", "§ 5 ust. 1", "Section 4.2(b)", "załącznik nr 2 ust. 1". Chapters are not a part of it, and neither is
    /// the annex that an announcement puts the whole act in. Of a quoted one it is the address in the text that is quoted.
    /// </summary>
    public string Address => Addresses.Of(this);

    /// <summary>The address with all that it lies in, which tells apart provisions of the same address: "załącznik nr 1, rozdział 2, art. 7 ust. 2", or for a quoted one "art. 1 pkt 3, „art. 5 ust. 1”".</summary>
    public string Path => Addresses.PathOf(this);

    /// <summary>
    /// Whether it is a part of a text that another provision quotes, as when an act says how an article of another act is to read. It belongs to that provision and is in force elsewhere,
    /// if at all.
    /// </summary>
    public bool IsQuoted => Quote > 0;

    /// <summary>What it lies in; null when it is one of <see cref="ProvisionTree.Roots"/>.</summary>
    public Provision? Parent { get; internal init; }

    /// <summary>What lies in it, in order.</summary>
    public IReadOnlyList<Provision> Children => Inside;

    /// <summary>Index in <see cref="Document.Blocks"/> of the block it starts in.</summary>
    public int FirstBlock { get; internal init; }

    /// <summary>Its first character in the text of that block. One block may start several: "Art. 1. 1. The act…". When the number stands in <see cref="ListItem.Marker"/>, 0.</summary>
    public int Start { get; internal init; }

    /// <summary>Index of the block it ends in. Notes, headers and footers of pages that lie between are not a part of it.</summary>
    public int LastBlock { get; internal set; }

    /// <summary>The character after its last one in the text of <see cref="LastBlock"/>; 0 when that is a table or a picture, which belongs to it as a whole.</summary>
    public int End { get; internal set; }

    /// <summary>The page it starts on; null in formats without pages.</summary>
    public int? Page => Tree.PageOf(this, last: false);

    /// <summary>The page it ends on.</summary>
    public int? LastPage => Tree.PageOf(this, last: true);

    /// <summary>Where it is on the pages: about one area for each block. Empty in formats without places on a page.</summary>
    public IReadOnlyList<PageArea> Areas => field ??= Tree.AreasOf(this);

    /// <summary>Its text, as <see cref="Document.ToText"/> gives it, with everything that lies in it.</summary>
    public string ToText() => Tree.TextOf(this);

    /// <summary>What it is and how much lies in it, for the log. Holds nothing from the file.</summary>
    public override string ToString() => $"{Kind}, {Inside.Count} inside";
}

/// <summary>The provisions of a document, from <see cref="Document.Provisions"/>.</summary>
public sealed partial class ProvisionTree
{
    /// <summary>The outermost ones, in order: articles, chapters, annexes. Empty when the document is not built of provisions.</summary>
    public IReadOnlyList<Provision> Roots => _roots;

    /// <summary>Whether there are none, because the document is of another kind.</summary>
    public bool IsEmpty => _all.Length == 0;

    /// <summary>How many there are.</summary>
    public int Count => _all.Length;

    /// <summary>All of them in the order of the document, each before what lies in it.</summary>
    public IReadOnlyList<Provision> All => _all;

    /// <summary>
    /// Finds a provision by the way it is cited: "art. 7 ust. 2 pkt 3", "Art 7 ustęp 2", "§5", "Section 4.2(b)", "załącznik nr 2 § 1". Case, dots and spaces do not matter, and full words are as good
    /// as short ones. "art. 42" finds "art. 41–43" too when those were repealed together. More than one is given when the address stands in the document more than once, for example in an annex or in a quoted act: those in force here come first, and
    /// <see cref="Provision.Path"/> tells them apart. Empty when there is none, also when only something larger or smaller was found.
    /// </summary>
    public IReadOnlyList<Provision> Find(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return Citation.Find(this, address);
    }

    /// <summary>The smallest provision at a place of the document; null when there is none, as in a preamble or a footnote.</summary>
    /// <param name="block">Index in <see cref="Document.Blocks"/>.</param>
    /// <param name="character">Character of its text.</param>
    public Provision? At(int block, int character = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(block);
        ArgumentOutOfRangeException.ThrowIfNegative(character);
        return Innermost(block, character);
    }

    /// <summary>The smallest provision that holds the whole of a quotation found by <see cref="Document.Locate"/>; null when none does.</summary>
    public Provision? At(QuoteMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        return Holding(match);
    }

    /// <summary>The tree as JSON. The shape is described in docs/json.md. It cannot be read back, because it can always be made again from the document.</summary>
    /// <param name="indented">Whether to write it in lines with indents, for people.</param>
    [SuppressMessage("Design", "CA1024", Justification = "It does work.")]
    public string ToJson(bool indented = false) => ProvisionJson.Write(this, indented);
}
