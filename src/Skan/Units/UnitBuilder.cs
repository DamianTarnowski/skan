namespace Skan.Units;

/// <summary>
/// Puts what the blocks start with together into a tree. A number starts a unit only where it can: after the one before it, or as the first in a unit that is open. So a reference in a sentence, a
/// year or a stray list does not break the tree. Goes through the blocks once, with a stack of open units that has a fixed depth.
/// </summary>
internal sealed class UnitBuilder(ProvisionTree tree, List<Lead> leads, Tongue tongue, bool byNumbers)
{
    public const int MostDepth = 16;
    private const int MostQuotes = 4, MostMissing = 4, LongestTitle = 220;

    private readonly Provision _root = new(tree, ProvisionKind.Annex, "");
    private readonly List<Provision> _open = [];
    private Lead? _last; // the last one with text or a table in it
    private (int Block, int End) _end;
    private Provision? _untitled;
    private Order? _lastArticle, _lastSection;

    // The quotation that is open: how deep the stack was before it, how many quotation marks are open, whether it started without one, and the first unit in it.
    private int _quote, _marks, _number, _quotes;
    private bool _isLoose;
    private Provision? _quoteFirst;

    /// <summary>What was so before the quotation.</summary>
    private readonly Stack<(int Quote, int Marks, int Number, bool IsLoose, Provision? First, Order? Article, Order? Section)> _outside = [];

    private bool _isNewPart; // whether a heading, or a text that ends with a colon, stands between the last number and this one
    private int _depth; // how many units were open after the start of this paragraph; 0 where a list inside it cannot be placed
    private bool _wasPlaced; // whether the last paragraph started a unit
    private bool _isGlued; // "Section 7(b)" says itself where (b) lies
    private bool _isAnnouncement, _wasAnnouncement, _sectionsHoldArticles;
    private int[] _mains = [];
    private int _nextMain, _nextAnnex, _lastMainInScope;
    private int[] _annexes = [];

    /// <summary>How many articles, sections or clauses of the document itself there are, and how many of them come right after the one before.</summary>
    public int Mains { get; private set; }
    public int InOrder { get; private set; }

    public List<Provision> Build()
    {
        Look();
        _open.Add(_root);
        for (var i = 0; i < leads.Count; i++) Take(i);
        PopTo(1);
        return _root.Inside;
    }

    // ---- What has to be known before

    private void Look()
    {
        Letters();
        Contents();
        _mains = [.. Enumerable.Range(0, leads.Count).Where(i => leads[i].Marks is [{ IsMain: true, Quoted: false }, ..])];
        // A title "Załącznik nr 1 – Cennik" right before "Załącznik nr 2 – …" is a line of a list, not an annex.
        var annexes = new List<int>();
        // "Exhibit 10.4" over a contract is the name it was filed under, and after its clauses it is a paper of its own.
        var names = new HashSet<Order>();
        for (var i = 0; i < leads.Count && leads[i].Marks is not [{ Word: not ProvisionKind.Annex, Quoted: false }, ..]; i++)
            if (leads[i].Marks is [{ Word: ProvisionKind.Annex, Digits: Digits.Dotted } name, ..]) names.Add(name.Order);
        for (var i = 0; i < leads.Count; i++)
        {
            if (!IsAnnex(i)) continue;
            var end = i;
            while (end + 1 < leads.Count && IsAnnex(end + 1)) end++;
            if (end == i && i + 1 < leads.Count) annexes.Add(i);
            else if (end - i == 1 && leads[i].Marks[0].Order == leads[end].Marks[0].Order) annexes.Add(i);
            else if (end + 1 < leads.Count && annexes.Count == 0 && leads[i].Marks[0].Digits == Digits.None) annexes.Add(end); // "Załączniki do …" before the first one
            // Its name at the top of every page starts it once.
            if (annexes.Count > 1 && leads[annexes[^2]].Marks[0] is var before && before.Number.Length > 0 && before.Order == leads[annexes[^1]].Marks[0].Order && before.Number == leads[annexes[^1]].Marks[0].Number) annexes.RemoveAt(annexes.Count - 1);
            i = end;
        }
        _annexes = [.. annexes];
        _lastMainInScope = LastMain(0);
        // In acts of the European Union a section holds articles, in most contracts an article holds sections.
        var (articles, sections, dotted) = (0, 0, 0);
        foreach (var i in _mains)
        {
            // An annex may have another order.
            if (articles + sections + dotted > 0 && _annexes.Length > 0 && i > _annexes[0]) break;
            if (leads[i].Marks[0].Word == ProvisionKind.Article) articles++;
            else if (leads[i].Marks[0] is { Label: "Section" } section) if (section.Digits == Digits.Dotted) dotted++; else sections++;
        }
        _sectionsHoldArticles = articles > sections && sections > dotted;
        foreach (var lead in leads.Take(60))
        {
            if (lead.Marks.Length > 0) break;
            if (lead.Rest is { } text && text.StartsWith("OBWIESZCZENIE", StringComparison.OrdinalIgnoreCase)) { _isAnnouncement = true; break; }
        }

        bool IsAnnex(int i) => leads[i].Marks is [{ Word: ProvisionKind.Annex, Quoted: false } mark, ..] && !(mark.Digits == Digits.Dotted && names.Contains(mark.Order));
    }

    /// <summary>Tells Exhibit C from Article C, a hundred, by the one before it.</summary>
    private void Letters()
    {
        var before = new Dictionary<(ProvisionKind, bool), Mark>();
        foreach (var lead in leads)
        {
            if (lead.Marks is not [{ Word: { } word } mark, ..]) continue;
            if (mark is { Roman: > 0, Number.Length: 1 } && before.TryGetValue((word, mark.Quoted), out var last))
            {
                var letter = mark with { Digits = Digits.UpperLetter, Order = new(mark.Number[0] - 'A' + 1) };
                if (last.Digits == Digits.UpperLetter && letter.Order.Follows(last.Order)) lead.Marks[0] = letter;
                else if (last.Digits == Digits.UpperRoman && mark.Roman == last.Order.Main + 1) lead.Marks[0] = mark with { Digits = Digits.UpperRoman, Order = new(mark.Roman) };
            }
            before[(word, mark.Quoted)] = lead.Marks[0];
        }
    }

    /// <summary>Takes the marks from a table of contents: its lines name the units but do not start them.</summary>
    private void Contents()
    {
        foreach (var lead in leads) if (lead.IsContents) lead.Marks = [];
        var times = 0;
        for (var i = 0; i < leads.Count && times < 3; i++)
        {
            if (leads[i].Rest is not { Length: < 24 } title || leads[i].Marks.Length > 0) continue;
            if (title.Trim(' ', ':', '.').ToUpperInvariant() is not ("SPIS TREŚCI" or "CONTENTS" or "TABLE OF CONTENTS" or "INHALTSVERZEICHNIS" or "INHALT" or "INHALTSÜBERSICHT")) continue;
            // Or it is the title of § 1, which says what the contract is about.
            if (i > 0 && leads[i - 1] is { Marks: [{ IsMain: true }, ..], Rest: "" }) continue;
            times++;
            var first = i + 1;
            while (first < leads.Count && leads[first].Marks.Length == 0) first++;
            if (first >= leads.Count) return;
            var mark = leads[first].Marks[0];
            if (mark.Quoted || mark.Word is null && (mark.Around is Around.Bracket or Around.Brackets || mark.Digits is not (Digits.Number or Digits.Dotted))) continue;
            var again = first + 1;
            while (again < leads.Count && !(leads[again].Marks is [var other, ..] && other.Word == mark.Word && other.Order == mark.Order && other.Digits == mark.Digits && other.Around == mark.Around)) again++;
            // Where the contents are a table, the first number is that of the text itself, and the same number comes again only in an annex.
            var sentences = 0;
            for (var k = first; k < again; k++) if (leads[k] is { EndsSentence: true, Length: > 150 }) sentences++;
            // Or only a part of them is a table: then they end before the first sentence, and most of their numbers come again.
            if (again == leads.Count || sentences > 1 + (again - first) / 20) again = EndOfContents(first);
            if (again == first) continue;
            for (var k = first; k < again; k++) leads[k].Marks = [];
            i = again;
        }
    }

    /// <summary>The first sentence after the contents, when the numbers before it come again after it; otherwise where they start.</summary>
    private int EndOfContents(int first)
    {
        var end = first;
        while (end < leads.Count && leads[end] is not { EndsSentence: true, Length: > 150 }) end++;
        var later = new HashSet<(ProvisionKind?, Digits, Order)>();
        for (var k = end; k < leads.Count; k++) if (leads[k].Marks is [var mark, ..]) later.Add((mark.Word, mark.Digits, mark.Order));
        // The first one has to come again: else it is that of the text, and only the numbers in it are those of the next one too.
        if (!later.Contains((leads[first].Marks[0].Word, leads[first].Marks[0].Digits, leads[first].Marks[0].Order))) return first;
        var (all, again) = (0, 0);
        for (var k = first; k < end; k++)
        {
            if (leads[k].Marks is not [var mark, ..] || mark.Word is null && (mark.Around is Around.Bracket or Around.Brackets || mark.Digits is not (Digits.Number or Digits.Dotted))) continue;
            all++;
            if (later.Contains((mark.Word, mark.Digits, mark.Order))) again++;
        }
        return all >= 3 && again * 3 >= all * 2 ? end : first;
    }

    /// <summary>The last article or section before the next annex, seen from a place.</summary>
    private int LastMain(int from)
    {
        while (_nextAnnex < _annexes.Length && _annexes[_nextAnnex] <= from) _nextAnnex++;
        var end = _nextAnnex < _annexes.Length ? _annexes[_nextAnnex] : int.MaxValue;
        var at = Array.BinarySearch(_mains, end);
        at = (at < 0 ? ~at : at) - 1;
        return at >= 0 ? _mains[at] : -1;
    }

    // ---- One block

    private void Take(int i)
    {
        var lead = leads[i];
        while (_nextMain < _mains.Length && _mains[_nextMain] <= i) _nextMain++;
        if (lead.IsHeader && Array.BinarySearch(_annexes, i) < 0) return;
        if (lead.Inline is { } item)
        {
            if (_depth > 0) PlaceInline(item, lead);
            (_end, _last) = ((lead.Block, lead.To), lead);
            return;
        }
        // The list inside the last paragraph ends with it, unless this one goes on with its numbers.
        if (_depth > 0 && _open.Count > _depth && !(lead.Marks is [{ Word: null } next, ..] && Sibling(next, _depth - 1, _open.Count - 1, true) >= 0)) PopTo(_depth);
        _isGlued = false;
        while (_quote > 0 && Ended(lead, i)) CloseQuote();
        var placed = false;
        // In English every paragraph of a quotation starts with a quotation mark, and only the last one ends with one.
        var goesOn = _quote > 0 && tongue == Tongue.English && _last is { EndsQuote: false };
        foreach (var mark in lead.Marks)
        {
            if (placed) _end = (lead.Block, mark.Start); // of what the mark before started, if this one ends it
            if (mark.Quoted && _open.Count == 1 && mark.Word is not ProvisionKind.Annex) break; // what a preamble quotes
            if (mark.Quoted && !goesOn && mark.Word is not ProvisionKind.Annex && _open.Count > 1 && !(_quote > 0 && placed))
            {
                // „Art. 10. In the act … art. 5 reads: „Art. 5. …” …” is one in another; without the colon the end of the one before was lost.
                if (_quote > 0 && !(_last is { EndsWithColon: true } && _outside.Count < MostQuotes)) CloseQuote();
                OpenQuote(loose: false);
            }
            var done = mark.Word is { } word ? PlaceWord(word, mark, lead, i) : PlaceBare(mark, lead, i, placed);
            if (!done) break;
            placed = true;
        }
        if (!placed && lead.From > 0)
        {
            // Looked like the start of a unit in the middle of a text, and is none.
        }
        else if (!placed && lead.StartsQuote && _quote == 0 && _open.Count > 1)
        {
            // A quoted text that starts without a number may have numbers further on.
            OpenQuote(loose: false);
            _untitled = null;
        }
        else if (!placed) Content(lead, i);
        else if (lead.Rest is not null) Titled(lead);
        if (lead.IsText)
        {
            if (_quote > 0)
            {
                _marks += goesOn && lead.StartsWithMark ? Math.Max(lead.Open - 1, -_marks) : lead.Open;
                if (lead.EndsQuote && (_marks <= 0 || _isLoose && lead.Open < 0) || lead.EndsStraight && _marks <= 1) _marks = Math.Min(_marks, 0);
                else _marks = Math.Max(_marks, 1);
            }
        }
        // "II. The practice" is a heading too, though nobody says how it is cited, and so is a short line without a sign at its end.
        _isNewPart = !placed && (_isNewPart || lead.IsHeading || lead.EndsWithColon || IsPart(lead) || lead is { IsItem: false, StartsLower: false, StartsWithDash: false, EndsSentence: false, EndsWithComma: false, Rest: { Length: > 0 and < 80 } });
        _end = (lead.Block, lead.To);
        _last = lead;
        _depth = _quote > 0 || _open.Count < 2 || !(placed || _wasPlaced && lead.Marks.Length == 0) ? 0 : _open.Count;
        _wasPlaced = placed;
        while (_quote > 0 && _marks <= 0)
        {
            // The last word of an inner quotation may be that of the outer one too: "…””.
            var more = _marks;
            CloseQuote();
            if (more == 0) break;
            _marks += more;
        }
    }

    /// <summary>An item of a list inside a paragraph lies where the paragraph says.</summary>
    private void PlaceInline(InlineLists.Item item, Lead lead)
    {
        if (lead.Marks is not [var mark, ..] || _depth + item.Level - 1 is var level && (level < 1 || level > _open.Count)) return;
        _end = (lead.Block, lead.From);
        PopTo(level);
        if (item.IsRoman && mark.Roman > 0) mark = mark with { Digits = mark.Digits == Digits.UpperLetter ? Digits.UpperRoman : Digits.Roman, Order = new(mark.Roman) };
        Push(KindOf(mark, _open[^1]), mark, lead);
    }

    private void Titled(Lead lead)
    {
        _untitled = null;
        var unit = _open[^1];
        if (!CanHaveTitle(unit, lead)) return;
        var rest = lead.Rest!.TrimStart('–', '—', '-', ':', ' ');
        if (rest.Length == 0 || unit.Kind == ProvisionKind.Annex && char.IsLower(rest[0])) _untitled = unit; // "Annex 1 to the agreement" has its title below
        else if (IsTitle(rest, lead) || rest[0] == '[' && rest[^1] == ']') unit.Title = rest.Trim('[', ']');
    }

    private static bool CanHaveTitle(Provision unit, Lead lead) => unit.Kind <= ProvisionKind.Section || unit.Kind == ProvisionKind.Clause && (lead.IsHeading || lead.IsBold || unit.Mark.Word is not null);

    private static bool IsTitle(string text, Lead lead) => text.Length <= LongestTitle && (lead.IsHeading || lead.IsBold || text.Length <= 120 && text[^1] is not ('.' or ';' or ':' or ',')) && !char.IsLower(text[0]) && text[0] != '(';

    /// <summary>A block that starts no unit: a title under a number, more text of the unit that is open, or the end of a list that belongs to what the list lies in.</summary>
    private void Content(Lead lead, int i)
    {
        var untitled = _untitled;
        _untitled = null;
        if (!lead.IsText || lead.Length == 0) return;
        if (untitled is not null && !lead.IsItem && lead.Rest is { Length: > 0 } title && IsTitle(title, lead) && _open[^1] == untitled)
        {
            untitled.Title = title;
            return;
        }
        var floor = _quote > 0 ? _quote : 1;
        if (_open.Count <= floor || _last is null) return;
        if (IsPart(lead) && Next(i) is { Word: null, Quoted: false, Order: { IsFirst: true, Before: "" } })
        {
            // The part before it ends with all its numbers.
            while (_open.Count > floor && _open[^1].Mark.Word is null) Pop();
            return;
        }
        if (_quote == 0 && lead.IsSignature && i > _lastMainInScope)
        {
            while (_open.Count > 1 && _open[^1].Kind >= ProvisionKind.Article) Pop();
            return;
        }
        if (!IsOfList(_open[^1])) return;
        if (lead.IsBullet || lead.StartsWithDash)
        {
            if (Indent(lead)) return;
            if (_last.EndsWithColon) return;
            Pop();
        }
        else if (lead.StartsLower)
        {
            // Without a sign at its end the last line was cut by the end of a page, and this is the rest of it.
            if (_last.EndsWithComma || _last.EndsSentence || _last.Page == lead.Page) Pop();
        }
        else if (lead.IsHeading || !(lead.Left is { } left && _open[^1].Mark.Start == 0 && _open[^1].Left is { } own && left > own + 6))
        {
            if (_last.EndsWithColon) return;
            var next = _last.EndsWithComma ? null : Next(i); // after "a lamp;" there is no more of the same point
            var level = _open.Count - 1;
            while (level >= floor && IsOfList(_open[level]) && !(next is { Word: null, Quoted: false } mark && Continues(mark, _open[level].Mark))) level--;
            PopTo(level + 1); // more text of (a) when (b) comes next, or of what the list lies in
        }
    }

    private static bool Continues(Mark mark, Mark last) =>
        mark.SameForm(last) && mark.Order.Follows(last.Last) || mark.Roman > 0 && last.Digits is Digits.Roman or Digits.UpperRoman && mark.Around == last.Around && mark.Roman == last.Order.Main + 1;

    /// <summary>The mark that comes after a block, when it is not far.</summary>
    private Mark? Next(int i)
    {
        for (var k = i + 1; k < leads.Count && k <= i + 12; k++) if (leads[k].Marks is [var mark, ..]) return mark;
        return null;
    }

    /// <summary>"II. The practice" or "B. The rest" is the heading of a part, though nobody says how such a part is cited.</summary>
    private static bool IsPart(Lead lead)
    {
        if (lead.Marks is [{ Word: null, Quoted: false, Digits: Digits.UpperRoman or Digits.UpperLetter }, ..]) return true;
        if (lead.Marks.Length > 0 || lead.Rest is not { Length: < LongestTitle } text || text.IndexOf(". ", StringComparison.Ordinal) is var dot && dot is not (> 0 and < 10)) return false;
        return text.Length > dot + 2 && char.IsUpper(text[dot + 2]) && (dot == 1 && char.IsAsciiLetterUpper(text[0]) || char.IsUpper(text[0]) && MarkReader.Roman(text.AsSpan(0, dot)) > 0);
    }

    private static bool IsOfList(Provision unit) => unit.Kind >= ProvisionKind.Point;

    /// <summary>A part that starts with a dash is one of a list only after a colon, or after another that says there is more; otherwise it ends the list before it.</summary>
    private bool Indent(Lead lead)
    {
        if (tongue == Tongue.English) return false;
        var mark = new Mark(Digits.Dash, Around.None, "", new(1));
        for (var level = _open.Count - 1; level >= Math.Max(1, _quote); level--)
        {
            if (_open[level].Inside is not [.., { Kind: ProvisionKind.Indent } before]) continue;
            if (level + 1 < _open.Count && _open[level + 1] == before && !(_last!.EndsWithComma || level + 2 < _open.Count)) return false;
            PopTo(level + 1);
            return Push(ProvisionKind.Indent, mark with { Number = (before.Mark.Order.Main + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), Order = new(before.Mark.Order.Main + 1) }, lead);
        }
        return _last!.EndsWithColon && Push(ProvisionKind.Indent, mark with { Number = "1" }, lead);
    }

    // ---- Quotations

    private void OpenQuote(bool loose)
    {
        _outside.Push((_quote, _marks, _number, _isLoose, _quoteFirst, _lastArticle, _lastSection));
        _quote = _open.Count;
        _number = ++_quotes;
        _marks = 0;
        _isLoose = loose;
        _quoteFirst = null;
        (_lastArticle, _lastSection) = (null, null);
    }

    private void CloseQuote()
    {
        PopTo(_quote);
        (_quote, _marks, _number, _isLoose, _quoteFirst, _lastArticle, _lastSection) = _outside.Pop();
    }

    /// <summary>Whether a quotation whose end was not seen must have ended before this block, because its number goes on where the text around the quotation stopped.</summary>
    private bool Ended(Lead lead, int i)
    {
        if (lead.Marks is not [var mark, ..] || mark.Quoted) return false;
        if (mark.Word is ProvisionKind.Annex) return Array.BinarySearch(_annexes, i) >= 0;
        if (mark.IsMain) return !_isLoose && (mark.Word == ProvisionKind.Article ? _outside.Peek().Article : _outside.Peek().Section) is { } last && mark.Order.Follows(last) && !IsRepeated(mark, i) && !((mark.Word == ProvisionKind.Article ? _lastArticle : _lastSection) is { } own && mark.Order.Follows(own));
        if (mark.Word is not null || !_last!.EndsQuote) return false;
        for (var level = _quote - 1; level >= 0; level--)
            if (LastPart(_open[level], _outside.Peek().Number) is { } last && last.Mark.SameForm(mark) && last.Mark.Word is null && mark.Order.Follows(last.Mark.Last)) return true;
        return false;
    }

    /// <summary>
    /// Whether the same number comes again after the end of a quotation: then this one is still quoted. „Chapter 2 … Art. 2 … Art. 3 …” in art. 1 goes on just as the act does, which has an art. 2 too.
    /// </summary>
    private bool IsRepeated(Mark mark, int i)
    {
        for (int k = _nextMain, looked = 0; k < _mains.Length && looked < 20; k++, looked++)
        {
            if (leads[_mains[k]].Marks is not [var other, ..] || other.Word != mark.Word || other.Order != mark.Order) continue;
            for (var at = i; at < _mains[k] && at < i + 400; at++) if (leads[at].EndsQuote || leads[at].EndsStraight) return true;
            return false;
        }
        return false;
    }

    // ---- Units with a word before the number

    private bool PlaceWord(ProvisionKind kind, Mark mark, Lead lead, int i)
    {
        if (kind == ProvisionKind.Annex)
        {
            if (_quote > 0 || Array.BinarySearch(_annexes, i) < 0) return false;
            PopTo(1);
            (_lastArticle, _lastSection) = (null, null);
            _lastMainInScope = LastMain(i);
            _wasAnnouncement = _isAnnouncement;
            _isAnnouncement = false;
            return Push(kind, mark, lead);
        }
        if (byNumbers) return false;
        if (kind == ProvisionKind.Section && _sectionsHoldArticles && mark.Label == "Section") (kind, mark) = (ProvisionKind.Subchapter, mark with { Word = ProvisionKind.Subchapter });
        if (kind < ProvisionKind.Article)
        {
            if (!lead.IsHeading && lead.Rest is not { Length: < LongestTitle } || _quote == 0 && _isAnnouncement) return false;
            var parents = _quote > 0 ? _quote : 1;
            var level = parents;
            while (level < _open.Count && _open[level].Kind < ProvisionKind.Article && Rank(_open[level]) < Rank(kind, mark)) level++;
            // The name of the chapter printed again over the page.
            if (_open[level - 1].Inside is [.., { } same] && same.Kind == kind && same.Mark.Order == mark.Order && !lead.IsHeading) return false;
            PopTo(level);
            return Push(kind, mark, lead);
        }
        // "Section 7(c)" after "Section 7(b)" goes on in the same section.
        _isGlued = mark.IsGlued;
        if (_isGlued && _open.FindLastIndex(u => u.Kind == kind && u.Quote == _number && u.Mark.Word == mark.Word && u.Mark.Order == mark.Order) is > 0 and var known)
        {
            PopTo(known + 1);
            return true;
        }
        // An announcement has no articles of its own: it lists those of others that are not in the text it announces.
        if (_quote == 0 && _isAnnouncement && _open.Count > 1) OpenQuote(loose: true);
        var floor = _quote > 0 ? _quote : 1;
        var article = _open.FindIndex(floor, u => u.Kind == ProvisionKind.Article);
        var under = kind != ProvisionKind.Article && article >= 0; // § 2 of art. 5, Section 1.2 of Article I
        ref var last = ref kind == ProvisionKind.Article ? ref _lastArticle : ref _lastSection;
        if (under)
        {
            if (last is { } before ? !(mark.Order.ComesAfter(before, 20) || mark.Noted && mark.Order == before) && mark.Digits != Digits.Dotted || mark.Digits == Digits.Dotted && _quote == 0 && !Fits(mark, before) : _quote == 0 && !Fits(mark, null)) return false;
            PopTo(Above(mark, article + 1));
        }
        else
        {
            if (_quote == 0 && !Fits(mark, last)) return false;
            var level = floor;
            while (level < _open.Count && _open[level].Kind < ProvisionKind.Article) level++;
            // Section 4.2 lies in Section 4.
            PopTo(Above(mark, level));
        }
        if (_quote == 0)
        {
            Mains++;
            if (last is { } right && mark.Order.Follows(right) || mark.Order.Before.Length > 0 && mark.Order.IsFirst) InOrder++;
        }
        last = mark.Last;
        if (kind == ProvisionKind.Article) _lastSection = under ? _lastSection : null;
        return Push(kind, mark, lead);
    }

    /// <summary>How much of the stack stays: to the section whose number the dotted one starts with.</summary>
    private int Above(Mark mark, int floor)
    {
        for (var level = _open.Count - 1; mark.Order.Before.Length > 0 && level >= floor; level--)
            if (_open[level].Kind >= ProvisionKind.Article && _open[level].Number == mark.Order.Before) return level + 1;
        return floor;
    }

    /// <summary>Whether an article can stand here, by the numbers before it and after it. One that is out of line is a reference or a quotation, unless a new act starts.</summary>
    private bool Fits(Mark mark, Order? last)
    {
        if (last is { } before && (mark.Order.Follows(before) || mark.Noted && mark.Order == before)) return true;
        var next = Next(mark, 0);
        if (last is not { } so) return mark.Order.IsFirst || next is null || next.Value.Follows(mark.Last) || next.Value.Before == mark.Number || Next(mark, 1)?.Follows(mark.Last) == true;
        // 4.2.1 after 4.2 goes down, and 3.1 after 2.9 goes on; but 5.3 between 2.1 and 2.2 is a reference.
        if (mark.Order.Before != so.Before) return _open.Exists(u => u.Number == mark.Order.Before && u.Number.Length > 0 && u.Mark.Digits == Digits.Dotted) || !(next is { } after && after.Follows(so)) && !(Next(mark, 1) is { } later && later.Follows(so));
        if (mark.Order.CompareTo(so) > 0) return !(next is { } n && n.Follows(so)) && !(Next(mark, 1) is { } m && m.Follows(so));
        return mark.Order.IsFirst && next is { } second && second.Follows(mark.Order);
    }

    private Order? Next(Mark mark, int after)
    {
        for (int i = _nextMain, seen = 0, looked = 0; i < _mains.Length && looked < 20; i++, looked++)
            if (leads[_mains[i]].Marks is [var other, ..] && other.Word == mark.Word && seen++ == after) return other.Order;
        return null;
    }

    private int Rank(Provision unit) => Rank(unit.Kind, unit.Mark);

    /// <summary>What lies in what. Book, title and division stand in another order in Poland than in Germany, where the names are the same but the kinds are not.</summary>
    private int Rank(ProvisionKind kind, Mark mark) => kind switch
    {
        ProvisionKind.Division when tongue == Tongue.German => 6,
        ProvisionKind.Title when tongue == Tongue.German => 7,
        ProvisionKind.Subchapter => mark.Label == "Section" ? 9 : 8,
        ProvisionKind.Book when tongue == Tongue.German => 0,
        _ => (int)kind,
    };

    // ---- Units with a number alone

    private bool PlaceBare(Mark mark, Lead lead, int i, bool chained)
    {
        var floor = _quote > 0 ? _quote : 1;
        if (mark.Digits == Digits.Dash)
        {
            return false; // told from the end of a list by Content
        }
        if (mark.Digits is Digits.UpperRoman or Digits.UpperLetter && (tongue != Tongue.English || mark.Around == Around.Dot || _open.Count <= 1)) return false;
        if (mark is { Digits: Digits.Number, Around: Around.None } && !(byNumbers && lead.IsHeading && lead.Rest is { Length: > 0 })) return false;
        var asRoman = mark.Roman > 0 && mark.Digits is Digits.Letter or Digits.Double or Digits.UpperLetter
            ? mark with { Digits = mark.Digits == Digits.UpperLetter ? Digits.UpperRoman : Digits.Roman, Order = new(mark.Roman) } : (Mark?)null;
        if (mark.Digits == Digits.Dotted) return PlaceDotted(mark, lead, floor);
        if (_isGlued)
        {
            var chosen = asRoman is { } one2 && (one2.Order.IsFirst || _open[^1].Mark.Digits == Digits.Letter) ? one2 : mark;
            if (_open[^1].LastOwn is { } open && open.Mark.SameForm(chosen) && open.Mark.Order == chosen.Order)
            {
                _open.Add(open); // (a)(ii) after (a)(i): it goes on
                return true;
            }
            return Push(KindOf(chosen, _open[^1]), chosen, lead);
        }
        // "(h) …: (i) …; (ii) …" is a list in (h), though i comes after h too.
        if (asRoman is { Order.IsFirst: true } start && (chained || (Next(i) is { } next ? next.Roman == 2 && next.Around == mark.Around : _last is { EndsWithColon: true })) && !(_quote > 0 && _quoteFirst is null)) return First(start);
        if (chained && _quoteFirst is null && _quote > 0 || chained && mark.Order.IsFirst) return First(asRoman is { Order.IsFirst: true } r ? r : mark);
        if (_quote > 0 && _quoteFirst is null) return First(mark);
        for (var pass = 0; pass < 2; pass++)
        {
            var level = pass == 1 && mark is { Roman: > 0, Number.Length: 2 } ? -1 : Sibling(mark, floor - 1, _open.Count - 1, pass == 0);
            var chosen = mark;
            if (asRoman is { } roman && Sibling(roman, floor - 1, _open.Count - 1, pass == 0) is var other && other > level) (level, chosen) = (other, roman);
            if (level < 0) continue;
            PopTo(level + 1);
            return Push(KindOf(chosen, _open[^1]), chosen, lead);
        }
        if (asRoman is { Order.IsFirst: true } one) return First(one);
        return mark.Order.IsFirst && First(mark);

        bool First(Mark mark)
        {
            if (_open.Count == 1 && !(byNumbers && mark is { Digits: Digits.Number, Around: Around.Dot or Around.None }) && !_isAnnouncement) return false;
            var colon = chained || _last is { EndsWithColon: true };
            if (_isNewPart && !chained && _open.FindIndex(Math.Max(1, floor), u => u.Mark.Word is null && u.Mark.SameForm(mark)) is > 0 and var again)
            {
                // The numbers start again in a new part, and not inside the last point of the part before it.
                PopTo(again);
            }
            else if (!colon)
            {
                // A list cannot start again in itself, and what stands higher does not lie in what stands lower.
                var level = _open.Count;
                for (var k = _open.Count - 1; k >= Math.Max(1, floor); k--)
                {
                    if (_open[k].Mark.Word is not null || _open[k].Kind <= ProvisionKind.Section) break;
                    if (_open[k].Mark.SameForm(mark)) return false;
                    if (Weight(_open[k].Mark) > Weight(mark)) level = k;
                }
                if (level < _open.Count && !_isNewPart && _open[level - 1].HasForm(mark)) return false;
                PopTo(level);
            }
            return Push(KindOf(mark, _open[^1]), mark, lead);
        }
    }

    /// <summary>How low it stands where nothing else tells. In Germany "(1)" is a paragraph and "1." lies in it.</summary>
    private int Weight(Mark mark) => mark.Digits switch
    {
        Digits.Number => mark.Around == Around.Bracket ? 2 : mark.Around == Around.Brackets ? tongue == Tongue.German ? -1 : 1 : 0,
        Digits.Dotted => 0, Digits.Letter => 3, Digits.UpperLetter => 5, Digits.Dash => 6, _ => 4,
    };

    /// <summary>The deepest open unit whose last part this one comes after; -1 when there is none.</summary>
    private int Sibling(Mark mark, int from, int to, bool exact)
    {
        for (var level = to; level >= from; level--)
        {
            if (_open[level].LastInline is { } inline && inline.Mark.SameForm(mark) && mark.Order.Follows(inline.Mark.Order)) return level;
            if (LastPart(_open[level], _number) is not { Mark.Word: null } last) continue;
            // 5 comes after 4.7.3, when 4 itself was not read.
            if (!exact && byNumbers && _open[level].Kind < ProvisionKind.Article && mark is { Digits: Digits.Number, Around: Around.Dot or Around.None } && last.Mark.Digits == Digits.Dotted && mark.Order.GoesOnAfter(last.Mark.Order, MostMissing)) return level;
            if (!last.Mark.SameForm(mark)) continue;
            if (exact ? mark.Order.Follows(last.Mark.Last) || mark.Noted && mark.Order == last.Mark.Order : mark.Order.ComesAfter(last.Mark.Last, MostMissing)) return level;
        }
        return -1;
    }

    /// <summary>The last part of a unit that is quoted as deep as it says; those of a quotation that has ended stand between and do not count.</summary>
    private static Provision? LastPart(Provision unit, int quote) => unit.Quote == quote ? unit.LastOwn : unit.Inside is [.., var last] && last.Quote == quote ? last : null;

    /// <summary>4.2 lies in 4, or stands after 4.1.</summary>
    private bool PlaceDotted(Mark mark, Lead lead, int floor)
    {
        var level = _open.Count - 1;
        while (level >= floor && !Holds(_open[level])) level--;
        if (level < floor)
        {
            // 4.2.1 lies in 4 when 4.2 was not read.
            level = _open.Count - 1;
            while (level >= floor && !(_open[level].Kind is ProvisionKind.Clause or ProvisionKind.Section or ProvisionKind.Article or ProvisionKind.Paragraph && _open[level].Mark is { Digits: Digits.Number or Digits.Dotted, Order.Letters: "" } && mark.Order.Before.StartsWith(_open[level].Number + ".", StringComparison.Ordinal))) level--;
        }
        if (level < floor)
        {
            // The number above it was not read, or there is none.
            if (!byNumbers && _open.Count == 1) return false;
            level = floor - 1;
            while (level + 1 < _open.Count && _open[level + 1].Mark.Digits != Digits.Dotted && _open[level + 1].Mark.Word is not null) level++;
            if (_quote > 0 && _quoteFirst is null) { }
            else if (LastPart(_open[level], _number) is { Mark.Digits: Digits.Dotted } other ? !(mark.Order.IsFirst || mark.Order.GoesOnAfter(other.Mark.Order, MostMissing)) : !mark.Order.IsFirst) return false;
        }
        else if (_open[level].LastDotted is { } last ? !mark.Order.GoesOnAfter(last.Mark.Order, MostMissing) : mark.Order.Main > 1 + MostMissing) return false;
        PopTo(level + 1);
        return Push(ProvisionKind.Clause, mark, lead);

        // 3.3 lies in "3." and not in "(3)".
        bool Holds(Provision unit) => unit.Kind is ProvisionKind.Clause or ProvisionKind.Section or ProvisionKind.Article or ProvisionKind.Paragraph && unit.Mark.Around != Around.Brackets && (unit.Number == mark.Order.Before || unit.Mark.Digits == Digits.UpperRoman && unit.Mark.Order.Main.ToString(System.Globalization.CultureInfo.InvariantCulture) == mark.Order.Before);
    }

    private ProvisionKind KindOf(Mark mark, Provision parent) => mark.Digits switch
    {
        Digits.Number when mark.Around == Around.Bracket => tongue == Tongue.English ? parent.Kind < ProvisionKind.Paragraph ? ProvisionKind.Paragraph : ProvisionKind.Point : ProvisionKind.Point,
        Digits.Number when mark.Around == Around.Brackets => parent.Kind < ProvisionKind.Paragraph || _quote == _open.Count ? ProvisionKind.Paragraph : ProvisionKind.Point,
        Digits.Number when tongue == Tongue.German => parent.Kind is ProvisionKind.Paragraph or ProvisionKind.Section or ProvisionKind.Article ? ProvisionKind.Point : byNumbers ? ProvisionKind.Clause : ProvisionKind.Paragraph,
        Digits.Number => byNumbers && parent.Kind <= ProvisionKind.Subchapter ? ProvisionKind.Clause : tongue == Tongue.Polish || parent.Kind < ProvisionKind.Paragraph || _quote == _open.Count ? ProvisionKind.Paragraph : ProvisionKind.Point,
        Digits.Letter => ProvisionKind.Letter,
        _ => ProvisionKind.Item,
    };

    // ---- The stack

    private bool Push(ProvisionKind kind, Mark mark, Lead lead)
    {
        if (_open.Count > MostDepth) return false;
        var parent = _open[^1];
        if (lead.Inline is null) parent.DropInline(mark);
        var unit = new Provision(tree, kind, mark.Number) { IsInline = lead.Inline is not null, Mark = mark, Parent = parent == _root ? null : parent, FirstBlock = lead.Block, Start = mark.Start, Quote = _number, Left = lead.Left, AnnouncesAct = _wasAnnouncement && kind == ProvisionKind.Annex };
        parent.Add(unit);
        _open.Add(unit);
        if (_quote > 0) _quoteFirst ??= unit;
        return true;
    }

    private void Pop()
    {
        (_open[^1].LastBlock, _open[^1].End) = _end;
        _open.RemoveAt(_open.Count - 1);
    }

    private void PopTo(int count)
    {
        while (_open.Count > count) Pop();
    }
}
