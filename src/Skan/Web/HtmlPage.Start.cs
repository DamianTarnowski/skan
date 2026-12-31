using System.Globalization;
using Skan.Reading;

namespace Skan.Web;

internal sealed partial class HtmlPage
{
    private void Start(HtmlTokens token)
    {
        var tag = token.Tag;
        var drawing = _counts[(int)HtmlTag.Svg] > 0;
        var empty = Book is not null && token.SelfClosing;
        if (empty && HtmlTags.Traits(tag).HasFlag(HtmlTraits.Raw)) return;
        switch (tag)
        {
            case HtmlTag.Html:
                if (token[HtmlAttribute.Lang] is { Length: > 0 and < 40 } language) Info = Info with { Language = language.Trim() };
                if (_count == 1)
                {
                    // Its look passes to everything. Whether it is shown is left to scripts by pages that hide themselves until they are ready.
                    _ = Look(token, ref _open[0], _open[0].Look.Size);
                    _open[0].Look.Invisible = false;
                }
                return;
            case HtmlTag.Meta: Meta(token); return;
            case HtmlTag.Base: Base(token); return;
            case HtmlTag.Head or HtmlTag.Param or HtmlTag.Source or HtmlTag.Track or HtmlTag.Col or HtmlTag.Colgroup or HtmlTag.Wbr: return;
            case HtmlTag.Link:
                // The colour behind the text may be set in a file that is not here, so white letters prove nothing.
                if (!_stylesKnown && _open[0].Look.Behind >= 0 && token.Raw(HtmlAttribute.Rel).Contains("stylesheet", StringComparison.OrdinalIgnoreCase)) _open[0].Look.Behind = HtmlLook.Unknown;
                return;
            case HtmlTag.Script or HtmlTag.Style or HtmlTag.Noframes: token.RawText(); return;
            case HtmlTag.Iframe:
                if (!token.Raw(HtmlAttribute.Srcdoc).IsWhiteSpace()) _context.Warn(WarningKind.LeftOut, "A page inside the page was left out.");
                token.RawText();
                return;
            case HtmlTag.Title: Title(token, drawing); return;
            case HtmlTag.Body:
                if (_counts[(int)HtmlTag.Body] > 0) return;
                break;
            case HtmlTag.Br: LineBreak(); return;
        }

        if (Book is not null && !empty && IsContents(token))
        {
            LeaveOut(token);
            return;
        }
        if (_count > MostOpen - 2 && (HtmlTags.Traits(tag) & (HtmlTraits.Void | HtmlTraits.Raw)) == 0 && !Nest(tag, token, empty)) return;
        Imply(tag);
        var parent = _open[_count - 1];
        if (tag is HtmlTag.Tr or HtmlTag.Td or HtmlTag.Th or HtmlTag.Thead or HtmlTag.Tbody or HtmlTag.Tfoot or HtmlTag.Caption && _counts[(int)HtmlTag.Table] == 0)
        {
            Break(); // a part of a table without a table
            return;
        }

        var element = new Element { Tag = tag, Look = parent.Look, Link = parent.Link, Muted = parent.Muted, Menu = parent.Menu, Name = tag == HtmlTag.Other ? Hash(token.Span) : 0, Math = Part(token.Span, tag, parent.Math) };
        var traits = HtmlTags.Traits(tag);
        var box = Look(token, ref element, parent.Look.Size);
        element.Block = traits.HasFlag(HtmlTraits.Block) || box.Block;
        if (element.Muted is null && Unseen(token, tag, traits, box) is { } reason)
        {
            // A menu that opens when it is touched is not hidden from anyone; text in it that is no entry still is.
            if (tag == HtmlTag.Body) { }
            else if (reason != HiddenReason.SameColour && (_counts[(int)HtmlTag.Nav] > 0 || tag == HtmlTag.Ul && _counts[(int)HtmlTag.Li] > 0)) element.Menu = true;
            else element.Muted = reason;
        }
        if (element.Math == MathPart.Note) element.Muted ??= HiddenReason.Marked;
        if (tag == HtmlTag.Body) element.Look.Invisible = false;
        var muted = element.Muted is not null && !_keep;

        if (traits.HasFlag(HtmlTraits.Void) || traits.HasFlag(HtmlTraits.Raw))
        {
            Alone(token, tag, element, muted);
            return;
        }
        if (!muted && element.Block && IsNote(token))
        {
            Flush();
            FlushMark();
            element.Note = _blocks.Count + 1;
        }
        if (_mail && !muted) StartMarked(token, ref element);
        if (!muted) Enter(token, tag, ref element, box);
        if (!muted && element.Math != MathPart.None) StartPart(token, ref _open[_count - 1], ref element);
        _counts[(int)tag]++;
        _open[_count++] = element;
        if (empty || (drawing || element.Math != MathPart.None) && token.SelfClosing) Pop();
    }

    /// <summary>
    /// Makes room at the greatest depth: what is opened there stands beside the last element and not in it. It still looks like it, so that no text comes out of hiding by lying deep.
    /// </summary>
    private bool Nest(HtmlTag tag, HtmlTokens token, bool empty)
    {
        while (_count > MostOpen - 2)
        {
            if (_open[_count - 1].Muted is not null && !_keep)
            {
                if (!empty) Beyond(tag, tag == HtmlTag.Other ? Hash(token.Span) : 0); // what ends itself has no end to wait for
                return false;
            }
            var (look, muted, dead) = (_open[_count - 1].Look, _open[_count - 1].Muted, _open[_count - 1].Dead);
            if (!dead) Beyond(_open[_count - 1].Tag, _open[_count - 1].Name);
            Pop();
            _open[_count - 1].Look = look;
            _open[_count - 1].Muted ??= muted;
        }
        return true;

        void Beyond(HtmlTag kind, uint name) => _beyond[(kind, name)] = _beyond.GetValueOrDefault((kind, name)) + 1;
    }

    private void LineBreak()
    {
        if (!_hidden.IsEmpty) _hidden.Line();
        if (_open[_count - 1].Muted is not null && !_keep) return;
        if (_counts[(int)HtmlTag.Pre] > 0) _text.Verbatim("\n"); else NewLine();
    }

    /// <summary>What an element means for the blocks.</summary>
    private void Enter(HtmlTokens token, HtmlTag tag, ref Element element, in HtmlBox box)
    {
        element.Before = _state;
        switch (tag)
        {
            case HtmlTag.Pre:
                Flush();
                break;
            case >= HtmlTag.H1 and <= HtmlTag.H6:
                Flush();
                _state.Heading = tag - HtmlTag.H1 + 1;
                break;
            case HtmlTag.Ul or HtmlTag.Ol:
                Flush();
                _lists.Push(new()
                {
                    Ordered = tag == HtmlTag.Ol && !element.Look.NoMarks,
                    Next = token.Number(HtmlAttribute.Start, 1),
                    Kind = Kind(token.Raw(HtmlAttribute.Type), box.Marks),
                });
                break;
            case HtmlTag.Li:
                Flush();
                FlushMark();
                _state = new() { Item = true, Lists = _state.Lists, Level = Math.Max(0, _lists.Count - _state.Lists - 1) };
                if (_lists.TryPeek(out var list) && list.Ordered)
                {
                    var number = token.Number(HtmlAttribute.Value, list.Next);
                    list.Next = number == int.MaxValue ? number : number + 1;
                    _state.Marker = Number(number, list.Kind) + ".";
                }
                break;
            case HtmlTag.Table:
                Flush();
                FlushMark();
                _grids.Push(new(_blocks.Count));
                break;
            case HtmlTag.Tr:
                _grids.Peek().StartRow();
                break;
            case HtmlTag.Td or HtmlTag.Th:
                Flush();
                _grids.Peek().StartCell(tag == HtmlTag.Th, Math.Clamp(token.Number(HtmlAttribute.Colspan, 1), 1, 1_000), token.Number(HtmlAttribute.Rowspan, 1), _blocks.Count, _context);
                _state = new() { Lists = _lists.Count };
                break;
            case HtmlTag.Thead or HtmlTag.Tbody or HtmlTag.Tfoot:
                _grids.Peek().StartGroup(_context);
                break;
            case HtmlTag.Caption:
                Flush();
                _grids.Peek().StartCaption(_blocks.Count);
                break;
            case HtmlTag.Option: _text.Space(); break;
            case HtmlTag.Q: _text.Append("\"", element.Look.Text, element.Link); break;
            default:
                if (element.Block) Break();
                break;
        }
    }

    /// <summary>Elements without content, and those whose content is only characters.</summary>
    private void Alone(HtmlTokens token, HtmlTag tag, in Element element, bool muted)
    {
        switch (tag)
        {
            case HtmlTag.Hr:
                if (!muted) Flush();
                break;
            case HtmlTag.Img:
                Image(token, element);
                break;
            case HtmlTag.Input:
                if (token.Raw(HtmlAttribute.Type).Trim() is var type && (type.IsEmpty || type is "text" or "submit" or "button" or "email" or "tel" or "number" or "date" or "url" or "search") && token[HtmlAttribute.Value] is { Length: > 0 } value)
                    Shown(value, element, muted);
                break;
            case HtmlTag.Textarea or HtmlTag.Xmp or HtmlTag.Plaintext:
                var text = token.RawText();
                if (!muted) Flush();
                if (tag == HtmlTag.Textarea) text = HtmlEntities.Decode(text);
                if ((element.Muted ?? element.Look.Hidden) is { } unseen)
                {
                    Hide(text, unseen);
                    if (!_keep) break;
                }
                _text.Verbatim(text.TrimStart("\r\n"));
                Flush(code: tag != HtmlTag.Textarea);
                break;
        }
    }

    private void Shown(string text, in Element element, bool muted)
    {
        if ((element.Muted ?? element.Look.Hidden) is { } reason) Hide(" " + text + " ", reason);
        if (muted || element.Look.Hidden is not null && !_keep) return;
        _text.Space();
        _text.Append(text, element.Look.Text, element.Link);
        _text.Space();
    }

    private void Image(HtmlTokens token, in Element element)
    {
        var description = token[HtmlAttribute.Alt]?.Trim();
        if (string.IsNullOrEmpty(description)) description = null;
        int width = token.Number(HtmlAttribute.Width, -1), height = token.Number(HtmlAttribute.Height, -1);
        // A picture of one point counts who opened the mail; if it says something, nobody sees it.
        if ((element.Muted ?? (element.Look.Invisible ? HiddenReason.Marked : width is 0 or 1 || height is 0 or 1 ? HiddenReason.TooSmall : null)) is { } reason)
        {
            if (description is not null) Hide(" " + description + " ", reason);
            if (!_keep || description is null) return;
        }
        if (description is { Length: <= 8 } sign && !sign.AsSpan().ContainsAnyInRange('0', 'z') && new StringInfo(sign).LengthInTextElements == 1)
        {
            _text.Append(sign, element.Look.Text, element.Link); // a smiley drawn as a picture
            return;
        }
        if (description is not null) _context.Characters(description.Length);
        var picture = new Picture { Description = description, PixelWidth = width > 1 ? width : null, PixelHeight = height > 1 ? height : null };
        if (token.Raw(HtmlAttribute.Src).Length > (Book is null ? 5 : 0)) picture = WithData(picture, token[HtmlAttribute.Src]!.Trim());
        else if (Book is not null && (token[HtmlAttribute.XlinkHref] ?? token[HtmlAttribute.Href]) is { } drawn) picture = WithData(picture, drawn.Trim()); // a cover, mostly: a drawing around a picture
        _pictures.Add(picture);
    }

    private Picture WithData(Picture picture, string source)
    {
        if (source.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) && _attached is not null)
        {
            var (type, data) = _attached(Uri.UnescapeDataString(source[4..]));
            return data.IsEmpty || !_context.Options.PictureData ? picture : picture with { ContentType = type, Data = data };
        }
        if (Book is not null && !source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return Book.Picture(picture, source);
        var comma = source.IndexOf(',');
        if (!_context.Options.PictureData || comma < 5 || !source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return picture;
        var head = source.AsSpan(5, comma - 5);
        if (!head.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return picture;
        _context.Unpacked(source.Length);
        var bytes = new byte[(source.Length - comma) / 4 * 3 + 3];
        var body = Uri.UnescapeDataString(source.AsSpan(comma + 1));
        if (!Convert.TryFromBase64String(body, bytes, out var length)) return picture;
        return picture with { ContentType = head[..^7].Length > 0 && head.IndexOf(';') is > 0 and var end ? head[..end].ToString() : null, Data = bytes.AsMemory(0, length) };
    }

    /// <summary>Ends elements whose end tag may be missing: a new item ends the one before it.</summary>
    private void Imply(HtmlTag tag)
    {
        if (HtmlTags.Traits(tag).HasFlag(HtmlTraits.EndsParagraph) && _counts[(int)HtmlTag.P] > 0) Close(HtmlTag.P);
        switch (tag)
        {
            case HtmlTag.Li: Close(HtmlTag.Li, HtmlTag.Li, HtmlTag.Ul, HtmlTag.Ol); break;
            case HtmlTag.Dt or HtmlTag.Dd: Close(HtmlTag.Dt, HtmlTag.Dd, HtmlTag.Dl); break;
            case HtmlTag.Option: Close(HtmlTag.Option, HtmlTag.Option, HtmlTag.Select); break;
            case HtmlTag.A: End(HtmlTag.A); break;
            case >= HtmlTag.H1 and <= HtmlTag.H6: if (_open[_count - 1].Tag is >= HtmlTag.H1 and <= HtmlTag.H6) Pop(); break;
            case HtmlTag.Caption or HtmlTag.Thead or HtmlTag.Tbody or HtmlTag.Tfoot: Back(false, false); break;
            case HtmlTag.Tr: Back(true, false); break;
            case HtmlTag.Td or HtmlTag.Th:
                Back(true, true);
                if (_counts[(int)HtmlTag.Table] > 0 && _open[_count - 1] is { Tag: not HtmlTag.Tr } above)
                {
                    if (above.Muted is null || _keep) _grids.Peek().StartRow();
                    _counts[(int)HtmlTag.Tr]++;
                    _open[_count++] = above with { Tag = HtmlTag.Tr, Block = false, Own = 0 };
                }
                break;
        }
    }

    /// <summary>Closes the nearest of two elements unless another one stands in between.</summary>
    private void Close(HtmlTag tag, HtmlTag other = HtmlTag.Table, HtmlTag wall = HtmlTag.Table, HtmlTag wall2 = HtmlTag.Table)
    {
        if (other == HtmlTag.Table) other = tag;
        if (_counts[(int)tag] == 0 && _counts[(int)other] == 0) return;
        for (var i = _count - 1; i > 0; i--)
        {
            var at = _open[i].Tag;
            if (_open[i].Dead) continue;
            if (at == tag || at == other)
            {
                while (_count > i) Pop();
                return;
            }
            if (at == wall || at == wall2 || at is HtmlTag.Table or HtmlTag.Td or HtmlTag.Th or HtmlTag.Caption or HtmlTag.Button) break;
        }
        _context.Work(_count / 8);
    }

    private void End(HtmlTag tag)
    {
        if (_counts[(int)tag] == 0) return;
        for (var i = _count - 1; i > 0; i--)
        {
            if (_open[i].Dead) continue;
            if (_open[i].Tag == tag)
            {
                _context.Work((_count - i) / 8);
                if (i == _count - 1) Pop(); else Kill(i);
                return;
            }
            if (_open[i].Tag is HtmlTag.Table or HtmlTag.Td or HtmlTag.Th) return;
        }
    }

    /// <summary>Goes back to the open table, to its group of rows, or to its row.</summary>
    private void Back(bool toGroup, bool toRow)
    {
        if (_counts[(int)HtmlTag.Table] == 0) return;
        while (_count > 1)
        {
            var tag = _open[_count - 1] is { Dead: false } top ? top.Tag : HtmlTag.Other;
            if (tag == HtmlTag.Table || toGroup && tag is HtmlTag.Thead or HtmlTag.Tbody or HtmlTag.Tfoot || toRow && tag == HtmlTag.Tr) return;
            Pop();
        }
    }

    private HtmlBox Look(HtmlTokens token, ref Element element, float parentSize)
    {
        ref var look = ref element.Look;
        var before = look.Text;
        var around = look.Colour;
        switch (element.Tag)
        {
            case HtmlTag.B or HtmlTag.Strong: look.Text |= TextStyle.Bold; break;
            case HtmlTag.I or HtmlTag.Em: look.Text |= TextStyle.Italic; break;
            case HtmlTag.Del: look.Text |= TextStyle.Strikethrough; break;
            case HtmlTag.Code: look.Text |= TextStyle.Code; break;
            case HtmlTag.Sup: look.Text |= TextStyle.Superscript; break;
            case HtmlTag.Sub: look.Text |= TextStyle.Subscript; break;
            case HtmlTag.A when token.Has(HtmlAttribute.Href):
                element.Link = Address(token);
                look.Colour = 0x0000EE; // links do not take the colour of the text around them
                if (Book is not null && Says(token, "noteref")) look.Text |= TextStyle.Superscript;
                break;
            case HtmlTag.Font when token.Has(HtmlAttribute.Color):
                look.Colour = Colour(token[HtmlAttribute.Color], look.Colour);
                break;
            case HtmlTag.Body when token.Has(HtmlAttribute.Text):
                look.Colour = Colour(token[HtmlAttribute.Text], look.Colour);
                break;
            case HtmlTag.Table: look.KeepsSpaces = look.KeepsLines = false; break;
            case HtmlTag.Button or HtmlTag.Input or HtmlTag.Select or HtmlTag.Textarea: (look.Behind, look.Size) = (HtmlLook.Unknown, 13); break;
        }
        if (token.Has(HtmlAttribute.Bgcolor)) look.Behind = Colour(token[HtmlAttribute.Bgcolor], look.Behind);
        if (token.Has(HtmlAttribute.Background)) look.Behind = HtmlLook.Unknown;

        var box = HtmlBox.Start with { Around = around };
        var css = token[HtmlAttribute.Style] is { } written ? HtmlStyleSheet.Plain(written) : "";
        // What is said to be important counts over everything that is not, wherever it stands.
        for (var important = false; ; important = true)
        {
            if (!_sheet.IsEmpty) Rules(token, ref box, ref look, parentSize, important);
            if (css.Length > 0)
            {
                _context.Work(1 + css.Length / 16);
                box.Read(css, ref look, parentSize, important);
            }
            if (important || !_sheet.Insists && !css.Contains('!')) break;
        }
        element.Own = look.Text & ~before;
        return box;
    }

    private void Rules(HtmlTokens token, ref HtmlBox box, ref HtmlLook look, float parentSize, bool important)
    {
        Span<char> selector = stackalloc char[256];
        var name = token.Span;
        if (name.Length > 40) name = name[..40];
        var length = name.ToLowerInvariant(selector);
        _sheet.Apply(selector[..length], ref box, ref look, parentSize, important, _context);
        for (var pass = 0; pass < 2; pass++)
        {
            var words = token.Raw(pass == 0 ? HtmlAttribute.Class : HtmlAttribute.Id);
            if (words.Contains('&')) words = HtmlEntities.Decode(words, attribute: true);
            foreach (var range in words.SplitAny(" \t\r\n\f"))
            {
                var word = words[range];
                if (word.IsEmpty || word.Length > 200) continue;
                _context.Work();
                selector[length] = pass == 0 ? '.' : '#';
                word.CopyTo(selector[(length + 1)..]);
                _sheet.Apply(selector.Slice(length, word.Length + 1), ref box, ref look, parentSize, important, _context);
                _sheet.Apply(selector[..(length + word.Length + 1)], ref box, ref look, parentSize, important, _context);
            }
        }
    }

    private static int Colour(string? value, int otherwise) => value is null ? otherwise : HtmlColours.Read(value.ToLowerInvariant(), otherwise, otherwise);

    private HiddenReason? Unseen(HtmlTokens token, HtmlTag tag, HtmlTraits traits, in HtmlBox box)
    {
        if (token.Has(HtmlAttribute.Hidden) || traits.HasFlag(HtmlTraits.Unseen) || tag == HtmlTag.Dialog && !token.Has(HtmlAttribute.Open) || tag == HtmlTag.Noscript && !_mail) return HiddenReason.Marked;
        return box.Hidden;
    }

    private string? Address(HtmlTokens token)
    {
        var raw = token.Raw(HtmlAttribute.Href).Trim();
        if (raw.IsEmpty || raw[0] == '#') return null;
        var address = HtmlEntities.Decode(raw, attribute: true).Trim();
        if (address.AsSpan().ContainsAny('\t', '\n', '\r')) address = address.ReplaceLineEndings("").Replace("\t", "");
        if (IsAllowed(address)) return address;
        if (_base is null || address.Length > LongestBase || !Uri.TryCreate(_base, address, out var whole) || whole.Scheme is not ("http" or "https")) return null;
        _context.Held(whole.AbsoluteUri.Length * 2L); // a long base is written out for every short link
        return whole.AbsoluteUri;
    }

    private static bool IsAllowed(string address) =>
        address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

    private void Base(HtmlTokens token)
    {
        if (_base is null && token[HtmlAttribute.Href]?.Trim() is { Length: <= LongestBase } address && IsAllowed(address) && Uri.TryCreate(address, UriKind.Absolute, out var found) && found.Scheme != "mailto") _base = found;
    }

    private void Title(HtmlTokens token, bool drawing)
    {
        var text = new InlineText();
        text.Append(HtmlEntities.Decode(token.RawText()));
        var title = text.Take().Text.Replace('\n', ' ');
        if (title.Length == 0) return;
        _context.Characters(title.Length);
        if (!drawing) { if (Info.Title is null) Info = Info with { Title = title }; }
        else
        {
            var unseen = _open[_count - 1].Muted ?? (_open[_count - 1].Look.Invisible ? HiddenReason.Marked : null);
            if (unseen is { } reason) Hide(" " + title + " ", reason);
            if (unseen is null || _keep) _pictures.Add(new() { Description = title }); // what a drawing says about itself
        }
    }

    private void Meta(HtmlTokens token)
    {
        if (token[HtmlAttribute.Content]?.Trim() is not { Length: > 0 and < 10_000 } content) return;
        var name = token[HtmlAttribute.Name] ?? token[HtmlAttribute.Property] ?? "";
        switch (name.Trim().ToLowerInvariant())
        {
            case "author" or "dc.creator" or "dcterms.creator": Info = Info with { Author = Info.Author ?? content }; break;
            case "description" or "dc.description" or "og:description": Info = Info with { Subject = Info.Subject ?? content }; break;
            case "keywords": Info = Info with { Keywords = Info.Keywords ?? content }; break;
            case "generator": Info = Info with { Producer = Info.Producer ?? content }; break;
            case "og:title" or "dc.title": Info = Info with { Title = Info.Title ?? content }; break;
            case "article:published_time" or "date" or "dcterms.created": Info = Info with { Created = Info.Created ?? Date(content) }; break;
            case "article:modified_time" or "last-modified" or "dcterms.modified": Info = Info with { Modified = Info.Modified ?? Date(content) }; break;
        }
    }

    private static DateTimeOffset? Date(string text) =>
        DateTimeOffset.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.fffzzz", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    private static char Kind(ReadOnlySpan<char> type, string? marks) => type is "a" or "A" or "i" or "I" ? type[0]
        : marks is null ? '1'
        : marks.Contains("lower-alpha", StringComparison.Ordinal) || marks.Contains("lower-latin", StringComparison.Ordinal) ? 'a'
        : marks.Contains("upper-alpha", StringComparison.Ordinal) || marks.Contains("upper-latin", StringComparison.Ordinal) ? 'A'
        : marks.Contains("lower-roman", StringComparison.Ordinal) ? 'i' : marks.Contains("upper-roman", StringComparison.Ordinal) ? 'I' : '1';

    private static string Number(int number, char kind)
    {
        if (kind == '1' || number <= 0 || kind is 'i' or 'I' && number > 3_999) return number.ToString(CultureInfo.InvariantCulture);
        var text = "";
        if (kind is 'a' or 'A')
            for (var rest = number; rest > 0; rest = (rest - 1) / 26) text = (char)('a' + (rest - 1) % 26) + text;
        else
            foreach (var (value, letters) in (ReadOnlySpan<(int, string)>)[(1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")])
                for (; number >= value; number -= value) text += letters;
        return kind is 'A' or 'I' ? text.ToUpperInvariant() : text;
    }
}
