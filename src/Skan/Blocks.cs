using System.Globalization;
using Skan.Office;
using Skan.Reading;

namespace Skan;

/// <summary>A rectangle on a page as people see it (after rotation), in points (1/72 inch) from its upper left corner.</summary>
public readonly record struct Bounds(double Left, double Top, double Right, double Bottom)
{
    /// <summary>Width.</summary>
    public double Width => Right - Left;

    /// <summary>Height.</summary>
    public double Height => Bottom - Top;

    /// <summary>The smallest rectangle that holds both.</summary>
    public Bounds Union(Bounds other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    /// <summary>Left, top, right and bottom as they stand in JSON, such as "[72, 90.5, 180.2, 104]".</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"[{Math.Round(Left, 3)}, {Math.Round(Top, 3)}, {Math.Round(Right, 3)}, {Math.Round(Bottom, 3)}]");
}

/// <summary>What part of the document a block belongs to.</summary>
public enum BlockRole
{
    /// <summary>The text itself.</summary>
    Body,
    /// <summary>Printed at the top of the pages, again and again.</summary>
    PageHeader,
    /// <summary>Printed at the bottom of the pages, such as the page number.</summary>
    PageFooter,
    /// <summary>A footnote or an endnote.</summary>
    Footnote,
    /// <summary>A comment somebody left beside the text.</summary>
    Comment,
    /// <summary>Notes of the speaker under a slide.</summary>
    SpeakerNotes,
    /// <summary>In a mail: an older one that it answers, with the line above it, such as "On … Anna wrote:". What was written between the quoted lines is <see cref="Body"/>.</summary>
    Quoted,
    /// <summary>
    /// In a mail: another one that it hands on, with the names and dates above it. Unlike <see cref="Quoted"/>, those who got the mail may see it here for the first time, and it is often all
    /// there is to the mail. Everything that the other mail quotes belongs to it.
    /// </summary>
    Forwarded,
    /// <summary>In a mail: the signature of the sender, or a line such as "Sent from my iPhone".</summary>
    Signature,
}

/// <summary>A piece of a document: <see cref="Heading"/>, <see cref="Paragraph"/>, <see cref="ListItem"/>, <see cref="Code"/>, <see cref="Table"/> or <see cref="Picture"/>.</summary>
/// <remarks>These six are all there are. More may come in a later version, so a <c>switch</c> over them should have a case for the rest.</remarks>
public abstract record Block
{
    private protected Block() { }

    /// <summary>What it is called in JSON. Being internal, it also keeps others from making blocks of their own, which no output would know.</summary>
    internal abstract string TypeName { get; }

    /// <summary>The page (slide, sheet) it is on, counted from 1; null in formats without pages, such as Word.</summary>
    public int? Page { get; init; }

    /// <summary>Where it is on the page; null when the format does not say.</summary>
    public Bounds? Bounds { get; init; }

    /// <summary>What it belongs to.</summary>
    public BlockRole Role { get; init; }

    /// <summary>
    /// Whether it was read from a picture of the page by another program and put in by <see cref="Document.WithRecognized"/>, and not taken from the file. Such a text may be wrong in any letter or digit,
    /// so a program that shows it should say so and point to the original.
    /// </summary>
    public bool IsRecognized { get; init; }

    /// <summary>How sure that program was, from 0 to 1: the mean of <see cref="Word.Confidence"/> over the letters of the block. Null when it did not say, or the block comes from the file.</summary>
    public double? Confidence { get; init; }
}

/// <summary>A block made of text: <see cref="Heading"/>, <see cref="Paragraph"/>, <see cref="ListItem"/> or <see cref="Code"/>.</summary>
public abstract record TextBlock : Block
{
    private protected TextBlock(string text) => Text = text;

    /// <summary>The text, without line breaks other than those the author made.</summary>
    public string Text { get; init => field = value ?? throw new ArgumentNullException(nameof(value)); }

    /// <summary>Parts of <see cref="Text"/> that look different or lead somewhere, in order, not overlapping.</summary>
    public IReadOnlyList<TextSpan> Spans { get; init => field = Listed<TextSpan>.Of(value); } = Listed<TextSpan>.Of([]);

    /// <summary>
    /// Where the text stands when the end of a page or of a column cuts it: its parts in order, with nothing but a space between them. Empty when it stands in one place, which
    /// <see cref="Block.Page"/> and <see cref="Block.Bounds"/> give; otherwise those are the place of the first part.
    /// </summary>
    public IReadOnlyList<TextPart> Parts { get; init => field = Listed<TextPart>.Of(value); } = Listed<TextPart>.Of([]);

    /// <summary>Only while the document is being read.</summary>
    internal IReadOnlyList<TextMark> Marks { get; init; } = [];
}

/// <summary>A part of a text that goes on over a page or a column: from <paramref name="Start"/>, <paramref name="Length"/> characters (UTF-16). A word that was divided by a hyphen is cut where the hyphen stood.</summary>
/// <param name="Start">Where it starts in the text.</param>
/// <param name="Length">How long it is.</param>
/// <param name="Area">Its page and its place there.</param>
public readonly record struct TextPart(int Start, int Length, PageArea Area);

/// <summary>A heading.</summary>
/// <param name="Text">The text.</param>
/// <param name="Level">From 1, the title, to 6.</param>
public sealed record Heading(string Text, int Level) : TextBlock(Text)
{
    internal override string TypeName => "heading";
}

/// <summary>A paragraph.</summary>
/// <param name="Text">The text.</param>
public sealed record Paragraph(string Text) : TextBlock(Text)
{
    internal override string TypeName => "paragraph";
}

/// <summary>An item of a list.</summary>
/// <param name="Text">The text, without the mark in front.</param>
public sealed record ListItem(string Text) : TextBlock(Text)
{
    internal override string TypeName => "listItem";

    /// <summary>How deep the list lies in other lists; 0 is the outermost.</summary>
    public int Level { get; init; }

    /// <summary>What stands in front of a numbered item, such as "1." or "b)"; null for a bullet.</summary>
    public string? Marker { get; init; }
}

/// <summary>Text whose line breaks and spaces matter.</summary>
/// <param name="Text">The text.</param>
public sealed record Code(string Text) : TextBlock(Text)
{
    internal override string TypeName => "code";
}

/// <summary>How a part of a text looks.</summary>
[Flags]
public enum TextStyle
{
    /// <summary>As the rest.</summary>
    None = 0,
    /// <summary>Bold.</summary>
    Bold = 1,
    /// <summary>Italic.</summary>
    Italic = 2,
    /// <summary>Crossed out.</summary>
    Strikethrough = 4,
    /// <summary>Raised, as the 2 in "art. 109²" or the number of a footnote. The outputs write digits as ², so 109² does not turn into 1092.</summary>
    Superscript = 8,
    /// <summary>Lowered, as in H₂O.</summary>
    Subscript = 16,
    /// <summary>Letters of one width, as in a program.</summary>
    Code = 32,
}

/// <summary>A part of a text: from <paramref name="Start"/>, <paramref name="Length"/> characters (UTF-16).</summary>
public readonly record struct TextSpan(int Start, int Length, TextStyle Style)
{
    /// <summary>Address it leads to. Only web and mail addresses are given; anything else in a file from a stranger is left out.</summary>
    public string? Link { get; init; }
}

/// <summary>A table. Only cells that have something in them are listed, so a large sparse sheet stays small.</summary>
/// <param name="RowCount">Number of rows.</param>
/// <param name="ColumnCount">Number of columns.</param>
/// <param name="Cells">The cells, row by row.</param>
public sealed partial record Table(int RowCount, int ColumnCount, IReadOnlyList<TableCell> Cells) : Block
{
    internal override string TypeName => "table";

    /// <summary>The cells, row by row.</summary>
    public IReadOnlyList<TableCell> Cells { get; init => field = Listed<TableCell>.Of(value); } = Listed<TableCell>.Of(Cells);

    /// <summary>Name of the sheet, or the caption.</summary>
    public string? Name { get; init; }

    /// <summary>How many rows at the top are a header; 0 when the file does not say and it cannot be told.</summary>
    public int HeaderRows { get; init; }

    /// <summary>The last page, when the table goes on over several; otherwise null.</summary>
    public int? LastPage { get; init; }
}

/// <summary>A cell of a table.</summary>
/// <param name="Row">Its row, from 0.</param>
/// <param name="Column">Its column, from 0.</param>
/// <param name="Text">The text as a person sees it, so a number or a date comes in the format of the sheet, and the white space around it is gone.</param>
public sealed record TableCell(int Row, int Column, string Text)
{
    /// <summary>How many rows it covers.</summary>
    public int RowSpan { get; init; } = 1;

    /// <summary>How many columns it covers.</summary>
    public int ColumnSpan { get; init; } = 1;

    /// <summary>The number behind the text, unrounded, when the cell of a sheet holds one. <see cref="Table.Values"/> gives it as a decimal, and reads the numbers that other tables have only as text.</summary>
    public double? Number { get; init; }

    /// <summary>A decimal: <see cref="Number"/> with the digits that a double cannot hold. Null when there are none, which is nearly always.</summary>
    internal object? Exact { get; init; }

    /// <summary>The formula, when the cell of a sheet has one.</summary>
    public string? Formula { get; init; }

    /// <summary>Address in a sheet, such as "B7".</summary>
    public string? Address { get; init; }

    /// <summary>The page it is on, when the table goes over several.</summary>
    public int? Page { get; init; }

    /// <summary>Where it is on the page.</summary>
    public Bounds? Bounds { get; init; }

    /// <summary>Parts of the text that look different or lead somewhere.</summary>
    public IReadOnlyList<TextSpan> Spans { get; init => field = Listed<TextSpan>.Of(value); } = Listed<TextSpan>.Of([]);
}

/// <summary>A picture.</summary>
public sealed record Picture : Block
{
    private readonly Bytes _data;
    private readonly long? _size;

    internal override string TypeName => "picture";

    /// <summary>What the author wrote for those who cannot see it.</summary>
    public string? Description { get; init; }

    /// <summary>Type of <see cref="Data"/>, such as "image/jpeg"; null when it is not known or the picture was not asked for.</summary>
    public string? ContentType { get; init; }

    /// <summary>The file of the picture, when <see cref="ReadOptions.PictureData"/> asked for it. It comes from the document as it was, so treat it as a file from a stranger.</summary>
    public ReadOnlyMemory<byte> Data { get => _data.Memory; init => _data = new(value); }

    /// <summary>How many bytes the file of the picture has, also when <see cref="Data"/> was left out of the JSON that the document was made from. 0 when the picture was not asked for.</summary>
    public long Size { get => _size ?? Data.Length; init => _size = value; }

    /// <summary>Width in pixels, when known.</summary>
    public int? PixelWidth { get; init; }

    /// <summary>Height in pixels, when known.</summary>
    public int? PixelHeight { get; init; }
}
