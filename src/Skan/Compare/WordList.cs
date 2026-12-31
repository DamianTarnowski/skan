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

    /// <param name="wanted">Which blocks to read.</param>
    /// <param name="shown">What to compare of a text on this page: as many characters as it has, with spaces in place of what does not count.</param>
    public WordList Read(Func<Block, bool> wanted, Func<string, int?, string>? shown = null)
    {
        for (var i = 0; i < document.Blocks.Count; i++)
        {
            var block = document.Blocks[i];
            if (!wanted(block)) continue;
            if (block is TextBlock text)
            {
                _part++;
                Add(new(i, Segment.Whole, _part, 0, QuoteIndex.TextOf(text), text is ListItem { Marker: { Length: > 0 } marker } ? marker : null), shown, block.Page);
            }
            else if (block is Table table)
            {
                _part++;
                if (!string.IsNullOrWhiteSpace(table.Name)) Add(new(i, Segment.Name, _part, 0, table.Name, null), shown, block.Page);
                var row = -1;
                for (var c = 0; c < table.Cells.Count; c++)
                {
                    var cell = table.Cells[c];
                    if (cell.Row != row) (_part, row) = (_part + 1, cell.Row);
                    Add(new(i, c, _part, cell.Column, QuoteIndex.Shown(cell.Text, cell.Spans), null), shown, cell.Page ?? block.Page);
                }
            }
        }
        Words = [.. _words];
        _words.Clear();
        _words.TrimExcess();
        return this;
    }

    private void Add(Segment segment, Func<string, int?, string>? shown, int? page)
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
        Take(shown is null ? segment.Text : shown(segment.Text, page), index);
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
            if ((Is(at, "-") && !IsNumber(at + 1) || Is(at, "·") || Is(at, "*") || names.Key(_words[at].Id) is [var sign] && IsBullet(sign)) && EndsWord(_words[at].End)) { count++; continue; }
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

        // "– 50 EUR" may be an item of a list and may be a debt.
        bool IsNumber(int at) => at < _words.Count && names.Key(_words[at].Id) is ([WordNames.Number, ..] or [>= '0' and <= '9', ..]);
        // Empty boxes and rings are left out, because a full one in their place is an answer. So are signs of money and of comparison, which say something of the number after them.
        static bool IsBullet(char c) => c is '\u2022' or '\u2023' or '\u2043' or '\u2219' or '\u25E6' or '\u25AA' or '\u25AB' or '\u25A0' or '\u25CF' or '\u25C6' or '\u25C7' or >= '\u25B6' and <= '\u25BB'
            or >= '\u2190' and <= '\u2194' or '\u2794' or >= '\u2798' and <= '\u27AF' or >= '\u27B1' and <= '\u27BE' or '\u2756';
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
            // "word – word": the dash is not in the key, but only beside it.
            if ((before[i] & Before.Dash) != 0 && i > 0 && IsApart(text, origins[i - 1], origin) && !(value < _valued.Count && _valued[value].Start < origin))
            {
                var dash = EndOf(text, origins[i - 1]);
                while (dash < origin - 1 && char.IsWhiteSpace(text[dash])) dash++;
                Put(exact ? text.AsSpan(dash, 1) : "-", segment, dash, dash + 1, WordMarks.None);
            }
            if (value < _valued.Count && _valued[value] is var known && known.Start <= origin)
            {
                Put(known.Key, segment, known.Start, known.End, WordMarks.None);
                while (i < key.Length && origins[i] < known.End) i++;
                continue;
            }
            var limit = value < _valued.Count ? _valued[value].Start : int.MaxValue;
            var c = key[i];
            if (c == ' ') { i++; continue; }
            if ((before[i] & Before.Raised) != 0)
            {
                var stop = i + 1;
                while (stop < key.Length && (before[stop] & Before.Raised) != 0) stop++;
                _key.Clear().Append('^').Append(key, i, stop - i);
                Put(exact ? text.AsSpan(origin, End(stop) - origin) : _key.ToString(), segment, origin, End(stop), WordMarks.None);
                i = stop;
                continue;
            }
            if (char.IsAsciiDigit(c) && Account(key, before, origins, i, limit) is > 0 and var last)
            {
                _key.Clear().Append(WordNames.Number);
                for (var at = i; at < last; at++) if (char.IsAsciiDigit(key[at])) _key.Append(key[at]);
                if (exact) _key.Append(WordNames.Written).Append(Raw(text.AsSpan(origin, End(last) - origin)));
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
                // The dots of a list of contents, the line or the dots of a place to fill in: how many there are says nothing.
                while (end < key.Length && key[end] == c && origins[end] < limit) end++;
                if (end - i < LongLeader) end = i + 1;
            }
            var stopAt = End(end);
            if (exact) Put(Raw(text.AsSpan(origin, stopAt - origin)), segment, origin, stopAt, marks);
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
            else Put(end - i >= LongLeader && !char.IsLetterOrDigit(c) ? c == '-' ? "----" : c == '*' ? "****" : "...." : key.AsSpan(i, end - i), segment, origin, stopAt, marks);
            i = end;

            int End(int at) => Math.Max(origin + 1, EndOf(text, origins[at - 1]));
        }

        static bool IsApart(string text, int from, int to) => to - from > 1 && text.AsSpan(from + 1, to - from - 1).ContainsAny(' ', '\u00A0', '\n');
    }

    /// <summary>The end of the character at this place with its accents. So many accents are folded in one go; those after them are characters of their own.</summary>
    private static int EndOf(string text, int at)
    {
        const int MostInOne = 16;
        var end = at + 1;
        while (end < text.Length && end < at + MostInOne && (char.IsLowSurrogate(text[end]) || text[end] >= '\u0300' && char.GetUnicodeCategory(text[end]) == UnicodeCategory.NonSpacingMark)) end++;
        return end;
    }

    private void Put(ReadOnlySpan<char> key, int segment, int start, int end, WordMarks marks) => _words.Add(new(names.Of(key), segment, start, end, marks));

    /// <summary>The end of an account, a tax number or a telephone: nine digits or more, in groups or not. 0 when there is none. However it is grouped, it is the same.</summary>
    private static int Account(string key, Before[] before, int[] origins, int start, int limit)
    {
        int digits = 0, at = start, end = 0;
        for (var groups = 0; groups < MostGroups; groups++)
        {
            var from = at;
            while (at < key.Length && char.IsAsciiDigit(key[at]) && origins[at] < limit && (before[at] & Before.Raised) == 0) at++;
            if (at == from) break;
            if (at - from == 1 && groups > 0 && digits < 8 || at < key.Length && FoldedText.InWord(key[at]) && origins[at] < limit && (before[at] & Before.Raised) == 0) return 0;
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
            var isUnsure = date.CanSwap || date.ShortYear;
            var key = isUnsure && date.IsDigits ? Tight(written) : string.Create(CultureInfo.InvariantCulture, $"{date.Year}-{date.Month}-{date.Day}");
            // The name of the month in the letters all texts are compared in, or one accent written in two ways would make two dates.
            if (!date.IsDigits) key += "~" + string.Concat(FoldedText.Of(written.ToString()).Key.ToLowerInvariant().Where(char.IsLetter));
            _valued.Add((date.Start, date.End, WordNames.Date + (isUnsure ? WordNames.Unsure.ToString() : "") + key + (exact ? WordNames.Written + Raw(written) : "")));
        }
        var dates = _valued.Count;
        foreach (var number in _values.Numbers)
        {
            var (start, end) = (number.Start, number.End);
            // A dash apart from the number or brackets around it, of which nobody can say whether they are a minus, stay signs of their own beside it.
            if (number.Sign == Sign.Unsure)
            {
                while (start < end && !char.IsAsciiDigit(text[start]) && !(text[start] == '.' && start + 1 < end && char.IsAsciiDigit(text[start + 1]))) start++;
                while (end > start && !char.IsAsciiDigit(text[end - 1]) && text[end - 1] is not ('%' or '‰')) end--;
                if (start == end) continue;
            }
            var written = text.AsSpan(start, end - start);
            // Rows of numbers come out both as one and as many; which of them is meant cannot be known.
            if (number.IsLoose && written.ContainsAny(' ', '\u00A0', '\n')) continue;
            var key = number.Doubt == 0 && (char.IsAsciiDigit(written[^1]) || written[^1] is '%' or '‰')
                ? (number.Sign == Sign.Minus ? "-" : "") + (number.Value / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture) + (number.Of == 100 ? "%" : number.Of == 1000 ? "‰" : "")
                : WordNames.Unsure + Tight(written);
            _valued.Add((start, end, WordNames.Number + key + (exact ? WordNames.Written + Raw(written) : "")));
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

    /// <summary>As it is written, but with one space for any white space.</summary>
    private static string Raw(ReadOnlySpan<char> written)
    {
        if (!written.ContainsAny(" \t\n\r\u00A0\u202F\u2009\u2007")) return written.ToString();
        var to = new StringBuilder(written.Length);
        foreach (var c in written)
            if (!char.IsWhiteSpace(c)) to.Append(c); else if (to.Length > 0 && to[^1] != ' ') to.Append(' ');
        return to.ToString();
    }

    private static string Tight(ReadOnlySpan<char> written)
    {
        var to = new StringBuilder(written.Length);
        foreach (var c in written) if (!char.IsWhiteSpace(c)) to.Append(DateReader.IsDash(c) ? '-' : c == '\u2019' ? '\'' : c);
        return to.ToString();
    }
}
