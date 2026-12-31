using System.Text;
using Skan.Pdf;
using Skan.Pdf.Layout;
using Skan.Reading;

namespace Skan.Recognition;

/// <summary>Puts recognised pages into a document: makes blocks of them, takes out what they replace, and finds the place for the rest.</summary>
internal sealed class Insertion(Document document, ReadContext context)
{
    /// <summary>How far a box of the other program may be off, in points.</summary>
    private const double Slack = 2;

    private const string Missed = "Some of the text that an earlier program had recognised on the page was replaced, although nothing new was found at its place.";

    private readonly Dictionary<int, DocumentPage> _old = [];
    private readonly Dictionary<int, Sheet> _sheets = [];
    private readonly Dictionary<int, List<Block>> _new = []; // for each recognised page

    /// <summary>What was read on a page.</summary>
    /// <param name="Page">The page of the document.</param>
    /// <param name="Words">The words, in points, and whether each was cut from a line that runs up or down.</param>
    /// <param name="Lines">The lines, in points.</param>
    /// <param name="HasPlaces">Whether the other program said where its words stand.</param>
    /// <param name="HasText">Whether it found any text at all.</param>
    private sealed record Sheet(DocumentPage Page, List<(Word Word, bool IsStanding)> Words, List<Bounds> Lines, bool HasPlaces, bool HasText)
    {
        /// <summary>
        /// Whether the text that the file has on the page is itself recognised, or cannot be read. When the page was only a scan, what it has now came from an earlier call, and the rest is really of the file.
        /// That such a page was a scan is known by its <see cref="DocumentPage.ScannedParts"/>.
        /// </summary>
        public bool Replaces => Page.Content == PageContent.Unreadable || Page.Content == PageContent.ScanWithText && Page.ScannedParts.Count == 0;

        /// <summary>Words that the page has and that stay.</summary>
        public List<Word> Kept { get; } = [];

        /// <summary>Where text of the page stays that is no picture.</summary>
        public List<Place> Staying { get; } = [];

        public Places? Read { get; set; }
        public RecognizedWords.Sheet? Laid { get; set; }
    }

    public Document With(IEnumerable<RecognizedPage> pages)
    {
        context.Work(document.Blocks.Count + document.Pages.Count);
        foreach (var page in document.Pages) _old.TryAdd(page.Number, page);
        var reader = new RecognizedWords(context);
        foreach (var page in pages) _sheets[page.Number] = Read(page, reader);
        WithoutTwice();
        var (blocks, moved) = WithoutOld();
        foreach (var sheet in _sheets.Values)
        {
            if (sheet.Replaces)
            {
                // Where the old text stays, the new one is not needed.
                var staying = new Places(sheet.Staying, context);
                sheet.Kept.AddRange(sheet.Page.Words.Where(w => !sheet.HasText || staying.Holds(w.Bounds)));
                if (sheet.HasText) sheet.Words.RemoveAll(w => staying.Holds(w.Word.Bounds));
            }
            Look(sheet, reader);
        }
        Layout(reader);
        blocks = Merged(blocks, moved);
        return document with
        {
            Blocks = blocks, Pages = [.. document.Pages.Select(New)], Warnings = [.. document.Warnings.Where(w => !IsSettled(w)), .. context.Warnings],
            Changes = [.. document.Changes.Select(c => c with { At = Moved(c.At) })],
            Comments = [.. document.Comments.Select(c => c with { From = Moved(c.From), To = Moved(c.To), Blocks = [.. c.Blocks.Where(b => b >= 0 && b < moved.Length && moved[b] >= 0).Select(b => moved[b])] })],
        };

        TextPosition? Moved(TextPosition? at) => at is { } place && place.Block >= 0 && place.Block < moved.Length && moved[place.Block] >= 0 ? place with { Block = moved[place.Block] } : null;
    }

    /// <summary>Whether a warning has nothing more to say. Letters that cannot be read are still there when nothing was found in their place.</summary>
    private bool IsSettled(Warning warning) => warning.Page is { } page && _sheets.TryGetValue(page, out var sheet)
        && (warning.Kind == WarningKind.NeedsOcr || warning.Kind == WarningKind.UnreadableText && sheet.Page.Content == PageContent.Unreadable && sheet.HasText && sheet.Staying.Count == 0);

    /// <summary>Whether nothing of the page was text before: a scan, or a page drawn from shapes that another program drew and read.</summary>
    private static bool HadNoText(DocumentPage page) => page.Content is PageContent.Scan or PageContent.Drawing;

    private DocumentPage New(DocumentPage page) => !_sheets.TryGetValue(page.Number, out var sheet) || !ReferenceEquals(sheet.Page, page) ? page : page with
    {
        IsRecognized = true, Content = HadNoText(page) ? PageContent.ScanWithText : page.Content, Words = sheet.Laid is null ? sheet.Kept : [.. sheet.Laid.Words, .. sheet.Kept],
        ScannedParts = HadNoText(page) && page.ScannedParts.Count == 0 ? [new(0, 0, page.Width, page.Height)] : page.ScannedParts,
    };

    // ---- what was read ----

    private Sheet Read(RecognizedPage page, RecognizedWords reader)
    {
        var old = _old[page.Number];
        if (page.Words.Count == 0)
        {
            context.Characters(page.Text?.Length ?? 0);
            var isEmpty = string.IsNullOrWhiteSpace(page.Text);
            _new[page.Number] = isEmpty ? [] : Paragraphs(RecognizedWords.Whole(page.Text!), page.Number);
            return new(old, [], [], false, !isEmpty);
        }
        double x = page.Width > 0 && old.Width > 0 ? old.Width / page.Width : 1, y = page.Height > 0 && old.Height > 0 ? old.Height / page.Height : 1;
        var words = reader.Clean(page, x, y, out var lost);
        if (lost) context.Warn(WarningKind.LeftOut, "Some words that were recognised on the page have a place that makes no sense, and were left out.", page.Number);
        context.Work(page.Lines.Count);
        return new(old, words, page.Lines.Select(l => RecognizedWords.Place(l, x, y)).OfType<Bounds>().ToList(), true, words.Count > 0);
    }

    /// <summary>Takes out what was recognised where the file has the text itself.</summary>
    private void WithoutTwice()
    {
        var own = new Dictionary<int, List<Place>>();
        foreach (var block in document.Blocks)
        {
            context.Work();
            if (block.IsRecognized || block is Picture) continue;
            foreach (var (page, place) in On(block))
            {
                if (!_sheets.TryGetValue(page, out var sheet) || sheet.Replaces) continue;
                if (!own.TryGetValue(page, out var list)) own[page] = list = [];
                list.Add(place);
            }
        }
        foreach (var (page, sheet) in _sheets)
        {
            if (sheet.Replaces) continue;
            var blocks = new Places(own.GetValueOrDefault(page) ?? [], context);
            context.Work(sheet.Page.Words.Count);
            // After an earlier call some of the words are of the file and some are not.
            sheet.Kept.AddRange(sheet.Page.IsRecognized ? sheet.Page.Words.Where(w => blocks.Holds(w.Bounds)) : sheet.Page.Words);
            if (sheet.Words.Count == 0) continue;
            var words = new Places(sheet.Kept.Select(w => new Place(w.Bounds)), context);
            sheet.Words.RemoveAll(w => words.Holds(w.Word.Bounds, isWord: true) || (sheet.Kept.Count == 0 || sheet.Page.IsRecognized) && blocks.Holds(w.Word.Bounds));
        }
    }

    private void Look(Sheet sheet, RecognizedWords reader)
    {
        if (!sheet.HasPlaces) return;
        var (page, words) = (sheet.Page, sheet.Words.ConvertAll(w => w.Word));
        // A format that does not say how large its pages are.
        double width = page.Width > 0 ? page.Width : Math.Max(1, words.Select(w => w.Bounds.Right).DefaultIfEmpty().Max()), height = page.Height > 0 ? page.Height : Math.Max(1, words.Select(w => w.Bounds.Bottom).DefaultIfEmpty().Max());
        sheet.Laid = reader.Look(page.Number, width, height, words, sheet.Lines, sheet.Words.ConvertAll(w => w.IsStanding));
    }

    /// <summary>Where a block stands, page by page. Of a table only its cells count: something else may stand where it has none.</summary>
    private IEnumerable<(int Page, Place Place)> On(Block block)
    {
        switch (block)
        {
            case TextBlock { Parts: { Count: > 0 } parts }:
                context.Work(parts.Count);
                foreach (var part in parts) yield return (part.Area.Page, new(part.Area.Bounds, part.Length));
                break;
            case Table table when table.Cells.Any(c => c.Bounds is not null):
                context.Work(table.Cells.Count);
                foreach (var cell in table.Cells) if (cell.Bounds is { } box && (cell.Page ?? table.Page) is { } page) yield return (page, new(box));
                break;
            default:
                if (block.Bounds is { } bounds && block.Page is { } number) yield return (number, new(bounds, block is TextBlock { Text: var text } ? text.Length : null));
                break;
        }
    }

    /// <summary>Paragraphs of a text without places: an empty line parts them, and so does a short line that ends a sentence.</summary>
    private List<Block> Paragraphs(string text, int page)
    {
        var output = new List<Block>();
        var part = new List<string>();
        foreach (var line in text.EnumerateLines())
        {
            context.Work(1 + line.Length / 8);
            if (line.IsWhiteSpace()) Flush(); else part.Add(line.Trim().ToString());
        }
        Flush();
        return output;

        void Flush()
        {
            if (part.Count == 0) return;
            var longest = part.Max(l => l.Length);
            var maker = new TextMaker();
            for (var i = 0; i < part.Count; i++)
            {
                maker.Add([.. part[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => new LayoutWord { Text = w, Left = 0, Right = 0, Base = 0, Size = 1, Top = 0, Bottom = 0 })]);
                if (i + 1 < part.Count && (part[i].Length >= 0.75 * longest || !".:!?".Contains(part[i][^1]))) continue;
                output.Add(new Paragraph(maker.Done().Text) { Page = page, IsRecognized = true });
                maker = new();
            }
            part.Clear();
        }
    }

    private void Layout(RecognizedWords reader)
    {
        var sheets = _sheets.Values.Where(s => s.Laid is { Words.Count: > 0 }).Select(s => s.Laid!).ToList();
        if (sheets.Count == 0) return;
        reader.Settle(sheets);
        var layout = new PageLayout(context);
        var parts = new List<PageParts>();
        foreach (var sheet in sheets)
        {
            var (page, words) = reader.Laid(sheet);
            parts.Add(new(sheet.Number, sheet.Width, sheet.Height, sheet.Frame, layout.Read(page, sheet.Frame, words, null), []) { Lines = PdfReader.NoteLines(page, sheet.Frame, context) });
        }
        foreach (var block in new Structure(context, [], false) { IsRecognized = true }.Blocks(parts))
        {
            var number = block.Page!.Value;
            if (!_new.TryGetValue(number, out var list)) _new[number] = list = [];
            list.Add(Back(block));
        }
    }

    /// <summary>The block with its places on the page as it was scanned, which may lie askew.</summary>
    private Block Back(Block block)
    {
        if (block is TextBlock { Parts: { Count: > 0 } parts } text) block = text with { Parts = [.. parts.Select(p => p with { Area = p.Area with { Bounds = On(p.Area.Page, p.Area.Bounds) } })] };
        if (block is Table table) block = table with { Cells = [.. table.Cells.Select(c => c.Bounds is { } b ? c with { Bounds = On(c.Page ?? table.Page!.Value, b) } : c)] };
        return block.Bounds is { } place ? block with { Bounds = On(block.Page!.Value, place) } : block;

        Bounds On(int page, Bounds b) => _sheets[page].Laid!.Straight is { } straight ? straight.Back.Around(b.Left, b.Top, b.Right, b.Bottom) : b;
    }

    // ---- what goes ----

    /// <summary>The blocks without the text that is replaced, and for each old one its new index, or -1 when it is gone or cut.</summary>
    private (List<Block> Blocks, int[] Moved) WithoutOld()
    {
        var output = new List<Block>(document.Blocks.Count);
        var moved = new int[document.Blocks.Count];
        var late = new SortedDictionary<int, List<Block>>(); // what lost its first page, until its new one begins
        for (var i = 0; i < moved.Length; i++)
        {
            var block = document.Blocks[i];
            while (late.Count > 0 && late.First() is var (page, waiting) && (page < block.Page || page == block.Page && block.Role != BlockRole.PageHeader))
            {
                output.AddRange(waiting);
                late.Remove(page);
            }
            var left = Without(block);
            moved[i] = ReferenceEquals(left, block) ? output.Count : -1;
            if (left is null) continue;
            if (left.Page is { } now && now > block.Page)
            {
                if (!late.TryGetValue(now, out var list)) late[now] = list = [];
                list.Add(left);
            }
            else output.Add(left);
        }
        foreach (var rest in late.Values) output.AddRange(rest);
        return (output, moved);
    }

    private Block? Without(Block block)
    {
        switch (block)
        {
            case Picture: return block;
            case TextBlock { Parts: { Count: > 0 } parts } text:
                context.Work(parts.Count);
                var stay = parts.Where(p => !IsGone(block, p.Area.Page, new(p.Area.Bounds, p.Length))).ToList();
                return stay.Count == parts.Count ? block : stay.Count == 0 ? null : Cut(text, stay);
            case Table table when table.Cells.Any(c => c.Bounds is not null):
                var cells = Left(table);
                return cells.Count == table.Cells.Count ? block : cells.Count == 0 ? null : Cut(table, cells);
            default: return IsGone(block, block.Page, block.Bounds is { } box ? new(box, (block as TextBlock)?.Text.Length) : null) ? null : block;
        }
    }

    /// <summary>
    /// Whether the new text takes the place of the old one here. When only a part of it was read, as of a paragraph on a picture that was cut, it stays, and the new words in it go: so nothing is lost, and
    /// nothing comes twice.
    /// </summary>
    private bool IsGone(Block block, int? page, Place? place)
    {
        if (page is not { } number || !_sheets.TryGetValue(number, out var sheet)) return false;
        if (block.IsRecognized) return true; // what is read last counts
        if (!sheet.Replaces || !sheet.HasText) return false;
        if (!sheet.HasPlaces || place is not { } old) return true;
        var found = ReadOn(sheet).Under(old.Box);
        if (found.Count > 0 && (sheet.Page.Content == PageContent.Unreadable || IsCovered(old.Box, found))) return true;
        sheet.Staying.Add(old);
        return false;
    }

    private Places ReadOn(Sheet sheet) => sheet.Read ??= new(sheet.Words.Select(w => new Place(w.Word.Bounds)), context);

    /// <summary>Whether the words run through the whole of a text: no line of it is without one, and they are about as wide.</summary>
    private static bool IsCovered(Bounds box, List<Bounds> words)
    {
        var heights = words.ConvertAll(w => w.Height);
        heights.Sort();
        var high = heights[heights.Count / 2];
        words.Sort((a, b) => a.Top.CompareTo(b.Top));
        var (down, left, right) = (words[0].Bottom, words[0].Left, words[0].Right);
        if (words[0].Top - box.Top > 0.8 * high) return false;
        foreach (var word in words)
        {
            if (word.Top - down > 1.35 * high) return false; // even in a text with wide spaces the next line is nearer
            (down, left, right) = (Math.Max(down, word.Bottom), Math.Min(left, word.Left), Math.Max(right, word.Right));
        }
        return box.Bottom - down <= 0.8 * high && right - left >= 0.6 * box.Width;
    }

    /// <summary>
    /// The cells that stay, page by page. A row goes when each cell of it was read again, and one in which nothing was read stays. When some of a row was read, it goes if the table as a whole was, and
    /// what it had more than the new text gets a warning.
    /// </summary>
    private List<TableCell> Left(Table table)
    {
        context.Work(table.Cells.Count * 2L);
        var output = new List<TableCell>(table.Cells.Count);
        var pages = new Dictionary<int, List<TableCell>>();
        var gone = new HashSet<TableCell>(ReferenceEqualityComparer.Instance);
        foreach (var cell in table.Cells)
        {
            if ((cell.Page ?? table.Page) is not { } page || !_sheets.TryGetValue(page, out var sheet)) continue;
            if (table.IsRecognized || sheet.Replaces && sheet.HasText && !sheet.HasPlaces) gone.Add(cell);
            else if (sheet.Replaces && sheet.HasText)
            {
                if (!pages.TryGetValue(page, out var list)) pages[page] = list = [];
                list.Add(cell);
            }
        }
        foreach (var (page, cells) in pages)
        {
            var sheet = _sheets[page];
            var rows = new Dictionary<int, (int All, int Read)>();
            int all = 0, read = 0;
            foreach (var cell in cells)
            {
                // A cell without a letter has nothing to lose, and one without a place goes with its row.
                var counts = cell.Bounds is not null && cell.Text.AsSpan().IndexOfAnyExcept(" \n.,-_|•") >= 0;
                var found = counts && ReadOn(sheet).Under(cell.Bounds!.Value).Count > 0;
                var (a, b) = rows.GetValueOrDefault(cell.Row);
                rows[cell.Row] = (a + (counts ? 1 : 0), b + (found ? 1 : 0));
                (all, read) = (all + (counts ? 1 : 0), read + (found ? 1 : 0));
            }
            var isWhole = sheet.Page.Content == PageContent.Unreadable && read > 0;
            foreach (var cell in cells)
            {
                var row = rows[cell.Row];
                if (read > 0 && (isWhole || row.Read == row.All || row.Read > 0 && read >= 0.8 * all))
                {
                    gone.Add(cell);
                    if (row.Read < row.All && !isWhole) context.Warn(WarningKind.LeftOut, Missed, page);
                }
                else if (cell.Bounds is { } box) sheet.Staying.Add(new(box));
            }
        }
        foreach (var cell in table.Cells) if (!gone.Contains(cell)) output.Add(cell);
        return output;
    }

    /// <summary>The parts of a text that stay, one after another.</summary>
    private TextBlock Cut(TextBlock text, List<TextPart> stay)
    {
        context.Work((long)stay.Count * (1 + text.Spans.Count));
        var to = new StringBuilder();
        var (spans, parts) = (new List<TextSpan>(), new List<TextPart>());
        var end = 0;
        foreach (var part in stay)
        {
            // A word may go on over the end of a page. Where a part between them is gone, they are two.
            if (to.Length > 0 && part.Start > end) to.Append(' ');
            end = part.Start + part.Length;
            var shift = to.Length - part.Start;
            to.Append(text.Text, part.Start, part.Length);
            parts.Add(part with { Start = part.Start + shift });
            foreach (var span in text.Spans)
            {
                int start = Math.Max(span.Start, part.Start), stop = Math.Min(span.Start + span.Length, end);
                if (stop > start) spans.Add(span with { Start = start + shift, Length = stop - start });
            }
        }
        return text with { Text = to.ToString(), Spans = spans, Parts = parts.Count > 1 ? parts : [], Page = parts[0].Area.Page, Bounds = parts[0].Area.Bounds };
    }

    /// <summary>The rows of a table that stay, moved up.</summary>
    private static Table Cut(Table table, List<TableCell> stay)
    {
        var rows = stay.Select(c => c.Row).Distinct().Order().ToArray();
        // How many rows that stay come before an old one.
        int Before(long row) => Array.BinarySearch(rows, (int)Math.Min(row, int.MaxValue)) is var at && at < 0 ? ~at : at;
        var pages = stay.Select(c => c.Page ?? table.Page).OfType<int>().ToList();
        int? first = pages.Count > 0 ? pages.Min() : table.Page, last = pages.Count > 0 ? pages.Max() : null;
        var places = stay.Where(c => (c.Page ?? table.Page) == first).Select(c => c.Bounds).OfType<Bounds>().ToList();
        return table with
        {
            RowCount = rows.Length, HeaderRows = Before(table.HeaderRows), Cells = [.. stay.Select(c => c with { Row = Before(c.Row), RowSpan = Math.Max(1, Before((long)c.Row + c.RowSpan) - Before(c.Row)) })],
            Page = first, LastPage = last == first ? null : last, Bounds = places.Count > 0 ? places.Aggregate((a, b) => a.Union(b)) : null, Marks = [],
        };
    }

    // ---- what comes ----

    /// <summary>Puts the new blocks of each page among those that it has, or where the page would be.</summary>
    private List<Block> Merged(List<Block> blocks, int[] moved)
    {
        var output = new List<Block>(blocks.Count);
        var places = new int[blocks.Count];
        var waiting = new Queue<int>(_new.Where(n => n.Value.Count > 0).Select(n => n.Key).Order());
        for (int from = 0, end; from < blocks.Count; from = end)
        {
            end = from + 1;
            if (blocks[from].Page is { } page)
            {
                while (waiting.TryPeek(out var before) && before < page) output.AddRange(_new[waiting.Dequeue()]);
                while (end < blocks.Count && blocks[end].Page == page) end++;
                if (waiting.TryPeek(out var here) && here == page)
                {
                    Mix(blocks, from, end, _new[waiting.Dequeue()], output, places);
                    continue;
                }
            }
            for (var i = from; i < end; i++)
            {
                places[i] = output.Count;
                output.Add(blocks[i]);
            }
        }
        while (waiting.TryDequeue(out var rest)) output.AddRange(_new[rest]);
        for (var i = 0; i < moved.Length; i++) if (moved[i] >= 0) moved[i] = places[moved[i]];
        return output;
    }

    /// <summary>Puts each block that the page has before the first new one that stands under it.</summary>
    private void Mix(List<Block> blocks, int from, int end, List<Block> fresh, List<Block> output, int[] places)
    {
        var page = _sheets[blocks[from].Page!.Value].Page;
        // A text without places stands where the scan does: under the head of the page and over its foot.
        var scan = page.ScannedParts.Count > 0 ? page.ScannedParts.Aggregate((a, b) => a.Union(b)) : new Bounds(0, 0, page.Width, page.Height);
        // How high the new blocks from each one on begin. What stands over all of them comes before them, even when nothing is right under it, as under a stamp in a corner.
        var highest = new double[fresh.Count + 1];
        highest[^1] = double.PositiveInfinity;
        for (var i = fresh.Count - 1; i >= 0; i--) highest[i] = Math.Min(highest[i + 1], fresh[i].Bounds?.Top ?? double.NegativeInfinity);
        var before = new List<(int At, int Block)>();
        for (var i = from; i < end; i++)
        {
            context.Work(1 + fresh.Count / 4);
            var at = 0;
            if (blocks[i].Bounds is { } box)
                for (; at < fresh.Count; at++)
                {
                    if (fresh[at].Role == BlockRole.PageHeader && blocks[i].Role != BlockRole.PageHeader && blocks[i] is not Picture) continue;
                    if (fresh[at].Bounds is not { } other)
                    {
                        if (blocks[i] is Picture || blocks[i].Role == BlockRole.PageHeader || (box.Top + box.Bottom) / 2 < scan.Top + 0.1 * scan.Height) break;
                    }
                    else if (highest[at] >= box.Bottom - 1 || other.Top >= box.Top - 1 && other.Left < box.Right && other.Right > box.Left) break;
                }
            before.Add((at, i));
        }
        var next = 0;
        foreach (var (at, block) in before.OrderBy(b => b.At)) // which keeps the order of those that go to one place
        {
            while (next < at) output.Add(fresh[next++]);
            places[block] = output.Count;
            output.Add(blocks[block]);
        }
        while (next < fresh.Count) output.Add(fresh[next++]);
    }

    /// <summary>A rectangle, and how many letters stand in it, when it is that of a text.</summary>
    private readonly record struct Place(Bounds Box, int? Letters = null)
    {
        /// <summary>Whether text of this height would fill it with what it has. A few letters across a whole page, as those of a watermark, do not say what stands under them.</summary>
        public bool IsFull(double height) => Letters is not { } letters || letters >= 0.1 * Box.Width * Box.Height / Math.Max(1, 0.6 * height * height);
    }

    /// <summary>Rectangles on a page, sorted by their height on it, because every word asks for them.</summary>
    private sealed class Places
    {
        private const double Band = 16;
        private const int MostBands = 8; // of one rectangle; what is higher lies in a list of its own

        private readonly ReadContext _context;
        private readonly Dictionary<int, List<Place>> _bands = [];
        private readonly List<Place> _high = [];

        public Places(IEnumerable<Place> all, ReadContext context)
        {
            _context = context;
            foreach (var place in all)
            {
                var b = place.Box;
                context.Work();
                if (!double.IsFinite(b.Left + b.Top + b.Right + b.Bottom)) continue;
                var (from, to) = (BandOf(b.Top - Slack), BandOf(b.Bottom + Slack));
                if (to - from > MostBands) _high.Add(place);
                else for (var band = from; band <= to; band++) List(band).Add(place);
            }
        }

        private List<Place> List(int band) => _bands.TryGetValue(band, out var list) ? list : _bands[band] = [];

        private static int BandOf(double y) => (int)Math.Clamp(Math.Floor(y / Band), -1e6, 1e6);

        /// <summary>Whether the middle of a word lies in one of them. With <paramref name="isWord"/> they are words too, and only one of about the same height counts.</summary>
        public bool Holds(Bounds word, bool isWord = false)
        {
            var (x, y) = ((word.Left + word.Right) / 2, (word.Top + word.Bottom) / 2);
            return In(_bands.GetValueOrDefault(BandOf(y))) || In(_high);

            bool In(List<Place>? list)
            {
                _context.Work(1 + (list?.Count ?? 0) / 8);
                if (list is null) return false;
                foreach (var place in list)
                    if (place.Box is var b && x > b.Left - Slack && x < b.Right + Slack && y > b.Top - Slack && y < b.Bottom + Slack && (isWord ? b.Height < 3 * word.Height + 2 * Slack : place.IsFull(word.Height))) return true;
                return false;
            }
        }

        /// <summary>
        /// Those that stand in a rectangle. Two programs draw their boxes a little differently, so it is enough that a third of the height is common; lines that follow each other share less.
        /// </summary>
        public List<Bounds> Under(Bounds box)
        {
            var output = new List<Bounds>();
            if (!double.IsFinite(box.Left + box.Top + box.Right + box.Bottom)) return output;
            var (from, to) = (BandOf(box.Top), BandOf(box.Bottom));
            if (to - from > _bands.Count) foreach (var (band, list) in _bands) Look(list, band);
            else for (var band = from; band <= to; band++) Look(_bands.GetValueOrDefault(band), band);
            Look(_high, null);
            return output;

            void Look(List<Place>? list, int? band)
            {
                _context.Work(1 + (list?.Count ?? 0) / 8);
                if (list is null || band < from || band > to) return;
                foreach (var (b, _) in list)
                {
                    if (band is { } here && Math.Max(from, BandOf(b.Top - Slack)) != here) continue; // it is in the list of each band that it touches
                    if ((b.Left + b.Right) / 2 is var x && (x < box.Left - Slack || x > box.Right + Slack) || Math.Min(b.Bottom, box.Bottom) - Math.Max(b.Top, box.Top) < 0.3 * Math.Min(b.Height, box.Height)) continue;
                    _context.Work();
                    output.Add(b);
                }
            }
        }
    }
}
