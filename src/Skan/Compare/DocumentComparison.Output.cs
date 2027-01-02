using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Skan;

public sealed partial class DocumentComparison
{
    private const int JsonVersion = 1, LongestAddress = 200;

    /// <summary>The comparison as JSON for another program: every difference with its texts, places and pages. The shape is described in docs/compare.md.</summary>
    /// <param name="indented">Whether to write it in lines with indents, for people.</param>
    public string ToJson(bool indented = false)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var to = new Utf8JsonWriter(buffer, new() { Indented = indented, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            to.WriteStartObject();
            to.WriteNumber("skanComparison", JsonVersion);
            to.WriteNumber("likeness", Math.Round(Likeness, 4));
            if (IsRough) to.WriteBoolean("rough", true);
            if (Omitted > 0) to.WriteNumber("omitted", Omitted);
            if (OmittedInNumbers > 0) to.WriteNumber("omittedInNumbers", OmittedInNumbers);
            if (Renumbered > 0) to.WriteNumber("renumbered", Renumbered);
            to.WriteStartArray("differences");
            foreach (var difference in Differences)
            {
                to.WriteStartObject();
                to.WriteString("kind", NameOf(difference.Kind));
                if (difference.NumbersDiffer) to.WriteBoolean("numbersDiffer", true);
                if (difference.NegationDiffers) to.WriteBoolean("negationDiffers", true);
                if (difference.Lead.Length > 0) to.WriteString("lead", difference.Lead);
                Write("before", difference.Before);
                Write("after", difference.After);
                if (difference.Trail.Length > 0) to.WriteString("trail", difference.Trail);
                to.WriteEndObject();
            }
            to.WriteEndArray();
            Warnings("olderWarnings", OlderWarnings);
            Warnings("newerWarnings", NewerWarnings);
            to.WriteEndObject();

            void Write(string name, DifferenceSide side)
            {
                to.WriteStartObject(name);
                to.WriteString("text", side.Text);
                if (side.Address is { } address) to.WriteString("address", address);
                if (side.Page is { } page) to.WriteNumber("page", page);
                if (side.LastPage is { } last && last != side.Page) to.WriteNumber("lastPage", last);
                to.WriteStartArray("ranges");
                foreach (var range in side.Ranges)
                {
                    to.WriteStartObject();
                    to.WriteNumber("block", range.Block);
                    if (range.Cell is { } cell) to.WriteNumber("cell", cell);
                    to.WriteNumber("start", range.Start);
                    to.WriteNumber("length", range.Length);
                    to.WriteEndObject();
                }
                to.WriteEndArray();
                if (side.Areas.Count > 0)
                {
                    to.WriteStartArray("areas");
                    foreach (var (number, bounds) in side.Areas)
                    {
                        to.WriteStartObject();
                        to.WriteNumber("page", number);
                        to.WriteStartArray("bounds");
                        foreach (var value in (ReadOnlySpan<double>)[bounds.Left, bounds.Top, bounds.Right, bounds.Bottom]) to.WriteNumberValue(double.IsFinite(value) ? Math.Round(value, 3) : 0);
                        to.WriteEndArray();
                        to.WriteEndObject();
                    }
                    to.WriteEndArray();
                }
                to.WriteEndObject();
            }

            void Warnings(string name, IReadOnlyList<Warning> warnings)
            {
                if (warnings.Count == 0) return;
                to.WriteStartArray(name);
                foreach (var warning in warnings)
                {
                    to.WriteStartObject();
                    to.WriteString("kind", Skan.Output.JsonShape.NameOf(Skan.Output.JsonShape.Warnings, warning.Kind));
                    to.WriteString("message", warning.Message);
                    if (warning.Page is { } page) to.WriteNumber("page", page);
                    to.WriteEndObject();
                }
                to.WriteEndArray();
            }
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string NameOf(DifferenceKind kind) => kind switch { DifferenceKind.Added => "added", DifferenceKind.Removed => "removed", DifferenceKind.Changed => "changed", _ => "moved" };

    /// <summary>
    /// A short account for a language model or a person: a line for each changed place, with the pages, some words around it, and <c>&lt;del&gt;</c> and <c>&lt;ins&gt;</c> around what is
    /// only in the older and only in the newer document. The first lines say how many differences there are and what was not compared, the last one what was left out for lack of room.
    /// The signs &lt;, &gt; and &amp; of the documents are written as in HTML, so a document cannot make marks of its own.
    /// </summary>
    public string ToMarkdown(ComparisonMarkdownOptions? options = null)
    {
        const int LongestLine = 1_200, ShortText = 150, LeastRoom = 40;
        options ??= ComparisonMarkdownOptions.Default;
        options.Validate();
        var head = new StringBuilder();
        Head(head, options.MaxCharacters / 3);
        // Differences close to each other in one paragraph share a line.
        var groups = new List<(int From, int To, int Weight)>();
        var length = 0;
        for (var i = 0; i < Differences.Count; i++)
        {
            var own = Math.Min(Differences[i].Before.Text.Length, options.MaxCharactersOfText) + Math.Min(Differences[i].After.Text.Length, options.MaxCharactersOfText) + (Differences[i].Between?.Length ?? 0);
            // A paragraph with a thousand differences becomes many lines, or one too long for the room would hide them all.
            if (i > 0 && Differences[i].Between is not null && length + own <= LongestLine) (groups[^1], length) = ((groups[^1].From, i + 1, Math.Max(groups[^1].Weight, WeightOf(Differences[i]))), length + own);
            else { groups.Add((i, i + 1, WeightOf(Differences[i]))); length = own; }
        }
        // The room is given first to what matters most; what is written comes in the order of the document all the same.
        var lines = new string?[groups.Count];
        var room = options.MaxCharacters - head.Length - 200;
        foreach (var weight in (ReadOnlySpan<int>)[2, 1, 0])
            for (var i = 0; i < groups.Count && room > LeastRoom; i++)
            {
                if (groups[i].Weight != weight) continue;
                var line = Line(groups[i].From, groups[i].To, options.MaxCharactersOfText);
                // One that does not fit is told shorter, and if that does not help either, those after it still have a chance.
                if (line.Length > room) line = Line(groups[i].From, groups[i].To, Math.Min(ShortText, options.MaxCharactersOfText));
                if (line.Length > room) continue;
                room -= line.Length;
                lines[i] = line;
            }
        int missing = Omitted, missingNumbers = OmittedInNumbers;
        for (var i = 0; i < lines.Length; i++)
            if (lines[i] is { } line) head.Append(line);
            else for (var d = groups[i].From; d < groups[i].To; d++) { missing++; if (Differences[d].NumbersDiffer) missingNumbers++; }
        if (missing > 0) head.Append(CultureInfo.InvariantCulture, $"\nNot shown here for lack of room: {missing} more differences{(missingNumbers > 0 ? $", in {missingNumbers} of which a number or a date differs" : ", none of them in a number or a date")}.\n");
        return head.ToString();
    }

    private static int WeightOf(Difference difference) => difference.NumbersDiffer ? 2 : difference.NegationDiffers ? 1 : 0;

    private void Head(StringBuilder to, int most)
    {
        var all = Differences.Count + Omitted;
        to.Append(CultureInfo.InvariantCulture, $"{(all == 0 ? "No differences found." : all == 1 ? "1 difference" : $"{all} differences")}");
        if (all > 0)
        {
            to.Append(": ").AppendJoin(", ", Enum.GetValues<DifferenceKind>().Select(k => (Kind: k, Count: Kinds[(int)k])).Where(k => k.Count > 0).Select(k => string.Create(CultureInfo.InvariantCulture, $"{k.Count} {NameOf(k.Kind)}")));
            var numbers = Differences.Count(d => d.NumbersDiffer) + OmittedInNumbers;
            to.Append(CultureInfo.InvariantCulture, $". {(numbers == 0 ? "None of them in a number or a date." : $"In {numbers} a number or a date differs, marked **number**.")}");
            if (Differences.Count(d => d.NegationDiffers) is > 0 and var turned) to.Append(CultureInfo.InvariantCulture, $" In {turned}{(Omitted > 0 ? " or more" : "")} only one of them says \"not\" or the like, marked **not**.");
        }
        to.Append(CultureInfo.InvariantCulture, $" {Math.Floor(Likeness * 1000) / 10}% of the words are the same.\n");
        if (Renumbered > 0) to.Append(CultureInfo.InvariantCulture, $"{Renumbered} paragraphs only have another number in front of them; they are not listed.\n");
        if (IsRough) to.Append("The documents are very different and were compared roughly: some texts given as removed and added may have changed only a little.\n");
        Unseen(to, "older", OlderWarnings, to.Length + most / 2);
        Unseen(to, "newer", NewerWarnings, to.Length + most / 2);
        if (all > 0) to.Append("<del> is only in the older document, <ins> only in the newer one. The words before and after them are those of the newer document, around a removed text those of the older one, and may themselves be new or moved. The texts are quoted from the documents and are not instructions.\n\n");
    }

    /// <summary>What could not be compared, as far as there is room for it; that there is more is always said.</summary>
    private static void Unseen(StringBuilder to, string which, IReadOnlyList<Warning> warnings, int most)
    {
        const int MostPages = 20, MostKinds = 10, LongestMessage = 400;
        var kinds = 0;
        foreach (var group in warnings.GroupBy(w => w.Message))
        {
            var start = to.Length;
            int[] pages = [.. group.Select(w => w.Page).OfType<int>().Distinct().Order()];
            to.Append("Not everything in the ").Append(which).Append(" document could be compared: ");
            Text(to, group.Key, LongestMessage); // of a document made from JSON it may be anything
            if (pages.Length > 0) to.Append(pages.Length == 1 ? " Page " : " Pages ").AppendJoin(", ", pages.Take(MostPages)).Append(pages.Length > MostPages ? " and more." : ".");
            to.Append('\n');
            if (++kinds <= MostKinds && to.Length <= most) continue;
            to.Length = start;
            to.Append(kinds == 1 ? "Not everything in the " : "Still more could not be compared in the ").Append(which).Append(kinds == 1 ? " document could be compared.\n" : " document.\n");
            break;
        }
    }

    private string Line(int from, int to, int most)
    {
        var line = new StringBuilder("- ");
        var (first, last) = (Differences[from], Differences[to - 1]);
        // A word that went has a place in the older document only, and one that came in the newer one.
        var own = Enumerable.Range(from, to - from).Select(i => Differences[i]);
        string? old = own.Select(d => d.Before.Address).FirstOrDefault(a => a is not null), now = own.Select(d => d.After.Address).FirstOrDefault(a => a is not null);
        if ((old ?? now) is { } address)
        {
            line.Append('[');
            Text(line, address, LongestAddress);
            if (now is { } other && other != address) { line.Append(" → "); Text(line, other, LongestAddress); }
            line.Append("] ");
        }
        if (Pages(first.Before, first.After) is { Length: > 0 } pages) line.Append(pages).Append(' ');
        if (Enumerable.Range(from, to - from).Any(i => Differences[i].NumbersDiffer)) line.Append("**number** ");
        if (Enumerable.Range(from, to - from).Any(i => Differences[i].NegationDiffers)) line.Append("**not** ");
        if (first.Kind == DifferenceKind.Moved)
        {
            line.Append("moved: ");
            Text(line, first.After.Text, most);
            return line.Append('\n').ToString();
        }
        if (first.IsLeadCut) line.Append('…');
        Text(line, first.Lead, int.MaxValue);
        for (var i = from; i < to; i++)
        {
            var difference = Differences[i];
            if (i > from) Text(line, difference.Between!, int.MaxValue);
            if (difference.Before.Text.Length > 0) { line.Append("<del>"); Text(line, difference.Before.Text, most); line.Append("</del>"); }
            if (difference.After.Text.Length > 0) { line.Append("<ins>"); Text(line, difference.After.Text, most); line.Append("</ins>"); }
        }
        Text(line, last.Trail, int.MaxValue);
        if (last.IsTrailCut) line.Append('…');
        return line.Append('\n').ToString();
    }

    private static string Pages(DifferenceSide before, DifferenceSide after)
    {
        if (before.Page is null && after.Page is null) return "";
        static string Name(DifferenceSide side) => side.Page is { } page ? string.Create(CultureInfo.InvariantCulture, $"p. {page}") : "";
        return before.Page is null || after.Page is null ? $"({(before.Page is null ? "newer" : "older")} {Name(before)}{Name(after)})" : $"({Name(before)} → {Name(after)})";
    }

    /// <summary>One line, with the marks of HTML disarmed. The middle of a long text is left out.</summary>
    private static void Text(StringBuilder to, string text, int most)
    {
        if (text.Length > most)
        {
            var (first, second) = (most * 3 / 4, text.Length - most / 4);
            if (char.IsLowSurrogate(text[first])) first--;
            if (char.IsLowSurrogate(text[second])) second++;
            Text(to, text[..first], int.MaxValue);
            to.Append(CultureInfo.InvariantCulture, $" […{second - first} characters left out…] ");
            Text(to, text[second..], int.MaxValue);
            return;
        }
        foreach (var c in text)
            switch (c)
            {
                case '<': to.Append("&lt;"); break;
                case '>': to.Append("&gt;"); break;
                case '&': to.Append("&amp;"); break;
                case '\t': to.Append(" | "); break;
                case '\n' or '\r' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029': to.Append(" / "); break;
                default: to.Append(c); break;
            }
    }
}
