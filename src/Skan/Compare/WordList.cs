using System.Globalization;
using System.Text;
using Skan.Output;
using Skan.Quotes;
using Skan.Values;

namespace Skan.Compare;

/// <summary>A text that belongs together: that of a block, of a cell, or the name of a table.</summary>
/// <param name="Block">Index of the block.</param>
/// <param name="Cell">Index of the cell; <see cref="Whole"/> for a block of text and <see cref="Name"/> for the name of a table.</param>
/// <param name="Part">Counts paragraphs and rows of tables: what is compared as one.</param>
/// <param name="Column">Column of the cell.</param>
/// <param name="Text">The text as the outputs give it.</param>
/// <param name="Marker">The number in front of an item of a list.</param>
internal readonly record struct Segment(int Block, int Cell, int Part, int Column, string Text, string? Marker)
{
    public const int Whole = -1, Name = -2;
}

[Flags]
internal enum WordMarks : byte
{
    None = 0,
    /// <summary>Belongs to the number or the bullet in front of a paragraph.</summary>
    Label = 1,
    /// <summary>Is a part of <see cref="Segment.Marker"/>, and so not of the text.</summary>
    Marker = 2,
    /// <summary>A hyphen with a space after it was left out of the word.</summary>
    Joined = 4,
}

/// <summary>A word, a number, a date or a punctuation mark.</summary>
internal readonly record struct ListedWord(int Id, int Segment, int Start, int End, WordMarks Marks)
{
    public bool IsLabel => (Marks & WordMarks.Label) != 0;

    /// <summary>Whether it stands in <see cref="Segment.Marker"/> and its places are those there.</summary>
    public bool IsMarker => (Marks & WordMarks.Marker) != 0;

    /// <summary>Where it starts in the text of its block; what is in front of the text starts where the text does.</summary>
    public int From => IsMarker ? 0 : Start;

    /// <summary>Where it ends in the text of its block.</summary>
    public int To => IsMarker ? 0 : End;
}

/// <summary>The words of a document in reading order, in the shape in which they are compared.</summary>
internal sealed class WordList(Document document, WordNames names, bool exact, Effort effort)
{
    private const int MostGroups = 12, LongLeader = 4;

    private readonly List<ListedWord> _words = [];
    private readonly List<Segment> _segments = [];
    private readonly TextValues _values = new();
    private readonly List<(int Start, int End, string Key)> _valued = [];
    private readonly StringBuilder _key = new();
    private int _part = -1;

    public Document Document => document;
    public WordNames Names => names;
    public IReadOnlyList<Segment> Segments => _segments;
    public ListedWord[] Words { get; private set; } = [];
    public bool IsPdf { get; } = document.Format == DocumentFormat.Pdf;

    public int Part(int word) => _segments[Words[word].Segment].Part;

    public WordList Read(Func<Block, bool> wanted)
    {
        for (var i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            if (!wanted(block)) continue;
            if (block is TextBlock text)
            {
                _part++;
                Add(new(i, Segment.Whole, _part, 0, QuoteIndex.TextOf(text), text is ListItem { Marker: { Length: > 0 } marker } ? marker : null));
            }
            else if (block is Table table)
            {
                _part++;
                if (!string.IsNullOrWhiteSpace(table.Name)) Add(new(i, Segment.Name, _part, 0, table.Name, null));
                var row = -1;
                for (var c = 0; c < table.Cells.Count; c++)
                {
                    var cell = table.Cells[c];
                    if (cell.Row != row) (_part, row) = (_part + 1, cell.Row);
                    Add(new(i, c, _part, cell.Column, QuoteIndex.Shown(cell.Text, cell.Spans), null));
                }
            }
        }
        Words = [.. _words];
        _words.Clear();
        _words.TrimExcess();
        return this;
    }

    private void Add(Segment segment)
    {
        var first = _words.Count;
        var index = _segments.Count;
        _segments.Add(segment);
        effort.Pass(segment.Text.Length + 1);
        if (segment.Marker is { } marker)
        {
            Take(marker, index);
            for (var i = first; i < _words.Count; i++) _words[i] = _words[i] with { Marks = WordMarks.Label | WordMarks.Marker };
        }
        var own = _words.Count;
        Take(segment.Text, index);
        if (segment.Cell != Segment.Whole) return;
        for (int i = own, end = own + LabelLength(own, segment.Text); i < end; i++) _words[i] = _words[i] with { Marks = _words[i].Marks | WordMarks.Label };
    }

    /// <summary>How many of the first words of a paragraph are its number: "1.", "2a)", "(iv)", "§ 3.", "–". A paragraph that is nothing but "§ 3" is one too, but one that is only "3." may be anything.</summary>
    private int LabelLength(int first, string text)
    {
        var count = 0;
        for (var labels = 0; labels < 2; labels++)
        {
            var at = first + count;
            if (at >= _words.Count) break;
            if (Is(at, "-") || Is(at, "·") || Is(at, "*") || _words[at] is { End: var bullet } && names.Key(_words[at].Id) is [>= '\u2022' and <= '\u2BFF'] && EndsWord(bullet)) { count++; continue; }
            if (labels == 0 && Is(at, "\"")) at++; // „3. in an act that changes another
            var hasSign = Is(at, "§");
            if (hasSign) at++;
            var isOpen = Is(at, "(");
            if (isOpen) at++;
            if (at >= _words.Count || !IsCounter(_words[at])) break;
            at++;
            if (hasSign && !isOpen && (at == _words.Count || at + 1 == _words.Count && Is(at, "."))) return at + (at < _words.Count ? 1 : 0) - first;
            if (at >= _words.Count || !(Is(at, ")") || !isOpen && Is(at, ".")) || !EndsWord(_words[at].End)) break;
            count = at + 1 - first;
        }
        return first + count < _words.Count ? count : 0;

        bool Is(int at, string key) => at < _words.Count && names.Key(_words[at].Id) == key;
        bool EndsWord(int end) => end < text.Length && char.IsWhiteSpace(text[end]);
        bool IsCounter(ListedWord word)
        {
            var written = text.AsSpan(word.Start, word.End - word.Start);
            if (written.Length is 0 or > 5) return false;
            var digits = 0;
            while (digits < written.Length && char.IsAsciiDigit(written[digits])) digits++;
            if (digits > 3) return false;
            if (digits > 0) return written.Length - digits <= 2 && !written[digits..].ContainsAnyExceptInRange('a', 'z');
            return written.Length == 1 && char.IsLetter(written[0]) || !written.ContainsAnyExcept("ivx") || !written.ContainsAnyExcept("IVXL");
        }
    }

    private void Take(string text, int segment)
    {
        if (text.Length == 0) return;
        var folded = FoldedText.Of(text);
        var (key, before, origins) = (folded.Key, folded.Before, folded.Origins);
        FindValues(text);
        var value = 0;
        for (var i = 0; i < key.Length;)
        {
            var origin = origins[i];
            while (value < _valued.Count && _valued[value].End <= origin) value++;
            if (value < _valued.Count && _valued[value] is var known && known.Start <= origin)
            {
                Put(known.Key, segment, known.Start, known.End, WordMarks.None);
                while (i < key.Length && origins[i] < known.End) i++;
                continue;
            }
            var limit = value < _valued.Count ? _valued[value].Start : int.MaxValue;
            var c = key[i];
            // "word – word": the dash is not in the key, but only beside it.
            if ((before[i] & Before.Dash) != 0 && i > 0 && IsApart(text, origins[i - 1], origin)) Put("-", segment, Dash(text, origins[i - 1] + 1), WordMarks.None);
            if (c == ' ') { i++; continue; }
            if ((before[i] & Before.Raised) != 0)
            {
                var stop = i + 1;
                while (stop < key.Length && (before[stop] & Before.Raised) != 0) stop++;
                _key.Clear().Append('^').Append(key, i, stop - i);
                Put(_key.ToString(), segment, origin, End(stop), WordMarks.None);
                i = stop;
                continue;
            }
            if (char.IsAsciiDigit(c) && Account(key, i) is > 0 and var last)
            {
                _key.Clear().Append(WordNames.Number);
                for (var at = i; at < last; at++) if (char.IsAsciiDigit(key[at])) _key.Append(key[at]);
                if (exact) _key.Append(WordNames.Written).Append(text, origin, End(last) - origin);
                Put(_key.ToString(), segment, origin, End(last), WordMarks.None);
                i = last;
                continue;
            }
            var end = i + 1;
            var marks = WordMarks.None;
            var hasDash = false;
            if (FoldedText.InWord(c))
            {
                for (; end < key.Length && FoldedText.InWord(key[end]) && origins[end] < limit && (before[end] & Before.Raised) == 0; end++)
                {
                    if ((before[end] & Before.Break) != 0) marks |= WordMarks.Joined;
                    if ((before[end] & Before.Dash) == 0) continue;
                    if (IsApart(text, origins[end - 1], origins[end])) break;
                    hasDash = true;
                }
            }
            else if (c is '.' or '_' or '-' or '*' or '·')
            {
                // The dots of a list of contents and of a place to fill in: how many there are says nothing.
                while (end < key.Length && key[end] == c) end++;
                if (end - i < LongLeader) end = i + 1;
            }
            var stopAt = End(end);
            if (exact) Put(text.AsSpan(origin, stopAt - origin), segment, origin, stopAt, marks);
            else if (hasDash)
            {
                _key.Clear().Append(c);
                for (var at = i + 1; at < end; at++)
                {
                    if ((before[at] & Before.Dash) != 0) _key.Append('-');
                    _key.Append(key[at]);
                }
                Put(_key.ToString(), segment, origin, stopAt, marks);
            }
            else Put(end - i >= LongLeader && !char.IsLetterOrDigit(c) ? "...." : key.AsSpan(i, end - i), segment, origin, stopAt, marks);
            i = end;

            int End(int at) => Math.Max(origin + 1, EndOf(text, origins[at - 1]));
        }

        static bool IsApart(string text, int from, int to) => to - from > 1 && text.AsSpan(from + 1, to - from - 1).ContainsAny(' ', '\u00A0', '\n');
        static (int, int) Dash(string text, int from)
        {
            while (from < text.Length - 1 && char.IsWhiteSpace(text[from])) from++;
            return (from, from + 1);
        }
    }

    /// <summary>The end of the character at this place with its accents. So many accents are folded in one go; those after them are characters of their own.</summary>
    private static int EndOf(string text, int at)
    {
        const int MostInOne = 16;
        var end = at + 1;
        while (end < text.Length && end < at + MostInOne && (char.IsLowSurrogate(text[end]) || text[end] >= '\u0300' && char.GetUnicodeCategory(text[end]) == UnicodeCategory.NonSpacingMark)) end++;
        return end;
    }

    private void Put(ReadOnlySpan<char> key, int segment, (int Start, int End) at, WordMarks marks) => Put(key, segment, at.Start, at.End, marks);

    private void Put(ReadOnlySpan<char> key, int segment, int start, int end, WordMarks marks) => _words.Add(new(names.Of(key), segment, start, end, marks));

    /// <summary>The end of an account, a tax number or a telephone: nine digits or more, in groups or not. 0 when there is none. However it is grouped, it is the same.</summary>
    private static int Account(string key, int start)
    {
        int digits = 0, at = start, end = 0;
        for (var groups = 0; groups < MostGroups; groups++)
        {
            var from = at;
            while (at < key.Length && char.IsAsciiDigit(key[at])) at++;
            if (at == from) break;
            if (at - from == 1 && groups > 0 && digits < 8 || at < key.Length && FoldedText.InWord(key[at])) return 0;
            digits += at - from;
            end = at;
            if (at >= key.Length || key[at] is not (' ' or '-')) break;
            at++;
        }
        return digits >= 9 ? end : 0;
    }

    /// <summary>Finds the numbers and dates of a text and gives them keys that say their value, so that 1.234,50 and 1 234,50 are the same word.</summary>
    private void FindValues(string text)
    {
        _valued.Clear();
        // Read as text also in a cell: what is a cell here may be a paragraph in the other document.
        _values.Read(text, false);
        foreach (var date in _values.Dates)
        {
            var written = text.AsSpan(date.Start, date.End - date.Start);
            var key = date.CanSwap || date.ShortYear ? Tight(written) : string.Create(CultureInfo.InvariantCulture, $"{date.Year}-{date.Month}-{date.Day}");
            if (!date.IsDigits) key += "~" + string.Concat(written.ToString().ToLowerInvariant().Where(char.IsLetter));
            _valued.Add((date.Start, date.End, WordNames.Date + key + (exact ? WordNames.Written + written.ToString() : "")));
        }
        var dates = _valued.Count;
        foreach (var number in _values.Numbers)
        {
            var (start, end) = (number.Start, number.End);
            // "– 12 pieces" is an item of a list.
            if (number.Sign == Sign.Unsure && DateReader.IsDash(text[start]) && start + 1 < end && char.IsWhiteSpace(text[start + 1]) && text.AsSpan(0, start).IsWhiteSpace())
                do start++; while (start < end && char.IsWhiteSpace(text[start]));
            var written = text.AsSpan(start, end - start);
            // Rows of numbers come out both as one and as many; which of them is meant cannot be known.
            if (number.IsLoose && written.ContainsAny(' ', '\u00A0', '\n')) continue;
            var isKnown = number.Doubt == 0 && (number.Sign != Sign.Unsure || start != number.Start);
            var key = isKnown && char.IsAsciiDigit(written[^1]) | written[^1] is '%' or '‰'
                ? (number.Sign == Sign.Minus ? "-" : "") + (number.Value / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture) + (number.Of == 100 ? "%" : number.Of == 1000 ? "‰" : "")
                : Tight(written);
            _valued.Add((start, end, WordNames.Number + key + (exact ? WordNames.Written + written.ToString() : "")));
        }
        if (dates > 0 && _valued.Count > dates || !IsInOrder()) Sort();
    }

    private bool IsInOrder()
    {
        for (var i = 1; i < _valued.Count; i++) if (_valued[i].Start < _valued[i - 1].End) return false;
        return true;
    }

    /// <summary>Puts them in order. Of those that lie in each other a date wins, and otherwise the first and longest.</summary>
    private void Sort()
    {
        _valued.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Key[0] != b.Key[0] ? a.Key[0] == WordNames.Date ? -1 : 1 : b.End.CompareTo(a.End));
        var kept = 0;
        for (var i = 0; i < _valued.Count; i++)
        {
            if (kept > 0 && _valued[i].Start < _valued[kept - 1].End)
            {
                if (_valued[i].Key[0] == WordNames.Date && _valued[kept - 1].Key[0] != WordNames.Date) _valued[kept - 1] = _valued[i];
                continue;
            }
            _valued[kept++] = _valued[i];
        }
        _valued.RemoveRange(kept, _valued.Count - kept);
    }

    private static string Tight(ReadOnlySpan<char> written)
    {
        var to = new StringBuilder(written.Length);
        foreach (var c in written) if (!char.IsWhiteSpace(c)) to.Append(DateReader.IsDash(c) ? '-' : c == '\u2019' ? '\'' : c);
        return to.ToString();
    }
}
