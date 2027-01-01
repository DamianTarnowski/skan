using System.Globalization;

namespace Skan.Units;

/// <summary>Reads what the blocks of a document start with. Looks only at the first characters of each, except for counting quotation marks.</summary>
internal sealed class MarkReader(Tongue tongue)
{
    private const int Looked = 400, MostMarks = 5, MostParts = 8;
    private static readonly System.Buffers.SearchValues<char> Opening = System.Buffers.SearchValues.Create("„“«”»,'");
    private static readonly System.Buffers.SearchValues<char> Cuts = System.Buffers.SearchValues.Create("„“«\")–");

    /// <summary>What stands after a range of numbers, because only what is gone is printed so.</summary>
    private static readonly string[] Gone = ["uchyl", "pomini", "skreśl", "utrac", "repealed", "omitted", "deleted", "reserved", "revoked", "weggefallen", "aufgehoben"];

    // The start of the text without the numbers of footnotes and without doubled spaces; for each character its place in the block and whether it is raised.
    private readonly char[] _text = new char[Looked + 1];
    private readonly int[] _from = new int[Looked + 1];
    private readonly bool[] _raised = new bool[Looked + 1];
    private int _length;
    private readonly List<int> _notes = []; // where the numbers of footnotes stood

    // Places in the middle of blocks that may start a unit cost a look each, so a text made of nothing else would take long.
    private int _looks = 200_000, _seen;

    public void Read(List<Lead> to, int index, Block block)
    {
        if (block is not TextBlock text)
        {
            to.Add(new Lead { Block = index, Left = block.Bounds?.Left, Page = block.Page });
            return;
        }
        var above = to.Count > 0 ? to[^1] : null;
        var from = FirstAnnex(text.Text);
        if (from > 0) to.Add(Part(index, text, 0, from));
        else from = FirstClauses(to, index, text);
        var start = to.Count;
        Parts(to, index, text, from);
        if (tongue == Tongue.English && to.Count == start + 1) Items(to, text, above);
    }

    /// <summary>Parts the last lead where the items of a list start that runs on inside the paragraph, "the Supplier shall (a) …; and (b) …".</summary>
    private void Items(List<Lead> to, TextBlock block, Lead? above)
    {
        var lead = to[^1];
        // Without a number over them the marks would say nothing: each definition of a clause may have its own (a) and (b).
        if (lead.Marks.Length == 0 && (lead.StartsWithMark || above is not { Marks.Length: > 0, Length: <= LongestTitle, Rest: { } title } || title.Contains(". ", StringComparison.Ordinal))) return;
        var items = InlineLists.In(lead.From == 0 ? (block as ListItem)?.Marker : null, lead.From == 0 ? block.Text : block.Text[lead.From..]);
        if (items.Count == 0 || items.Count > _looks) return;
        _looks -= items.Count;
        to.RemoveAt(to.Count - 1);
        to.Add(Part(lead.Block, block, lead.From, lead.From + items[0].At));
        for (var i = 0; i < items.Count; i++)
        {
            var part = Part(lead.Block, block, lead.From + items[i].At, i + 1 < items.Count ? lead.From + items[i + 1].At : block.Text.Length);
            part.Inline = items[i];
            to.Add(part);
        }
    }

    private void Parts(List<Lead> to, int index, TextBlock text, int from)
    {
        for (var at = from + 1; at < text.Text.Length && _looks > 0; at++)
        {
            var next = Cut(text.Text, at);
            if (next < 0) break;
            at = next;
            Take(null, text, at, text.Text.Length);
            _looks -= 1 + _seen / Looked;
            var end = 0;
            // "(clauses 1.1, 2.2) Payment" has a number before a bracket too; only with the number of a footnote does it start something.
            if (One(ref end, [], hasMarker: false) is not { } mark || char.IsLetterOrDigit(text.Text[at]) && mark is { Noted: false, Word: null }) continue;
            to.Add(Part(index, text, from, at));
            from = at;
        }
        to.Add(Part(index, text, from, text.Text.Length));
    }

    /// <summary>"ARTICLE V INTELLECTUAL PROPERTY 5.1 Inventions. …", where the title and its first clause were read as one paragraph: the place of the last of such clauses. Those before it are added.</summary>
    private int FirstClauses(List<Lead> to, int index, TextBlock block)
    {
        var (from, text) = (0, block.Text);
        for (var depth = 0; depth < 3; depth++)
        {
            Take(from == 0 ? (block as ListItem)?.Marker : null, block, from, Math.Min(text.Length, from + 60));
            var end = 0;
            if (One(ref end, [], hasMarker: from == 0 && block is ListItem { Marker: not null }) is not { Digits: Digits.Number or Digits.Dotted or Digits.UpperRoman, Order: { Raised: 0, Letters: "" } } mark) break;
            var first = $" {(mark.Digits == Digits.Dotted ? mark.Number : mark.Order.Main.ToString(CultureInfo.InvariantCulture))}.1";
            var at = text.AsSpan(from, Math.Min(text.Length - from, LongestTitle)).IndexOf(first, StringComparison.Ordinal);
            if (at <= 0) break;
            at += from;
            var next = at + first.Length;
            if (next < text.Length && text[next] == '.') next++;
            if (next + 1 >= text.Length || text[next] != ' ' || !(char.IsUpper(text[next + 1]) || text[next + 1] is '“' or '„' or '"' or '(')) break;
            // "Article 5 and Section 5.1 Payment" only speaks of it.
            var word = at;
            while (word > from && char.IsLetter(text[word - 1])) word--;
            if (word < at && (char.IsLower(text[word]) || UnitWords.Starts.ContainsKey(text[word..at].ToUpperInvariant()))) break;
            if (!IsTitle(text.AsSpan(from + end, at - from - Math.Min(end, at - from)))) break;
            to.Add(Part(index, block, from, at + 1));
            from = at + 1;
        }
        return from;
    }

    private const int LongestTitle = 160;

    private static readonly string[] Small = ["and", "or", "of", "the", "to", "for", "in", "on", "by", "with", "from", "upon", "under", "as", "at", "a", "an", "not"];

    /// <summary>"GRANT OF RIGHTS" and "Independent contractor." are titles, "The amount is USD" is none.</summary>
    private static bool IsTitle(ReadOnlySpan<char> text)
    {
        text = text.Trim();
        if (text.IsEmpty || text[^1] is '.' or ':' or '-' or '\u2013' or '\u2014') return true;
        foreach (var part in text.Split(' '))
        {
            var word = text[part].Trim(",;()\"'");
            if (word.IsEmpty || !char.IsLower(word[0])) continue;
            var isSmall = false;
            foreach (var small in Small) isSmall |= word.SequenceEqual(small);
            if (!isSmall) return false;
        }
        return true;
    }

    /// <summary>"Annexes to the regulation of … (Journal of Laws item 377) Annex 1": where the journal prints the line of all annexes and the name of the first one as one paragraph, the place of that name.</summary>
    private static int FirstAnnex(string text)
    {
        const string Name = "Załącznik nr ";
        if (!text.StartsWith("Załącznik", StringComparison.Ordinal) || text.StartsWith(Name, StringComparison.Ordinal)) return 0;
        var at = text.AsSpan(0, Math.Min(text.Length, 1000)).IndexOf(") " + Name, StringComparison.Ordinal);
        return at < 0 || at + 2 + Name.Length >= text.Length || !char.IsAsciiDigit(text[at + 2 + Name.Length]) ? 0 : at + 2;
    }

    /// <summary>The next place inside a text where a unit may start: a quotation after a colon, "…in the following wording: „Art. 5.", or a number with that of a footnote, "…; 5)19) a copy".</summary>
    private static int Cut(string text, int from)
    {
        for (var at = from; ; at++)
        {
            var step = text.AsSpan(at).IndexOfAny(Cuts);
            if (step < 0) return -1;
            at += step;
            var start = at;
            if (text[at] == ')')
            {
                while (start > from && char.IsAsciiDigit(text[start - 1]) && at - start < 4) start--;
                if (start == at || start == 0 || text[start - 1] is not (')' or '.')) continue;
                start--;
                for (var letters = 0; start > from && char.IsAsciiLetterLower(text[start - 1]) && letters < 3; letters++) start--;
                while (start > from && char.IsAsciiDigit(text[start - 1]) && at - start < 14) start--;
                if (start <= from || !char.IsLetterOrDigit(text[start]) || text[start - 1] != ' ') continue;
                var before = start - 1;
                while (before > 0 && text[before] == ' ') before--;
                if (text[before] is ';' or ':' or ')' or ',' || text[before] == '.' && !IsShort(text, before)) return start;
            }
            else if (text[at] == '–')
            {
                // "Changes in other acts Art. 466–506. (omitted)": the title of a chapter and the range below it, read as one paragraph.
                while (start > from && char.IsAsciiLetterOrDigit(text[start - 1]) && at - start < 8) start--;
                var note = text.AsSpan(at, Math.Min(30, text.Length - at));
                if (start == at || note.IndexOf(". (") is not (> 0 and var open) || !IsGone(note[(open + 3)..])) continue;
                start -= text.AsSpan(0, start).EndsWith("Art. ") ? 5 : text.AsSpan(0, start).EndsWith("§ ") ? 2 : start;
                if (start > from && text[start - 1] == ' ') return start;
            }
            else
            {
                var before = at - 1;
                while (before > 0 && char.IsWhiteSpace(text[before])) before--;
                if (before > 0 && text[before] == ':') return start;
            }
        }
    }

    private static bool IsGone(ReadOnlySpan<char> text)
    {
        foreach (var word in Gone) if (text.StartsWith(word, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// The rest of a range, from the dash on: "–43. (repealed)". Without the note it is a reference in a sentence. Only its two ends are looked at, however many numbers lie between them.
    /// </summary>
    private Mark? Range(ref int at, Mark first)
    {
        var from = at;
        while (At(from) == ' ') from++;
        if (first.Digits != Digits.Number || !IsDash(At(from))) return null;
        from++;
        while (At(from) == ' ') from++;
        if (Number(ref from, dotted: false, any: false) is not { } last || last.Order.CompareTo(first.Order) <= 0) return null;
        var end = from;
        if (At(end) is not ('.' or ')')) return null;
        // The number of a footnote may touch it.
        var note = ++end;
        while (char.IsAsciiDigit(At(note)) && note - end < 3) note++;
        if (note > end && At(note) == ')') end = note + 1;
        while (At(end) == ' ') end++;
        if (At(end) is not ('(' or '[') || !IsGone(_text.AsSpan(end + 1, _length - end - 1))) return null;
        at = from;
        return first with { Number = $"{first.Number}–{last.Number}", Upper = last.Order };
    }

    /// <summary>Whether a dot ends a short word such as "art." and no sentence.</summary>
    private static bool IsShort(string text, int dot)
    {
        var start = dot;
        while (start > 0 && char.IsLetter(text[start - 1]) && dot - start < 5) start--;
        return dot - start is > 0 and < 5;
    }

    private Lead Part(int index, TextBlock block, int from, int to)
    {
        var text = block;
        var lead = new Lead { Block = index, From = from, To = to, Left = from > 0 ? null : block.Bounds?.Left, Page = block.Page, IsHeading = block is Heading };
        var item = from > 0 ? null : block as ListItem;
        lead.IsText = true;
        lead.IsItem = item is not null;
        lead.IsBullet = item is { Marker: null };
        lead.IsBold = from == 0 && text.Spans is [{ Start: 0 } span, ..] && span.Length >= text.Text.Length && span.Style.HasFlag(TextStyle.Bold);
        Take(item?.Marker, text, from, to);
        var marks = new List<Mark>();
        var at = 0;
        while (marks.Count < MostMarks && One(ref at, marks, item?.Marker is not null) is { } mark) marks.Add(mark);
        if (marks.Count > 0) lead.Marks = [.. marks];
        while (at < _length && _text[at] == ' ') at++;
        if (_length < Looked) lead.Rest = Clean(at);
        if (at < _length)
        {
            lead.StartsLower = char.IsLower(_text[at]);
            lead.StartsWithDash = IsDash(_text[at]) && at + 1 < _length && _text[at + 1] == ' ';
        }
        var own = text.Text.AsSpan(from, to - from);
        Ends(lead, own);
        lead.StartsWithMark = own.TrimStart() is ['“' or '„', ..];
        lead.StartsQuote = lead.Open > 0 && own.TrimStart() is ['„' or '“' or '«' or '”', ..] or [',', ',', ..];
        return lead;
    }

    private string Clean(int from)
    {
        var to = from;
        Span<char> kept = stackalloc char[Looked];
        for (var i = from; i < _length; i++)
            if (!_raised[i] || i > from && char.IsAsciiDigit(_text[i - 1])) kept[to++ - from] = _text[i];
        return new string(kept[..(to - from)]).Trim();
    }

    // ---- The start of a block

    private void Take(string? marker, TextBlock block, int start, int stop)
    {
        _length = 0;
        _notes.Clear();
        if (marker is not null)
        {
            foreach (var c in marker.AsSpan(0, Math.Min(marker.Length, 60))) Put(c, 0, false);
            Put(' ', 0, false);
        }
        var text = block.Text;
        var spans = block.Spans;
        int next = 0, high = spans.Count;
        while (next < high) if (spans[(next + high) / 2] is var middle && middle.Start + middle.Length <= start) next = (next + high) / 2 + 1; else high = (next + high) / 2;
        for (var i = start; i < stop && _length < Looked && i - start < 8 * Looked; i++) // what nobody sees may be long
        {
            _seen = i - start;
            while (next < spans.Count && spans[next].Start + spans[next].Length <= i) next++;
            if (!(next < spans.Count && spans[next].Start <= i && spans[next].Style.HasFlag(TextStyle.Superscript)) && !IsRaised(text[i]))
            {
                Put(text[i], i, false);
                continue;
            }
            // A raised run: a part of the number, as in 109², or the number of a footnote.
            var end = i;
            var note = false;
            for (var span = next; end < stop && end - i < 40; end++)
            {
                while (span < spans.Count && spans[span].Start + spans[span].Length <= end) span++;
                if (!(span < spans.Count && spans[span].Start <= end && spans[span].Style.HasFlag(TextStyle.Superscript)) && !IsRaised(text[end])) break;
                note |= !char.IsLetterOrDigit(Lowered(text[end]));
            }
            if (!note && _length > 0 && char.IsAsciiDigit(_text[_length - 1]))
                for (var k = i; k < end; k++) Put(Lowered(text[k]), k, true);
            else _notes.Add(_length);
            i = end - 1;
        }

        void Put(char c, int from, bool raised)
        {
            if (char.IsWhiteSpace(c) || c is '\u200B' or '\u00AD') c = ' ';
            if (_length >= Looked || c == ' ' && (_length == 0 || _text[_length - 1] == ' ')) return;
            (_text[_length], _from[_length], _raised[_length]) = (c, from, raised);
            _length++;
        }
    }

    private static bool IsRaised(char c) => c is '²' or '³' or '¹' or '⁰' or >= '⁴' and <= '⁹' or '⁾';

    private static char Lowered(char c) => c switch { '¹' => '1', '²' => '2', '³' => '3', '⁰' => '0', >= '⁴' and <= '⁹' => (char)(c - '⁴' + '4'), '⁾' => ')', _ => c };

    private static bool IsDash(char c) => c is '-' or '–' or '—' or '−';

    private char At(int i) => i < _length ? _text[i] : '\0';

    private Mark? One(ref int at, List<Mark> before, bool hasMarker)
    {
        var from = at;
        while (At(from) == ' ') from++;
        var quoted = false;
        // „Art. 5 …, or with straight quotation marks, which open only when a unit follows them.
        if (At(from) is '„' or '“' or '«' or '"' or '”' && !(before.Count > 0 && before[^1].Quoted)) (quoted, from) = (true, from + 1);
        else if (At(from) == ',' && At(from + 1) == ',') (quoted, from) = (true, from + 2);
        while (At(from) == ' ') from++;
        if (from >= _length) return null;
        var end = from;
        // "Art. 531. § 1. …" is the only place where a word follows a mark.
        var mark = before.Count == 0 || before is [{ Word: ProvisionKind.Article }] && _text[from] == '§' ? Word(ref end) : null;
        if (mark is null)
        {
            end = from;
            mark = Bare(ref end, before, hasMarker);
        }
        if (mark is not { } found) return null;
        at = end;
        return found with { Start = _from[from], Quoted = quoted, Noted = found.Noted || _notes.Exists(n => n > from && n <= end) };
    }

    private Mark? Word(ref int at)
    {
        var from = at;
        while (at < _length && at - from < 14 && (char.IsLetter(_text[at]) || _text[at] == '§' && at == from)) if (_text[at++] == '§') break;
        if (at == from || !(char.IsUpper(_text[from]) || _text[from] == '§')) return null;
        Span<char> upper = stackalloc char[14];
        var length = _text.AsSpan(from, at - from).ToUpperInvariant(upper);
        if (!UnitWords.Starts.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(upper[..length], out var known)) return null;
        var (kind, label) = known;
        // "Teil" and "Titel" are common words of other meaning; so is "Part" and "Title", but then no number follows.
        if (kind == ProvisionKind.Article && At(at) == '.') at++;
        while (At(at) == ' ') at++;
        if (Same("nr", at) || Same("no", at)) { at += 2; if (At(at) == '.') at++; while (At(at) == ' ') at++; }
        var number = at;
        // In Polish and German "§ 1.1." is the first paragraph of § 1; elsewhere 1.1 is one number.
        var mark = Number(ref at, dotted: kind is ProvisionKind.Section or ProvisionKind.Clause || kind is ProvisionKind.Article or ProvisionKind.Annex && tongue == Tongue.English, any: true);
        if (mark is null)
        {
            at = number;
            // An act has often a single annex, without a number: "Załącznik do ustawy z dnia…".
            if (kind != ProvisionKind.Annex || !(at >= _length || Same("do ", at) || Same("to ", at) || Same("zu", at) || At(at) is '(' or ':')) return null;
            return new Mark(Digits.None, Around.None, "", new(0)) { Word = kind, Label = label };
        }
        if (kind >= ProvisionKind.Article && Range(ref at, mark.Value) is { } range) mark = range;
        else if (kind >= ProvisionKind.Article && IsDash(At(at)) && char.IsAsciiDigit(At(at + 1))) return null; // "Art. 41–43 apply to…"
        var dot = At(at) is '.' or ':';
        if (dot) at++;
        var noted = false;
        var isGlued = !dot && kind >= ProvisionKind.Article && At(at) == '(' && IsBeforeText(at);
        if (!isGlued && At(at) is not ('\0' or ' ' or '–' or '—' or '-'))
        {
            // "Art. 5.2)": the number of a footnote that nobody raised.
            var note = at;
            while (char.IsAsciiDigit(At(note)) && note - at < 3) note++;
            if (dot && note > at && At(note) == ')') (at, noted) = (note + 1, true);
            else if (!(dot && char.IsAsciiDigit(At(at)) && kind is ProvisionKind.Section or ProvisionKind.Article)) return null;
        }
        var next = at;
        while (At(next) == ' ') next++;
        var c = At(next);
        // What follows tells a start from a sentence that begins with "§ 5 ust. 1 stosuje się…" or "Section 4.2 applies to…".
        if (kind == ProvisionKind.Annex ? char.IsLower(c) && !Same("do ", next) && !Same("to ", next) && !Same("zu", next) : c is ',' or ';' or ')' || char.IsLower(c) && !(dot && kind is >= ProvisionKind.Article && _length - next > 30 && !Same("ust", next) && !Same("pkt", next) && !Same("abs", next)))
            return null;
        return mark.Value with { Word = kind, Label = label, Noted = noted, IsGlued = isGlued };
    }

    /// <summary>Whether a text starts after "(b)(iv)", and not the rest of a sentence as in "Section 7(b)(iv) applies to…".</summary>
    private bool IsBeforeText(int at)
    {
        for (var groups = 0; At(at) == '(' && groups < 4; groups++)
        {
            var from = ++at;
            while (char.IsAsciiLetterOrDigit(At(at)) && at - from < 5) at++;
            if (at == from || At(at) != ')') return false;
            at++;
        }
        while (At(at) == ' ') at++;
        return At(at) is '\0' or '„' or '“' or '"' || char.IsUpper(At(at));
    }

    private bool Same(string word, int at)
    {
        for (var i = 0; i < word.Length; i++)
            if (char.ToLowerInvariant(At(at + i)) != word[i]) return false;
        return word.Length != 2 || !char.IsLetter(At(at + 2));
    }

    /// <summary>A number after a word, or before a dot or a bracket.</summary>
    private Mark? Number(ref int at, bool dotted, bool any)
    {
        var from = at;
        if (char.IsAsciiDigit(At(at)))
        {
            var main = 0;
            while (char.IsAsciiDigit(At(at)) && !_raised[at])
            {
                if (at - from >= 6) return null;
                main = main * 10 + (_text[at++] - '0');
            }
            var before = "";
            var parts = 1;
            while (dotted && At(at) == '.' && char.IsAsciiDigit(At(at + 1)) && parts < MostParts)
            {
                before = new(_text, from, at - from);
                if (++at < _length && _text[at] == '0' && char.IsAsciiDigit(At(at + 1)) && !any && tongue != Tongue.English) return null; // a date, but in English contracts 1.01 is a number
                main = 0;
                var start = at;
                while (char.IsAsciiDigit(At(at)) && !_raised[at])
                {
                    if (at - start >= 6) return null;
                    main = main * 10 + (_text[at++] - '0');
                }
                parts++;
            }
            if (dotted && At(at) == '.' && char.IsAsciiDigit(At(at + 1))) return null; // more levels than anything has
            if (!any && parts == 3 && main >= 1000) return null; // 1.12.2031
            var raised = 0;
            var high = at;
            while (at < _length && _raised[at] && char.IsAsciiDigit(_text[at]) && at - high < 4) raised = raised * 10 + (_text[at++] - '0');
            var letters = at;
            while (at < _length && at - letters < 4 && char.IsAsciiLetterLower(_text[at])) at++;
            // Section 1A, or everything in capitals: ART. 5A.
            if (at == letters) while (at < _length && at - letters < 2 && char.IsAsciiLetterUpper(_text[at])) at++;
            if (at - letters > 3 || char.IsLetterOrDigit(At(at))) return null;
            var suffix = new string(_text, letters, at - letters);
            var number = high == letters ? new string(_text, from, at - from) : string.Concat(_text.AsSpan(from, high - from), Up(_text.AsSpan(high, letters - high)), suffix);
            return new(parts > 1 ? Digits.Dotted : Digits.Number, Around.None, number, new(main, raised, suffix.ToLowerInvariant(), before));
        }
        if (!any) return null;
        while (char.IsLetter(At(at)) && at - from < 14) at++;
        if (at == from || char.IsLetterOrDigit(At(at))) return null;
        var word = _text.AsSpan(from, at - from);
        // "Article V" or "Exhibit V": the builder tells by those before it, and this is only what is more likely.
        if (word is ['L' or 'C']) return new(Digits.UpperLetter, Around.None, new(word), new(word[0] - 'A' + 1)) { Roman = Roman(word) };
        if (UpperRoman(word) is { } roman) return new(Digits.UpperRoman, Around.None, new(word), new(roman.Value, 0, roman.Letters)) { Roman = roman.Value };
        if (word.Length == 1 && char.IsAsciiLetterUpper(word[0])) return new(Digits.UpperLetter, Around.None, new(word), new(word[0] - 'A' + 1));
        var upper = new string(word).ToUpperInvariant();
        if (UnitWords.Ordinals.TryGetValue(upper, out var ordinal)) return new(Digits.Number, Around.None, ordinal.ToString(CultureInfo.InvariantCulture), new(ordinal));
        return UnitWords.Names.Contains(upper) ? new(Digits.Number, Around.None, upper.ToLowerInvariant(), new(0, 0, upper)) : null;
    }

    private static string Up(ReadOnlySpan<char> digits)
    {
        Span<char> to = stackalloc char[digits.Length];
        for (var i = 0; i < digits.Length; i++) to[i] = "⁰¹²³⁴⁵⁶⁷⁸⁹"[digits[i] - '0'];
        return new(to);
    }

    /// <summary>XII, or IVa, or in a heading of capitals IVA.</summary>
    private static (int Value, string Letters)? UpperRoman(ReadOnlySpan<char> word)
    {
        var end = word.IndexOfAnyExcept("IVXLC");
        if (end < 0) end = word.Length;
        if (end == 0 || end > 9 || word.Length - end > 2) return null;
        var isCapital = word[end..] is [>= 'A' and <= 'H'];
        if (end < word.Length && !isCapital && word[end..].ContainsAnyExceptInRange('a', 'z')) return null;
        return Roman(word[..end]) is > 0 and var value && !(isCapital && value >= 40) ? (value, new string(word[end..]).ToLowerInvariant()) : null;
    }

    /// <summary>What a Roman number is worth; 0 when it is none.</summary>
    public static int Roman(ReadOnlySpan<char> word)
    {
        if (word.Length is 0 or > 9) return 0;
        var value = 0;
        var last = 1000;
        foreach (var c in word)
        {
            var one = char.ToUpperInvariant(c) switch { 'I' => 1, 'V' => 5, 'X' => 10, 'L' => 50, 'C' => 100, _ => 0 };
            if (one == 0) return 0;
            value += one > last ? one - 2 * last : one;
            last = one;
        }
        // Written back, it has to be the same: IIX and VV are no numbers.
        Span<char> back = stackalloc char[24];
        var length = 0;
        var rest = value;
        foreach (var (worth, sign) in ((int, string)[])[(100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")])
            for (; rest >= worth && length < 20; rest -= worth) foreach (var c in sign) back[length++] = c;
        return word.Equals(back[..length], StringComparison.OrdinalIgnoreCase) ? value : 0;
    }

    private Mark? Bare(ref int at, List<Mark> before, bool hasMarker)
    {
        var from = at;
        var c = At(at);
        if (IsDash(c))
        {
            if (before.Count > 0) return null;
            at++;
            if (At(at) != ' ') return null;
            var twice = IsDash(At(at + 1)) && At(at + 2) == ' ';
            if (twice) at += 2;
            return new(Digits.Dash, twice ? Around.Brackets : Around.None, "", new(0));
        }
        var open = c == '(';
        if (open) at++;
        if (Number(ref at, dotted: !open, any: false) is { } number)
        {
            if (!open && Range(ref at, number) is { } range) number = range;
            // "7.0 PRICE" is the seventh, and 7.1 comes after it.
            var isWhole = number is { Digits: Digits.Dotted, Upper: null, Order: { Main: 0, Raised: 0, Letters: "" } } && !number.Order.Before.Contains('.');
            if (isWhole) number = new(Digits.Number, Around.Dot, number.Order.Before, new(number.Order.At(0)));
            var next = At(at);
            if (open)
            {
                if (next != ')' || number.Digits == Digits.Dotted) return null;
                at++;
                return Free(at) ? number with { Around = Around.Brackets } : null;
            }
            var around = isWhole ? Around.Dot : Around.None;
            if (next == '.') { at++; around = Around.Dot; next = At(at); if (next == ')') at++; }
            else if (next == ')') { at++; around = Around.Bracket; }
            // The number of a footnote that touches the mark: "1a.2)", "14)4)".
            var note = at;
            while (char.IsAsciiDigit(At(note)) && note - at < 3) note++;
            var noted = around != Around.None && note > at && At(note) == ')';
            if (noted) at = note + 1;
            // "2.TERM AND RENEWAL": some programs lose the space.
            var isStuck = around == Around.Dot && from == 0 && number is { Digits: Digits.Number, Number.Length: <= 2 } && char.IsUpper(At(at)) && char.IsLetter(At(at + 1));
            if (!Free(at) && !isStuck) return null;
            if (around == Around.None || isWhole)
            {
                // "2.5 million" is no clause, "2.5 Payment" may be; a number alone is one only in front of a title.
                var text = at;
                while (At(text) == ' ') text++;
                if (char.IsLower(At(text)) || text >= _length && !hasMarker || number.Digits != Digits.Dotted && before.Count > 0) return null;
            }
            return number with { Around = number.Digits == Digits.Dotted ? Around.None : around, Noted = noted };
        }
        at = open ? from + 1 : from;
        var start = at;
        while (at - start < 6 && char.IsAsciiLetter(At(at))) at++;
        var word = _text.AsSpan(start, at - start);
        if (word.IsEmpty || at < _length && _raised[at]) return null;
        var closing = At(at) == ')' ? open ? Around.Brackets : Around.Bracket : !open && At(at) == '.' && hasMarker | char.IsAsciiLetterLower(word[0]) && At(at + 1) == ' ' ? Around.Dot : Around.None;
        if (closing == Around.None) return null;
        at++;
        var isNoted = false;
        if (closing != Around.Dot)
        {
            var note = at;
            while (char.IsAsciiDigit(At(note)) && note - at < 3) note++;
            isNoted = note > at && At(note) == ')';
            if (isNoted) at = note + 1;
        }
        if (!Free(at)) return null;
        var isLower = !word.ContainsAnyExceptInRange('a', 'z');
        if (!isLower && word.ContainsAnyExceptInRange('A', 'Z')) return null;
        var roman = Roman(word);
        var first = char.ToLowerInvariant(word[0]) - 'a' + 1;
        var text2 = new string(word);
        if (word.Length == 1) return new(isLower ? Digits.Letter : Digits.UpperLetter, closing, text2, new(first)) { Roman = roman, Noted = isNoted };
        if (word.Length == 2 && isLower && closing != Around.Dot) return new(tongue == Tongue.Polish ? Digits.Letter : Digits.Double, closing, text2, new(first, 0, text2[1..])) { Roman = roman, Noted = isNoted };
        return roman > 0 && (word.Length > 1) ? new(isLower ? Digits.Roman : Digits.UpperRoman, closing, text2, new(roman)) { Roman = roman, Noted = isNoted } : null;
    }

    private bool Free(int at) => At(at) is '\0' or ' ' or '„' or '“' or '"' or '[' or '–' or '(';

    // ---- The end of a block

    private void Ends(Lead lead, ReadOnlySpan<char> text)
    {
        var end = text.Length;
        // Numbers of footnotes after the last sign: "…uchylony)6)".
        while (end > 0 && char.IsWhiteSpace(text[end - 1])) end--;
        var quote = end;
        while (quote > 0 && text[quote - 1] is '.' or ',' or ';' or ')' or ' ' or >= '0' and <= '9' && end - quote < 8) quote--;
        var last = quote > 0 ? text[quote - 1] : '\0';
        lead.EndsQuote = last is '”' or '»' or '"' || last == '“' && tongue != Tongue.English || last == '\'' && quote > 1 && text[quote - 2] == '\'';
        lead.EndsStraight = last == '"';
        if (end > 0)
        {
            var c = text[end - 1];
            lead.EndsWithColon = c == ':';
            lead.EndsWithComma = c is ',' or ';' || Ending(text[..end]);
            lead.EndsSentence = c is '.' or '!' or '?' || lead.EndsQuote;
        }
        var open = 0;
        for (var i = 0; i < text.Length && text[i..].IndexOfAny(Opening) is >= 0 and var step; i++)
        {
            i += step;
            var next = i + 1 < text.Length ? text[i + 1] : ' ';
            if (text[i] is ',' or '\'')
            {
                // ,,typed'' with commas and apostrophes.
                if (next != text[i] || tongue == Tongue.English) continue;
                if (text[i] == '\'') open -= i > 0 && !char.IsWhiteSpace(text[i - 1]) ? 1 : 0;
                else if (IsBeforeWord(text, i, i + 2)) open++;
                i++;
            }
            else open += text[i] switch { '„' or '«' => 1, '»' => -1, '“' when tongue == Tongue.English => 1, '”' when tongue == Tongue.English => -1, _ => IsBeforeWord(text, i, i + 1) ? 1 : -1 };
        }
        lead.Open = open;
        lead.IsContents = IsContents(text[..end]);
        lead.IsSignature = end is > 0 and < 160 && IsSignature(text[..end]);
    }

    /// <summary>Outside English “ and ” open or close, and only what stands around them tells which.</summary>
    private static bool IsBeforeWord(ReadOnlySpan<char> text, int from, int to) =>
        (from == 0 || char.IsWhiteSpace(text[from - 1]) || text[from - 1] == '(') && to < text.Length && (char.IsLetterOrDigit(text[to]) || text[to] == '§');

    /// <summary>Whether the last word joins what follows: "…, or".</summary>
    private static bool Ending(ReadOnlySpan<char> text)
    {
        var at = text.LastIndexOf(' ');
        return at > 0 && text[(at + 1)..] is "i" or "oraz" or "lub" or "albo" or "a" or "and" or "or" or "und" or "oder";
    }

    /// <summary>"3. Payment ....... 12"</summary>
    private static bool IsContents(ReadOnlySpan<char> text)
    {
        var at = text.Length;
        while (at > 0 && char.IsAsciiDigit(text[at - 1])) at--;
        if (at == text.Length || text.Length - at > 4) return false;
        var dots = 0;
        for (; at > 0 && (text[at - 1] is '.' or '…' or ' ' or '_' or '·'); at--) dots += text[at - 1] switch { '…' => 3, ' ' => 0, _ => 1 };
        return dots >= 4;
    }

    /// <summary>"Minister Infrastruktury: A. Adamczyk", or a line of dots to sign on.</summary>
    private static bool IsSignature(ReadOnlySpan<char> text)
    {
        if (text.StartsWith(".....") || text.StartsWith("……") || text.StartsWith("_____")) return true;
        var colon = text.LastIndexOf(':');
        if (colon < 5 || !char.IsUpper(text[0])) return false;
        var name = text[(colon + 1)..].Trim();
        if (name.StartsWith("wz. ")) name = name[4..]; // signed for somebody
        return name.Length is >= 4 and < 60 && char.IsUpper(name[0]) && name[1] == '.' && name[^1] != '.' && !name.ContainsAny("0123456789;,");
    }
}
