using Skan.Reading;

namespace Skan.Web;

/// <summary>What an element of MathML does with what is in it.</summary>
internal enum MathPart : byte
{
    /// <summary>No part of a formula.</summary>
    None,
    Group, Leaf, Words, Space, Fraction, Above, Accent, Below, Both, Root, Square, Row, Rows, Fenced,
    /// <summary>The same formula in another language, for programs. Browsers do not show it.</summary>
    Note,
}

/// <summary>Formulas in one line, as people type them and as those of Word are written: a/b, x^2, √(a+b), ∑_(i=1)^n.</summary>
internal sealed partial class HtmlPage
{
    private int _index = -1; // where a fraction, an index or the name of a function ended

    private static MathPart Part(ReadOnlySpan<char> name, HtmlTag tag, MathPart around)
    {
        if (tag == HtmlTag.Math) return MathPart.Group;
        if (tag == HtmlTag.A && around != MathPart.None) return MathPart.Group;
        if (tag != HtmlTag.Other) return MathPart.None; // elements of pages end a formula that was left open
        if (name.IndexOf(':') is >= 0 and < 5 and var colon) name = name[(colon + 1)..]; // books write "m:mfrac"
        else if (around == MathPart.None) return MathPart.None;
        Span<char> small = stackalloc char[16];
        if (name.Length > small.Length) return around == MathPart.None ? MathPart.None : MathPart.Group;
        small = small[..name.ToLowerInvariant(small)];
        if (around == MathPart.None) return small is "math" ? MathPart.Group : MathPart.None;
        return small switch
        {
            "mi" or "mn" or "mo" or "ms" => MathPart.Leaf,
            "mtext" => MathPart.Words,
            "mspace" => MathPart.Space,
            "mfrac" => MathPart.Fraction,
            "msup" => MathPart.Above,
            "mover" => MathPart.Accent,
            "msub" or "munder" => MathPart.Below,
            "msubsup" or "munderover" => MathPart.Both,
            "mroot" => MathPart.Root,
            "msqrt" => MathPart.Square,
            "mtr" or "mlabeledtr" => MathPart.Row,
            "mtable" => MathPart.Rows,
            "mfenced" => MathPart.Fenced,
            "annotation" or "annotation-xml" => MathPart.Note,
            _ => MathPart.Group,
        };
    }

    private void StartPart(HtmlTokens token, ref Element around, ref Element element)
    {
        var part = ++around.Parts;
        if (around.Math == MathPart.None) _index = -1;
        // Where the last cell with something in it ends.
        if (around.Math is MathPart.Row or MathPart.Rows && _text.Length != around.Last) around.Inner = _text.Length;
        var before = (around.Math, part) switch
        {
            (MathPart.Fraction, 2) => "/",
            (MathPart.Accent, 2) when element.Math == MathPart.Leaf => "",
            (MathPart.Above or MathPart.Accent, 2) or (MathPart.Both, 3) => "^",
            (MathPart.Below or MathPart.Both, 2) => "_",
            (MathPart.Root, 2) => "^(1/",
            (MathPart.Row, > 1) => ", ",
            (MathPart.Fenced, > 1) => around.Between!,
            (MathPart.Rows, > 1) => "; ",
            _ => "",
        };
        if (around.Math == MathPart.Row) _text.Append(before, around.Look.Text, around.Link); // the first cell may be empty, and then the space after the row above stays
        else if (before.Length > 0) Sign(before, around);
        around.Last = _text.Length;
        element.Over = around.Math == MathPart.Accent && part == 2 && element.Math == MathPart.Leaf;
        element.Closes = around.Math == MathPart.Root && part == 2;
        element.Stands = around.Math is MathPart.Fraction or MathPart.Above or MathPart.Accent or MathPart.Below or MathPart.Both or MathPart.Root && element.Math is not (MathPart.Leaf or MathPart.Words or MathPart.Space);
        (element.From, element.Taken) = (_text.Length, _text.Taken);
        if (element.Math == MathPart.Square) _text.Append("√", element.Look.Text, element.Link);
        else if (element.Math == MathPart.Fenced)
        {
            _text.Append(Fence(HtmlAttribute.Open, "("), element.Look.Text, element.Link);
            (element.Between, element.After) = (Fence(HtmlAttribute.Separators, ",") is { Length: > 0 } sign ? sign + " " : "", Fence(HtmlAttribute.Close, ")"));
        }
        else if (element.Math == MathPart.Space) _text.Space();
        element.Inner = element.Last = _text.Length;

        // A bracket is one letter; anything longer is no bracket.
        string Fence(HtmlAttribute side, string otherwise) => token[side]?.Trim() is { Length: <= 4 } sign ? sign : otherwise;
    }

    /// <summary>A line or a hat over a letter is written on it. Anything else over it is an index.</summary>
    private ReadOnlySpan<char> Over(ReadOnlySpan<char> text, ref Element element)
    {
        element.Over = false;
        var accent = text is not [var sign] ? "" : sign switch
        {
            '\u00AF' or '\u203E' or '\u02C9' => "\u0304",
            '^' or '\u02C6' => "\u0302",
            '~' or '\u02DC' or '\u223C' => "\u0303",
            '.' or '\u02D9' => "\u0307",
            '\u00A8' => "\u0308",
            '\u2192' => "\u20D7",
            (>= '\u0300' and < '\u0370') or (>= '\u20D0' and < '\u2100') => sign.ToString(),
            _ => "",
        };
        _text.NoSpace();
        if (accent.Length > 0 && _text.EndsWithLetter) return accent;
        Sign("^", element);
        return text;
    }

    private void EndPart(in Element element)
    {
        var isHere = element.Taken == _text.Taken;
        if (isHere && element.Math == MathPart.Square) _context.Work(1 + _text.Bracket(element.Inner) / 16);
        if (isHere && element.Math is MathPart.Row or MathPart.Rows && _text.Length == element.Last) _text.Cut(element.Inner); // no commas for the empty cells at the end
        if (element.After is { Length: > 0 }) Sign(element.After, element);
        if (isHere && element.Stands) _context.Work(1 + _text.Bracket(element.From) / 16);
        if (element.Closes) Sign(")", element);
        if (element.Math is MathPart.Fraction or MathPart.Above or MathPart.Accent or MathPart.Below or MathPart.Both) _index = _text.Length;
    }

    private void Sign(string sign, in Element element)
    {
        _text.NoSpace();
        _text.Append(sign, element.Look.Text, element.Link);
    }
}
