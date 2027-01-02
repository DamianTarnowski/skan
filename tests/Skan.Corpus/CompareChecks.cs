using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Skan;

/// <summary>
/// Measures of the comparison of two versions of a document.
///
///     compare (folder) (where to) [--part work|aside]   puts known changes into real documents and counts which were found
///     same (folder) (where to) [--part work|aside]      compares X.html with X.pdf, which say the same
///     two (older) (newer)                               writes the comparison of two files
/// </summary>
internal static class CompareChecks
{
    private sealed record Planted(string What, string Before, string After, int Block)
    {
        /// <summary>The block in the changed document; of a removed one the next.</summary>
        public int New { get; init; }
    }


    private sealed class Sum { public int Planted, Found, Exact, Flagged, Turned, Missed; }

    public static void Two(string older, string newer)
    {
        var clock = Stopwatch.StartNew();
        var (a, b) = (Read(older)!, Read(newer)!);
        var read = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var comparison = DocumentComparison.Compare(a, b);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{comparison}, likeness {comparison.Likeness:F4}, read {read:F0} ms, compared {clock.Elapsed.TotalMilliseconds:F0} ms\n{comparison.ToMarkdown(new() { MaxCharacters = 20_000 })}"));
    }

    private static Document? Read(string path) => (Document.Read(File.ReadAllBytes(path), new() { FileName = Path.GetFileName(path) }) as ReadResult.Done)?.Document;

    /// <summary>The page of an act without what the web site adds: the notes shown once more under the pointer, its list of contents and its own headings.</summary>
    private static Document? Page(string path)
    {
        var html = File.ReadAllText(path);
        foreach (var (pattern, with) in ((string, string)[])[("<span class=\"tooltip-text\">.*?</span></span>", ""), ("<div class=\"toc\">.*?</div>", ""), ("<h2 class=\"part\">.*?</h2>", ""), ("</span><span class=\"head-", "</span> <span class=\"head-"), ("<div>(\\d+\\))</div>\\s*<div>", "<div>$1 ")])
            html = Regex.Replace(html, pattern, with, RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return (Document.Read(Encoding.UTF8.GetBytes(html), new() { FileName = Path.GetFileName(path) }) as ReadResult.Done)?.Document;
    }

    /// <summary>Half of the files are there to look into; of the others only the sums are written.</summary>
    private static bool IsOf(string part, string path)
    {
        var sum = Path.GetFileNameWithoutExtension(path).Aggregate(17u, (h, c) => h * 31 + c);
        return part == "all" || sum / 7 % 2 == 0 == (part == "work");
    }

    public static void Same(string[] files, string output, string part, bool isBare)
    {
        Directory.CreateDirectory(output);
        int count = 0, differences = 0, numbers = 0, clean = 0, words = 0, rough = 0;
        double likeness = 0, time = 0;
        var (kinds, classes) = (new SortedDictionary<string, int>(StringComparer.Ordinal), new SortedDictionary<string, int>(StringComparer.Ordinal));
        foreach (var html in files.Where(f => f.EndsWith(".html", StringComparison.Ordinal) && IsOf(part, f)))
        {
            if (!File.Exists(Path.ChangeExtension(html, ".pdf")) || (isBare ? Page(html) : Read(html)) is not { } a || Read(Path.ChangeExtension(html, ".pdf")) is not { } b) continue;
            var clock = Stopwatch.StartNew();
            var comparison = DocumentComparison.Compare(a, b);
            time += clock.Elapsed.TotalMilliseconds;
            var length = a.ToText().Split((char[])[' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
            count++;
            words += length;
            differences += comparison.Differences.Count;
            numbers += comparison.Differences.Count(d => d.NumbersDiffer);
            likeness += comparison.Likeness;
            if (comparison.Differences.Count == 0) clean++;
            if (comparison.IsRough) rough++;
            foreach (var d in comparison.Differences) kinds[d.Kind.ToString()] = kinds.GetValueOrDefault(d.Kind.ToString()) + 1;
            var (lettersA, lettersB) = (Letters(a), Letters(b));
            var notes = new StringBuilder();
            foreach (var d in comparison.Differences)
            {
                // What the other file does not have at all is a difference of the files, and what it has elsewhere is one of the order in which they are read.
                var (before, after) = (Letters(d.Before.Text), Letters(d.After.Text));
                var what = d.Kind == DifferenceKind.Moved ? "moved" : d.Kind == DifferenceKind.Changed ? before.Equals(after, StringComparison.OrdinalIgnoreCase) ? "changed only in case or signs" : "changed"
                    : before.Length + after.Length == 0 ? "signs alone" : (before.Length > 0 ? lettersB : lettersA).Contains(before + after, StringComparison.OrdinalIgnoreCase) ? "elsewhere in the other file" : "not in the other file";
                classes[what] = classes.GetValueOrDefault(what) + 1;
                notes.AppendLine($"{what}\t{d.Before.Page}\t{d.After.Page}\t{d.NumbersDiffer}\t{Flat(d.Lead)}\t{Flat(d.Before.Text)}\t{Flat(d.After.Text)}\t{Flat(d.Trail)}");
            }
            if (part == "aside") continue;
            File.WriteAllText(Path.Combine(output, Path.GetFileNameWithoutExtension(html) + ".tsv"), notes.ToString(), new UTF8Encoding(false));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(html),-14} {length,7} words {comparison.Differences.Count,5} differences {comparison.Differences.Count(d => d.NumbersDiffer),5} numbers, likeness {comparison.Likeness:F4}, {clock.Elapsed.TotalMilliseconds,6:F0} ms{(comparison.IsRough ? " rough" : "")}"));
            File.WriteAllText(Path.Combine(output, Path.GetFileNameWithoutExtension(html) + ".md"), comparison.ToMarkdown(new() { MaxCharacters = 1_000_000 }), new UTF8Encoding(false));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{part}: {count} pairs, {words} words, {differences} differences ({string.Join(", ", kinds.Select(k => $"{k.Key} {k.Value}"))}), {numbers} with numbers, {clean} pairs without any, {rough} rough, mean likeness {likeness / Math.Max(1, count):F4}, {time:F0} ms"));
        foreach (var (what, n) in classes) Console.WriteLine($"  {what,-32}{n,6}");
    }

    private static string Letters(Document document) => Letters(document.ToText(new() { PageHeadersAndFooters = true }));

    private static string Letters(string text) => string.Concat(text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit));

    public static void Plant(string[] files, string output, string part, bool isCross, int every)
    {
        Directory.CreateDirectory(output);
        using var notes = part == "aside" ? null : new StreamWriter(Path.Combine(output, "planted.tsv"), false, new UTF8Encoding(false));
        var sums = new SortedDictionary<string, Sum>(StringComparer.Ordinal);
        int documents = 0, extra = 0, extraNumbers = 0, self = 0, differences = 0;
        var time = 0.0;
        foreach (var file in files.Where(f => IsOf(part, f)))
        {
            if (Read(file) is not { } document || document.Blocks.Count < 3) continue;
            // cross: the page of the act is the older version, and the PDF with changes put into it the newer one.
            var older = document;
            if (isCross && (Page(Path.ChangeExtension(file, ".html")) is not { } page || (older = page).Blocks.Count < 3 || DocumentComparison.Compare(page, document).Likeness < 0.9)) continue;
            var made = isCross ? new HashSet<string>(DocumentComparison.Compare(older, document).Differences.Select(Key)) : [];
            documents++;
            if (DocumentComparison.Compare(document, document).Differences.Count > 0) self++;
            for (var seed = 1; seed <= 5; seed++)
            {
                var random = new Random(seed * 1000 + 7);
                var (changed, planted) = Change(document, random, every);
                if (planted.Count == 0) continue;
                var clock = Stopwatch.StartNew();
                var comparison = DocumentComparison.Compare(older, changed);
                time += clock.Elapsed.TotalMilliseconds;
                differences += comparison.Differences.Count;
                var used = new HashSet<Difference>(ReferenceEqualityComparer.Instance);
                foreach (var one in planted)
                {
                    if (!sums.TryGetValue(one.What, out var sum)) sums[one.What] = sum = new();
                    sum.Planted++;
                    var hits = comparison.Differences.Where(d => !used.Contains(d) && Holds(d, one, isCross)).ToList();
                    if (hits.Count == 0) { sum.Missed++; notes?.WriteLine($"missed\t{one.What}\t{Path.GetFileName(file)}\t{seed}\t{Flat(one.Before)}\t{Flat(one.After)}\t{(document.Blocks[one.Block] is TextBlock t ? Flat(t.Text) : "")}\t{string.Join(" ## ", comparison.Differences.Where(d => d.After.Ranges.Any(r => r.Block == one.New || r.Block == one.New - 1)).Select(d => $"{d.Kind}: {Flat(d.Before.Text)} => {Flat(d.After.Text)}"))}"); continue; }
                    sum.Found++;
                    var best = hits.FirstOrDefault(h => IsExactly(h.Before.Text, one.Before) && IsExactly(h.After.Text, one.After));
                    if (best is not null) sum.Exact++;
                    else notes?.WriteLine($"wider\t{one.What}\t{Path.GetFileName(file)}\t{seed}\t{Flat(one.Before)}\t{Flat(one.After)}\t{hits[0].Kind}\t{Flat(hits[0].Before.Text)}\t{Flat(hits[0].After.Text)}");
                    if ((best ?? hits[0]).NumbersDiffer) sum.Flagged++;
                    if ((best ?? hits[0]).NegationDiffers) sum.Turned++;
                    if (one.What is ("spelled" or "not" or "word") && (best ?? hits[0]) is var d0 && (d0.NumbersDiffer != (one.What == "spelled") || d0.NegationDiffers != (one.What == "not"))) notes?.WriteLine($"mark\t{one.What}\t{Path.GetFileName(file)}\t{seed}\t{Flat(d0.Lead)}\t{Flat(d0.Before.Text)}\t{Flat(d0.After.Text)}\t{Flat(d0.Trail)}");
                    used.Add(best ?? hits[0]);
                }
                foreach (var d in comparison.Differences.Where(d => !used.Contains(d) && !made.Contains(Key(d))))
                {
                    extra++;
                    if (d.NumbersDiffer) extraNumbers++;
                    notes?.WriteLine($"extra\t{d.Kind}{(d.NumbersDiffer ? " number" : "")}{(d.NegationDiffers ? " not" : "")}\t{Path.GetFileName(file)}\t{seed}\t{Flat(d.Before.Text)}\t{Flat(d.After.Text)}");
                }
            }
        }
        Console.WriteLine($"{part}: {documents} documents, {self} differ from themselves; {differences} differences, {extra} that nobody made ({extraNumbers} with numbers), {time:F0} ms");
        foreach (var (what, s) in sums) Console.WriteLine($"  {what,-12} planted {s.Planted,5}, found {s.Found,5}, missed {s.Missed,4}, exactly {s.Exact,5}, flagged {s.Flagged,5}, turned {s.Turned,5}");
    }

    /// <summary>Writes pairs of versions with known changes, for a question to a language model: both as Markdown, the comparison, and what was changed where.</summary>
    public static void Texts(string[] files, string output, string part, int every)
    {
        foreach (var file in files.Where(f => IsOf(part, f)))
        {
            if (Read(file) is not { Blocks.Count: > 10 } document) continue;
            var name = Path.Combine(output, Path.GetFileNameWithoutExtension(file));
            var (changed, planted) = Change(document, new Random(7), every);
            File.WriteAllText(name + ".older.md", document.ToMarkdown(), new UTF8Encoding(false));
            File.WriteAllText(name + ".newer.md", changed.ToMarkdown(), new UTF8Encoding(false));
            File.WriteAllText(name + ".compared.md", DocumentComparison.Compare(document, changed).ToMarkdown(new() { MaxCharacters = 20_000 }), new UTF8Encoding(false));
            File.WriteAllLines(name + ".planted.tsv", planted.Select(p => string.Join('\t', p.What, All(p.Before), All(p.After), Text(document, p.Block), Text(changed, p.New))), new UTF8Encoding(false));
        }

        static string All(string text) => text.ReplaceLineEndings(" ").Replace('\t', ' ');
        static string Text(Document from, int block) => block >= from.Blocks.Count ? "" : All(from.Blocks[block] switch { TextBlock t => t.Text, Table t => string.Join(' ', t.Cells.Select(c => c.Text)), _ => "" });
    }

    private static string Flat(string text) => (text.Length > 160 ? text[..160] + "…" : text).ReplaceLineEndings("⏎").Replace('\t', '|');

    private static string Bare(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>A whole paragraph comes with the number in front of it.</summary>
    private static bool IsExactly(string text, string wanted) => Bare(text) is var bare && Bare(wanted) is var all && (bare == all || all.Length > 40 && bare.Length - all.Length is > 0 and < 8 && bare.EndsWith(all, StringComparison.Ordinal));

    private static string Key(Difference d) => $"{d.Kind} {d.Before.Text}\n{d.After.Text}";

    private static bool Holds(Difference difference, Planted planted, bool isCross)
    {
        var (before, after) = (Bare(difference.Before.Text), Bare(difference.After.Text));
        if (isCross && planted.What is not ("new" or "paragraph" or "moved") && difference.After.Ranges.All(r => r.Block != planted.New)) return false;
        if (!isCross && planted.What != "new" && difference.Before.Ranges.All(r => r.Block != planted.Block)) return false; // in its own place, and not in one like it
        if (isCross)
        {
            // The two files write dashes and quotation marks in their own ways.
            (before, after) = (Letters(before), Letters(after));
            if (planted.What == "moved") return difference.Kind == DifferenceKind.Moved && (before.Contains(Letters(planted.Before), StringComparison.Ordinal) || Letters(planted.Before).Contains(before, StringComparison.Ordinal));
            if (planted.What == "paragraph") return difference.Kind == DifferenceKind.Removed && before.Contains(Letters(planted.Before), StringComparison.Ordinal);
            planted = planted with { Before = Letters(planted.Before), After = Letters(planted.After) };
        }
        if (planted.What == "moved") return difference.Kind == DifferenceKind.Moved && (before.Contains(Bare(planted.Before), StringComparison.Ordinal) || Bare(planted.Before).Contains(before, StringComparison.Ordinal));
        return before.Contains(Bare(planted.Before), StringComparison.Ordinal) && after.Contains(Bare(planted.After), StringComparison.Ordinal) && (planted.Before.Length == 0 || before.Length > 0) && (planted.After.Length == 0 || after.Length > 0)
            // One word is found when it is given with a few around it, not when the whole paragraph is.
            && (planted.Before.Length + planted.After.Length > 40 || before.Length + after.Length < 200);
    }

    private static readonly string[] Words = ["lawenda", "kasztan", "parasol", "wiadukt", "latarnia"], Sentences = ["Strony wyłączają odpowiedzialność za opóźnienie przesyłek kurierskich.", "Kaucja przepada na rzecz drugiej strony po upływie 21 dni.", "Zdania tego nie było w poprzedniej wersji dokumentu."];

    /// <summary>Makes about one change for every twenty blocks, each in a block of its own.</summary>
    private static (Document, List<Planted>) Change(Document document, Random random, int every)
    {
        var blocks = document.Blocks.ToList();
        var planted = new List<Planted>();
        var plain = Enumerable.Range(0, blocks.Count).Where(i => blocks[i].Role == BlockRole.Body && (blocks[i] is TextBlock { Text.Length: > 60, Spans.Count: 0 } || blocks[i] is Table { RowCount: > 2 })).OrderBy(_ => random.Next()).ToList();
        var touched = new HashSet<int>();
        var moves = new List<(int From, Block Block)>();
        var gone = new HashSet<int>();
        var put = new Dictionary<int, Block>();
        var kinds = new[] { "word", "number", "date", "not", "sentence", "paragraph", "new", "moved", "row", "cell", "spelled" };
        for (int n = 0, k = random.Next(kinds.Length); n < plain.Count && planted.Count < Math.Max(2, blocks.Count / every); n++, k++)
        {
            var i = plain[n];
            if (touched.Contains(i - 1) || touched.Contains(i) || touched.Contains(i + 1)) continue;
            if (blocks[i] is Table table)
            {
                var rows = table.Cells.GroupBy(c => c.Row).Where(r => r.Sum(c => c.Text.Length) > 12 && r.Count() > 1).ToList();
                if (rows.Count < 2) continue;
                var row = rows[random.Next(1, rows.Count)];
                if (k % 2 == 0)
                {
                    planted.Add(new("row", string.Concat(row.Select(c => c.Text)), "", i));
                    blocks[i] = table with { Cells = [.. table.Cells.Where(c => c.Row != row.Key).Select(c => c.Row > row.Key ? c with { Row = c.Row - 1 } : c)], RowCount = table.RowCount - 1 };
                }
                else if (row.FirstOrDefault(c => Number.IsMatch(c.Text)) is { } cell)
                {
                    var match = Number.Match(cell.Text);
                    var other = Other(match.Value, random);
                    planted.Add(new("cell", match.Value, other, i));
                    blocks[i] = table with { Cells = [.. table.Cells.Select(c => c == cell ? c with { Text = c.Text[..match.Index] + other + c.Text[(match.Index + match.Length)..], Spans = [], Number = null } : c)] };
                }
                else continue;
                touched.Add(i);
                continue;
            }
            var text = (TextBlock)blocks[i];
            var words = Regex.Matches(text.Text, @"(?<=\s)\p{L}{4,}(?=\s)");
            var kind = kinds[k % kinds.Length];
            string Put(int at, int length, string with) => text.Text[..at] + with + text.Text[(at + length)..];
            switch (kind)
            {
                case "word" when words.Count > 0:
                    var word = words[random.Next(words.Count)];
                    var instead = Words[random.Next(Words.Length)];
                    Plant(Put(word.Index, word.Length, instead), new(kind, word.Value, instead, i));
                    break;
                case "number" or "date" when Number.Matches(text.Text) is { Count: > 0 } numbers:
                    var number = numbers[random.Next(numbers.Count)];
                    var other = Other(number.Value, random);
                    Plant(Put(number.Index, number.Length, other), new("number", number.Value, other, i));
                    break;
                case "spelled" when Regex.Matches(text.Text, @"(?<=\s)(dwóch|trzech|czterech|pięciu|sześciu|siedmiu|czternastu|trzydziestu|two|three|five|six|ten|thirty|sixty|ninety)(?=\s)") is { Count: > 0 } spelled:
                    var said = spelled[random.Next(spelled.Count)];
                    var now = said.Value[0] > 127 || Regex.IsMatch(said.Value, "^(two|three|five|six|ten|thirty|sixty|ninety)$") ? "eleven" : "jedenastu";
                    Plant(Put(said.Index, said.Length, now), new(kind, said.Value, now, i));
                    break;
                case "not":
                    if (Regex.Match(text.Text, @"(?<=\s)(nie|not) ") is { Success: true } no) Plant(Put(no.Index, no.Length, ""), new(kind, no.Value, "", i));
                    else if (words.Count > 0) { var place = words[random.Next(words.Count)].Index; Plant(Put(place, 0, "nie "), new(kind, "", "nie", i)); }
                    break;
                case "sentence":
                    var sentence = Sentences[random.Next(Sentences.Length)];
                    Plant(text.Text + " " + sentence, new(kind, "", sentence, i));
                    break;
                case "paragraph":
                    planted.Add(new(kind, text.Text, "", i));
                    gone.Add(i);
                    touched.Add(i);
                    break;
                case "new":
                    var added = Sentences[random.Next(Sentences.Length)] + " " + Words[random.Next(Words.Length)] + " " + random.Next(100, 999);
                    planted.Add(new(kind, "", added, i));
                    put[i] = new Paragraph(added);
                    touched.Add(i);
                    break;
                case "moved" when text.Text.Count(c => c == ' ') > 8 && blocks.Count > 10 && !touched.Contains((i + blocks.Count / 2) % blocks.Count):
                    planted.Add(new(kind, text.Text, text.Text, i));
                    gone.Add(i);
                    put[(i + blocks.Count / 2) % blocks.Count] = text;
                    touched.Add(i);
                    touched.Add((i + blocks.Count / 2) % blocks.Count);
                    break;
            }

            void Plant(string to, Planted what)
            {
                blocks[i] = text switch { Heading h => h with { Text = to, Parts = [] }, ListItem l => l with { Text = to, Parts = [] }, Paragraph p => p with { Text = to, Parts = [] }, Code c => c with { Text = to, Parts = [] }, _ => throw new InvalidOperationException() };
                planted.Add(what);
                touched.Add(i);
            }
        }
        var result = new List<Block>();
        for (var i = 0; i < blocks.Count; i++)
        {
            for (var p = 0; p < planted.Count; p++) if (planted[p].Block == i) planted[p] = planted[p] with { New = result.Count };
            if (!gone.Contains(i)) result.Add(blocks[i]);
            if (put.TryGetValue(i, out var block)) result.Add(block);
        }
        return (document with { Blocks = result }, planted);
    }

    private static readonly Regex Number = new(@"(?<![\p{L}\d.,/\-–])\d+(?:[  ]\d{3})*(?:[.,]\d+)?(?![\d\p{L}/\-–]|[.,]\d|[  ]\d)");

    /// <summary>The same number with another digit.</summary>
    private static string Other(string number, Random random)
    {
        var digits = Enumerable.Range(0, number.Length).Where(i => char.IsAsciiDigit(number[i])).ToList();
        if (digits.Count == 0) return "17"; // digits of another script
        var at = digits[random.Next(digits.Count)];
        var digit = (char)('1' + (number[at] - '0' + random.Next(1, 8)) % 9);
        if (digit == number[at]) digit = digit == '9' ? '8' : (char)(digit + 1);
        return number[..at] + digit + number[(at + 1)..];
    }
}
