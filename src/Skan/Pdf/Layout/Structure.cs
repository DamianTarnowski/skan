using System.Text;
using Skan.Reading;

namespace Skan.Pdf.Layout;

/// <summary>What was found on one page.</summary>
internal sealed record PageParts(int Number, double Width, double Height, Frame Frame, List<Region> Regions, List<Picture> Pictures)
{
    /// <summary>What the marks in the content say, by the number a word has in <see cref="LayoutWord.Mark"/>.</summary>
    public List<ContentMark> Marks { get; init; } = [];

    /// <summary>What the structure of the document says about the same marks.</summary>
    public List<Tag?> Tags { get; init; } = [];

    /// <summary>Level lines in the lower part of the page, the lowest first.</summary>
    public List<Rule> Lines { get; init; } = [];
}

/// <summary>Makes paragraphs, headings and lists out of lines, by comparing them with the rest of the document.</summary>
/// <param name="context">What the reading may cost.</param>
/// <param name="titles">The titles of the outline, as letters and digits only, with their depth.</param>
/// <param name="isTagged">Whether the file itself says what its headings are.</param>
internal sealed class Structure(ReadContext context, Dictionary<string, int> titles, bool isTagged)
{
    private const int LongestHeading = 220;

    private sealed record Draft(List<LayoutLine> Lines, int Page, Frame Frame)
    {
        public BlockRole Role { get; set; }
        public string Text { get; set; } = "";
        public IReadOnlyList<TextSpan> Spans { get; set; } = [];
        public double Size { get; init; }
        public bool IsBold { get; init; }
        public Tag? Tag { get; init; }
        public int Level { get; set; } // of a heading; 0 for none
        public int Mark { get; set; } // length of the mark of a list item
        public bool IsBullet { get; set; }
        public double Left => Lines.Min(l => l.Left);
        public Bounds Bounds => Lines.Select(l => l.Bounds).Aggregate((a, b) => a.Union(b));
        public double GapBefore { get; init; }
        public bool IsAtEdge { get; init; } // of the page, where its running title stands
        public bool IsAside { get; init; } // runs up or down a page of level text
        public bool EndsColumn { get; set; }
        public bool ContinuesNote { get; set; } // which began on the page before, or in the column before
        public IReadOnlyList<TextPart> Parts { get; init; } = []; // when it was joined over columns or pages
    }

    /// <summary>Whether the words were recognised on pictures. Then pages between those that are here may be missing, and the blocks say where they come from.</summary>
    public bool IsRecognized { get; init; }

    private double _body = 10;
    private bool _bodyIsBold;
    private HashSet<string>? _words;
    private readonly Dictionary<Table, (TagTable Table, int First, int Last)> _sources = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _contents = []; // pages with a list of what is in the document

    public List<Block> Blocks(List<PageParts> pages)
    {
        Measure(pages);
        MarkRepeated(pages);
        if (isTagged) DropBadTags(pages);
        var order = new List<object>(); // Draft, Block
        foreach (var page in pages)
        {
            var from = order.Count;
            foreach (var region in page.Regions)
            {
                if (region.Table is { } table)
                {
                    var frame = region.Frame ?? page.Frame;
                    var placed = table.ToTable(page.Number) with { Bounds = frame.Out(table.Bounds), Cells = Turned(table.Cells, frame) };
                    if (IsRecognized) placed = placed with { IsRecognized = true, Confidence = Sure(table.Words) };
                    if (table.Source is { } source) _sources[placed] = source;
                    order.Add(placed);
                }
                else Paragraphs(region, page, order);
            }
            Insert(order, from, page);
        }
        var drafts = order.OfType<Draft>().ToList();
        Headings(drafts);
        Footnotes(drafts, pages.ToDictionary(p => p.Number));
        Join(order);
        Parts(order);
        return Finished(order);
    }

    /// <summary>The mean over the letters of the words that have a number.</summary>
    private static double? Sure(IEnumerable<LayoutWord> words)
    {
        var (sum, letters) = (0.0, 0L);
        foreach (var word in words) if (word.Confidence is { } sure) (sum, letters) = (sum + sure * word.Text.Length, letters + word.Text.Length);
        return letters == 0 ? null : Math.Round(sum / letters, 4);
    }

    private static List<TableCell> Turned(List<TableCell> cells, Frame frame) => frame.Turn == 0 ? cells : cells.ConvertAll(c => c with { Bounds = c.Bounds is { } b ? frame.Out(b) : null });

    /// <summary>The size and weight in which most of the document is set.</summary>
    private void Measure(List<PageParts> pages)
    {
        var styles = new Dictionary<(double Size, bool Bold), int>();
        void Count(List<LayoutWord> words)
        {
            context.Work(words.Count);
            foreach (var word in words) styles[(Rounded(word.Size), word.IsBold)] = styles.GetValueOrDefault((Rounded(word.Size), word.IsBold)) + word.Text.Length;
        }
        foreach (var page in pages) foreach (var region in page.Regions) foreach (var line in region.Lines) Count(line.Words);
        if (styles.Values.Sum() < 200) foreach (var page in pages) foreach (var region in page.Regions) if (region.Table is not null) Count(region.Table.Words); // hardly anything but tables
        if (styles.Count == 0) return;
        var bySize = styles.GroupBy(s => s.Key.Size).OrderByDescending(g => g.Sum(s => s.Value)).ThenBy(g => g.Key).First();
        _body = Math.Max(1, bySize.Key);
        _bodyIsBold = bySize.Where(s => s.Key.Bold).Sum(s => s.Value) > bySize.Where(s => !s.Key.Bold).Sum(s => s.Value);
        _words = [];
        foreach (var page in pages) foreach (var region in page.Regions) foreach (var line in region.Lines) foreach (var word in line.Words) if (_words.Count < 200_000) _words.Add(word.Text.Trim('.', ',', ';', ':', '(', ')', '"', '\u201D', '\u201E', '?', '!'));
    }

    private static double Rounded(double size) => Math.Round(size * 2) / 2;

    /// <summary>Lines that come back at the same height on page after page, and lone numbers at the edges, are the frame of the pages and not their text.</summary>
    private void MarkRepeated(List<PageParts> pages)
    {
        var seen = new Dictionary<(string Text, int Place), HashSet<int>>();
        var notes = Notes(pages);
        // In large letters another number makes another text: "Chapter 1", "Chapter 2". So it does in notes, which in acts of law say much the same on page after page.
        (string, int) Key(LayoutLine line, PageParts page) => (line.Size > 1.2 * _body || notes.Contains(line) || IsSection(line) ? line.Text : Shape(line.Text), (int)Math.Round((line.Top < page.Height / 2 ? line.Base : line.Base - page.Height) / 6));
        IEnumerable<(PageParts Page, LayoutLine Line)> Edges()
        {
            foreach (var page in pages)
                foreach (var region in page.Regions)
                    foreach (var line in region.Lines)
                        if (page.Frame.Turn == 0 && region.Frame is null && line.Text.Length < 300 && (line.Bottom < page.Height * 0.14 || line.Top > page.Height * 0.86)) yield return (page, line);
        }
        // "§ 2" and "§ 6" at the tops of two pages are the sections that start there, unless the same number stands on those pages once more.
        var sections = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var page in pages)
            foreach (var region in page.Regions)
            {
                context.Work(region.Lines.Count);
                foreach (var line in region.Lines) if (Lists.SectionOf(line.Text, out _) is { } section) sections[section] = sections.GetValueOrDefault(section) + 1;
            }
        bool IsSection(LayoutLine line) => Lists.SectionOf(line.Text, out var isAlone) is { } section && isAlone && sections[section] == 1;
        foreach (var (page, line) in Edges())
        {
            context.Work(line.Text.Length / 8 + 1);
            var key = Key(line, page);
            if (!seen.TryGetValue(key, out var on)) seen[key] = on = [];
            on.Add(page.Number);
        }
        foreach (var (page, line) in Edges())
        {
            var (shape, place) = Key(line, page);
            var count = 0;
            for (var near = -1; near <= 1; near++) if (seen.TryGetValue((shape, place + near), out var on)) count = Math.Max(count, on.Count);
            var isRepeated = pages.Count >= 3 && count >= Math.Max(3, Math.Min(pages.Count / 4, 8)) && shape.Length > 0;
            var isNumber = IsPageNumber(line.Text) && !notes.Contains(line) && (line.Bottom < page.Height * 0.09 || line.Top > page.Height * 0.9);
            if (isRepeated || isNumber || line.Size <= 1.15 * _body && IsArtifact(line, page)) line.Role = line.Top < page.Height / 2 ? BlockRole.PageHeader : BlockRole.PageFooter;
        }
        Watermarks(pages);
        new PageNumbers(context).Mark(pages);
    }

    /// <summary>Lines that begin with the raised number of a note, and those that go on right under them.</summary>
    private HashSet<LayoutLine> Notes(List<PageParts> pages)
    {
        var notes = new HashSet<LayoutLine>(ReferenceEqualityComparer.Instance);
        foreach (var page in pages)
            foreach (var region in page.Regions)
            {
                context.Work(region.Lines.Count);
                LayoutLine? before = null, start = null; // lines of a note
                foreach (var line in region.Lines)
                {
                    var isStart = line.Words.Count > 1 && line.Words[0] is { Script: TextStyle.Superscript, Text: var number } && (char.IsAsciiDigit(number[0]) || number[0] == '*');
                    if (isStart) start = line;
                    // A second line may be as short as "p. 1." and must not be taken for the number of the page, which is digits alone or stands elsewhere.
                    var goesOn = before is not null && Math.Abs(line.Size - before.Size) < 0.5 && line.Base - before.Base is > 0 and var step && step < 1.35 * line.Size && Math.Abs(line.Left - start!.Left) < 5 * line.Size && line.Text.AsSpan().ContainsAnyExceptInRange('0', '9');
                    before = isStart || goesOn ? line : null;
                    if (before is not null) notes.Add(line);
                }
            }
        return notes;
    }

    /// <summary>Huge or slanted letters at the same place of most pages lie under the text and would cut it in two.</summary>
    private void Watermarks(List<PageParts> pages)
    {
        if (pages.Count < 3) return;
        var seen = new Dictionary<(string, int, int), HashSet<int>>();
        for (var turn = 0; turn < 2; turn++)
            foreach (var page in pages)
                foreach (var region in page.Regions)
                    foreach (var line in region.Lines)
                    {
                        if (line.Size < 2.5 * _body && line.Angle is 0 or 90 or 270 || line.Text.Length > 100 || line.Role != BlockRole.Body) continue;
                        context.Work(line.Text.Length / 8 + 1);
                        var key = (line.Text, (int)Math.Round(line.Base / 6), (int)Math.Round(line.Left / 6));
                        if (turn == 0)
                        {
                            if (!seen.TryGetValue(key, out var on)) seen[key] = on = [];
                            on.Add(page.Number);
                        }
                        else if (seen[key].Count >= Math.Max(3, pages.Count / 2)) line.Role = line.Top < page.Height / 2 ? BlockRole.PageHeader : BlockRole.PageFooter;
                    }
    }

    /// <summary>
    /// Many files are tagged by a program that takes the look of a paragraph for its meaning, and call whole pages headings. A level in which many texts cannot be headings says nothing, and its
    /// texts are judged by how they look.
    /// </summary>
    private void DropBadTags(List<PageParts> pages)
    {
        var levels = new (int All, int Bad, int Plain)[7];
        long all = 0, tagged = 0;
        void Count(int level, StringBuilder text, double size, bool isBold)
        {
            if (level < 0 || text.Length == 0) return;
            levels[level].All++;
            tagged += text.Length;
            if (size <= 1.05 * _body && !isBold) levels[level].Plain++;
            if (text.Length > 200 || text[^1] is ',' or ';' || text[^1] is '.' or ':' && text.Length > 60 && size < 1.3 * _body || char.IsLower(text[0]) && text.Length > 40) levels[level].Bad++;
        }
        foreach (var page in pages)
            foreach (var region in page.Regions)
            {
                var (open, size, isBold) = (-1, 0.0, false);
                var text = new StringBuilder();
                foreach (var line in region.Lines)
                {
                    context.Work(line.Text.Length / 8 + 1);
                    all += line.Text.Length;
                    var level = TagOf(line, page) is { Kind: TagKind.Heading } tag ? tag.Level : -1;
                    // The mark of a list or a wide gap would start another text, but here it is enough to know that much of it is no heading.
                    if (level != open || Lists.Mark(line.Text, out _) > 0)
                    {
                        Count(open, text, size, isBold);
                        text.Clear();
                        open = level;
                    }
                    if (level >= 0) text.Append(text.Length > 0 ? " " : "").Append(line.Text);
                    (size, isBold) = (line.Size, line.IsBold && !_bodyIsBold);
                }
                Count(open, text, size, isBold);
            }
        var isAllBad = tagged > 0.4 * all && all > 1_000;
        // A few that cannot be headings are enough when most of the others look like the text around them.
        bool IsBad((int All, int Bad, int Plain) level) => isAllBad || level.Bad * 4 > level.All && (level.Bad >= 2 || level.All == 1) || level.Bad >= 2 && level.Bad * 10 > level.All && level.Plain * 2 > level.All;
        foreach (var page in pages)
        {
            context.Work(page.Tags.Count / 4 + 1);
            for (var i = 0; i < page.Tags.Count; i++)
                if (page.Tags[i] is { Kind: TagKind.Heading, Level: var level } && IsBad(levels[level])) page.Tags[i] = null;
        }
    }

    /// <summary>Whether the file says that the line is no part of the text, but of the frame of its page.</summary>
    private static bool IsArtifact(LayoutLine line, PageParts page) => line.Words[0].Mark is >= 0 and var mark && page.Marks[mark].IsArtifact;

    /// <summary>What the file says the line is, when it says the same of its first and its last word.</summary>
    private static Tag? TagOf(LayoutLine line, PageParts page) =>
        line.Words[0].Mark is >= 0 and var first && line.Words[^1].Mark is >= 0 and var last && page.Tags[first] is { } a && page.Tags[last] is { } b && a.Kind == b.Kind ? a : null;

    /// <summary>The text with every number replaced by one sign, so that "Page 3 of 9" and "Page 4 of 9" are the same.</summary>
    private static string Shape(string text)
    {
        var to = new StringBuilder(text.Length);
        foreach (var c in text) if (!char.IsAsciiDigit(c)) to.Append(c); else if (to.Length == 0 || to[^1] != '0') to.Append('0');
        return to.ToString();
    }

    public static bool IsPageNumber(string text)
    {
        var trimmed = text.Trim(' ', '-', '\u2013', '\u2014', '|', '[', ']', '.', '\u2022');
        if (trimmed.Length is 0 or > 24) return false;
        if (trimmed.Length <= 4 && !trimmed.AsSpan().ContainsAnyExceptInRange('0', '9')) return true;
        if (trimmed.Length <= 5 && !trimmed.AsSpan().ContainsAnyExcept("ivxlc")) return true;
        var shape = Shape(trimmed).ToLowerInvariant();
        return shape is "page 0" or "page 0 of 0" or "strona 0" or "strona 0 z 0" or "str. 0" or "0 / 0" or "0/0" or "0 of 0" or "0 z 0" or "s. 0" or "seite 0" or "seite 0 von 0" or "página 0" or "p. 0";
    }

    private void Paragraphs(Region region, PageParts page, List<object> output)
    {
        var (lines, start) = (region.Lines, output.Count);
        if (lines.Count == 0) return;
        context.Work(lines.Count * 8L);
        var right = lines.Max(l => l.Right);
        var steps = lines.Zip(lines.Skip(1), (a, b) => b.Base - a.Base).Where(s => s > 0).Order().ToList();
        var step = Math.Min(steps.Count > 0 ? steps[steps.Count / 2] : _body * 1.2, _body * 2);
        var part = new List<LayoutLine>();
        double before = 100, last = double.NaN, first = double.MaxValue; // first: how far the paragraph reaches to the left
        void Flush()
        {
            if (part.Count == 0) return;
            var text = new TextMaker(_words);
            foreach (var line in part) text.Add(line);
            var draft = new Draft([.. part], page.Number, region.Frame ?? page.Frame) { IsAside = region.Frame is not null || part[0].Angle != 0, Role = part[0].Role, Size = part.Max(l => l.Size), IsBold = part.TrueForAll(l => l.IsWhollyBold), GapBefore = before, Tag = TagOf(part[0], page), IsAtEdge = part[^1].Bottom < page.Height * 0.09 || part[0].Top > page.Height * 0.9 };
            (draft.Text, draft.Spans) = text.Done();
            draft.Mark = Lists.Mark(draft.Text, out var isBullet);
            draft.IsBullet = isBullet;
            if (draft.Text.Length > 0) output.Add(draft);
            last = part[^1].Base;
            part.Clear();
        }
        foreach (var line in lines)
        {
            if (part.Count > 0 && Breaks(part, first, line, page, step, right)) Flush();
            if (part.Count == 0) (before, first) = (double.IsNaN(last) ? 100 : (line.Base - last) / Math.Max(1, line.Size), double.MaxValue);
            part.Add(line);
            first = Math.Min(first, line.Left);
        }
        Flush();
        if (output.Count > 0 && output[^1] is Draft end) end.EndsColumn = true;
        // The number of a page may stand right under its last line, and the text goes on behind it.
        Draft? text = null;
        for (var i = start; i < output.Count; i++)
        {
            if (output[i] is not Draft draft) continue;
            if (draft.Role == BlockRole.Body) text = draft; else if (text is not null && draft.Role is BlockRole.PageHeader or BlockRole.PageFooter) text.EndsColumn = true;
        }
    }

    private bool Breaks(List<LayoutLine> part, double first, LayoutLine line, PageParts page, double step, double right)
    {
        var p = part[^1];
        var gap = line.Base - p.Base;
        // Lines of a large heading stand further apart than those of the text.
        var isLarge = line.Size > 1.15 * _body && Math.Abs(line.Size - p.Size) < 0.5 && line.IsBold == p.IsBold;
        if (gap > Math.Max(step, isLarge ? 1.1 * line.Size : 0) * 1.35 || gap < 0 || line.IsSpread || p.IsSpread || line.StartsClause || line.Angle != p.Angle || line.Role != p.Role) return true;
        if (Math.Abs(line.Size - p.Size) > 0.12 * _body) return true;
        if (isTagged && TagOf(p, page)?.Kind == TagKind.Heading != (TagOf(line, page)?.Kind == TagKind.Heading)) return true;
        var isShort = p.Right < right - 3 * _body;
        var isUnderTitle = p.Left > line.Left + 3 * _body; // the end of a sentence never stands in the middle
        if (Lists.Mark(line.Text, out _) > 0 || Lists.IsArticle(line.Text) && (isShort || isUnderTitle || Ends(p) || line.Words[0].IsBold && !p.Words[^1].IsBold || p.IsWhollyBold && !line.IsWhollyBold)) return true;
        if (Ends(p) && Lists.IsClause(line.Words) || Math.Abs(line.Left - part[0].Left) < _body && Lists.GoesOn(part[0].Text, line.Text)) return true;
        if (Lists.IsPart(line.Text) && line.Left > Math.Max(first, p.Left) + 3 * _body && (isShort || Ends(p))) return true; // "Chapter 4" in the middle, in the letters of the text
        var isCentred = Math.Abs(line.Left + line.Right - p.Left - p.Right) < 6 && Math.Abs(line.Left - p.Left) > _body;
        // "§ 3" under the title of a chapter. The last words of a sentence, "… in \n§ 3.", start at the left edge.
        if (line.Text.Length < 20 && line.Left > p.Left + 3 * _body && line.Right < p.Right - 3 * _body && Lists.SectionOf(line.Text, out var isAlone) is not null && isAlone) return true;
        if (line.IsBold != p.IsBold && (isCentred || isShort && line.Left - p.Left < 3 * _body)) return true;
        // A first line set in from the ones before starts a paragraph, unless it hangs under the mark of a list.
        if (part.Count > 1 && line.Left > first + 0.8 * _body && line.Left < p.Left + 4 * _body && p.Left < line.Left - 0.8 * _body && Lists.Mark(part[0].Text, out _) == 0) return true;
        return p.Right < right - (right - first) * 0.25 && ".:!?".Contains(p.Text[^1]);
    }

    /// <summary>Whether a sentence or a remark such as "(repealed)" ends with a line. The number of a note may stand behind it.</summary>
    private static bool Ends(LayoutLine line)
    {
        var last = line.Words.Count - 1;
        while (last > 0 && line.Words[last].Script == TextStyle.Superscript) last--;
        return ".;:\u201D\")]".Contains(line.Words[last].Text[^1]);
    }

    // ---- headings ----

    private void Headings(List<Draft> drafts)
    {
        foreach (var draft in drafts) if (draft.Text.Length < 24 && draft.Text.Trim(' ', ':', '.').ToLowerInvariant() is "contents" or "table of contents" or "spis treści" or "inhalt" or "inhaltsverzeichnis" or "table des matières" or "sommaire" or "índice" or "indice") _contents.Add(draft.Page);
        var styles = new Dictionary<(double Size, bool Bold), List<Draft>>();
        // The commonest size is not always that of the text: a form has more small print than text. Where most of what is set in a style are whole paragraphs, it is no style of headings.
        var prose = new Dictionary<(double Size, bool Bold), (long All, long Long)>();
        foreach (var draft in drafts)
        {
            if (draft.Role != BlockRole.Body || draft.Text.Length == 0) continue;
            context.Work(draft.Text.Length / 8 + 1);
            var letters = draft.Text.Count(char.IsLetter); // a form is full of dotted lines
            var isLong = draft.Text.Length > LongestHeading || draft.Lines.Count > 4 || draft.Text.Length > 40 && draft.Text[^1] is '.' or ';' or ',';
            var (all, whole) = prose.GetValueOrDefault((Rounded(draft.Size), draft.IsBold));
            prose[(Rounded(draft.Size), draft.IsBold)] = (all + letters, whole + (isLong ? letters : 0));
        }
        foreach (var draft in drafts)
        {
            context.Work(draft.Text.Length / 8 + 1);
            if (!MayBeHeading(draft)) continue;
            var key = (Rounded(draft.Size), draft.IsBold);
            if ((!draft.IsBold || _bodyIsBold) && prose[key] is { Long: > 400 } much && much.Long * 2 > much.All && !Lists.IsPart(draft.Text)) continue;
            if (!styles.TryGetValue(key, out var list)) styles[key] = list = [];
            list.Add(draft);
        }
        // What the file says goes first: its tags, then its outline. The rest is told by size and weight. An outline made of whole paragraphs says as little as such tags.
        if (titles.Keys.Count(t => t.Length > 150) * 5 > titles.Count) titles.Clear();
        var known = new List<(double Size, int Level)>();
        foreach (var draft in drafts)
        {
            if (draft.Role != BlockRole.Body || draft.Text.Length > 2 * LongestHeading || draft.Text.Length == 0) continue;
            if (isTagged && draft.Tag is { Kind: TagKind.Heading } tag) draft.Level = tag.Level > 0 ? tag.Level : 2;
            else if (titles.Count > 0 && draft.Size >= 0.95 * _body && draft.Lines.Count <= 4 && titles.TryGetValue(PdfCatalogue.Letters(draft.Text), out var depth)) draft.Level = Math.Min(depth, 6);
            if (draft.Level > 0) known.Add((draft.Size, draft.Level));
        }
        var least = new double[7]; // the smallest letters of each level
        Array.Fill(least, double.MaxValue);
        foreach (var (size, depth) in known) least[Math.Clamp(depth, 1, 6)] = Math.Min(least[Math.Clamp(depth, 1, 6)], size);
        var deepest = known.Count == 0 ? 0 : Math.Min(6, known.Max(k => k.Level) + 1);
        var level = 0;
        foreach (var style in styles.OrderByDescending(s => s.Key.Size).ThenByDescending(s => s.Key.Bold))
        {
            level++;
            foreach (var draft in style.Value.Where(d => d.Level == 0))
            {
                if (known.Count == 0) draft.Level = Math.Min(level, 6);
                else draft.Level = Array.FindIndex(least, s => s <= draft.Size + 0.3) is > 0 and var found ? found : deepest;
            }
        }
    }

    /// <summary>Small text at the foot of a page that begins with a raised number or a star. The number in the text is a raised one as well.</summary>
    private void Footnotes(List<Draft> drafts, Dictionary<int, PageParts> pages)
    {
        var page = -1;
        var isOpen = true; // going upwards, only notes and the frame of the page have been met so far
        var above = new List<Draft>(); // lines that go on a note which begins higher up, or on the page before
        var rests = new Dictionary<int, List<Draft>>(); // of each page, those that no note of its own takes
        var lasts = new Dictionary<int, Draft>(); // of each page, the lowest note
        var highest = -1; // note of the page
        var isRaised = false; // whether one of its notes begins with a raised number
        for (var i = drafts.Count - 1; i >= 0; i--)
        {
            context.Work();
            var draft = drafts[i];
            if (draft.Page != page)
            {
                Leave(isWhole: isOpen);
                (page, isOpen, highest, isRaised) = (draft.Page, true, -1, false);
            }
            if (draft.IsAside || !isOpen) { above.Clear(); continue; }
            if (draft.Role is BlockRole.PageHeader or BlockRole.PageFooter) continue;
            var isNote = draft.Tag?.Kind == TagKind.Note || draft.Size < 0.95 * _body && StartsAsNote(draft);
            if (draft.Level > 0 || draft.Role != BlockRole.Body || !isNote && draft.Size > 0.95 * _body)
            {
                Leave(isWhole: false);
                isOpen = false;
                continue;
            }
            if (!isNote) { above.Add(draft); continue; }
            draft.Role = BlockRole.Footnote;
            lasts.TryAdd(page, draft);
            isRaised |= IsRaised(draft);
            highest = i;
            foreach (var rest in above) rest.Role = BlockRole.Footnote;
            above.Clear();
        }
        Leave(isWhole: isOpen);
        foreach (var (number, rest) in rests)
        {
            if (!lasts.TryGetValue(number - 1, out var note)) continue;
            context.Work(rest.Count);
            // From the top: the first that takes up the last note of the page before. A line over it says so too, when that note was cut in the middle of a sentence or fills its page to the end.
            var first = rest.FindLastIndex(d => Math.Abs(d.Size - note.Size) < 0.6 && (GoesOn(note, d, true) && d.Bounds.Top > 0.5 * pages[number].Height || LineOver(d, pages[number]) && !Lists.IsArticle(d.Text) && Lists.Mark(d.Text, out _) == 0));
            if (first < 0) continue;
            for (var i = first; i >= 0; i--) rest[i].Role = BlockRole.Footnote;
            rest[first].ContinuesNote = note.Text[^1] is not ('.' or '!' or '?' or ':' or ';') || GoesOn(note, rest[first], true);
        }

        void Leave(bool isWhole)
        {
            // Right under the text, with nothing below, stands no foot of a page: small print of the text itself may begin with a number too. So may a whole page of it, such as an index.
            var isMarked = highest >= 0 && (drafts[highest].Tag?.Kind == TagKind.Note || LineOver(drafts[highest], pages[page]));
            if (highest >= 0 && !isMarked && (isWhole ? !isRaised : drafts[highest].GapBefore < 1.6 && drafts[highest].Bounds.Bottom < pages[page].Height * 0.4))
            {
                for (var i = highest; i < drafts.Count && drafts[i].Page == page; i++) if (drafts[i].Role == BlockRole.Footnote) drafts[i].Role = BlockRole.Body;
                lasts.Remove(page);
            }
            else if (above.Count > 0 && !isWhole) rests[page] = [.. above];
            if (!isMarked && !isRaised) lasts.Remove(page); // not sure enough that another page should go on with it
            above.Clear();
        }
    }

    /// <summary>Whether a line stands right over the first line of a text, as over the notes at the foot of a page.</summary>
    private static bool LineOver(Draft draft, PageParts page)
    {
        var top = draft.Lines[0].Top;
        return page.Lines.Exists(r => r.Y0 < top + 1 && r.Y0 > top - 2.2 * draft.Size && r.X0 > draft.Left - 3 * draft.Size && r.X0 < draft.Left + 3 * draft.Size && r.X1 - r.X0 < page.Width * 0.85);
    }

    /// <summary>Whether it begins with a raised number or sign.</summary>
    private static bool IsRaised(Draft draft) => draft.Lines[0].Words[0].Script == TextStyle.Superscript || draft.Spans.Count > 0 && draft.Spans[0] is { Start: 0 } span && span.Style.HasFlag(TextStyle.Superscript);

    private static bool StartsAsNote(Draft draft)
    {
        var text = draft.Text;
        if (text[0] is '*' or '\u2020' or '\u2021') return true;
        var digits = 0;
        while (digits < text.Length && digits < 4 && char.IsAsciiDigit(text[digits])) digits++;
        if (digits == 0) return false;
        return IsRaised(draft) || digits < text.Length && text[digits] == ' ' && digits + 1 < text.Length && !char.IsAsciiDigit(text[digits + 1]);
    }

    private bool MayBeHeading(Draft draft)
    {
        if (draft.Role != BlockRole.Body || draft.IsAside || draft.IsBullet) return false;
        var text = draft.Text;
        if (text.Length > LongestHeading || draft.Lines.Count > 4) return false;
        var letters = 0;
        foreach (var c in text) if (char.IsLetter(c)) letters++;
        if (letters < 2 || letters * 3 < text.Length) return false;
        if (Lists.IsPart(text) && text[^1] is not (',' or ';' or '.' or ':') && !draft.IsAtEdge && !_contents.Contains(draft.Page)) return true;
        if (text[^1] is ',' or ';' || text[^1] == '.' && draft.Size < 1.5 * _body && (draft.Mark == 0 || draft.Lines.Count > 1)) return false;
        if (IsCaption(text)) return false;
        if (draft.Size > 1.15 * _body) return true;
        return draft.IsBold && !_bodyIsBold && draft.Lines.Count <= 2 && draft.Size >= 0.95 * _body;
    }

    /// <summary>"Figure 2.1: …", "Tabela 3. …": a text that belongs to a picture or a table.</summary>
    public static bool IsCaption(string text)
    {
        var space = text.IndexOf(' ');
        if (space is < 3 or > 11 || space + 1 >= text.Length) return false;
        var number = space + 1;
        var roman = number; // Table IX.
        while (roman < text.Length && text[roman] is 'I' or 'V' or 'X' or 'L') roman++;
        var isRoman = roman > number && roman - number <= 7 && (roman == text.Length || text[roman] is '.' or ':' || text[roman] == ' ' && roman + 1 < text.Length && char.IsUpper(text[roman + 1]));
        if (number + 2 < text.Length && char.IsAsciiLetterUpper(text[number])) number += text[number + 1] is '-' or '.' or '–' ? 2 : 1; // Table A-2, Table B1
        if (!isRoman && !char.IsAsciiDigit(text[number])) return false;
        return text.AsSpan(0, space).TrimEnd('.').ToString().ToLowerInvariant() is "figure" or "fig" or "table" or "tab" or "chart" or "exhibit" or "rysunek" or "rys" or "tabela" or "wykres" or "abbildung" or "abb" or "tabelle" or "figura" or "tabla" or "tableau";
    }

    /// <summary>"Chapter 2" and the title under it are one heading, and all chapters are of one level, though one title is set in bold and another is not.</summary>
    private void Parts(List<object> order)
    {
        var levels = new Dictionary<string, int>();
        for (var turn = 0; turn < 2; turn++)
            for (var i = 0; i < order.Count; i++)
            {
                if (order[i] is not Draft { Level: > 0 } draft || !Lists.IsPart(draft.Text)) continue;
                context.Work(draft.Text.Length / 8 + 1);
                var name = draft.Text[..draft.Text.IndexOf(' ')].ToLowerInvariant();
                if (turn == 1)
                {
                    draft.Level = levels[name];
                    continue;
                }
                if (draft.Text.LastIndexOf(' ') == name.Length && i + 1 < order.Count && order[i + 1] is Draft { Level: > 0 } title && title.Page == draft.Page && title.Lines[0].Base - draft.Lines[^1].Base is > 0 and var gap && gap < 3 * title.Size && !Lists.IsPart(title.Text) && Math.Abs(title.Size - draft.Size) < 0.5 * draft.Size)
                {
                    order[i] = draft = new Draft([.. draft.Lines, .. title.Lines], draft.Page, draft.Frame) { Size = title.Size, IsBold = title.IsBold, GapBefore = draft.GapBefore, Level = Math.Min(draft.Level, title.Level), Text = draft.Text + " " + title.Text };
                    context.Work(1 + (order.Count - i) / 64);
                    order.RemoveAt(i + 1);
                }
                levels[name] = Math.Min(levels.GetValueOrDefault(name, 6), draft.Level);
            }
    }

    // ---- joining over columns and pages ----

    private void Join(List<object> order)
    {
        // Whatever grows over hundreds of pages is put together once, at the end.
        var output = new List<object>(order.Count);
        var open = new List<Draft>(); // the parts of the last paragraph, which stands at this place
        var at = -1;
        var notes = new List<Draft>(); // the parts of the last note
        var noteAt = -1;
        foreach (var item in order)
        {
            context.Work();
            switch (item)
            {
                case Table table:
                    Close();
                    if (!JoinTable(output, table)) output.Add(new LongTable(table, _sources.TryGetValue(table, out var source) ? source : null));
                    continue;
                case Draft { Role: BlockRole.Body } draft: // a footer or a picture may stand between the two halves
                    if (open.Count > 0 && open[^1].EndsColumn && open[0].Level == 0 && draft.Level == 0 && draft.Mark == 0 && !(IsRecognized && draft.Page > open[^1].Page + 1) && GoesOn(open[^1], draft, open.Count > 1))
                    {
                        open.Add(draft);
                        continue;
                    }
                    Close();
                    open.Add(draft);
                    at = output.Count;
                    break;
                case Draft { Role: BlockRole.Footnote } draft:
                    if (draft.ContinuesNote && notes.Count > 0)
                    {
                        notes.Add(draft);
                        continue;
                    }
                    CloseNote();
                    notes.Add(draft);
                    noteAt = output.Count;
                    break;
            }
            output.Add(item);
        }
        Close();
        CloseNote();
        order.Clear();
        foreach (var item in output) order.Add(item is LongTable table ? table.Done() : item);

        void CloseNote()
        {
            if (notes.Count > 1) output[noteAt] = Joined(notes);
            notes.Clear();
        }

        void Close()
        {
            if (open.Count > 1)
            {
                output[at] = Joined(open);
            }
            open.Clear();
        }
    }

    private Draft Joined(List<Draft> drafts)
    {
        var first = drafts[0];
        var text = new TextMaker(_words);
        var parts = new List<TextPart>(drafts.Count);
        foreach (var draft in drafts)
        {
            var from = -1;
            foreach (var line in draft.Lines)
            {
                text.Add(line);
                if (from < 0) from = text.LineStart;
            }
            // The hyphen of a divided word went away, and so did the place it had in the part before.
            if (parts.Count > 0 && parts[^1] is var last && last.Start + last.Length > from) parts[^1] = last with { Length = Math.Max(0, from - last.Start) };
            parts.Add(new(from, text.Length - from, new(draft.Page, draft.Frame.Out(draft.Bounds))));
        }
        var (whole, spans) = text.Done();
        return new([.. drafts.SelectMany(d => d.Lines)], first.Page, first.Frame)
        {
            Role = first.Role, Tag = first.Tag, Size = first.Size, IsBold = first.IsBold, GapBefore = first.GapBefore, EndsColumn = drafts[^1].EndsColumn, Mark = first.Mark, IsBullet = first.IsBullet, Text = whole, Spans = spans, Parts = parts,
        };
    }

    private static bool GoesOn(Draft a, Draft b, bool isLong) =>
        Math.Abs(a.Size - b.Size) < 0.6 && (isLong || a.Text.Length > 40) && a.Text[^1] is not ('.' or '!' or '?' or ':' or ';') && (char.IsLower(b.Text[0]) || a.Text[^1] is '-' or '\u00AD' or ',' && char.IsLetterOrDigit(b.Text[0]));

    /// <summary>A table, and what of it is on the pages after its first.</summary>
    private sealed class LongTable(Table first, (TagTable Table, int First, int Last)? source)
    {
        private readonly List<TableCell> _more = [];
        private readonly List<string> _header = [.. first.Cells.Where(c => c.Row == 0).Select(c => c.Text)];
        private int _rows = first.RowCount;
        private int? _lastPage = first.LastPage;
        private (TagTable Table, int First, int Last)? _source = source;
        private List<TableCell>? _cells; // of the first part, once one of them has to change
        private double? _sure = first.Confidence;
        private int _filled = first.Cells.Count;

        /// <summary>Takes a table that goes on at the top of the next page, which is one with this one, and says whether it does.</summary>
        public bool Add(Table table, (TagTable Table, int First, int Last)? source)
        {
            if (first.ColumnCount != table.ColumnCount || (_lastPage ?? first.Page) != table.Page - 1) return false;
            if (source is { } next && _source is { } last && next.Table == last.Table)
            {
                // The tags know that it is one table, and also when a page ends in the middle of a row.
                var cut = next.First == last.Last ? 1 : 0;
                var before = _more.Count > 0 ? _more : _cells ??= [.. first.Cells];
                foreach (var cell in table.Cells) if (cut == 0 || cell.Row > 0 || !GoesOn(before, cell)) _more.Add(cell with { Row = cell.Row + _rows - cut, Page = table.Page });
                (_rows, _lastPage, _source) = (_rows + table.RowCount - cut, table.Page, next);
                return true;
            }
            if (first.Bounds is not { } a || table.Bounds is not { } b || Math.Abs(a.Left - b.Left) > 6 || Math.Abs(a.Right - b.Right) > 6) return false;
            var isRepeated = _header.SequenceEqual(table.Cells.Where(c => c.Row == 0).Select(c => c.Text));
            var skip = isRepeated ? Math.Max(1, first.HeaderRows) : 0;
            if (skip > 0 && table.Cells.Any(c => c.Row < skip && c.Row + c.RowSpan > skip)) skip = 0;
            foreach (var cell in table.Cells) if (cell.Row >= skip) _more.Add(cell with { Row = cell.Row + _rows - skip, Page = table.Page });
            (_rows, _lastPage) = (_rows + table.RowCount - skip, table.Page);
            if (_sure is { } sure && table.Confidence is { } own) _sure = Math.Round((sure * _filled + own * table.Cells.Count) / Math.Max(1, _filled + table.Cells.Count), 4);
            _sure ??= table.Confidence;
            _filled += table.Cells.Count;
            return true;
        }

        /// <summary>Puts the rest of a cell behind its beginning on the page before.</summary>
        private bool GoesOn(List<TableCell> cells, TableCell cell)
        {
            for (var i = cells.Count - 1; i >= 0 && cells[i].Row + 100 > _rows; i--)
            {
                if (cells[i].Column != cell.Column || cells[i].Row + cells[i].RowSpan != _rows) continue;
                var before = cells[i];
                if (cell.Text.Length == 0) return true;
                var text = before.Text.Length == 0 ? cell.Text : before.Text + " " + cell.Text;
                var shift = text.Length - cell.Text.Length;
                cells[i] = before with { Text = text, Spans = [.. before.Spans, .. cell.Spans.Select(s => s with { Start = s.Start + shift })] };
                return true;
            }
            return cell.Text.Length == 0;
        }

        public Table Done() => _more.Count == 0 && _rows == first.RowCount ? first : first with { RowCount = _rows, LastPage = _lastPage, Confidence = _sure, Cells = [.. _cells ?? first.Cells, .. _more] };
    }

    private bool JoinTable(List<object> output, Table table)
    {
        var k = output.Count - 1;
        for (; k >= 0 && output[k] is Draft { Role: not BlockRole.Body } or Picture; k--) context.Work();
        return k >= 0 && output[k] is LongTable before && before.Add(table, _sources.TryGetValue(table, out var source) ? source : null);
    }

    // ---- output ----

    /// <summary>Puts pictures before the first thing that stands under them.</summary>
    private static void Insert(List<object> order, int from, PageParts page)
    {
        foreach (var picture in page.Pictures)
        {
            var box = picture.Bounds!.Value;
            var at = from;
            for (; at < order.Count; at++)
            {
                var other = order[at] is Draft draft ? draft.Frame.Out(draft.Bounds) : ((Block)order[at]).Bounds ?? default;
                if (order[at] is Draft { Role: BlockRole.PageHeader }) continue;
                if (other.Top >= box.Top - 1 && other.Left < box.Right && other.Right > box.Left) break;
            }
            order.Insert(at, picture);
        }
    }

    private List<Block> Finished(List<object> order)
    {
        var output = new List<Block>(order.Count);
        var lists = new ListLevels();
        foreach (var item in order)
        {
            if (item is Block block)
            {
                output.Add(block);
                continue;
            }
            var draft = (Draft)item;
            Block made;
            if (draft.Level > 0)
            {
                var text = new TextMaker(_words);
                foreach (var line in draft.Lines) text.Add(line, TextStyle.Bold | TextStyle.Italic);
                (draft.Text, draft.Spans) = text.Done();
                if (draft.Text.Length == 0) continue;
                made = new Heading(draft.Text, draft.Level) { Spans = draft.Spans };
            }
            else if (draft.Mark > 0 && draft.Role == BlockRole.Body)
            {
                var level = lists.Next(draft.Text.AsSpan(0, draft.Mark), draft.IsBullet, draft.Left, draft.Text[^1] == ':');
                var start = draft.IsBullet && Lists.IsAnswer(draft.Text[0]) ? 0 : draft.Mark;
                while (start < draft.Text.Length && draft.Text[start] == ' ') start++;
                made = new ListItem(draft.Text[start..]) { Marker = draft.IsBullet ? null : draft.Text[..draft.Mark], Level = level, Spans = Shifted(draft.Spans, start), Parts = [.. draft.Parts.Select((p, i) => i == 0 ? p with { Length = Math.Max(0, p.Length - start) } : p with { Start = p.Start - start })] };
            }
            else
            {
                made = new Paragraph(draft.Text) { Spans = draft.Spans, Parts = draft.Parts };
            }
            if (made is not ListItem && draft.Role == BlockRole.Body) lists.Interrupt(draft.Level > 0);
            if (IsRecognized) made = made with { IsRecognized = true, Confidence = Sure(draft.Lines.SelectMany(l => l.Words)) };
            output.Add(made with { Page = draft.Page, Role = draft.Role, Bounds = draft.Parts.Count > 0 ? draft.Parts[0].Area.Bounds : draft.Frame.Out(draft.Bounds) });
        }
        return output;
    }

    private static IReadOnlyList<TextSpan> Shifted(IReadOnlyList<TextSpan> spans, int by)
    {
        if (spans.Count == 0) return spans;
        var output = new List<TextSpan>(spans.Count);
        foreach (var span in spans)
        {
            int start = Math.Max(0, span.Start - by), end = span.Start + span.Length - by;
            if (end > start) output.Add(span with { Start = start, Length = end - start });
        }
        return output;
    }
}
