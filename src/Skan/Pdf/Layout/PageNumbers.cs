using Skan.Reading;

namespace Skan.Pdf.Layout;

/// <summary>
/// Finds the numbers of pages that stand right under the text, wherever it ends, and so at another height each time. That is how pages look that were printed from a web page, where the pages of the
/// paper and those of the file need not be the same either. What gives the numbers away is that they count on from page to page.
/// </summary>
internal sealed class PageNumbers(ReadContext context)
{
    /// <summary>How many pages of the file one page of the paper may take, and how many have to count on before they are believed.</summary>
    private const int Farthest = 4, Fewest = 4, FewestInRow = 3, LongestText = 24, MostDigits = 4;

    private static readonly string[] Names = ["page ", "pg. ", "p. ", "strona ", "str. ", "s. ", "seite "], Ofs = [" of ", "/", " / ", " z ", " von "];

    /// <summary>A line that may be the number of a page. It follows the one at Before, -1 for none; Length numbers count on up to here, on so many Pages, and strictly when each stands on the page after the one before.</summary>
    private readonly record struct Found(LayoutLine Line, bool IsFirst, int Page, int Value, int Before, int Length, int Pages, bool IsStrict);

    public void Mark(List<PageParts> pages)
    {
        if (pages.Count < FewestInRow) return;
        var all = new List<Found>();
        var last = new Dictionary<(string Kind, int Value), int>();
        foreach (var page in pages)
        {
            if (page.Frame.Turn != 0) continue;
            var isFirst = true;
            var lowest = 0.0;
            foreach (var region in page.Regions)
            {
                context.Work(region.Lines.Count);
                if (region.Table is not null) lowest = Math.Max(lowest, region.Bounds.Bottom);
                foreach (var line in region.Lines) if (line.Role == BlockRole.Body && region.Frame is null) lowest = Math.Max(lowest, line.Bottom);
            }
            foreach (var region in page.Regions)
                foreach (var line in region.Lines)
                {
                    if (line.Role != BlockRole.Body) continue;
                    // What stands at the left edge is rather the number of a clause, unless nothing comes after it.
                    if (region.Frame is null && (line.Left + line.Right > 0.6 * page.Width || line.Bottom >= lowest) && ValueOf(line.Text) is var (kind, value, isSaid) && IsAlone(page, region, line))
                    {
                        if (isSaid) line.Role = RoleOf(isFirst); else Add(line, isFirst, page.Number, kind, value);
                    }
                    isFirst = false;
                }
        }
        var isPart = new bool[all.Count];
        for (var i = all.Count - 1; i >= 0; i--)
        {
            var one = all[i];
            // A scale beside a chart and the numbers in a table of contents count on too, but on one page.
            isPart[i] |= one.Length >= (one.IsStrict ? FewestInRow : Fewest) && one.Pages >= FewestInRow && one.Pages * 3 >= one.Length;
            if (!isPart[i]) continue;
            one.Line.Role = RoleOf(one.IsFirst);
            if (one.Before >= 0) isPart[one.Before] = true;
        }

        void Add(LayoutLine line, bool isFirst, int page, string kind, int value)
        {
            var (before, length, on, isStrict) = (-1, 1, 1, true);
            for (var step = 1; step < Farthest; step++)
            {
                if (!last.TryGetValue((kind, value - step), out var at) || all[at] is var known && (page - known.Page > Farthest || step > Math.Max(1, page - known.Page)) || all[at].Length < length) continue;
                (before, length) = (at, all[at].Length + 1);
                (on, isStrict) = (all[at].Pages + (page > all[at].Page ? 1 : 0), all[at].IsStrict && step == 1 && page == all[at].Page + 1);
            }
            last[(kind, value)] = all.Count;
            all.Add(new(line, isFirst, page, value, before, length, on, isStrict));
        }
    }

    private static BlockRole RoleOf(bool isFirst) => isFirst ? BlockRole.PageHeader : BlockRole.PageFooter;

    private bool IsAlone(PageParts page, Region region, LayoutLine line)
    {
        context.Work(page.Regions.Count);
        return !page.Regions.Exists(r => r != region && r.Bounds.Top < line.Bottom - 1 && r.Bounds.Bottom > line.Top + 1);
    }

    /// <summary>"3", "- 3 -", "Page 3 of 80", "A-3", "iii": the number, what numbers it counts among, and whether the words alone say what it is.</summary>
    private static (string Kind, int Value, bool IsSaid)? ValueOf(string text)
    {
        if (text.Length > LongestText) return null;
        var rest = text.AsSpan().Trim(" -\u2013\u2014|[]\u2022");
        var kind = "";
        var isNamed = false;
        foreach (var name in Names)
        {
            if (!rest.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            isNamed = true;
            rest = rest[name.Length..];
            break;
        }
        if (rest is [>= 'A' and <= 'Z', '-', _, ..])
        {
            kind = rest[..1].ToString();
            rest = rest[2..];
        }
        var digits = rest.IndexOfAnyExceptInRange('0', '9') is >= 0 and var end ? end : rest.Length;
        if (digits == 0) return Roman(rest) is > 0 and var roman ? ("i" + kind, roman, false) : null;
        if (digits > MostDigits) return null;
        var value = int.Parse(rest[..digits], System.Globalization.CultureInfo.InvariantCulture);
        var after = rest[digits..];
        if (after.IsEmpty) return (kind, value, false);
        foreach (var of in Ofs)
            if (after.StartsWith(of, StringComparison.OrdinalIgnoreCase) && after.Length > of.Length && !after[of.Length..].ContainsAnyExceptInRange('0', '9')) return (kind, value, isNamed);
        return null;
    }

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
}
