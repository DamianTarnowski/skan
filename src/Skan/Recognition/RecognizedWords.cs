using System.Text;
using Skan.Pdf;
using Skan.Pdf.Layout;
using Skan.Reading;

namespace Skan.Recognition;

/// <summary>
/// Turns words that were recognised on a picture into words as the layout of a page wants them: level, with the line they stand on and the size of their letters. A PDF says all that, a program for OCR only
/// draws a box around each word, a little off here and there, on paper that lay askew in the scanner. So the words of a line are looked at together, and lines together with the others of the page.
/// </summary>
internal sealed class RecognizedWords(ReadContext context)
{
    /// <summary>The part of the height of a font that is over its base line, and the part under it, as elsewhere for fonts that say nothing.</summary>
    private const double Over = 0.8, Under = 0.2;

    private const double LeastTurn = 0.1 * Math.PI / 180, MostTurn = 10 * Math.PI / 180;
    private const int Neighbours = 12; // looked at from each word in each row of the page

    /// <summary>Words that follow each other on one line, with its base, and the size of the letters.</summary>
    internal sealed class Run
    {
        public List<int> Words { get; } = [];
        public double Base, Size, Left = double.MaxValue, Right = double.MinValue;
        public int Letters;
    }

    /// <summary>A page whose words are being looked at.</summary>
    internal sealed class Sheet(int number, double width, double height, IReadOnlyList<Word> words, IReadOnlyList<Bounds> lines)
    {
        public int Number { get; } = number;
        public double Width { get; } = width;
        public double Height { get; } = height;

        /// <summary>The words, in points; in the end line by line from the top.</summary>
        public IReadOnlyList<Word> Words { get; set; } = words;
        public IReadOnlyList<Bounds> Lines { get; } = lines;
        public Frame Frame { get; set; } = new(0);

        /// <summary>From the page as it was scanned to one that lies straight, and back; null when it does.</summary>
        public (Matrix There, Matrix Back)? Straight { get; set; }

        public Bounds[] Boxes { get; set; } = []; // of the words, straight and level
        public short[] Angles { get; set; } = [];
        public List<Run> Runs { get; set; } = [];
    }

    /// <summary>Looks at the words of one page by themselves. <paramref name="standing"/> says how those are turned that were cut from a line that runs up (270) or down (90); 0 for the others.</summary>
    public Sheet Look(int number, double width, double height, IReadOnlyList<Word> words, IReadOnlyList<Bounds> lines, IReadOnlyList<short> standing)
    {
        var sheet = new Sheet(number, width, height, words, lines);
        // The more words stand on one page, the more of them lie over each other, and the longer each step after this takes. A full page of a newspaper has 5,000.
        context.Work(words.Count * 8L + (long)words.Count * words.Count / 4_000);
        var turn = Turn(words);
        sheet.Frame = new(turn);
        var boxes = words.Select(w => sheet.Frame.In(w.Bounds)).ToArray();
        var angles = new short[boxes.Length];
        Stand(words, boxes, standing, turn, angles);
        if (Skew(Runs(boxes, angles, words)) is var skew && Math.Abs(skew) >= LeastTurn)
        {
            double cos = Math.Cos(skew), sin = Math.Sin(skew), x = width / 2, y = height / 2;
            var there = new Matrix(cos, -sin, sin, cos, x - x * cos - y * sin, y + x * sin - y * cos);
            sheet.Straight = (there, new(cos, sin, -sin, cos, x - x * cos + y * sin, y - x * sin - y * cos));
            for (var i = 0; i < boxes.Length; i++)
            {
                // The box around a word that is askew is a little larger than the word.
                var b = words[i].Bounds;
                var (middle, level) = there.At((b.Left + b.Right) / 2, (b.Top + b.Bottom) / 2);
                double s = Math.Abs(sin), whole = cos * cos - s * s, w = Math.Clamp((b.Width * cos - b.Height * s) / whole, 0.5 * b.Width, b.Width), h = Math.Clamp((b.Height * cos - b.Width * s) / whole, 0.5 * b.Height, b.Height);
                boxes[i] = sheet.Frame.In(new(middle - w / 2, level - h / 2, middle + w / 2, level + h / 2));
            }
        }
        (sheet.Boxes, sheet.Angles) = (boxes, angles);
        var runs = Runs(boxes, angles, words);
        Measure(runs, boxes, words);
        Align(runs);
        sheet.Runs = runs;
        return sheet;

        double Skew(List<Run> all)
        {
            var slopes = new List<(double Slope, double Weight)>();
            foreach (var run in all)
            {
                if (run.Words.Count < 3) continue;
                double mx = 0, my = 0, xx = 0, xy = 0;
                foreach (var i in run.Words) (mx, my) = (mx + (boxes[i].Left + boxes[i].Right) / 2, my + (boxes[i].Top + boxes[i].Bottom) / 2);
                (mx, my) = (mx / run.Words.Count, my / run.Words.Count);
                foreach (var i in run.Words)
                {
                    var (dx, dy) = ((boxes[i].Left + boxes[i].Right) / 2 - mx, (boxes[i].Top + boxes[i].Bottom) / 2 - my);
                    (xx, xy) = (xx + dx * dx, xy + dx * dy);
                }
                if (xx > 1) slopes.Add((xy / xx, xx));
            }
            var half = slopes.Sum(s => s.Weight) / 2;
            if (half < 500) return 0; // two or three words say nothing
            slopes.Sort((a, b) => a.Slope.CompareTo(b.Slope));
            foreach (var (slope, weight) in slopes) if ((half -= weight) <= 0) return Math.Abs(Math.Atan(slope)) <= MostTurn ? Math.Atan(slope) : 0;
            return 0;
        }
    }

    /// <summary>
    /// Finds the words that run up or down beside level text, as a stamp at the edge does. Which of the two it is cannot be told from one box, but from the order in which those beside each other came. Each group
    /// of them speaks only for itself, and one that says nothing runs upwards, as nearly all do.
    /// </summary>
    private static void Stand(IReadOnlyList<Word> words, Bounds[] boxes, IReadOnlyList<short> standing, short turn, short[] angles)
    {
        for (int from = 0, end; from < boxes.Length; from = end)
        {
            for (end = from + 1; end < boxes.Length && (IsOver(boxes[end - 1], boxes[end]) || IsHigh(end - 1) && IsHigh(end) && IsBeside(boxes[end - 1], boxes[end])); end++) { }
            // Short words are hardly higher than wide, or not at all, and are told by those of their line: when they stand between two, or when they are a little higher.
            var last = -1;
            for (var i = from; i < end; i++)
                if (IsHigh(i))
                {
                    for (var k = last < 0 ? i : last + 1; k <= i; k++) angles[k] = 270;
                    last = i;
                }
            if (last < 0) continue;
            for (var i = from + 1; i < end; i++) if (angles[i] == 0 && angles[i - 1] != 0 && IsHigher(boxes[i])) angles[i] = 270;
            for (var i = end - 2; i >= from; i--) if (angles[i] == 0 && angles[i + 1] != 0 && IsHigher(boxes[i])) angles[i] = 270;
            var way = new Way();
            for (var i = from + 1; i < end; i++) if (angles[i - 1] != 0 && angles[i] != 0) way.Add(boxes[i - 1], boxes[i]);
            for (var i = from; i < end; i++) if (angles[i] != 0) angles[i] = turn == 0 && standing[i] != 0 ? standing[i] : way.Angle;
        }

        bool IsHigh(int i) => turn == 0 && standing[i] != 0 || words[i].Text.Length >= 4 && boxes[i].Height > 2 * boxes[i].Width;
        static bool IsHigher(Bounds b) => b.Height > 1.2 * b.Width;
    }

    /// <summary>Whether two boxes stand one over the other, as the words of a line that runs up or down.</summary>
    private static bool IsOver(Bounds a, Bounds b) =>
        Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 0.7 * Math.Max(a.Width, b.Width) && Math.Max(b.Top - a.Bottom, a.Top - b.Bottom) < 1.5 * a.Width;

    /// <summary>Whether two boxes stand beside each other, as lines that run up or down.</summary>
    private static bool IsBeside(Bounds a, Bounds b) => Math.Abs(b.Left - a.Left) is var step && step > 0.5 * b.Width && step < 4 * b.Width && b.Top < a.Bottom && b.Bottom > a.Top;

    /// <summary>Which way a group of words or lines runs that are higher than wide: the words of a line follow each other upwards or downwards, and lines that run downwards from right to left.</summary>
    private struct Way
    {
        private int _words, _lines;

        public void Add(Bounds a, Bounds b)
        {
            if (IsOver(a, b)) _words += Math.Sign(b.Top - a.Top); else _lines -= Math.Sign(b.Left - a.Left);
        }

        public readonly short Angle => _words > 0 || _words == 0 && _lines > 0 ? (short)90 : (short)270;
    }

    /// <summary>How far the page is turned for reading, when most of its words are higher than wide. The order in which they came says whether they run down or up.</summary>
    private static short Turn(IReadOnlyList<Word> words)
    {
        int tall = 0, all = 0, down = 0;
        Bounds? before = null;
        foreach (var word in words)
        {
            if (word.Text.Length < 3) continue;
            var b = word.Bounds;
            all++;
            if (b.Height <= 1.5 * b.Width) continue;
            tall++;
            if (before is { } last && Math.Min(last.Right, b.Right) - Math.Max(last.Left, b.Left) > 0.5 * Math.Min(last.Width, b.Width)) down += Math.Sign(b.Top - last.Top);
            before = b;
        }
        return tall < 3 || tall * 3 <= all * 2 ? (short)0 : down >= 0 ? (short)90 : (short)270;
    }

    /// <summary>
    /// Joins each word with the nearest one to its right that stands on the same line. A box that is close around the ink of a dash or a full stop is far lower than those of the words, so it is enough that it
    /// lies in their line, and from then on it counts as high as they are.
    /// </summary>
    private List<Run> Runs(Bounds[] boxes, short[] angles, IReadOnlyList<Word> words)
    {
        var heights = boxes.Where((_, i) => angles[i] == 0).Select(b => b.Height).Order().ToArray();
        if (heights.Length == 0) return [];
        var band = Math.Max(1, heights[heights.Length / 2]);
        var bands = new Dictionary<int, List<int>>();
        int BandOf(Bounds b) => (int)Math.Clamp((b.Top + b.Bottom) / 2 / band, -1e6, 1e6);
        var order = Enumerable.Range(0, boxes.Length).Where(i => angles[i] == 0).OrderBy(i => boxes[i].Left).ToArray();
        context.Work(order.Length * 20L);
        foreach (var i in order)
        {
            if (!bands.TryGetValue(BandOf(boxes[i]), out var list)) bands[BandOf(boxes[i])] = list = [];
            list.Add(i);
        }
        var marks = new bool[boxes.Length];
        for (var i = 0; i < boxes.Length; i++) marks[i] = boxes[i].Height < 0.6 * band && IsMark(words[i].Text);
        var hasLine = new bool[boxes.Length]; // of the marks that a word stands before; the others do not know yet how high their line is
        var levels = (Bounds[])boxes.Clone();
        int[] next = new int[boxes.Length], before = new int[boxes.Length];
        Array.Fill(next, -1);
        Array.Fill(before, -1);
        foreach (var i in order)
        {
            var a = levels[i];
            var isLoose = marks[i] && !hasLine[i];
            var reach = isLoose ? band : a.Height;
            var (best, nearest) = (-1, 1.5 * reach);
            for (int at = BandOf(a) - 1, last = at + 2; at <= last; at++)
            {
                if (!bands.TryGetValue(at, out var list)) continue;
                var from = a.Right - 0.4 * reach;
                int low = 0, high = list.Count;
                while (low < high) if (boxes[list[(low + high) / 2]].Left < from) low = (low + high) / 2 + 1; else high = (low + high) / 2;
                for (var end = Math.Min(list.Count, low + Neighbours); low < end; low++)
                {
                    var b = boxes[list[low]];
                    if (list[low] == i || b.Left <= a.Left) continue;
                    if (b.Left - a.Right >= nearest) break;
                    if (before[list[low]] >= 0) continue;
                    if (isLoose || marks[list[low]])
                    {
                        var (mark, line) = isLoose && !marks[list[low]] ? (a, b) : (b, a);
                        var room = 0.35 * (isLoose && marks[list[low]] ? band : line.Height);
                        if (mark.Top < line.Top - room || mark.Bottom > line.Bottom + room) continue;
                    }
                    else if (Math.Abs(b.Top + b.Bottom - a.Top - a.Bottom) > 0.9 * Math.Min(a.Height, b.Height) || Math.Max(a.Height, b.Height) > 2.5 * Math.Min(a.Height, b.Height)) continue;
                    (best, nearest) = (list[low], b.Left - a.Right);
                }
            }
            if (best < 0) continue;
            (next[i], before[best]) = (best, i);
            if (marks[best] && !isLoose) (levels[best], hasLine[best]) = (levels[best] with { Top = a.Top, Bottom = a.Bottom }, true);
        }
        var runs = new List<Run>();
        foreach (var i in order)
        {
            if (before[i] >= 0) continue;
            var run = new Run();
            for (var at = i; at >= 0; at = next[at])
            {
                run.Words.Add(at);
                (run.Left, run.Right) = (Math.Min(run.Left, boxes[at].Left), Math.Max(run.Right, boxes[at].Right));
            }
            runs.Add(run);
        }
        return runs;
    }

    /// <summary>
    /// Finds the base line and the size of the letters of each run. Some programs draw every box of a line with the same height, others close around the ink, so that "sea" is half as high as "Oak" and "gap" hangs lower.
    /// Which of the two it is, is told by which of them makes the words of the lines agree better.
    /// </summary>
    private void Measure(List<Run> runs, Bounds[] boxes, IReadOnlyList<Word> words)
    {
        context.Work(words.Count * 8L);
        double even = 0, close = 0;
        for (var turn = 0; turn < 2; turn++)
            foreach (var run in runs)
            {
                run.Letters = run.Words.Sum(i => words[i].Text.Length);
                if (turn == 0 && run.Words.Count < 3) continue;
                var (size, foot) = Of(run, false);
                if (turn == 0)
                {
                    var (own, stand) = Of(run, true);
                    foreach (var i in run.Words)
                    {
                        if (IsMark(words[i].Text)) continue;
                        var (up, down) = Ink(words[i].Text);
                        even += Math.Abs(boxes[i].Bottom - foot - Under * size) + Math.Abs(boxes[i].Top - foot + Over * size);
                        close += Math.Abs(boxes[i].Bottom - stand - down * own) + Math.Abs(boxes[i].Top - stand + up * own);
                    }
                }
                else (run.Size, run.Base) = close < 0.9 * even ? Of(run, true) : (size, foot);
            }
        if (close < 0.9 * even) Loose();

        // Signs that stand alone, as a dash in a cell does, say nothing about their size when the box is close around them. They get that of the text, and the line that they would stand on.
        void Loose()
        {
            var sizes = runs.Where(r => !r.Words.TrueForAll(i => IsMark(words[i].Text))).Select(r => (r.Size, (double)r.Letters)).ToArray();
            if (sizes.Length == 0) return;
            var usual = Middle(sizes);
            foreach (var run in runs)
            {
                if (run.Size >= 0.8 * usual || !run.Words.TrueForAll(i => IsMark(words[i].Text))) continue;
                var (box, text) = (boxes[run.Words[0]], words[run.Words[0]].Text);
                (run.Size, run.Base) = (usual, ".,;_…".Contains(text[0]) ? box.Bottom : (box.Top + box.Bottom) / 2 + 0.3 * usual);
            }
        }

        (double Size, double Base) Of(Run run, bool isClose)
        {
            var sizes = run.Words.Select(i => (Value: isClose ? boxes[i].Height / (Ink(words[i].Text) is var (up, down) ? up + down : 1) : boxes[i].Height, Weight: Says(words[i].Text))).ToArray();
            var size = Math.Max(0.5, Middle(sizes));
            return (size, Middle([.. run.Words.Select(i => (boxes[i].Bottom - (isClose ? Ink(words[i].Text).Down : Under) * size, Says(words[i].Text)))]));
        }

        // A dash or a full stop says little about the height of a line.
        static double Says(string text) => 0.05 + Math.Min(6, text.Count(char.IsLetterOrDigit));
    }

    /// <summary>Whether a text is only signs, such as a dash, a full stop or the mark of a list.</summary>
    private static bool IsMark(string text)
    {
        foreach (var c in text) if (char.IsLetterOrDigit(c)) return false;
        return true;
    }

    /// <summary>How far the letters of a word reach over and under the line, in heights of the font.</summary>
    private static (double Up, double Down) Ink(string text)
    {
        double up = 0.5, down = 0;
        foreach (var c in text)
        {
            if (char.IsUpper(c) || char.IsDigit(c) || "bdfhklt()[]/ß§%\"'„”ćśźżńóáéíúñäöü!?ij".Contains(c) || c > '\u02FF') up = 0.72;
            if ("gjpqy,;()[]ąęçQ§".Contains(c)) down = 0.2;
        }
        return (up, down);
    }

    /// <summary>The middle value, where heavy ones count for more.</summary>
    private static double Middle((double Value, double Weight)[] values)
    {
        Array.Sort(values, (a, b) => a.Value.CompareTo(b.Value));
        var half = values.Sum(v => v.Weight) / 2;
        for (var i = 0; i < values.Length; i++)
        {
            half -= values[i].Weight;
            if (half < 1e-9) return half > -1e-9 && i + 1 < values.Length ? (values[i].Value + values[i + 1].Value) / 2 : values[i].Value;
        }
        return values[^1].Value;
    }

    /// <summary>Puts runs that stand beside each other in one row, as the cells of a table do, on one line: each box is a point off in its own way.</summary>
    private void Align(List<Run> runs)
    {
        runs.Sort((a, b) => a.Base != b.Base ? a.Base.CompareTo(b.Base) : a.Left.CompareTo(b.Left));
        context.Work(runs.Count * 8L);
        for (int from = 0, end; from < runs.Count; from = end)
        {
            var first = runs[from];
            for (end = from + 1; end < runs.Count && end - from < 200 && runs[end].Base - first.Base < 0.35 * Math.Min(first.Size, runs[end].Size) && Math.Max(first.Size, runs[end].Size) < 1.35 * Math.Min(first.Size, runs[end].Size); end++) { }
            if (end - from < 2) continue;
            var row = runs.GetRange(from, end - from);
            row.Sort((a, b) => a.Left.CompareTo(b.Left));
            var overlap = false;
            for (var i = 1; i < row.Count; i++) overlap |= row[i].Left < row[i - 1].Right - 0.5 * first.Size;
            if (overlap) { end = from + 1; continue; }
            var foot = row.Sum(r => r.Base * r.Letters) / Math.Max(1, row.Sum(r => r.Letters));
            foreach (var run in row) run.Base = foot;
        }
    }

    /// <summary>
    /// Gives lines that differ only by a little the same size, on all pages together: otherwise one line in five would be a heading or a note. The fewer words a line has, the less its height says.
    /// </summary>
    public void Settle(List<Sheet> sheets)
    {
        var runs = sheets.SelectMany(s => s.Runs).Where(r => r.Letters > 0).OrderBy(r => r.Size).ToList();
        if (runs.Count == 0) return;
        context.Work(runs.Count * 16L);
        // The size around which there are most letters is that of the text.
        double most = -1, inside = 0;
        var (first, last) = (0, 0);
        for (int low = 0, high = 0; high < runs.Count; high++)
        {
            inside += runs[high].Letters;
            while (runs[low].Size < runs[high].Size / 1.16) inside -= runs[low++].Letters;
            if (inside <= most) continue;
            (most, first, last) = (inside, low, high);
        }
        var body = Middle([.. runs.GetRange(first, last - first + 1).Select(r => (r.Size, (double)r.Letters))]);
        var others = new List<Run>();
        foreach (var run in runs) if (Math.Abs(run.Size / body - 1) < 0.08 + 0.16 / Math.Sqrt(run.Words.Count)) run.Size = body; else others.Add(run);
        for (int from = 0, end; from < others.Count; from = end)
        {
            for (end = from + 1; end < others.Count && others[end].Size < 1.12 * others[from].Size; end++) { }
            var size = others.GetRange(from, end - from).Sum(r => r.Size * r.Letters) / others.GetRange(from, end - from).Sum(r => r.Letters);
            for (var i = from; i < end; i++) others[i].Size = size;
        }
    }

    /// <summary>The words as the layout wants them. Puts those of the sheet in order as well.</summary>
    public (PageDrawing Page, List<LayoutWord> Words) Laid(Sheet sheet)
    {
        var (output, order) = (new List<LayoutWord>(sheet.Words.Count), new List<int>(sheet.Words.Count));
        context.Work(sheet.Words.Count * 4L);
        foreach (var run in sheet.Runs.OrderBy(r => r.Base).ThenBy(r => r.Left))
            foreach (var i in run.Words)
            {
                var (word, box) = (sheet.Words[i], sheet.Boxes[i]);
                // The number of a note stays small and raised.
                var isRaised = run.Words.Count > 1 && word.Text.Length <= 3 && char.IsAsciiDigit(word.Text[0]) && box.Height < 0.6 * run.Size && box.Bottom < run.Base - 0.25 * run.Size;
                var (size, foot) = isRaised ? (box.Height, box.Bottom - Under * box.Height) : (run.Size, run.Base);
                Add(i, new() { Text = word.Text, Left = box.Left, Right = Math.Max(box.Right, box.Left + 0.1), Base = foot, Size = size, Top = foot - Over * size, Bottom = foot + Under * size, Confidence = word.Confidence });
            }
        // What runs upwards has its feet at the right, and what runs downwards at the left, where its next line is too. A line is what has one base, so the bases of neighbours are made the same.
        foreach (var angle in (short[])[270, 90])
        {
            var isUp = angle == 270;
            var last = double.NaN;
            var standing = new List<(int Word, double Foot)>();
            var feet = Enumerable.Range(0, sheet.Boxes.Length).Where(i => sheet.Angles[i] == angle).Select(i => (i, Foot: isUp ? sheet.Boxes[i].Right - Under * sheet.Boxes[i].Width : sheet.Boxes[i].Left + Under * sheet.Boxes[i].Width));
            foreach (var (i, foot) in isUp ? feet.OrderBy(w => w.Foot) : feet.OrderByDescending(w => w.Foot))
            {
                if (!(Math.Abs(foot - last) < 0.5 * sheet.Boxes[i].Width)) last = foot;
                standing.Add((i, last));
            }
            foreach (var (i, foot) in isUp ? standing.OrderBy(w => w.Foot).ThenByDescending(w => sheet.Boxes[w.Word].Bottom) : standing.OrderByDescending(w => w.Foot).ThenBy(w => sheet.Boxes[w.Word].Top))
            {
                var box = sheet.Boxes[i];
                Add(i, new() { Text = sheet.Words[i].Text, Left = box.Left, Right = box.Right, Top = box.Top, Bottom = box.Bottom, Base = foot, Size = box.Width, Angle = angle, Confidence = sheet.Words[i].Confidence });
            }
        }
        sheet.Words = order.ConvertAll(i => sheet.Words[i]);
        var page = new PageDrawing(sheet.Width, sheet.Height);
        var straight = sheet.Straight?.There ?? Matrix.One;
        foreach (var line in sheet.Lines)
        {
            var (x, y) = ((line.Left + line.Right) / 2, (line.Top + line.Bottom) / 2);
            var ((x0, y0), (x1, y1)) = line.Width >= line.Height ? (straight.At(line.Left, y), straight.At(line.Right, y)) : (straight.At(x, line.Top), straight.At(x, line.Bottom));
            page.Rules.Add(line.Width >= line.Height ? new(x0, (y0 + y1) / 2, x1, (y0 + y1) / 2) : new((x0 + x1) / 2, y0, (x0 + x1) / 2, y1));
        }
        return (page, output);

        void Add(int i, LayoutWord word)
        {
            output.Add(word);
            order.Add(i);
        }
    }

    /// <summary>
    /// The words of a page in points, without those that hold nothing, and how each is turned that was cut from a line that runs up (270) or down (90). A text of several words is cut between them, along its line. <paramref name="lost"/> says whether one had a place that makes no sense.
    /// </summary>
    public List<(Word Word, short Angle)> Clean(RecognizedPage page, double x, double y, out bool lost)
    {
        var output = new List<(Word, short)>(Math.Min(page.Words.Count, 1 << 16));
        lost = false;
        // Lines beside each other say together which way they run. Those of one word are asked too, though there is nothing to cut in them.
        var angles = new List<short>(); // of the lines that are cut
        var way = new Way();
        Bounds? before = null;
        var open = 0;
        foreach (var word in page.Words)
        {
            context.Work();
            if (word.Text is not { } line || Box(word) is not { } b) continue;
            var isCut = IsStanding(line, b);
            if (!isCut && !(line.Length >= 4 && b.Height > 2 * b.Width)) continue;
            if (before is { } last)
                if (IsOver(last, b) || IsBeside(last, b)) way.Add(last, b); else Close();
            if (isCut) open++;
            before = b;
        }
        Close();
        var next = 0;
        foreach (var word in page.Words)
        {
            context.Work(2);
            var text = word.Text;
            context.Work((text?.Length ?? 0) / 8);
            if (string.IsNullOrWhiteSpace(text)) continue;
            context.Characters(text.Length);
            if (Box(word) is not { } b)
            {
                lost = true;
                continue;
            }
            var angle = IsStanding(text, b) ? angles[next++] : (short)0;
            text = Whole(text);
            for (int from = 0, end; from < text.Length; from = end + 1)
            {
                for (end = from; end < text.Length && !char.IsWhiteSpace(text[end]); end++) { }
                if (end == from) continue;
                context.Work();
                double start = (double)from / text.Length, stop = (double)end / text.Length;
                var part = end - from == text.Length ? b
                    : angle == 0 ? b with { Left = b.Left + b.Width * start, Right = b.Left + b.Width * stop }
                    : angle == 90 ? b with { Top = b.Top + b.Height * start, Bottom = b.Top + b.Height * stop }
                    : b with { Top = b.Bottom - b.Height * stop, Bottom = b.Bottom - b.Height * start };
                output.Add((word with { Text = text[from..end], Bounds = part, IsRecognized = true }, angle));
            }
        }
        return output;

        void Close()
        {
            for (; open > 0; open--) angles.Add(way.Angle);
            way = new();
        }

        Bounds? Box(Word word) => Place(word.Bounds, x, y) is { } b && b.Width + b.Height >= 0.2 ? b with { Right = Math.Max(b.Right, b.Left + 0.5), Bottom = Math.Max(b.Bottom, b.Top + 0.5) } : null;
    }

    /// <summary>Whether a text of several words is one line that runs up or down. A paragraph in a narrow column is higher than wide too, but not by so much for all its letters.</summary>
    private bool IsStanding(string text, Bounds b)
    {
        if (b.Height <= Math.Max(1.5, 0.2 * text.Length) * b.Width) return false;
        context.Work(text.Length / 8);
        foreach (var c in text.AsSpan().Trim()) if (char.IsWhiteSpace(c)) return true;
        return false;
    }

    /// <summary>A place in points, with its sides in order; null when it cannot be one.</summary>
    public static Bounds? Place(Bounds b, double x, double y)
    {
        b = new(Math.Min(b.Left, b.Right) * x, Math.Min(b.Top, b.Bottom) * y, Math.Max(b.Left, b.Right) * x, Math.Max(b.Top, b.Bottom) * y);
        return double.IsFinite(b.Left + b.Top + b.Right + b.Bottom) && Math.Max(Math.Max(Math.Abs(b.Left), Math.Abs(b.Right)), Math.Max(Math.Abs(b.Top), Math.Abs(b.Bottom))) < 1e5 ? b : null;
    }

    /// <summary>The text in its normal form, and without halves of characters, which nothing after this could write down.</summary>
    public static string Whole(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\u0300', '\uFFFF')) return text;
        if (text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
        {
            var to = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes()) to.Append(rune);
            text = to.ToString();
        }
        return text.IsNormalized() ? text : text.Normalize();
    }
}
