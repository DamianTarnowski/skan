namespace Skan.Units;

/// <summary>How the number of a unit is written, without the word before it.</summary>
internal enum Digits : byte { None, Number, Dotted, Letter, Double, Roman, UpperLetter, UpperRoman, Dash }

/// <summary>What stands around the number.</summary>
internal enum Around : byte { None, Dot, Bracket, Brackets }

/// <summary>The language of the document, as far as it decides what a number is called.</summary>
internal enum Tongue : byte { English, Polish, German }

/// <summary>The value of a number, to be compared with others: the 109, 2 and a of 109²a, or the 4 and 2 of 4.2.</summary>
internal readonly record struct Order(int Main, int Raised = 0, string Letters = "", string Before = "") : IComparable<Order>
{
    public int CompareTo(Order other) => Main != other.Main ? Main.CompareTo(other.Main) : Raised != other.Raised ? Raised.CompareTo(other.Raised)
        : Letters.Length != other.Letters.Length && (Letters.StartsWith(other.Letters, StringComparison.Ordinal) || other.Letters.StartsWith(Letters, StringComparison.Ordinal)) ? Letters.Length.CompareTo(other.Letters.Length)
        : string.CompareOrdinal(Letters, other.Letters);

    public bool IsFirst => Main == 1 && Raised == 0;

    /// <summary>Whether this comes right after another: 6 after 5, 5a after 5, 6 after 5c.</summary>
    public bool Follows(Order other) => Before == other.Before && (Main == other.Main ? CompareTo(other) > 0 : Main == other.Main + 1);

    /// <summary>Whether a few may be missing between them.</summary>
    public bool ComesAfter(Order other, int gap) => Before == other.Before && CompareTo(other) > 0 && Main - other.Main <= gap;

    /// <summary>The same for dotted numbers of any depth: 4.3 comes after 4.2.3, and 5 after 4.7.3. The first number in which they differ decides.</summary>
    public bool GoesOnAfter(Order other, int gap)
    {
        if (Before == other.Before) return ComesAfter(other, gap);
        for (var depth = 0; ; depth++)
        {
            var (own, its) = (At(depth), other.At(depth));
            if (own < 0 || its < 0) return own >= 0;
            if (own != its) return own > its && own - its <= gap;
        }
    }

    /// <summary>The number at a depth: 7 is the second of 4.7.3; -1 below the last one.</summary>
    public int At(int depth)
    {
        var from = 0;
        while (from < Before.Length)
        {
            var dot = Before.IndexOf('.', from) is >= 0 and var at ? at : Before.Length;
            if (depth-- == 0) return int.TryParse(Before.AsSpan(from, dot - from), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : -1;
            from = dot + 1;
        }
        return depth == 0 ? Main : -1;
    }
}

/// <summary>What a text starts with that may be the start of a unit: "Art. 7a.", "§ 5", "2)", "(b)", "–".</summary>
internal readonly record struct Mark(Digits Digits, Around Around, string Number, Order Order)
{
    /// <summary>The kind the word before the number says; null when there is none.</summary>
    public ProvisionKind? Word { get; init; }

    /// <summary>The word as addresses write it: "Section", "Schedule", "załącznik nr".</summary>
    public string Label { get; init; } = "";

    /// <summary>For i, v, x and the like: what it is worth as a Roman number, when it may be a letter or a number.</summary>
    public int Roman { get; init; }

    /// <summary>Where it starts in the text of the block.</summary>
    public int Start { get; init; }

    /// <summary>Whether the number of a footnote touches it. Consolidated acts print a changed paragraph so, and when two versions are given both have the same number.</summary>
    public bool Noted { get; init; }

    /// <summary>The last number of a range, "Art. 41–43. (repealed)"; null for everything else.</summary>
    public Order? Upper { get; init; }

    /// <summary>What the next one has to come after.</summary>
    public Order Last => Upper ?? Order;

    /// <summary>Whether an opening quotation mark stands before it.</summary>
    public bool Quoted { get; init; }

    /// <summary>Whether the paragraph or letter stands right after the number, "Section 7(b)(iv)".</summary>
    public bool IsGlued { get; init; }

    public bool IsGroup => Word is >= ProvisionKind.Part and <= ProvisionKind.Subchapter;
    public bool IsMain => Word is ProvisionKind.Article or ProvisionKind.Section or ProvisionKind.Clause;
    public bool SameForm(Mark other) => Digits == other.Digits && Around == other.Around;
}

/// <summary>A block as the builder of units sees it, or a part of one when units start in the middle of it.</summary>
internal sealed class Lead
{
    public int Block, From, To;
    public Mark[] Marks = [];

    /// <summary>What stands after the marks when it is short, without the numbers of footnotes; otherwise null.</summary>
    public string? Rest;

    public bool IsText, IsHeading, IsBullet, IsItem, IsBold;

    /// <summary>A line of a table of contents.</summary>
    public bool IsContents;

    /// <summary>The name of an annex printed as the header of a page.</summary>
    public bool IsHeader;
    public bool EndsWithColon, EndsWithComma, EndsSentence, StartsLower, StartsWithDash, IsSignature;

    /// <summary>Whether it ends with a closing quotation mark, and how many are open more than closed in it.</summary>
    public bool EndsQuote, EndsStraight, StartsQuote;

    /// <summary>Whether the first character is a quotation mark that opens, also when the text closes it again.</summary>
    public bool StartsWithMark;
    public int Open;

    /// <summary>An item of a list that runs on inside a paragraph.</summary>
    public InlineLists.Item? Inline;

    public int Length => To - From;
    public double? Left;
    public int? Page;
}
