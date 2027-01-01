using Skan.Quotes;

namespace Skan.Values;

/// <summary>Makes the places of numbers, references and the like, with their areas on the page.</summary>
internal sealed class PlaceMaker(Document document)
{
    private readonly AreaFinder _finder = new(document, wholeNumbers: true);

    /// <summary>A text with formats is put together anew each time it is asked for, and a long one may hold many numbers.</summary>
    private readonly Dictionary<ValueIndex.Place, string> _texts = [];

    public QuoteMatch At(QuoteMatchKind kind, ValueIndex.Place place, int start, int end, CellScale? under = null)
    {
        var block = document.Blocks[place.Block];
        var cell = place.Cell >= 0 ? ((Table)block).Cells[place.Cell] : null;
        if (!_texts.TryGetValue(place, out var text)) _texts[place] = text = cell is not null ? QuoteIndex.Shown(cell.Text, cell.Spans) : place.Cell == ValueIndex.Name ? ((Table)block).Name! : QuoteIndex.TextOf(block);
        var areas = new List<PageArea>();
        if (place.Cell != ValueIndex.Name) _finder.Find(areas, place.Block, cell is null ? null : place.Cell, text, start, end);
        var here = cell?.Page ?? block.Page;
        return new(kind, text[start..end])
        {
            Ranges = [place.Cell == ValueIndex.Name ? new(place.Block, 0, 0) : new(place.Block, start, end - start) { Cell = cell is null ? null : place.Cell }],
            Areas = areas,
            IsRecognized = block.IsRecognized,
            Page = areas.Count > 0 ? areas[0].Page : here,
            LastPage = areas.Count > 0 ? areas[^1].Page : here,
            Scale = under is not { Noughts: > 0 } scale ? 1 : scale.IsSure ? scale.Times : null,
        };
    }
}
