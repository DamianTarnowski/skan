namespace Skan.Compare;

/// <summary>
/// Finds the numbers of the pages in what is printed on every page, so that "Contract 2026, page 7" is one text on all of them, while another year in it is still seen. A number is that of
/// the page when it is as far from it on several pages, or when the file says that the page is called so.
/// </summary>
internal sealed class PageNumbers
{
    private const int EnoughPages = 3, MostDigits = 5;

    private readonly HashSet<int> _shifts = [0];
    private readonly Dictionary<int, string> _names = [];

    public PageNumbers(Document document, Func<Block, bool> wanted)
    {
        foreach (var page in document.Pages) if (page.Name is { Length: > 0 and <= 12 } name) _names.TryAdd(page.Number, name);
        var seen = new Dictionary<int, HashSet<int>>();
        foreach (var block in document.Blocks)
        {
            if (!wanted(block) || block is not TextBlock { Page: { } page } text) continue;
            foreach (var (start, end) in Numbers(text.Text))
            {
                var shift = int.Parse(text.Text.AsSpan(start, end - start), System.Globalization.CultureInfo.InvariantCulture) - page;
                if (!seen.TryGetValue(shift, out var pages)) seen[shift] = pages = [];
                if (pages.Count < EnoughPages && pages.Add(page) && pages.Count == EnoughPages) _shifts.Add(shift);
            }
        }
    }

    private static List<(int Start, int End)> Numbers(string text)
    {
        var numbers = new List<(int, int)>();
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i])) continue;
            var start = i;
            while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
            if (i - start <= MostDigits && !(start > 0 && char.IsLetter(text[start - 1])) && !(i < text.Length && char.IsLetter(text[i]))) numbers.Add((start, i));
        }
        return numbers;
    }

    /// <summary>The text with spaces in place of the number of its page, so that every other character stays where it is.</summary>
    public string Without(string text, int? page)
    {
        if (page is not { } number) return text;
        char[]? to = null;
        foreach (var (start, end) in Numbers(text))
        {
            var written = text.AsSpan(start, end - start);
            if (_shifts.Contains(int.Parse(written, System.Globalization.CultureInfo.InvariantCulture) - number) || _names.TryGetValue(number, out var name) && written.SequenceEqual(name))
                (to ??= text.ToCharArray()).AsSpan(start, end - start).Fill(' ');
        }
        return to is null ? text : new(to);
    }
}
