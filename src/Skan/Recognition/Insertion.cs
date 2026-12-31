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

    private readonly Dictionary<int, DocumentPage> _old = [];
    private readonly Dictionary<int, Sheet> _sheets = [];
    private readonly Dictionary<int, List<Block>> _new = []; // for each recognised page

    /// <summary>What was read on a page.</summary>
    /// <param name="Page">The page of the document.</param>
    /// <param name="Words">The words, in points.</param>
    /// <param name="HasText">Whether there is any text at all.</param>
    private sealed record Sheet(DocumentPage Page, RecognizedWords.Sheet? Words, bool HasText)
    {
        /// <summary>Whether the text that the page has is itself recognised, or cannot be read.</summary>
        public bool Replaces => !Page.IsRecognized && Page.Content is PageContent.ScanWithText or PageContent.Unreadable;

        /// <summary>Words of the file that stay.</summary>
        public List<Word> Kept { get; } = [];
    }

    public Document With(IEnumerable<RecognizedPage> pages)
    {
        context.Work(document.Blocks.Count + document.Pages.Count);
        foreach (var page in document.Pages) _old.TryAdd(page.Number, page);
        var reader = new RecognizedWords(context);
        foreach (var page in pages) _sheets[page.Number] = Read(page, reader);
        var (blocks, moved) = WithoutOld();
        foreach (var sheet in _sheets.Values)
        {
            if (!sheet.Replaces) continue;
            var stay = sheet.HasText ? new Places(blocks.Where(b => b is not Picture).SelectMany(b => On(b, sheet.Page.Number)), context) : null;
            sheet.Kept.AddRange(sheet.Page.Words.Where(w => stay?.Holds(w.Bounds, isAlike: false) ?? true));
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

    private bool IsSettled(Warning warning) => warning.Page is { } page && _sheets.TryGetValue(page, out var sheet) && (warning.Kind == WarningKind.NeedsOcr || warning.Kind == WarningKind.UnreadableText && sheet.Page.Content == PageContent.Unreadable);

    private DocumentPage New(DocumentPage page) => !_sheets.TryGetValue(page.Number, out var sheet) || !ReferenceEquals(sheet.Page, page) ? page : page with
    {
        IsRecognized = true, Content = page.Content == PageContent.Scan ? PageContent.ScanWithText : page.Content, Words = sheet.Words is null ? sheet.Kept : [.. sheet.Words.Words, .. sheet.Kept],
    };

    // ---- what was read ----

    private Sheet Read(RecognizedPage page, RecognizedWords reader)
    {
        var old = _old[page.Number];
        if (page.Words.Count == 0)
        {
            context.Characters(page.Text?.Length ?? 0);
            var isEmpty = string.IsNullOrWhiteSpace(page.Text);
            var kept = new Sheet(old, null, !isEmpty);
            if (!kept.Replaces) kept.Kept.AddRange(OwnWords(old));
            _new[page.Number] = isEmpty ? [] : Paragraphs(RecognizedWords.Whole(page.Text!), page.Number);
            return kept;
        }
        double x = page.Width > 0 && old.Width > 0 ? old.Width / page.Width : 1, y = page.Height > 0 && old.Height > 0 ? old.Height / page.Height : 1;
        var words = reader.Clean(page, x, y, out var lost);
        if (lost) context.Warn(WarningKind.LeftOut, "Some words that were recognised on the page have a place that makes no sense, and were left out.", page.Number);
        context.Work(page.Lines.Count);
        var lines = page.Lines.Select(l => RecognizedWords.Place(l, x, y)).OfType<Bounds>().ToList();
        var sheet = new Sheet(old, null, words.Count > 0);
        // Where the file has the word itself, it is not needed a second time.
        if (!sheet.Replaces)
        {
            sheet.Kept.AddRange(OwnWords(old));
            var own = new Places(sheet.Kept.Count > 0 ? sheet.Kept.Select(w => w.Bounds) : document.Blocks.Where(b => b is TextBlock && !b.IsRecognized).SelectMany(b => On(b, old.Number)), context);
            words.RemoveAll(w => own.Holds(w.Bounds, isAlike: sheet.Kept.Count > 0));
        }
        // A format that does not say how large its pages are.
        double width = old.Width > 0 ? old.Width : Math.Max(1, words.Select(w => w.Bounds.Right).DefaultIfEmpty().Max()), height = old.Height > 0 ? old.Height : Math.Max(1, words.Select(w => w.Bounds.Bottom).DefaultIfEmpty().Max());
        var whole = sheet with { Words = reader.Look(page.Number, width, height, words, lines) };
        whole.Kept.AddRange(sheet.Kept);
        return whole;
    }

    /// <summary>The words that the page has from the file and not from an earlier call.</summary>
    private IEnumerable<Word> OwnWords(DocumentPage page)
    {
        if (!page.IsRecognized) return page.Words;
        var own = new Places(document.Blocks.Where(b => !b.IsRecognized && b is not Picture).SelectMany(b => On(b, page.Number)), context);
        return page.Words.Where(w => own.Holds(w.Bounds, isAlike: false));
    }

    /// <summary>Where a block stands on a page.</summary>
    private static IEnumerable<Bounds> On(Block block, int page) => block switch
    {
        TextBlock { Parts: { Count: > 0 } parts } => parts.Where(p => p.Area.Page == page).Select(p => p.Area.Bounds),
        Table { LastPage: not null } table => table.Cells.Where(c => (c.Page ?? table.Page) == page).Select(c => c.Bounds).OfType<Bounds>(),
        _ => block.Page == page && block.Bounds is { } bounds ? [bounds] : [],
    };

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
        var sheets = _sheets.Values.Where(s => s.Words is { Words.Count: > 0 }).Select(s => s.Words!).ToList();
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

        Bounds On(int page, Bounds b) => _sheets[page].Words!.Straight is { } straight ? straight.Back.Around(b.Left, b.Top, b.Right, b.Bottom) : b;
    }

    // ---- what goes ----

    /// <summary>The blocks without the text that is replaced, and for each old one its new index, or -1 when it is gone or cut.</summary>
    private (List<Block> Blocks, int[] Moved) WithoutOld()
    {
        var output = new List<Block>(document.Blocks.Count);
        var moved = new int[document.Blocks.Count];
        var places = new Dictionary<int, Places>();
        for (var i = 0; i < moved.Length; i++)
        {
            var block = document.Blocks[i];
            var left = Without(block, places);
            moved[i] = ReferenceEquals(left, block) ? output.Count : -1;
            if (left is not null) output.Add(left);
        }
        return (output, moved);
    }

    private Block? Without(Block block, Dictionary<int, Places> places)
    {
        switch (block)
        {
            case TextBlock { Parts: { Count: > 0 } parts } text:
                context.Work(parts.Count);
                var stay = parts.Where(p => !IsGone(p.Area.Page, p.Area.Bounds)).ToList();
                return stay.Count == parts.Count ? block : stay.Count == 0 ? null : Cut(text, stay);
            case Table { LastPage: not null } table:
                context.Work(table.Cells.Count);
                var cells = table.Cells.Where(c => !IsGone(c.Page ?? table.Page, c.Bounds)).ToList();
                return cells.Count == table.Cells.Count ? block : cells.Count == 0 ? null : Cut(table, cells);
            case Picture: return block;
            default: return IsGone(block.Page, block.Bounds) ? null : block;
        }

        bool IsGone(int? page, Bounds? bounds)
        {
            if (page is not { } number || !_sheets.TryGetValue(number, out var sheet)) return false;
            if (block.IsRecognized) return true; // what is read last counts
            if (!sheet.Replaces || !sheet.HasText) return false;
            if (sheet.Words is not { } read || bounds is not { } box) return true;
            if (!places.TryGetValue(number, out var known)) places[number] = known = new(read.Words.Select(w => w.Bounds), context);
            return known.AnyIn(box);
        }
    }

    /// <summary>The parts of a text that stay, one after another.</summary>
    private static TextBlock Cut(TextBlock text, List<TextPart> stay)
    {
        var to = new StringBuilder();
        var (spans, parts) = (new List<TextSpan>(), new List<TextPart>());
        foreach (var part in stay)
        {
            if (to.Length > 0) to.Append(' ');
            var shift = to.Length - part.Start;
            to.Append(text.Text, part.Start, part.Length);
            parts.Add(part with { Start = part.Start + shift });
            foreach (var span in text.Spans)
            {
                int start = Math.Max(span.Start, part.Start), end = Math.Min(span.Start + span.Length, part.Start + part.Length);
                if (end > start) spans.Add(span with { Start = start + shift, Length = end - start });
            }
        }
        return text with { Text = to.ToString(), Spans = spans, Parts = parts.Count > 1 ? parts : [], Page = parts[0].Area.Page, Bounds = parts[0].Area.Bounds };
    }

    /// <summary>The rows of a table that stay, moved up.</summary>
    private static Table Cut(Table table, List<TableCell> stay)
    {
        var rows = new SortedDictionary<int, int>();
        foreach (var cell in stay) rows[cell.Row] = 0;
        var count = 0;
        foreach (var row in rows.Keys.ToList()) rows[row] = count++;
        int first = stay.Min(c => c.Page ?? table.Page)!.Value, last = stay.Max(c => c.Page ?? table.Page)!.Value;
        return new Table(count, table.ColumnCount, [.. stay.Select(c => c with { Row = rows[c.Row], RowSpan = Math.Min(c.RowSpan, count - rows[c.Row]) })])
        {
            Name = table.Name, Role = table.Role, Page = first, Bounds = first == table.Page ? table.Bounds : null, LastPage = last == first ? null : last, HeaderRows = first == table.Page ? Math.Min(table.HeaderRows, count) : 0,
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

    /// <summary>Rectangles on a page, sorted by their height on it, because every word asks for them.</summary>
    private sealed class Places
    {
        private const double Band = 16;
        private const int MostBands = 256; // of one rectangle; what is higher lies in a list of its own

        private readonly ReadContext _context;
        private readonly Dictionary<int, List<Bounds>> _bands = [];
        private readonly List<Bounds> _high = [];
        private readonly List<Bounds> _all = [];

        public Places(IEnumerable<Bounds> all, ReadContext context)
        {
            _context = context;
            foreach (var b in all)
            {
                context.Work();
                if (!double.IsFinite(b.Left + b.Top + b.Right + b.Bottom)) continue;
                _all.Add(b);
                var (from, to) = (BandOf(b.Top - Slack), BandOf(b.Bottom + Slack));
                if (to - from > MostBands) { _high.Add(b); continue; }
                context.Work((to - from) / 4);
                for (var band = from; band <= to; band++)
                {
                    if (!_bands.TryGetValue(band, out var list)) _bands[band] = list = [];
                    list.Add(b);
                }
            }
        }

        private static int BandOf(double y) => (int)Math.Clamp(y / Band, -1e6, 1e6);

        /// <summary>Whether the middle of a word lies in one of them. With <paramref name="isAlike"/> only one of about its height counts: a watermark over a page does not say what stands under it.</summary>
        public bool Holds(Bounds word, bool isAlike)
        {
            var (x, y) = ((word.Left + word.Right) / 2, (word.Top + word.Bottom) / 2);
            return In(_bands.GetValueOrDefault(BandOf(y))) || In(_high);

            bool In(List<Bounds>? list)
            {
                if (list is null) return false;
                _context.Work(1 + list.Count / 8);
                foreach (var b in list)
                    if (x > b.Left - Slack && x < b.Right + Slack && y > b.Top - Slack && y < b.Bottom + Slack && (!isAlike || b.Height < 3 * word.Height + 2 * Slack)) return true;
                return false;
            }
        }

        /// <summary>Whether the middle of any of them lies in a rectangle.</summary>
        public bool AnyIn(Bounds box)
        {
            _context.Work(1 + _all.Count / 8);
            foreach (var b in _all) if ((b.Left + b.Right) / 2 is var x && (b.Top + b.Bottom) / 2 is var y && x >= box.Left && x <= box.Right && y >= box.Top && y <= box.Bottom) return true;
            return false;
        }
    }
}
