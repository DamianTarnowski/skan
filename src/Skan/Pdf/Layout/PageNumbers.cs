using System.Globalization;
using Skan.Reading;

namespace Skan.Pdf.Layout;

/// <summary>
/// Finds the numbers of pages that stand right under the text, wherever it ends, and so at another height each time. That is how pages look that were printed from a web page, where the pages of the
/// paper and those of the file need not be the same either. What gives the numbers away is that they count on from page to page. A number that may be a part of the text stays there.
/// </summary>
internal sealed class PageNumbers(ReadContext context)
{
    /// <summary>How many pages of the file one page of the paper may take, and how many numbers have to count on before they are believed.</summary>
    private const int Farthest = 4, Fewest = 4, FewestInRow = 3, FewestSaid = 2, FewestLines = 5, LongestText = 24, MostDigits = 4;

    private static readonly string[] Names = ["page ", "pg. ", "p. ", "strona ", "str. ", "s. ", "seite "], Ofs = [" of ", "/", " / ", " z ", " von "];

    /// <summary>What a line says when it is the number of a page: among which others it counts, and whether its words alone tell what it is, "Page 3 of 80".</summary>
    private readonly record struct Number(string Kind, int Value, bool IsSaid);

    /// <summary>
    /// A line that may be the number of a page. It follows the one at Before, -1 for none. Up to here Length numbers count on, on so many Pages that have a text too; Firm of them stand under a text and
    /// not over it, and strictly each ends the page after the one before.
    /// </summary>
    private readonly record struct Found(LayoutLine Line, int Page, int At, bool IsFirst, bool IsSaid, int Before, int Length, int Pages, int Firm, bool IsStrict);

    private readonly List<Found> _all = [];
    private readonly Dictionary<(string Kind, int Value), int> _last = [];
    private int _at; // how many lines of text there were before

    public void Mark(List<PageParts> pages)
    {
        if (pages.Count < FewestSaid) return;
        foreach (var page in pages) if (page.Frame.Turn == 0) Look(page);
        var isPart = new bool[_all.Count];
        for (var i = _all.Count - 1; i >= 0; i--)
        {
            var one = _all[i];
            var fewest = one.IsSaid ? FewestSaid : one.IsStrict ? FewestInRow : Fewest;
            isPart[i] |= one.Length >= fewest && one.Pages >= Math.Min(fewest, FewestInRow) && one.Pages * 2 >= one.Length && one.Firm * 2 >= one.Length;
            if (!isPart[i]) continue;
            one.Line.Role = one.IsFirst ? BlockRole.PageHeader : BlockRole.PageFooter;
            if (one.Before >= 0) isPart[one.Before] = true;
        }
    }

    private void Look(PageParts page)
    {
        var lowest = 0.0;
        var lines = new List<LayoutLine?>(); // null for a table
        foreach (var region in page.Regions)
        {
            context.Work(region.Lines.Count + 1);
            if (region.Table is not null)
            {
                lowest = Math.Max(lowest, region.Bounds.Bottom);
                lines.Add(null);
            }
            if (region.Frame is not null) continue;
            foreach (var line in region.Lines)
            {
                if (line.Role != BlockRole.Body) continue;
                lowest = Math.Max(lowest, line.Bottom);
                lines.Add(line);
            }
        }
        // A number alone on its page is what the page says.
        var hasText = lines.Count > 1;
        Rows? rows = null;
        var (isFirst, at) = (true, 0);
        foreach (var region in page.Regions)
        {
            if (region.Table is not null) (isFirst, _at, at) = (false, _at + FewestLines, at + 1);
            foreach (var line in region.Lines)
            {
                if (line.Role != BlockRole.Body) continue;
                var isLast = line.Bottom >= lowest;
                // What stands at the left edge is rather the number of a clause, unless nothing comes after it.
                if (region.Frame is null && (isLast || line.Left + line.Right > 0.6 * page.Width) && NumberOf(line.Text) is { } number && (isLast || IsApart(lines, at)) && (rows ??= new(page, context)).IsAlone(region, line))
                    Add(line, number, page.Number, isFirst, isLast, hasText);
                isFirst = false;
                _at++;
                if (region.Frame is null) at++;
            }
        }
    }

    private void Add(LayoutLine line, Number number, int page, bool isFirst, bool isLast, bool hasText)
    {
        var (before, length, pages, firm, isStrict) = (-1, 1, hasText ? 1 : 0, isFirst ? 0 : 1, isLast);
        for (var step = 1; step < Farthest; step++)
        {
            if (!_last.TryGetValue((number.Kind, number.Value - step), out var at)) continue;
            var known = _all[at];
            // Numbers in a list, a scale or a table of contents count on too, but there is no page of text between them.
            if (page - known.Page > Farthest || step > Math.Max(1, page - known.Page) || page == known.Page && _at - known.At <= FewestLines || known.Length < length) continue;
            (before, length) = (at, known.Length + 1);
            (pages, firm) = (known.Pages + (hasText && page > known.Page ? 1 : 0), known.Firm + (isFirst ? 0 : 1));
            isStrict = isLast && known.IsStrict && step == 1 && page == known.Page + 1;
        }
        _last[(number.Kind, number.Value)] = _all.Count;
        _all.Add(new(line, page, _at, isFirst, number.IsSaid, before, length, pages, firm, isStrict));
    }

    /// <summary>Whether a line keeps away from the ones around it: "the sum is", "11" and "units" on three lines of a paragraph are one sentence.</summary>
    private static bool IsApart(List<LayoutLine?> lines, int i)
    {
        var line = lines[i]!;
        return IsWide(i - 1, i - 2) || IsWide(i + 1, i + 2);

        bool IsWide(int next, int far)
        {
            if (next < 0 || next >= lines.Count || lines[next] is not { } near) return false;
            var usual = far >= 0 && far < lines.Count && lines[far] is { } other ? Math.Min(Math.Abs(near.Base - other.Base), 2 * near.Size) : 0;
            return Math.Abs(line.Base - near.Base) > 1.25 * Math.Max(usual, near.Size);
        }
    }

    /// <summary>"3", "- 3 -", "Page 3 of 80", "A-3", "iii".</summary>
    private static Number? NumberOf(string text)
    {
        if (text.Length > LongestText) return null;
        var rest = text.AsSpan().Trim(" |[]\u2022");
        // "- 3 -" is a page, and "-3" may be a loss.
        if (rest.Length > 2 && IsDash(rest[0]) != IsDash(rest[^1])) return null;
        rest = rest.Trim(" -\u2013\u2014");
        var (kind, isNamed) = ("", false);
        foreach (var name in Names)
        {
            if (!rest.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            (kind, isNamed) = ("page ", true);
            rest = rest[name.Length..];
            break;
        }
        if (rest is [>= 'A' and <= 'Z', '-', _, ..])
        {
            kind += rest[0];
            rest = rest[2..];
        }
        var digits = rest.IndexOfAnyExceptInRange('0', '9') is >= 0 and var end ? end : rest.Length;
        if (digits == 0) return Roman(rest) is > 0 and var roman ? new("i" + kind, roman, false) : null;
        if (digits > MostDigits) return null;
        var value = int.Parse(rest[..digits], CultureInfo.InvariantCulture);
        var after = rest[digits..];
        // 2022, 2023 and 2024 are years.
        if (after.IsEmpty) return isNamed || value is < 1900 or > 2100 ? new(kind, value, false) : null;
        foreach (var of in Ofs)
        {
            if (!after.StartsWith(of, StringComparison.OrdinalIgnoreCase) || after.Length - of.Length is 0 or > MostDigits || after[of.Length..].ContainsAnyExceptInRange('0', '9')) continue;
            var all = int.Parse(after[of.Length..], CultureInfo.InvariantCulture);
            return value <= all ? new($"{kind}of {all}", value, isNamed) : null;
        }
        return null;
    }

    private static bool IsDash(char c) => c is '-' or '\u2013' or '\u2014';

    private static int Roman(ReadOnlySpan<char> text)
    {
        if (text.Length is 0 or > 7) return 0;
        var (sum, before) = (0, 0);
        for (var i = text.Length - 1; i >= 0; i--)
        {
            var value = text[i] switch { 'i' => 1, 'v' => 5, 'x' => 10, 'l' => 50, _ => 0 };
            if (value == 0) return 0;
            sum += value < before ? -value : value;
            before = Math.Max(before, value);
        }
        return sum;
    }

    /// <summary>The heights the regions of a page take, in an order that answers quickly whether something stands beside a line.</summary>
    private sealed class Rows
    {
        private readonly Region[] _sorted;
        private readonly double[] _tops;
        private readonly (double Bottom, Region Region, double Second)[] _lowest; // of the regions up to here: how far down the lowest reaches, and the next of another region

        public Rows(PageParts page, ReadContext context)
        {
            context.Work(page.Regions.Count * 4L);
            _sorted = [.. page.Regions.OrderBy(r => r.Bounds.Top)];
            _tops = [.. _sorted.Select(r => r.Bounds.Top)];
            _lowest = new (double, Region, double)[_sorted.Length];
            for (var i = 0; i < _sorted.Length; i++)
            {
                var (bottom, region) = (_sorted[i].Bounds.Bottom, _sorted[i]);
                if (i == 0) _lowest[i] = (bottom, region, double.MinValue);
                else if (_lowest[i - 1] is var before && bottom > before.Bottom) _lowest[i] = (bottom, region, before.Bottom);
                else _lowest[i] = before with { Second = Math.Max(before.Second, bottom) };
            }
        }

        public bool IsAlone(Region region, LayoutLine line)
        {
            var at = Array.BinarySearch(_tops, line.Bottom - 1);
            at = at < 0 ? ~at : at;
            while (at > 0 && at < _tops.Length && _tops[at - 1] >= line.Bottom - 1) at--;
            if (at == 0) return true;
            var (bottom, lowest, second) = _lowest[at - 1];
            return (lowest == region ? second : bottom) <= line.Top + 1;
        }
    }
}
