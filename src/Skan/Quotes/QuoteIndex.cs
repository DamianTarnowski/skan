using System.Runtime.CompilerServices;
using System.Text;
using Skan.Output;

namespace Skan.Quotes;

/// <summary>What <see cref="Document.Locate"/> searches: the texts of the blocks one after another. Made at the first question about a document and kept as long as the document is.</summary>
internal sealed class QuoteIndex
{
    private static readonly ConditionalWeakTable<Document, QuoteIndex> Known = [];

    public static QuoteIndex Of(Document document) => Known.GetValue(document, d => new(d));

    /// <summary>Text of a block, or of a cell when Cell is not negative. Base is where it starts among all the texts of its stream.</summary>
    private readonly record struct Segment(int Block, int Cell, int Base, string Text)
    {
        public const int Whole = -1, Label = -2;
    }

    /// <summary>One way to read the document from its start to its end.</summary>
    private sealed class Stream(List<Segment> segments, FoldedText text)
    {
        public List<Segment> Segments => segments;
        public FoldedText Text => text;
        public string Lower => field ??= text.Key.ToLowerInvariant();

        public int SegmentAt(int position)
        {
            int low = 0, high = segments.Count - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (segments[middle].Base <= position) low = middle; else high = middle - 1;
            }
            return low;
        }
    }

    private readonly Document _document;
    private readonly List<Stream> _streams = [];

    private QuoteIndex(Document document)
    {
        _document = document;
        // A quotation may go over a footnote or the numbers of a list, with them or without them, so the text is read both ways. What is printed on every page is apart from it.
        static bool Printed(Block b) => b.Role is BlockRole.PageHeader or BlockRole.PageFooter;
        static bool Main(Block b) => b.Role is BlockRole.Body or BlockRole.Quoted or BlockRole.Forwarded or BlockRole.Signature; // nobody's sentence goes on after an older mail
        Add(b => !Printed(b), labels: true);
        if (document.Blocks.Any(b => !Printed(b) && (!Main(b) || b is ListItem { Marker.Length: > 0 }))) Add(Main, labels: false);
        if (document.Blocks.Any(Printed)) Add(Printed, labels: false);
    }

    private void Add(Func<Block, bool> wanted, bool labels)
    {
        var segments = new List<Segment>();
        var folder = new Folder(1024);
        var at = 0;
        void Text(int block, int cell, string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            segments.Add(new(block, cell, at, text));
            folder.Add(text, at);
            at = checked(at + text.Length + 1);
            folder.Gap(at - 1);
        }
        for (var i = 0; i < _document.Blocks.Count; i++)
        {
            if (!wanted(_document.Blocks[i])) continue;
            switch (_document.Blocks[i])
            {
                case Table table:
                    Text(i, Segment.Label, table.Name);
                    for (var c = 0; c < table.Cells.Count; c++) Text(i, c, Shown(table.Cells[c].Text, table.Cells[c].Spans));
                    break;
                case var block:
                    if (labels && block is ListItem { Marker: { } marker }) Text(i, Segment.Label, marker);
                    Text(i, Segment.Whole, TextOf(block));
                    break;
            }
        }
        _streams.Add(new(segments, folder.Done()));
    }

    /// <summary>The text as the outputs give it: 109² and not 1092. Of the same length, so places in one are places in the other.</summary>
    public static string Shown(string text, IReadOnlyList<TextSpan> spans)
    {
        if (spans.Count == 0) return text;
        var to = new StringBuilder(text.Length);
        Inline.Plain(to, text, spans);
        return to.ToString();
    }

    public static string TextOf(Block block) => block switch
    {
        TextBlock text => Shown(text.Text, text.Spans),
        Picture picture => picture.Description ?? "",
        _ => "",
    };

    public QuoteMatches Locate(string quote, LocateOptions options)
    {
        List<QuoteMatch> exact = [], normalized = [], anyCase = [];
        var isComplete = true;
        var seen = new HashSet<(int, int, int)>();
        var areas = new AreaFinder(_document);
        Search(quote, plain: true);
        // A star may belong to the text, so the marks are taken away in two steps, and only when the quotation is not found as it is.
        foreach (var inside in (ReadOnlySpan<bool>)[false, true])
            if (exact.Count + normalized.Count + anyCase.Count == 0 && QuoteSearch.WithoutMarkdown(quote, inside) is { } clean) Search(clean, plain: false);
        QuoteMatch[] all = [.. InOrder(exact).Concat(InOrder(normalized)).Concat(InOrder(anyCase)).Take(options.MaxMatches)];
        return new(all, isComplete && all.Length == exact.Count + normalized.Count + anyCase.Count);

        void Search(string words, bool plain)
        {
            var folded = FoldedText.Of(words);
            if (folded.Key.Length == 0) return;
            foreach (var stream in _streams) if (!QuoteSearch.Hits(stream.Text, stream.Text.Key, folded, options, hit => Take(stream, hit, words, plain, ignoringCase: false))) isComplete = false;
            if (!options.IgnoreCase) return;
            // Only after all the ways to read the text, or a place found in other letters would keep out the same one in the right letters.
            var lower = new FoldedText(folded.Key.ToLowerInvariant(), folded.Before, folded.Origins);
            foreach (var stream in _streams) if (!QuoteSearch.Hits(stream.Text, stream.Lower, lower, options, hit => IsOfOtherLetters(stream, hit, folded.Key) ? Take(stream, hit, words, plain, ignoringCase: true) : true)) isComplete = false;
        }

        // A place with the right letters was either given already or is over the limit of those.
        static bool IsOfOtherLetters(Stream stream, Hit hit, string key) => !stream.Text.Key.AsSpan(hit.Start, hit.End - hit.Start).Trim('-').SequenceEqual(key.AsSpan().Trim('-'));

        // Says whether more places are wanted.
        bool Take(Stream stream, Hit hit, string words, bool plain, bool ignoringCase)
        {
            var (from, last) = (stream.Text.Origins[hit.Start], stream.Text.Origins[hit.End - 1]);
            var (first, final) = (stream.SegmentAt(from), stream.SegmentAt(last));
            var segments = stream.Segments;
            from -= segments[first].Base;
            var end = QuoteSearch.EndOf(segments[final].Text, last - segments[final].Base);
            var place = (segments[first].Block, segments[first].Cell, from);
            if (seen.Contains(place)) return true;
            if (ignoringCase ? anyCase.Count >= options.MaxMatches : normalized.Count >= options.MaxMatches && (!plain || exact.Count >= options.MaxMatches)) return false;
            // Of a million places over the limit no texts are made.
            if (first == final && exact.Count >= options.MaxMatches && plain && !ignoringCase && QuoteSearch.Same(words.AsSpan().Trim(), segments[first].Text.AsSpan(from, end - from)))
            {
                isComplete = false;
                return true;
            }
            var text = new StringBuilder();
            for (var i = first; i <= final; i++)
            {
                if (i > first) text.Append(segments[i].Block == segments[i - 1].Block ? ' ' : '\n');
                var start = i == first ? from : 0;
                text.Append(segments[i].Text, start, (i == final ? end : segments[i].Text.Length) - start);
            }
            var kind = ignoringCase ? QuoteMatchKind.IgnoringCase
                : plain && QuoteSearch.Same(words.AsSpan().Trim(), text.ToString()) ? QuoteMatchKind.Exact : QuoteMatchKind.Normalized;
            var list = kind switch { QuoteMatchKind.Exact => exact, QuoteMatchKind.Normalized => normalized, _ => anyCase };
            if (list.Count >= options.MaxMatches)
            {
                isComplete = false;
                return true;
            }
            seen.Add(place);
            list.Add(Describe(new QuoteMatch(kind, text.ToString()), segments, first, from, final, end, areas));
            return true;
        }
    }

    private static IEnumerable<QuoteMatch> InOrder(List<QuoteMatch> matches) => matches.OrderBy(m => m.Ranges[0].Block).ThenBy(m => m.Ranges[0].Cell ?? -1).ThenBy(m => m.Ranges[0].Start);

    private QuoteMatch Describe(QuoteMatch match, List<Segment> segments, int first, int from, int final, int end, AreaFinder finder)
    {
        var ranges = new List<QuoteRange>();
        var areas = new List<PageArea>();
        int? page = null, lastPage = null;
        var isRecognized = false;
        for (var i = first; i <= final; i++)
        {
            var segment = segments[i];
            isRecognized |= _document.Blocks[segment.Block].IsRecognized;
            var start = i == first ? from : 0;
            var stop = i == final ? end : segment.Text.Length;
            if (segment.Cell == Segment.Label) (start, stop) = (0, 0);
            // The number of an item and its text are one place, not two.
            if (ranges.Count > 0 && ranges[^1] is { Length: 0, Cell: null } label && label.Block == segment.Block && segment.Cell == Segment.Whole) ranges.RemoveAt(ranges.Count - 1);
            ranges.Add(new(segment.Block, start, stop - start) { Cell = segment.Cell >= 0 ? segment.Cell : null });
            var known = areas.Count;
            if (stop > start) finder.Find(areas, segment.Block, segment.Cell >= 0 ? segment.Cell : null, segment.Text, start, stop);
            var here = segment.Cell >= 0 ? ((Table)_document.Blocks[segment.Block]).Cells[segment.Cell].Page ?? _document.Blocks[segment.Block].Page : _document.Blocks[segment.Block].Page;
            page ??= areas.Count > known ? areas[known].Page : here;
            lastPage = areas.Count > known ? areas[^1].Page : here ?? lastPage;
        }
        return match with { Ranges = ranges, Areas = areas, IsRecognized = isRecognized, Page = page, LastPage = lastPage };
    }
}
