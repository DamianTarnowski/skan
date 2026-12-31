using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Web;

/// <summary>
/// Reads Markdown as people write it: headings, lists, code, tables with bars, bold, italic, links. What it does not know stays in the text as it is written, so nothing is lost.
/// </summary>
internal sealed class MarkdownText(string text, List<Block> to, ReadContext context)
{
    private const int MostColumns = 1_000;

    private readonly StringBuilder _open = new();
    private readonly List<string[]> _rows = [];
    private readonly List<int> _indents = []; // of the lists the current item lies in
    private (int Level, string? Marker)? _item;
    private bool _afterEmpty;

    public void Read()
    {
        var lines = new Lines(text);
        StringBuilder? code = null;
        var (fence, fenced) = ('`', 0);
        while (lines.Next(out var line))
        {
            context.Work();
            var body = line.TrimStart(" \t");
            var indent = Indent(line[..^body.Length]);
            if (code is not null)
            {
                if (Fence(body, fence) >= fenced && body.Trim().TrimStart(fence).IsEmpty) { Code(code); code = null; }
                else code.Append(line).Append('\n');
                continue;
            }
            if (body.IsWhiteSpace()) { Flush(); _afterEmpty = true; continue; }
            var afterEmpty = _afterEmpty;
            _afterEmpty = false;
            if (Fence(body, '`') >= 3 || Fence(body, '~') >= 3)
            {
                Flush();
                (code, fence, fenced) = (new(), body[0], Fence(body, body[0]));
                continue;
            }
            if (body[0] != '|') EndTable();
            if (indent >= 4 && _open.Length == 0 && _indents.Count == 0) { Indented(ref lines, line); continue; }
            if (Fence(body, '#') is > 0 and <= 6 and var level && (body.Length == level || body[level] is ' ' or '\t'))
            {
                Flush();
                _indents.Clear();
                var title = body[level..].Trim();
                var closing = title.TrimEnd('#');
                if (closing.IsEmpty || closing[^1] == ' ') title = closing.TrimEnd();
                Heading(title, level);
                continue;
            }
            if (_open.Length > 0 && _item is null && body.TrimEnd() is var rule && (rule.TrimEnd('=').IsEmpty || rule.TrimEnd('-').IsEmpty))
            {
                var title = _open.ToString();
                _open.Clear();
                Heading(title.Replace('\n', ' '), body[0] == '=' ? 1 : 2);
                continue;
            }
            if (IsRule(body)) { Flush(); _indents.Clear(); continue; }
            if (body[0] == '|' && body.TrimEnd().Length > 1) { Row(body); continue; }
            if (Mark(body, out var marker) is > 0 and var length)
            {
                Flush();
                while (_indents.Count > 0 && _indents[^1] >= indent + 2) _indents.RemoveAt(_indents.Count - 1);
                if (_indents.Count == 0 || indent >= _indents[^1] + 2) _indents.Add(indent); else _indents[^1] = indent;
                _item = (_indents.Count - 1, marker);
                body = body[length..].Trim();
                if (body.StartsWith("[ ] ") || body.StartsWith("[x] ")) body = string.Concat(body[1] == 'x' ? "☑ " : "☐ ", body[4..]);
                _open.Append(body);
                continue;
            }
            if (afterEmpty && indent == 0) _indents.Clear(); // the list is over
            while (body.StartsWith('>')) body = body[1..].TrimStart();
            if (body.IsWhiteSpace()) { Flush(); continue; }
            if (_open.Length > 0) _open.Append(_hard ? '\n' : ' ');
            _hard = body.EndsWith("  ") || body.EndsWith("\\");
            _open.Append(body.TrimEnd(" \t\\"));
        }
        if (code is not null) Code(code);
        Flush();
    }

    private bool _hard; // whether the last line ends with a break the author asked for

    private static int Indent(ReadOnlySpan<char> spaces)
    {
        var width = 0;
        foreach (var c in spaces) width += c == '\t' ? 4 - width % 4 : 1;
        return width;
    }

    private static int Fence(ReadOnlySpan<char> body, char mark)
    {
        var count = body.IndexOfAnyExcept(mark);
        return count < 0 ? body.Length : count;
    }

    private static bool IsRule(ReadOnlySpan<char> body)
    {
        if (body[0] is not ('-' or '*' or '_') || body.ContainsAnyExcept(body[0], ' ', '\t')) return false;
        return body.Count(body[0]) >= 3;
    }

    /// <summary>The length of the mark of a list item with the space after it; 0 when the line is none.</summary>
    private static int Mark(ReadOnlySpan<char> body, out string? marker)
    {
        marker = null;
        if (body[0] is '-' or '*' or '+') return body.Length > 1 && body[1] is ' ' or '\t' ? 2 : 0;
        var digits = body.IndexOfAnyExceptInRange('0', '9');
        if (digits is <= 0 or > 9 || body[digits] is not ('.' or ')') || body.Length == digits + 1 || body[digits + 1] is not (' ' or '\t')) return 0;
        marker = body[..(digits + 1)].ToString();
        return digits + 2;
    }

    private void Indented(ref Lines lines, ReadOnlySpan<char> first)
    {
        var code = new StringBuilder();
        var line = first;
        while (true)
        {
            code.Append(line.StartsWith('\t') ? line[1..] : line[Math.Min(4, line.Length)..]).Append('\n');
            var ahead = lines;
            if (!ahead.Next(out line) || !line.IsWhiteSpace() && !line.StartsWith('\t') && !line.StartsWith("    ")) break;
            context.Work();
            lines = ahead;
        }
        Code(code);
    }

    private void Code(StringBuilder code)
    {
        var body = code.ToString().TrimEnd('\n');
        if (body.Length == 0) return;
        context.Characters(body.Length);
        to.Add(new Code(body));
    }

    private void Heading(ReadOnlySpan<char> title, int level)
    {
        if (title.IsEmpty) return;
        var (plain, spans) = Inline(title);
        to.Add(new Heading(plain, level) { Spans = spans });
    }

    private void Flush()
    {
        EndTable();
        if (_open.Length > 0)
        {
            var (plain, spans) = Inline(_open.ToString().AsSpan().Trim());
            _open.Clear();
            if (plain.Length > 0) to.Add(_item is var (level, marker) ? new ListItem(plain) { Spans = spans, Level = Math.Max(0, level), Marker = marker } : new Paragraph(plain) { Spans = spans });
        }
        (_item, _hard) = (null, false);
    }

    private void Row(ReadOnlySpan<char> body)
    {
        if (_open.Length > 0) Flush();
        body = body.Trim()[1..];
        var cells = new List<string>();
        var start = 0;
        for (var i = 0; i <= body.Length; i++)
        {
            if (i < body.Length && (body[i] != '|' || i > 0 && body[i - 1] == '\\')) continue;
            if (i == body.Length && start == i) break;
            if (cells.Count == MostColumns) throw new ReadStopped(ReadRejection.TooLarge, $"A table in the text has more than {MostColumns} columns.");
            cells.Add(body[start..i].Trim().ToString().Replace("\\|", "|"));
            start = i + 1;
        }
        _rows.Add([.. cells]);
    }

    private void EndTable()
    {
        if (_rows.Count == 0) return;
        // The line of dashes under the header tells a table from text with bars in it.
        var isTable = _rows.Count > 1 && _rows[1].Length > 0 && _rows[1].All(c => c.Contains('-') && !c.AsSpan().ContainsAnyExcept("-: "));
        var cells = new List<TableCell>();
        int row = 0, width = 0;
        for (var i = 0; i < _rows.Count; i++)
        {
            context.Work();
            if (!isTable) { Paragraph("| " + string.Join(" | ", _rows[i]) + " |"); continue; }
            if (i == 1) continue;
            for (var column = 0; column < _rows[i].Length; column++)
            {
                var (plain, spans) = Inline(_rows[i][column].Replace("<br>", "\n"));
                if (plain.Length > 0) cells.Add(new(row, column, plain) { Spans = spans });
            }
            width = Math.Max(width, _rows[i].Length);
            row++;
        }
        _rows.Clear();
        if (isTable) to.Add(new Table(row, width, cells) { HeaderRows = 1 });

        void Paragraph(string line) { context.Characters(line.Length); to.Add(new Paragraph(line)); }
    }

    /// <summary>Takes the marks of bold, italic, crossed out, code and links out of a text. A mark without its pair is a character like any other.</summary>
    private (string, IReadOnlyList<TextSpan>) Inline(ReadOnlySpan<char> line)
    {
        context.Characters(line.Length);
        if (!line.ContainsAny("*_~`[\\&<")) return (line.ToString(), []);
        var pairs = Pairs(line);
        var inline = new InlineText();
        var style = TextStyle.None;
        string? link = null;
        var linkEnd = -1;
        for (var i = 0; i < line.Length;)
        {
            if (i == linkEnd) { i = pairs[i]; (link, linkEnd) = (null, -1); continue; }
            var c = line[i];
            if (c == '\\' && i + 1 < line.Length && char.IsAsciiLetterOrDigit(line[i + 1]) is false && line[i + 1] != ' ') { inline.Verbatim(line.Slice(i + 1, 1), style, link); i += 2; continue; }
            if (pairs[i] == 0)
            {
                var next = line[(i + 1)..].IndexOfAny("*_~`[]!\\");
                var end = next < 0 ? line.Length : i + 1 + next;
                if (linkEnd >= 0) end = Math.Min(end, linkEnd);
                inline.Verbatim(HtmlEntities.Decode(line[i..end]), style, link);
                i = end;
                continue;
            }
            switch (c)
            {
                case '`':
                    var ticks = Fence(line[i..], '`');
                    inline.Verbatim(line[(i + ticks)..(pairs[i] - ticks)].Trim(), style | TextStyle.Code, link);
                    i = pairs[i];
                    break;
                case '[' or '!':
                    var middle = pairs[i];
                    if (c == '!') { inline.Verbatim(line[(i + 2)..middle], style, link); i = pairs[middle]; break; }
                    var address = line[(middle + 2)..(pairs[middle] - 1)].Trim();
                    if (address.IndexOf(' ') is > 0 and var title) address = address[..title];
                    address = address.Trim("<>");
                    if (address.StartsWith("https://") || address.StartsWith("http://") || address.StartsWith("mailto:")) link = address.ToString();
                    linkEnd = middle;
                    i++;
                    break;
                default:
                    var width = c == '~' || i + 1 < line.Length && line[i + 1] == c && pairs[i + 1] == pairs[i] ? 2 : 1;
                    style ^= c == '~' ? TextStyle.Strikethrough : width == 2 ? TextStyle.Bold : TextStyle.Italic;
                    i += width;
                    break;
            }
        }
        return inline.Take();
    }

    /// <summary>For the start of every mark that has a pair, where it leads: past the closing ticks, or to the bracket that ends the words of a link and from there past its address.</summary>
    private int[] Pairs(ReadOnlySpan<char> line)
    {
        var pairs = new int[line.Length + 1];
        var ticks = new Dictionary<int, List<int>>(); // places of runs of ticks, by their length
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] != '`') continue;
            var run = Fence(line[i..], '`');
            if (!ticks.TryGetValue(run, out var places)) ticks[run] = places = [];
            places.Add(i);
            i += run - 1;
        }
        var open = new Dictionary<(char, int), int>();
        var bracket = new Stack<int>();
        for (var i = 0; i < line.Length; i++)
        {
            context.Work();
            var c = line[i];
            if (c == '\\') { i++; continue; }
            if (c == '`')
            {
                var run = Fence(line[i..], '`');
                // After a backslash the rest of a run is not a run that was counted.
                if (!ticks.TryGetValue(run, out var places) || places.BinarySearch(i) is var at && at < 0 || at + 1 == places.Count) { i += run - 1; continue; }
                pairs[i] = places[at + 1] + run;
                i = pairs[i] - 1;
                continue;
            }
            if (c == '[') { bracket.Push(i); continue; }
            if (c == ']')
            {
                if (!bracket.TryPop(out var begin) || i + 1 >= line.Length || line[i + 1] != '(') continue;
                var close = line[i..Math.Min(line.Length, i + 4_096)].IndexOf(')');
                if (close < 0) continue;
                var picture = begin > 0 && line[begin - 1] == '!';
                pairs[picture ? begin - 1 : begin] = i;
                pairs[i] = i + close + 1;
                i += close;
                if (!picture) bracket.Clear(); // a link holds no link
                continue;
            }
            if (c is not ('*' or '_' or '~')) continue;
            var length = Fence(line[i..], c);
            var before = i == 0 ? ' ' : line[i - 1];
            var after = i + length >= line.Length ? ' ' : line[i + length];
            var opens = !char.IsWhiteSpace(after) && (c != '_' || !char.IsLetterOrDigit(before));
            var closes = !char.IsWhiteSpace(before) && (c != '_' || !char.IsLetterOrDigit(after));
            foreach (var width in length == 1 ? (ReadOnlySpan<int>)[1] : length == 2 ? [2] : length == 3 ? [2, 1] : [])
            {
                if (c == '~' && width != 2) continue;
                var place = length == 3 && width == 1 ? i + 2 : i;
                if (closes && open.Remove((c, width), out var from))
                {
                    pairs[from] = pairs[place] = 1;
                    if (width == 2) pairs[from + 1] = pairs[place + 1] = 1;
                }
                else if (opens) open[(c, width)] = place;
            }
            i += length - 1;
        }
        return pairs;
    }
}
