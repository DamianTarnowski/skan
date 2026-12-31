using System.Text;

namespace Skan.Quotes;

/// <summary>
/// Finds which words of a page a part of a block is made of, and so the lines it takes. The words and the blocks come from the same page, but in a table or over the end of
/// a page not in the same order, so first the words that lie in the block are compared, then the whole page, then the next one.
/// </summary>
/// <param name="document">The document.</param>
/// <param name="wholeNumbers">Whether what is wanted is a number, which must not be shown inside a longer one: the words of a page are not always those of the text.</param>
internal sealed class AreaFinder(Document document, bool wholeNumbers = false)
{
    private const int MostPagesOfOneBlock = 100, PagesToLookAhead = 3;
    private const int StepsOfWord = 16; // folding a word takes far longer than comparing a letter

    // Looking up which words lie in a block goes through the page. A page of a million words with ten thousand blocks would take too long, so in the end whole blocks are given.
    private long _steps = 200_000_000;
    private Dictionary<int, DocumentPage>? _pages;
    private readonly Dictionary<int, Letters> _letters = [];
    private (int Block, int? Cell, Letters OnPage, Letters InText) _last = (-1, null, Letters.None, Letters.None);

    /// <summary>Letters without spaces and dashes, and for each the word it belongs to, or in the text of a block its place there.</summary>
    private sealed record Letters(string Text, int[] From, IReadOnlyList<Word> Words)
    {
        public static Letters None { get; } = new("", [], []);
    }

    public void Find(List<PageArea> to, int block, int? cell, string text, int start, int stop)
    {
        var whole = document.Blocks[block];
        if (whole is TextBlock { Parts: { Count: > 0 } parts })
        {
            // The parts are in order, so those before what is wanted are passed over quickly.
            int i = 0, high = parts.Count;
            while (i < high) if (parts[(i + high) / 2] is var middle && middle.Start + middle.Length <= start) i = (i + high) / 2 + 1; else high = (i + high) / 2;
            for (; i < parts.Count && parts[i].Start < stop; i++)
            {
                var (from, end) = (parts[i].Start, Math.Min(text.Length, parts[i].Start + parts[i].Length));
                if (end > from) Find(to, block, i, parts[i].Area.Page, parts[i].Area.Bounds, text.AsMemory(from, end - from), Math.Max(start, from) - from, Math.Min(stop, end) - from);
            }
            return;
        }
        var part = cell is { } index ? ((Table)whole).Cells[index] : null;
        if ((part?.Page ?? whole.Page) is not { } page) return;
        // The place of the table is on its first page and says nothing about a cell on another.
        Find(to, block, cell, page, part is null ? whole.Bounds : part.Bounds ?? (page == whole.Page ? whole.Bounds : null), text.AsMemory(), start, stop);
    }

    /// <param name="to">Where the areas go.</param>
    /// <param name="block">The block.</param>
    /// <param name="piece">Which cell of a table or part of a text it is.</param>
    /// <param name="page">Its page.</param>
    /// <param name="bounds">Its place there.</param>
    /// <param name="text">Its text.</param>
    /// <param name="start">Where what is wanted starts in it.</param>
    /// <param name="stop">Where it ends.</param>
    private void Find(List<PageArea> to, int block, int? piece, int page, Bounds? bounds, ReadOnlyMemory<char> text, int start, int stop)
    {
        _pages ??= ByNumber();
        if (_pages.TryGetValue(page, out var known) && known.Words.Count > 0 && Lines(to, block, piece, page, bounds, text, start, stop)) return;
        if (bounds is { } area) to.Add(new(page, area));
    }

    private Dictionary<int, DocumentPage> ByNumber()
    {
        var pages = new Dictionary<int, DocumentPage>();
        foreach (var page in document.Pages) pages.TryAdd(page.Number, page);
        return pages;
    }

    private bool Lines(List<PageArea> to, int block, int? cell, int page, Bounds? bounds, ReadOnlyMemory<char> text, int start, int stop)
    {
        if (_steps <= 0) return false;
        if (_last.Block != block || _last.Cell != cell)
        {
            _steps -= StepsOfWord * (long)_pages![page].Words.Count + text.Length;
            _last = (block, cell, bounds is { } area ? Of(_pages[page].Words.Where(w => Inside(w.Bounds, area))) : Letters.None, OfText(text.ToString()));
            _steps -= StepsOfWord * (long)_last.OnPage.Words.Count;
        }
        var (from, end) = (IndexOf(_last.InText.From, start), IndexOf(_last.InText.From, stop));
        if (from == end) return false;
        var wanted = _last.InText.Text[from..end];
        // Nearly always the words in the block are the text of the block, so what is wanted stands at the same place in both.
        if (from < _last.OnPage.Text.Length && _last.OnPage.Text.AsSpan(from).StartsWith(wanted) && Fits(_last.OnPage, from, wanted.Length)) return Add(to, page, _last.OnPage, from, wanted.Length);
        var fallback = QuoteSearch.Fallback(wanted);
        _steps -= _last.OnPage.Text.Length;
        // Otherwise the nearest place is taken, because the same words may stand in the block twice.
        if (Nearest(_last.OnPage, wanted, fallback, from) is { } inBlock) return Add(to, page, _last.OnPage, inBlock, wanted.Length);
        if (wholeNumbers)
        {
            // A 5 stands on any page, so outside of its block it counts only when there is no other.
            var (letters, places, last) = (OfPage(page), 0, 0);
            _steps -= letters.Text.Length;
            QuoteSearch.Find(letters.Text, wanted, fallback, i => { if (Fits(letters, i, wanted.Length)) (places, last) = (places + 1, i); return false; });
            return places == 1 && Add(to, page, letters, last, wanted.Length);
        }
        // All of it may stand on one of the next pages, when the block began on this one. This is asked first, because its first words may be the first words of another sentence here.
        for (var at = page; at < page + PagesToLookAhead && _pages!.ContainsKey(at) && _steps > 0; at++)
        {
            var letters = OfPage(at);
            _steps -= letters.Text.Length;
            int? found = null;
            QuoteSearch.Find(letters.Text, wanted, fallback, i => { found ??= i; return true; });
            if (found is { } i) return Add(to, at, letters, i, wanted.Length);
        }
        var done = 0;
        var first = to.Count;
        for (var at = page; at < page + MostPagesOfOneBlock && _pages!.ContainsKey(at) && _steps > 0; at++)
        {
            var letters = OfPage(at);
            _steps -= letters.Text.Length + wanted.Length - done;
            var rest = wanted[done..];
            if (done > 0 && rest.Length < 4) return true; // two or three letters, or the number of a footnote, stand on any page
            var table = done == 0 ? fallback : QuoteSearch.Fallback(rest);
            int? found = null;
            var (length, last) = QuoteSearch.Find(letters.Text, rest, table, i => { found ??= i; return true; });
            if (found is { } i) return Add(to, at, letters, i, rest.Length);
            // A part of it ends this page. Two or three letters agree anywhere, so less than a word's worth proves nothing.
            if (length >= Math.Min(4, rest.Length)) { Add(to, at, letters, last - length, length); done += length; }
            else if (done > 0) break;
        }
        to.RemoveRange(first, to.Count - first);
        // The number of a footnote may stand elsewhere on the page than in the text, so at last only the letters are compared. They still have to be a word or two.
        var (own, bare) = (OnlyLetters(_last.OnPage), string.Concat(wanted.Where(char.IsLetter)));
        _steps -= own.Text.Length;
        return bare.Length >= 6 && Nearest(own, bare, QuoteSearch.Fallback(bare), from) is { } place && Add(to, page, own, place, bare.Length);
    }

    private static Letters OnlyLetters(Letters letters)
    {
        var kept = Enumerable.Range(0, letters.Text.Length).Where(i => char.IsLetter(letters.Text[i])).ToArray();
        return new(string.Concat(kept.Select(i => letters.Text[i])), [.. kept.Select(i => letters.From[i])], letters.Words);
    }

    /// <summary>Whether a number found among the letters of a page does not go on in the same word.</summary>
    private bool Fits(Letters letters, int from, int length)
    {
        if (!wholeNumbers) return true;
        return !GoesOn(from) && !GoesOn(from + length);

        bool GoesOn(int at) => at > 0 && at < letters.Text.Length && char.IsAsciiDigit(letters.Text[at]) && char.IsAsciiDigit(letters.Text[at - 1]) && letters.From[at] == letters.From[at - 1];
    }

    private int? Nearest(Letters letters, string wanted, int[] fallback, int near)
    {
        int? best = null;
        QuoteSearch.Find(letters.Text, wanted, fallback, i =>
        {
            if (Fits(letters, i, wanted.Length) && (best is not { } b || Math.Abs(i - near) < Math.Abs(b - near))) best = i;
            return false;
        });
        return best;
    }

    private Letters OfPage(int number)
    {
        if (_letters.TryGetValue(number, out var known)) return known;
        if (_letters.Count > 8) _letters.Clear();
        _steps -= StepsOfWord * (long)_pages![number].Words.Count;
        return _letters[number] = Of(_pages![number].Words);
    }

    private static Letters Of(IEnumerable<Word> words)
    {
        var text = new StringBuilder();
        var of = new List<int>();
        var list = new List<Word>();
        foreach (var word in words)
        {
            var letters = Reduced(word.Text);
            text.Append(letters);
            for (var i = 0; i < letters.Length; i++) of.Add(list.Count);
            list.Add(word);
        }
        return new(text.ToString(), [.. of], list);
    }

    private static Letters OfText(string text)
    {
        var folded = FoldedText.Of(text);
        var letters = new StringBuilder(folded.Key.Length);
        var from = new List<int>(folded.Key.Length);
        for (var i = 0; i < folded.Key.Length; i++)
        {
            if (folded.Key[i] is ' ' or '-') continue;
            letters.Append(folded.Key[i]);
            from.Add(folded.Origins[i]);
        }
        return new(letters.ToString(), [.. from], []);
    }

    /// <summary>Index of the first letter that comes from this place in the text or from a later one.</summary>
    private static int IndexOf(int[] from, int place)
    {
        int low = 0, high = from.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (from[middle] < place) low = middle + 1; else high = middle;
        }
        return low;
    }

    private static readonly System.Buffers.SearchValues<char> Plain = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");

    private static string Reduced(string text)
    {
        if (text.Length > 0 && !text.AsSpan().ContainsAnyExcept(Plain)) return text;
        var key = FoldedText.Of(text).Key;
        return key.AsSpan().ContainsAny(' ', '-') ? key.Replace(" ", "").Replace("-", "") : key;
    }

    private static bool Inside(Bounds word, Bounds area)
    {
        var (x, y) = ((word.Left + word.Right) / 2, (word.Top + word.Bottom) / 2);
        return x >= area.Left - 1 && x <= area.Right + 1 && y >= area.Top - 1 && y <= area.Bottom + 1;
    }

    /// <summary>Adds the words the letters belong to, joined into lines.</summary>
    private static bool Add(List<PageArea> to, int page, Letters letters, int from, int length)
    {
        Bounds? line = null;
        for (int i = letters.From[from], last = letters.From[from + length - 1]; i <= last; i++)
        {
            var word = letters.Words[i].Bounds;
            if (line is { } so && SameLine(so, word)) line = so.Union(word);
            else
            {
                if (line is { } full) to.Add(new(page, full));
                line = word;
            }
        }
        if (line is { } rest) to.Add(new(page, rest));
        return true;
    }

    private static bool SameLine(Bounds line, Bounds word)
    {
        var height = Math.Min(line.Height, word.Height);
        var common = Math.Min(line.Bottom, word.Bottom) - Math.Max(line.Top, word.Top);
        var gap = Math.Max(word.Left - line.Right, line.Left - word.Right);
        return common >= height / 2 && gap <= 6 * Math.Max(line.Height, word.Height);
    }
}
