using System.Runtime.InteropServices;
using Skan.Reading;
using Skan.Web;

namespace Skan.Mail;

/// <summary>What the headers of a mail say about it.</summary>
/// <param name="Subject">Its subject.</param>
/// <param name="Answers">Whether they name a mail that it answers.</param>
/// <param name="From">Who sent it.</param>
internal readonly record struct MailFacts(string? Subject, bool Answers, string? From = null);

/// <summary>
/// Tells what the sender wrote from older mails and from the signature. The marks of mail programs come first, then the lines they write around older mails. What is not sure stays the
/// text of the sender: an old promise taken for a new one can be seen in the text, a new one that was left out as old cannot.
/// </summary>
internal sealed class MailParts
{
    private const int LongestAttribution = 4, LongestHead = 24;

    /// <summary>A line of the text, or a whole block that is not made of lines. Empty lines are not kept.</summary>
    private readonly record struct Line(int Block, int From, int To, bool Quoted, MailLabel Label);

    /// <summary>What was found to begin at a line: where the older mail itself begins, whether it is handed on, whether that is so sure that it needs no marks, whether it is a line such as "Anna wrote:", and whether it ends with a block of names and dates.</summary>
    private readonly record struct Lead(int Next, bool Forwarded, bool Sure, bool Said = false, bool Names = false);

    private readonly List<Block> _blocks;
    private readonly ReadContext _context;
    private readonly bool _plain, _forwards;
    private readonly string? _sender;
    private readonly HashSet<int>? _dashes;
    private readonly List<Line> _lines = [];
    private readonly BlockRole[] _roles;
    private readonly int[] _firstLines, _characters;
    private readonly int[]? _quoted, _forwarded, _setIn, _around, _head, _signed;
    private bool _answers, _said, _trustsSetIn;
    private (int End, bool IsOther) _run; // the lines with ">" that were looked at last

    /// <summary>Gives the blocks of a text of a mail their roles, and cuts those that hold both old and new text.</summary>
    /// <param name="blocks">The blocks.</param>
    /// <param name="facts">What the headers say.</param>
    /// <param name="context">Limits.</param>
    /// <param name="marks">What the marks of a page say; null for plain text.</param>
    /// <param name="dashes">For plain text, the blocks that begin with the line "-- ", which opens a signature.</param>
    public static void Tell(List<Block> blocks, MailFacts facts, ReadContext context, IReadOnlyList<MailRange>? marks, HashSet<int>? dashes = null)
    {
        if (blocks.Count == 0) return;
        var parts = new MailParts(blocks, facts, context, marks, dashes);
        parts.Look();
        parts.Write();
    }

    private MailParts(List<Block> blocks, MailFacts facts, ReadContext context, IReadOnlyList<MailRange>? marks, HashSet<int>? dashes)
    {
        (_blocks, _context, _plain, _dashes) = (blocks, context, marks is null, dashes);
        (_answers, _forwards) = MailWords.OfSubject(facts.Subject);
        _answers |= facts.Answers || _forwards;
        _sender = facts.From;
        foreach (var (mark, from, to) in marks ?? [])
        {
            ref var ends = ref mark == MailMark.Quoted ? ref _quoted : ref mark == MailMark.Forwarded ? ref _forwarded : ref mark == MailMark.SetIn ? ref _setIn : ref mark == MailMark.Around ? ref _around : ref mark == MailMark.Head ? ref _head : ref _signed;
            ends ??= new int[blocks.Count];
            context.Work(1 + (to - from) / 8);
            ends.AsSpan(from, to - from).Fill(to);
        }
        _firstLines = new int[blocks.Count + 1];
        for (var i = 0; i < blocks.Count; i++)
        {
            _firstLines[i] = _lines.Count;
            Split(i);
        }
        _firstLines[^1] = _lines.Count;
        _roles = new BlockRole[_lines.Count];
        _characters = new int[_lines.Count + 1];
        for (var i = 0; i < _lines.Count; i++) _characters[i + 1] = _characters[i] + (_lines[i].To > 0 ? _lines[i].To - _lines[i].From : Size(_blocks[_lines[i].Block]));
    }

    private int Size(Block block)
    {
        if (block is not Table table) return (block as TextBlock)?.Text.Length ?? 0;
        _context.Work(1 + table.Cells.Count);
        var size = 0L;
        foreach (var cell in table.Cells) size += 1 + cell.Text.Length;
        return (int)Math.Min(size, 1_000_000);
    }

    private void Split(int index)
    {
        if (_blocks[index] is not (Paragraph or Code)) { _lines.Add(new(index, 0, 0, false, MailLabel.None)); return; }
        var text = ((TextBlock)_blocks[index]).Text;
        var known = _lines.Count;
        ReadOnlySpan<char> before = default;
        for (var at = 0; at < text.Length;)
        {
            _context.Work();
            var end = text.IndexOf('\n', at);
            if (end < 0) end = text.Length;
            var line = text.AsSpan(at, end - at);
            if (!line.IsWhiteSpace())
            {
                // Plain text has been through MailText, which writes the marks with a space after them; without one it is the sign some programs put in front of "From".
                var quoted = line[0] == '>' && (!_plain || line.Length == 1 || line[1] == ' ') && !MailWords.EndsAddress(before[^Math.Min(before.Length, MailWords.LongestLine)..], line);
                before = line;
                _lines.Add(new(index, at, end, quoted, quoted ? MailLabel.None : MailWords.Label(line, out _)));
            }
            at = end + 1;
        }
        if (_lines.Count == known) _lines.Add(new(index, 0, 0, false, MailLabel.None));
    }

    private ReadOnlySpan<char> Text(int line) => _lines[line] is { To: > 0 } at ? ((TextBlock)_blocks[at.Block]).Text.AsSpan(at.From, at.To - at.From).Trim() : default;

    /// <summary>Where the mark that a line lies in ends, as a line; 0 when it lies in none.</summary>
    private int End(int[]? ends, int line) => ends is not null && ends[_lines[line].Block] is > 0 and var block ? _firstLines[block] : 0;

    private void Look()
    {
        var own = 0; // where the sender's text begins that has not been looked at for a signature
        for (var i = 0; i < _lines.Count;)
        {
            _context.Work();
            var (end, forwarded) = Older(i);
            if (end <= i) { i = _lines[i].Quoted && IsOther(i) ? Run(i) : i + 1; continue; }
            Sign(own, i);
            // Who hands a mail on wants it to be read, whatever its program put around it.
            _roles.AsSpan(i, end - i).Fill(forwarded || _forwards ? BlockRole.Forwarded : BlockRole.Quoted);
            own = i = end;
        }
        Sign(own, _lines.Count);
        // A mail is never only a signature: then that is what the sender had to say.
        if (!_roles.AsSpan().ContainsAny(BlockRole.Body, BlockRole.Forwarded)) _roles.AsSpan().Replace(BlockRole.Signature, BlockRole.Body);
    }

    /// <summary>The end of the older mail that begins at a line, or 0.</summary>
    private (int End, bool Forwarded) Older(int line)
    {
        if (End(_forwarded, line) is > 0 and var handed) return (handed, true);
        if (End(_quoted, line) is > 0 and var marked)
        {
            // Some people use the box for older mails to set in anything they quote, so a mail that answers nothing has to say that this is one.
            var says = Leads(line);
            _said |= says is not null;
            if (_answers || _said) return (marked, says is { Forwarded: true });
        }
        if (Leads(line) is not { } lead) return (_answers || _said) && IsRun(line) ? (Run(line), false) : default;
        if (lead.Next < _lines.Count)
        {
            var box = Marked(lead.Next);
            var end = box > 0 ? box : _lines[lead.Next].Quoted ? Run(lead.Next) : 0;
            // When the names of a forwarded mail stand above the mark, the mark is not around that mail: it begins with a quotation of its own, and goes on after it.
            if (lead.Names && (lead.Forwarded || _forwards) && (box == 0 || Marked(lead.Next - 1) != box)) end = 0;
            if (end > 0)
            {
                // "Jan wrote:" over words that are set in, in a mail that answers nothing, says nothing about the other boxes in it.
                var setIn = box > 0 && End(_quoted, lead.Next) == 0 && End(_forwarded, lead.Next) == 0;
                var sure = lead.Sure || IsPart;
                _trustsSetIn |= setIn && sure;
                _said |= sure || !setIn;
                return (end, lead.Forwarded);
            }
        }
        if (!lead.Sure) return default;
        _said = true;
        // Nothing says where it ends, so it goes on to the end of what it lies in.
        var last = _lines.Count;
        var around = Marked(line);
        if (End(_setIn, line) is > 0 and var set) last = set;
        else if (End(_around, line) is > 0 and var whole) last = whole;
        // "Anna wrote: […]", and only then lines with marks: what stands without them is an answer.
        // Another line of this kind on the way says that an older mail without marks quotes one with them; what comes after those is not sure to be old.
        if (lead.Said)
            for (var (i, again) = (lead.Next, false); i < last; i++)
            {
                _context.Work();
                if (Attribution(i) is { } next)
                {
                    again = true;
                    if (next.Next < last && (Marked(next.Next) is > 0 and var ends || _lines[next.Next].Quoted && (ends = Run(next.Next)) > 0)) return (Math.Min(ends, last), false);
                }
                else if (!again && (_lines[i].Quoted || Marked(i) is > 0 and var other && other != around))
                {
                    _trustsSetIn = true;
                    return (lead.Next, false);
                }
            }
        return (last, lead.Forwarded);
    }

    private int Marked(int line) => End(_forwarded, line) is > 0 and var handed ? handed : End(_quoted, line) is > 0 and var quoted ? quoted : End(_setIn, line);

    /// <summary>Whether lines from here on are quoted with ">" or by a box that was found to mean the same.</summary>
    private bool IsRun(int line)
    {
        if (_trustsSetIn && End(_setIn, line) > 0) return true;
        if (!_lines[line].Quoted) return false;
        if (_blocks[_lines[line].Block] is Code && !_said) return false; // what a program printed
        if (IsOther(line)) return false;
        // On a page nobody has to write the sign, so one line alone may be an arrow.
        return _plain || line + 1 < _lines.Count && _lines[line + 1].Quoted || _said && Text(line).StartsWith("> ");
    }

    private int Run(int line)
    {
        if (!_lines[line].Quoted) return End(_setIn, line);
        while (line < _lines.Count && _lines[line].Quoted) { line++; _context.Work(); }
        return line;
    }

    /// <summary>Whether the lines with ">" from here on are no quotation: what the program diff writes, or numbers with "more than" before them. They are told once, from the first.</summary>
    private bool IsOther(int line)
    {
        if (line < _run.End) return _run.IsOther;
        _run = (Run(line), IsDifference(line) || !_said);
        if (!_run.IsOther || IsDifference(line)) return _run.IsOther;
        for (var i = line; i < _run.End && _run.IsOther; i++) _run.IsOther = Text(i) is ['>', >= '0' and <= '9', ..];
        return _run.IsOther;
    }

    // The program diff writes "3c3", "< old", "---", "> new".
    private bool IsDifference(int line)
    {
        if (line == 0) return false;
        var before = Text(line - 1);
        return before is "---" && line > 1 && Text(line - 2).StartsWith("< ") || before.Length is > 2 and < 20 && char.IsAsciiDigit(before[0]) && !before.ContainsAnyExcept("0123456789,acd") && before.ContainsAny("acd");
    }

    /// <summary>What programs write in front of an older mail, if this line begins it.</summary>
    private Lead? Leads(int line)
    {
        if (End(_head, line) is > 0 and var head) return new(head, false, true);
        var text = Text(line);
        if (text.IsEmpty || _lines[line].Quoted) return null;
        if (text.Length <= MailWords.LongestLine)
        {
            if (MailWords.IsSeparator(text, out var forwarded)) return Head(line + 1) is > 0 and var after ? new(after, forwarded, true, Names: true) : new(line + 1, forwarded, true);
            if (MailWords.IsRule(text) && Head(line + 1) is > 0 and var under) return new(under, false, IsPart, Names: true);
            if (Attribution(line) is { } said) return said;
        }
        return Head(line) is > 0 and var names ? new(names, false, IsPart, Names: true) : null;
    }

    // A form on a web site sends "From: … To: … Subject: …" too, and people tell what another wrote and when. Without a mark this is an older mail only when the mail answers or hands on one.
    private bool IsPart => _answers || _said;

    private Lead? Attribution(int line)
    {
        Span<char> joined = stackalloc char[MailWords.LongestLine + 1];
        var length = 0;
        for (var i = line; i < _lines.Count && i < line + LongestAttribution; i++)
        {
            var text = Text(i);
            if (text.IsEmpty || _lines[i].Quoted || length + text.Length >= MailWords.LongestLine) return null;
            if (i > line)
            {
                // Programs fold the line inside a paragraph. What stands in another, or begins such a line itself, says that the words before it are an answer.
                if (_lines[i].Block != _lines[line].Block || MailWords.Opening(text)) return null;
                joined[length++] = '\n';
            }
            text.CopyTo(joined[length..]);
            length += text.Length;
            _context.Work();
            if (MailWords.MayEndAttribution(text) && MailWords.IsAttribution(joined[..length], out var sure)) return new(i + 1, false, sure && IsPart, true);
            // Only what begins like one may go on in the next line, or the last words of the sender would be taken with it.
            if (i == line && !(MailWords.Opening(text) && MailWords.HasDate(text)) || text[^1] is '.' or '!' or '?') return null;
        }
        return null;
    }

    /// <summary>The line after a block of names and dates that begins here, such as "From: … Sent: … To: … Subject: …"; 0 when there is none.</summary>
    private int Head(int line)
    {
        // People begin lines like this too: "A: yes", "Re: your note", "Priority: high". So a block that does not begin with who wrote it has to say it soon, and only once.
        if (line >= _lines.Count || _lines[line].Label is MailLabel.None or MailLabel.Other) return 0;
        var isFrom = _lines[line].Label == MailLabel.From;
        if (!isFrom && line > 0 && _lines[line - 1].Label != MailLabel.None) return 0; // looked at from its first line
        int seen = 0, last = line;
        var address = false;
        for (var i = line; i < _lines.Count && i < line + LongestHead && i - last < 4; i++)
        {
            _context.Work();
            var label = _lines[i].Label;
            if (label == MailLabel.None)
            {
                // A long list of names goes on in the next line. In another paragraph stands only something that is called by a word that is not known here.
                if ((seen & 1 << (int)MailLabel.From) == 0 || _lines[i].Block != _lines[last].Block && !MailWords.HasLabel(Text(i))) break;
                continue;
            }
            if (label == MailLabel.From && _lines[i].Block != _lines[line].Block) break;
            if (label != MailLabel.Other && (seen & 1 << (int)label) != 0)
            {
                if (!isFrom) return 0;
                break;
            }
            MailWords.Label(Text(i), out var value);
            address |= label is MailLabel.From or MailLabel.To && value.Contains('@');
            seen |= 1 << (int)label;
            last = i;
            if (label == MailLabel.Subject && seen == (1 << (int)MailLabel.Subject | 1 << (int)MailLabel.To | 1 << (int)MailLabel.Date | 1 << (int)MailLabel.From)) break;
        }
        bool Has(MailLabel label) => (seen & 1 << (int)label) != 0;
        // "From: Warsaw, To: Paris, Date: 5 May" is a journey.
        return Has(MailLabel.From) && (Has(MailLabel.Subject) && (Has(MailLabel.Date) || Has(MailLabel.To)) || address && Has(MailLabel.Date) && Has(MailLabel.To)) ? last + 1 : 0;
    }

    // ---- The signature

    /// <summary>Finds the signature in a stretch of the sender's own text.</summary>
    private void Sign(int from, int to)
    {
        var found = false;
        for (var i = from; i < to; i++)
        {
            _context.Work();
            if (End(_signed, i) is > 0 and var end && (i == from || End(_signed, i - 1) != end))
            {
                end = Math.Min(end, to);
                if (IsSignature(i, end, to))
                {
                    _roles.AsSpan(i, end - i).Fill(BlockRole.Signature);
                    if (i > from && Text(i - 1) is "--") _roles[i - 1] = BlockRole.Signature;
                    i = end - 1;
                    continue;
                }
            }
            if (found || !IsSign(i, to)) continue;
            found = true;
            _roles.AsSpan(i, to - i).Fill(BlockRole.Signature);
        }
    }

    /// <summary>Whether a box for the signature holds one. Some people go on writing in it, or paste a whole mail with its box into another.</summary>
    private bool IsSignature(int from, int to, int stretch)
    {
        if (from == 0 || !Fits(from, to, 15, 1_200) || to < stretch && !Fits(to, stretch, 10, 2_000)) return false;
        if (Text(from) is "--" or "—" && ++from == to) return false;
        var first = _blocks[_lines[from].Block] is Heading heading ? heading.Text : Text(from);
        return first.IsEmpty || IsTitle(first);
    }

    // Names and titles are short and no sentences.
    private static bool IsTitle(ReadOnlySpan<char> text) => text.Length is > 0 and <= 60 && text[^1] is not (':' or '?' or '.' or '!' or ';');

    private bool IsSign(int line, int to)
    {
        var text = Text(line);
        // Without the space behind it, which only programs write, it may be a line that somebody drew, unless the sender's name follows.
        if (text is "--" or "—") return Exact(line) ? Fits(line, to, 60, 6_000) : line + 1 < to && Fits(line, to, 12, 800) && IsTitle(Text(line + 1)) && MailWords.IsName(_sender, Text(line + 1));
        if (!MailWords.IsDevice(text) || !Fits(line, to, 3, 200)) return false;
        for (var i = line + 1; i < to; i++) if (!MailWords.IsDevice(Text(i)) && !MailWords.IsAddress(Text(i))) return false;
        return true;
    }

    private bool Exact(int line) => _dashes?.Contains(_lines[line].Block) == true && _lines[line].From == 0;

    private bool Fits(int from, int to, int lines, int characters) => to - from <= lines && _characters[to] - _characters[from] <= characters;

    // ---- Writing it down

    private void Write()
    {
        var first = 0;
        while (first < _roles.Length && _roles[first] == BlockRole.Body) first++;
        if (first == _roles.Length) return;
        var written = new List<Block>(_blocks.Count + 8);
        for (var i = 0; i < _blocks.Count; i++)
        {
            var (from, to) = (_firstLines[i], _firstLines[i + 1]);
            for (var start = from; start < to;)
            {
                var end = start + 1;
                while (end < to && _roles[end] == _roles[start]) end++;
                var block = start == from && end == to ? _blocks[i] : Part((TextBlock)_blocks[i], start == from ? 0 : _lines[start].From, end == to ? int.MaxValue : _lines[end].From);
                written.Add(_roles[start] == BlockRole.Body ? block : block with { Role = _roles[start] });
                _context.Work();
                start = end;
            }
        }
        _blocks.Clear();
        _blocks.AddRange(CollectionsMarshal.AsSpan(written));
    }

    private TextBlock Part(TextBlock block, int from, int to)
    {
        to = Math.Min(to, block.Text.Length);
        while (to > from && block.Text[to - 1] == '\n') to--;
        // The spans are in order. Those before are passed over by halves, for a block may be cut into many parts.
        int low = 0, high = block.Spans.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (block.Spans[middle].Start + block.Spans[middle].Length <= from) low = middle + 1; else high = middle;
        }
        var spans = new List<TextSpan>();
        for (; low < block.Spans.Count && block.Spans[low] is var span && span.Start < to; low++)
        {
            _context.Work();
            var start = Math.Max(span.Start, from);
            spans.Add(span with { Start = start - from, Length = Math.Min(span.Start + span.Length, to) - start });
        }
        return block with { Text = block.Text[from..to], Spans = spans };
    }
}
