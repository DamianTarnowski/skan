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

    /// <summary>Raised or lowered against the rest of its line.</summary>
    public TextStyle Script { get; set; }

    /// <summary>Whether it touches the word before it, as the ² in 109².</summary>
    public bool IsJoined { get; set; }

    /// <summary>The same word with something in front of it.</summary>
    public LayoutWord With(string text, double left) =>
        new() { Text = text, Left = left, Right = Right, Base = Base, Size = Size, Top = Top, Bottom = Bottom, IsBold = IsBold, IsItalic = IsItalic, IsMono = IsMono, Mark = Mark, Angle = Angle, Link = Link };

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

    private string? _text;

    public string Text => _text ??= string.Concat(Words.Select((w, i) => i == 0 || w.IsJoined ? w.Text : " " + w.Text));
    public double Width => Right - Left;
    public double Height => Bottom - Top;
    public Bounds Bounds => new(Left, Top, Right, Bottom);
    public bool IsBold => Words.Sum(w => w.IsBold ? w.Text.Length : 0) * 2 > Words.Sum(w => w.Text.Length);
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

    /// <summary>The dots that lead the eye from a title to its page number stand for nothing, and there may be a hundred of them: one sign is left.</summary>
    private void LeaveOutDots()
    {
        for (var i = 0; i < Words.Count; i++)
        {
            var end = i;
            var dots = 0;
            for (; end < Words.Count && !Words[end].Text.AsSpan().ContainsAnyExcept(".…_·"); end++) dots += Words[end].Text.Length;
            if (dots >= 4)
            {
                Words.RemoveRange(i, end - i);
                IsSpread = true;
                i--;
            }
            else if (Words[i].Text is { Length: > 5 } text && text.IndexOf(".....", StringComparison.Ordinal) is > 0 and var at) // "Introduction........3"
            {
                IsSpread = true;
                var rest = text[at..].TrimStart('.');
                var size = Words[i].Size;
                Words[i] = Words[i].With(text[..at], Words[i].Left);
                if (rest.Length > 0) Words.Insert(i + 1, Words[i].With(rest, Math.Max(Words[i].Left, Words[i].Right - rest.Length * size / 2)));
            }
            else i = Math.Max(i, end - 1);
        }
    }

    /// <summary>Marks what is raised or lowered, once the words are all there, and what touches the word before it.</summary>
    public LayoutLine Finish()
    {
        LeaveOutDots();
        for (var i = 0; i < Words.Count; i++)
        {
            var word = Words[i];
            if (word.Size < Size * 0.85 && word.Text.Length <= 12)
            {
                var rise = (Base - word.Base) / Size;
                if (rise > 0.12) word.Script = TextStyle.Superscript;
                else if (rise < -0.05) word.Script = TextStyle.Subscript;
            }
            if (i > 0 && (word.Script != 0 || Words[i - 1].Script != 0) && word.Left - Words[i - 1].Right < 0.12 * Size) word.IsJoined = true;
        }
        _text = null;
        return this;
    }
}
