namespace Skan.Pdf.Layout;

/// <summary>A word on a page, in the direction it is read: <see cref="Left"/> to <see cref="Right"/> along the line, <see cref="Base"/> across it.</summary>
internal sealed class LayoutWord
{
    public required string Text { get; init; }
    public required double Left { get; init; }
    public required double Right { get; init; }
    public required double Base { get; init; }
    public required double Size { get; init; }
    public required double Top { get; init; }
    public required double Bottom { get; init; }
    public bool IsBold { get; init; }
    public bool IsItalic { get; init; }
    public bool IsMono { get; init; }
    public int Mark { get; init; } = -1;
    public short Angle { get; init; }
    public string? Link { get; set; }

    /// <summary>How sure the program was that recognised it on a picture.</summary>
    public double? Confidence { get; init; }

    /// <summary>Raised or lowered against the rest of its line.</summary>
    public TextStyle Script { get; set; }

    /// <summary>Whether the file has a space before it, or behind it, and not only some white.</summary>
    public bool IsAfterSpace { get; init; }

    /// <inheritdoc cref="IsAfterSpace"/>
    public bool IsBeforeSpace { get; init; }

    /// <summary>Whether it touches the word before it, as the ² in 109².</summary>
    public bool IsJoined { get; set; }

    /// <summary>The same word with something in front of it.</summary>
    public LayoutWord With(string text, double left) =>
        new() { Text = text, Left = left, Right = Right, Base = Base, Size = Size, Top = Top, Bottom = Bottom, IsBold = IsBold, IsItalic = IsItalic, IsMono = IsMono, Mark = Mark, Angle = Angle, Link = Link, Confidence = Confidence, IsAfterSpace = IsAfterSpace, IsBeforeSpace = IsBeforeSpace };

    public double Middle => (Left + Right) / 2;
    public double Height => Bottom - Top;
    public Bounds Bounds => new(Left, Top, Right, Bottom);
}

/// <summary>Words that stand in one row without a wide gap between them.</summary>
internal sealed class LayoutLine
{
    public List<LayoutWord> Words { get; } = [];
    public double Left { get; private set; } = double.MaxValue;
    public double Right { get; private set; } = double.MinValue;
    public double Top { get; private set; } = double.MaxValue;
    public double Bottom { get; private set; } = double.MinValue;
    public double Base { get; private set; }
    public double Size { get; private set; }
    public short Angle { get; private set; }
    public BlockRole Role { get; set; }

    /// <summary>Whether it has a wide gap in it, as a title and its page number in a table of contents.</summary>
    public bool IsSpread { get; set; }

    /// <summary>Whether it starts with the number of a clause that hangs in the margin.</summary>
    public bool StartsClause { get; set; }

    private string? _text;

    public string Text => _text ??= string.Concat(Words.Select((w, i) => i == 0 || w.IsJoined ? w.Text : " " + w.Text));
    public double Width => Right - Left;
    public double Height => Bottom - Top;
    public Bounds Bounds => new(Left, Top, Right, Bottom);
    public bool IsBold => Words.Sum(w => w.IsBold ? w.Text.Length : 0) * 2 > Words.Sum(w => w.Text.Length);
    public bool IsWhollyBold => Words.TrueForAll(w => w.IsBold || !w.Text.AsSpan().ContainsAnyExcept("0123456789.,:;()[]-\u2013\u2014\u2022*"));
    public bool IsItalic => Words.Sum(w => w.IsItalic ? w.Text.Length : 0) * 2 > Words.Sum(w => w.Text.Length);
    public bool IsMono => Words.TrueForAll(w => w.IsMono);

    public void Add(LayoutWord word)
    {
        Words.Add(word);
        _text = null;
        (Left, Right) = (Math.Min(Left, word.Left), Math.Max(Right, word.Right));
        (Top, Bottom) = (Math.Min(Top, word.Top), Math.Max(Bottom, word.Bottom));
        if (word.Size > Size || Words.Count == 1) (Size, Base, Angle) = (word.Size, word.Base, word.Angle);
    }

    /// <summary>The dots that lead the eye from a title to its page number stand for nothing. Dots that lead nowhere are a place to write in a form, and stay.</summary>
    private void LeaveOutDots()
    {
        if (Words.Count == 0 || !IsPageNumber(Words[^1].Text.AsSpan().TrimStart('.'))) return;
        var last = Words[^1];
        if (last.Text[0] == '.') // "........3"
        {
            var rest = last.Text.TrimStart('.');
            if (last.Text.Length - rest.Length < 4) return;
            Words[^1] = last.With(rest, Math.Max(last.Left, last.Right - rest.Length * last.Size / 2));
            IsSpread = true;
        }
        var from = Words.Count - 1;
        var dots = 0;
        for (; from > 0 && !Words[from - 1].Text.AsSpan().ContainsAnyExcept(".\u2026_\u00B7"); from--) dots += Words[from - 1].Text.Length;
        if (dots >= 4 || dots > 0 && IsSpread)
        {
            Words.RemoveRange(from, Words.Count - 1 - from);
            IsSpread = true;
        }
        if (Words.Count > 1 && Words[^2].Text is var title && title.TrimEnd('.') is { Length: > 0 } bare && title.Length - bare.Length >= 4) // "Introduction........"
        {
            Words[^2] = Words[^2].With(bare, Words[^2].Left);
            IsSpread = true;
        }
    }

    private static bool IsPageNumber(ReadOnlySpan<char> text) => text.Length is > 0 and < 7 && (!text.ContainsAnyExceptInRange('0', '9') || !text.ContainsAnyExcept("ivxlc"));

    /// <summary>
    /// Whether a word is the rest of the one before it, set higher, lower or smaller, as in 1234 with a small 34 on the same base. Digits go on with digits and letters with letters: a small unit that
    /// touches its number is a word of its own. So is a date beside a price, the small number of a note that is hardly raised, and what follows the "2." of a list.
    /// </summary>
    private static bool GoesOn(LayoutWord before, LayoutWord word, bool isFirst)
    {
        if (before.IsBeforeSpace || word.IsAfterSpace) return false;
        var (size, largest, moved) = (Math.Min(before.Size, word.Size), Math.Max(before.Size, word.Size), Math.Abs(before.Base - word.Base));
        if (word.Left - before.Right is var gap && !(gap > -0.1 * size && gap < 0.05 * size)) return false;
        var isMoved = size >= 0.8 * largest && moved > 0.2 * size;
        if (!IsOfNumber(before.Text[^1]) || !IsOfNumber(word.Text[0])) return isMoved && char.IsLetter(before.Text[^1]) && char.IsLetter(word.Text[0]);
        if (before.Text.AsSpan(1).ContainsAny(OfDates) || word.Text.AsSpan().ContainsAny(OfDates) || IsDate(before.Text) || IsDate(word.Text)) return false;
        return isMoved ? !(isFirst && before.Text[^1] == '.') : size < 0.8 * largest && moved < 0.04 * largest;

        static bool IsOfNumber(char sign) => char.IsAsciiDigit(sign) || sign is ',' or '.';
    }

    private const string OfDates = "-/:\u2013";

    /// <summary>"03.01.2026", and no number with dots between its thousands.</summary>
    private static bool IsDate(ReadOnlySpan<char> text)
    {
        text = text.TrimEnd(".,");
        var first = text.IndexOf('.');
        var last = text.LastIndexOf('.');
        return first is 1 or 2 && last - first is 2 or 3 && text.Length - last is 3 or 5 && !text[(last + 1)..].ContainsAnyExceptInRange('0', '9');
    }

    /// <summary>Marks what is raised or lowered, once the words are all there, and what touches the word before it.</summary>
    public LayoutLine Finish()
    {
        LeaveOutDots();
        // What is small is raised against the large word before it, which may stand higher or lower than the first of the line.
        var near = Words.Find(w => w.Size >= 0.85 * Size)?.Base ?? Base;
        for (var i = 0; i < Words.Count; i++)
        {
            var word = Words[i];
            if (word.Size >= 0.85 * Size) near = word.Base;
            else if (word.Text.Length <= 12)
            {
                var rise = ((Math.Abs(near - Base) > 0.2 * Size ? near : Base) - word.Base) / Size;
                if (rise > 0.12) word.Script = TextStyle.Superscript;
                else if (rise < -0.05) word.Script = TextStyle.Subscript;
            }
        }
        // Small words beside large ones on forms and labels are no exponents: those are short.
        for (int from = 0, to; from < Words.Count; from = to)
        {
            var letters = 0;
            for (to = from; to < Words.Count && Words[to].Script == Words[from].Script; to++) letters += Words[to].Text.Count(char.IsLetter);
            if (Words[from].Script != 0 && letters >= 8) for (var i = from; i < to; i++) Words[i].Script = 0;
        }
        for (var i = 1; i < Words.Count; i++)
        {
            var word = Words[i];
            if ((word.Script != 0 || Words[i - 1].Script != 0) && word.Left - Words[i - 1].Right < 0.12 * Size || GoesOn(Words[i - 1], word, i == 1)) word.IsJoined = true;
        }
        _text = null;
        return this;
    }
}
