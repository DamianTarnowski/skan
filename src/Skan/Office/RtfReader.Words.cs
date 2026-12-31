using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Office;

internal sealed partial class RtfReader
{
    private void Word(ReadOnlySpan<char> name, int? number)
    {
        // Letters wait only while nothing comes between them, and most words change what they depend on.
        Flush();
        var on = number != 0;
        ref var look = ref _group.Look;
        ref var paragraph = ref _group.Paragraph;
        switch (name)
        {
            case "u": Unicode(number ?? 0); break;
            case "uc": _group.Skip = Math.Clamp(number ?? 1, 0, 10); break;
            case "upr": _tokens.SkipOld(); break;
            case "ud": break;
            case "bin": if (_group.Kind == Kind.Bytes) Raw(_tokens.Bytes); break;

            // The character sets.
            case "ansi": _head.Standard = Charsets.Page(1252)!; break;
            case "mac": _head.Standard = Charsets.Page(10000) ?? _head.Standard; break;
            case "pc": _head.Standard = Charsets.Page(437) ?? _head.Standard; break;
            case "pca": _head.Standard = Charsets.Page(850) ?? _head.Standard; break;
            case "ansicpg": _head.Standard = Charsets.Page(number ?? 0) ?? _head.Standard; break;
            case "deff": _usualFont = _group.Font = number ?? 0; break;
            case "deflang": _info = _info with { Language = Languages.Name(number ?? 0) ?? _info.Language }; break;

            // The tables in front.
            case "fonttbl": (_group.Kind, _group.Then) = (Kind.Fonts, Then.Font); break;
            case "falt" or "panose" or "fontemb" or "fname" when _group.Kind == Kind.Fonts: Skip(); break;
            case "fcharset": if (_group.Kind == Kind.Fonts) _head.Charset(number ?? 0); break;
            case "cpg": if (_group.Kind == Kind.Fonts) _head.Page(number ?? 0); break;
            case "colortbl": _group.Kind = Kind.Colours; break;
            case "red" or "green" or "blue": if (_group.Kind == Kind.Colours) _head.Colour(name, number ?? 0); break;
            case "stylesheet": _group.Kind = Kind.Styles; break;
            case "cs" or "ds" or "ts" or "tsrowd": _style = -1; break; // styles of letters, sections and tables, which have numbers of their own
            case "sbasedon": _below = number; break;
            case "listtable" or "listoverridetable" or "info": _group.Kind = Kind.Silent; break;
            case "list": if (Fresh(Then.List)) { _head.StartList(); _listId = 0; } break;
            case "listlevel": if (Fresh(Then.Level)) (_listStart, _listKind, _levelText, _restarts, _legal) = (1, 0, "", true, false); break;
            case "levelnfc" or "levelnfcn": _listKind = number ?? 0; break;
            case "levelstartat":
                _listStart = number ?? 1;
                if (_starts is [.., var last]) _starts[^1] = last with { Start = _listStart };
                break;
            case "levelnorestart": _restarts = !on; break;
            case "levellegal": _legal = on; break;
            case "leveltext": Value(Then.LevelText); break;
            case "listid": _listId = number ?? 0; break;
            case "listoverride": if (Fresh(Then.Override)) (_override, _starts) = (0, []); break;
            case "lfolevel": if (_starts.Count < 9) _starts.Add((_starts.Count, -1)); break;
            case "ls":
                paragraph.List = number ?? 0;
                _override = number ?? 0;
                break;
            case "ilvl": paragraph.Level = Math.Clamp(number ?? 0, 0, 8); break;
            case "listtext" or "pntext": Value(Then.Mark); break;

            // What the file says about itself.
            case "title": Value(Then.Title); break;
            case "author": Value(Then.Author); break;
            case "subject": Value(Then.Subject); break;
            case "doccomm": Value(Then.Remark); break;
            case "keywords": Value(Then.Keywords); break;
            case "generator": Value(Then.Producer); break;
            case "creatim" or "revtim":
                _group.Then = name is "creatim" ? Then.Created : Then.Modified;
                _year = _month = _day = _hour = _minute = 0;
                break;
            case "yr": _year = number ?? 0; break;
            case "mo": _month = number ?? 0; break;
            case "dy": _day = number ?? 0; break;
            case "hr": _hour = number ?? 0; break;
            case "min": _minute = number ?? 0; break;

            // How letters look.
            case "f":
                if (_group.Kind == Kind.Fonts) _head.StartFont(number ?? 0);
                _group.Font = number ?? 0;
                break;
            case "plain": (look, _group.Font, _group.Deleted, _group.Tracked) = (default, _usualFont, false, default); break;
            case "b": look.Bold = on; break;
            case "i": look.Italic = on; break;
            case "strike" or "striked": look.Strike = on; break;
            case "super": look.Raised = on ? TextStyle.Superscript : null; break;
            case "sub": look.Raised = on ? TextStyle.Subscript : null; break;
            case "nosupersub": look.Raised = null; break;
            // Half points. Less than two points is a matter of setting, and not of meaning.
            case "up": look.Raised = number is null or >= 4 ? TextStyle.Superscript : null; break;
            case "dn": look.Raised = number is null or >= 4 ? TextStyle.Subscript : null; break;
            case "v": look.Hidden = on; break;
            case "fs": look.Size = (number ?? 24) / 2.0; break;
            case "cf": look.Colour = _head.ColourOf(number ?? 0); break;
            case "cb" or "chcbpat" or "highlight": look.Behind = _head.ColourOf(number ?? 0); break;
            case "chshdng": if (number > 0) look.Behind = Look.Unknown; break;
            case "deleted": (_group.Deleted, _group.Tracked.MovedOut) = (on, false); break;
            case "mvf": _group.Deleted = _group.Tracked.MovedOut = on; break;
            case "revised": _group.Tracked.PutIn = on; break;
            case "mvt": _group.Tracked.MovedIn = on; break;
            case "revauth": _group.Tracked.PutBy = number ?? 0; break;
            case "revdttm": _group.Tracked.PutAt = number ?? 0; break;
            case "revauthdel": _group.Tracked.GoneBy = number ?? 0; break;
            case "revdttmdel": _group.Tracked.GoneAt = number ?? 0; break;
            case "mvauth": _group.Tracked.MovedBy = number ?? 0; break;
            case "mvdate": _group.Tracked.MovedAt = number ?? 0; break;
            case "revtbl": Value(Then.Authors); break;

            // Paragraphs.
            case "pard":
                paragraph = default;
                break;
            case "s": paragraph.Style = number ?? 0; _style = number ?? 0; break;
            case "outlinelevel": paragraph.Outline = _outline = number ?? 9; break;
            case "cbpat": paragraph.Behind = _head.ColourOf(number ?? 0); break;
            case "shading": if (number > 0) paragraph.Behind = Look.Unknown; break;
            case "intbl": paragraph.InTable = true; break;
            case "itap": (paragraph.Depth, paragraph.InTable) = (number ?? 0, number > 0); break;
            case "par": Paragraph(); break;
            case "sect": if (_group.Kind == Kind.Text) _group.Story.End(paragraph); break;
            case "page":
                _group.Story.Floating = false;
                if (_group.Kind == Kind.Text) _group.Story.End(paragraph);
                break;
            case "column": Say(" "); break;
            case "line" or "lbr" or "softline": if (_group.Kind == Kind.Text) Say("\n"); break;

            // Tables.
            case "trowd": _group.Story.StartRow(_group.Inner); break;
            case "trleft": _group.Story.LeftEdge(_group.Inner, Place(number)); break;
            case "trhdr": _group.Story.HeaderRow(_group.Inner); break;
            case "cellx": _group.Story.RightEdge(_group.Inner, Place(number)); break;
            case "clmrg": _group.Story.Merge(_group.Inner, EdgeRow.WithBefore); break;
            case "clvmrg": _group.Story.Merge(_group.Inner, EdgeRow.WithAbove); break;
            case "cell": if (_group.Kind == Kind.Text) _group.Story.EndCell(paragraph, false); break;
            case "row": if (_group.Kind == Kind.Text) _group.Story.EndRow(paragraph, false); break;
            case "nestcell": if (_group.Kind == Kind.Text) _group.Story.EndCell(paragraph, true); break;
            case "nestrow": if (_group.Kind == Kind.Text) _group.Story.EndRow(paragraph, true); break;
            case "nesttableprops": _group.Inner = true; break;

            // Characters.
            case "tab": Say(_group.Kind == Kind.Text ? "\t" : " "); break;
            case "lquote": Say("‘"); break;
            case "rquote": Say("’"); break;
            case "ldblquote": Say("“"); break;
            case "rdblquote": Say("”"); break;
            case "bullet": Say("•"); break;
            case "endash": Say("–"); break;
            case "emdash": Say("—"); break;
            case "emspace" or "enspace" or "qmspace": Say(" "); break;
            case "zwj": Say("\u200D"); break;
            case "zwnj": Say("\u200C"); break;

            // Fields.
            case "field":
                if (_group.Kind is not (Kind.Text or Kind.Value)) break;
                _group.Field = new() { Kind = _group.Kind, Value = _group.Value, Link = _group.Link };
                _group.Kind = Kind.Silent;
                break;
            case "fldinst": if (_group.Field is not null) Value(Then.Code); else Skip(); break;
            case "fldrslt" when _group.Field is { Said: true }: Skip(); break;
            case "fldrslt": if (_group.Field is { } field) (_group.Kind, _group.Value, _group.Link) = (field.Kind, field.Value, field.Link); break;
            case "ffres": if (_group.Field is not null) _group.Field.Now = number ?? 0; break;
            case "ffdefres": if (_group.Field is not null) _group.Field.First = number ?? 0; break;

            // Notes and what is printed on every page.
            case "chftn": Reference(); break;
            case "footnote": Note(); break;
            case "header" or "headerl" or "headerr" or "headerf": Printed(BlockRole.PageHeader); break;
            case "footer" or "footerl" or "footerr" or "footerf": Printed(BlockRole.PageFooter); break;
            case "annotation":
                if (_group.Kind != Kind.Text) { Skip(); break; }
                if (_tracks)
                {
                    _remark = new() { Id = "#" + ListNumbers.Plain(++_remarks), Author = _writer };
                    _context.Held(300);
                    if (!_group.Deleted) _group.Story.Comment(MarkKind.Here, _remark.Id!);
                    _comments.Add(new Trace([]) { Role = BlockRole.Comment, Remark = _remark });
                }
                _writer = null;
                Aside(new(_context, _head, _comments, BlockRole.Comment), Then.Comment);
                break;
            case "atnauthor": Value(Then.Writer); break;
            case "atndate": Value(Then.Written); break;
            case "atnref": Value(Then.Range); break;
            case "atrfstart": if (_tracks && _group.Kind == Kind.Text) Value(Then.RangeStart); else Skip(); break;
            case "atrfend": if (_tracks && _group.Kind == Kind.Text) Value(Then.RangeEnd); else Skip(); break;

            // Pictures, shapes and objects.
            case "shppict": _drawnTwice = true; break;
            case "nonshppict":
                if (_drawnTwice) Skip(); // the same picture for programs of old
                _drawnTwice = false;
                break;
            case "pict": (_group.Kind, _group.Then, _group.Drawn) = (Kind.Bytes, Then.Picture, new()); break;
            case "pngblip": Kindly("image/png"); break;
            case "jpegblip": Kindly("image/jpeg"); break;
            case "emfblip": Kindly("image/emf"); break;
            case "wmetafile": Kindly("image/wmf"); break;
            case "shp":
                if (_group.Kind is not (Kind.Text or Kind.Silent)) { Skip(); break; }
                _group.Story.Floating = true;
                (_group.Kind, _group.Then, _group.Drawn) = (Kind.Silent, Then.Shape, new());
                break;
            case "do":
                _group.Story.Floating = true;
                (_group.Kind, _group.Drawn) = (Kind.Silent, new());
                break;
            case "shpinst" or "shpgrp": break;
            case "shptxt" or "dptxbxtext":
                if (_group.Drawn is null) break;
                _group.Drawn.HasText = true;
                Aside(new(_context, _head, _group.Story.After, _group.Story.Role) { Paper = null }, Then.Box);
                break;
            case "picprop": _group.Kind = Kind.Silent; break;
            case "sp": break;
            case "sn": Value(Then.Name); break;
            case "sv": Value(Then.Property); break;
            case "background": // a picture or a colour behind all pages
                _main.Paper = null;
                Skip();
                break;
            case "object": (_group.Kind, _group.Then, _group.Drawn) = (Kind.Silent, Then.Object, new()); break;
            case "objdata": if (_group.Drawn is not null) _group.Kind = Kind.Bytes; else Skip(); break;
            case "result": if (_group.Kind == Kind.Silent) _group.Kind = Kind.Text; break;

            // Groups whose text is not a part of the document although they do not all say so.
            case "shprslt" or "nonesttables" or "filetbl" or "rsidtbl" or "listpicture" or "levelnumbers" or "listname" or "liststylename" or "pn" or "pnseclvl" or "xe" or "tc" or "tcn" or "rxe" or "txe" or "bkmkstart" or "bkmkend"
                or "atnid" or "atntime" or "atnicn" or "atnparent" or "ftnsep" or "ftnsepc" or "ftncn" or "aftnsep" or "aftnsepc" or "aftncn" or "objname" or "objclass" or "objsect" or "objalias" or "objtopic"
                or "objitem" or "datafield" or "template" or "operator" or "company" or "manager" or "category" or "comment" or "hlinkbase" or "userprops" or "private" or "themedata" or "colorschememapping" or "latentstyles" or "datastore" or "xmlnstbl" or "mmathPict"
                or "ffname" or "ffdeftext" or "ffformat" or "ffhelptext" or "ffstattext" or "ffentrymcr" or "ffexitmcr" or "ffl" or "blipuid" or "keycode" or "nextfile" or "passwordhash" or "wgrffmtfilter" or "mailmerge" or "docvar" or "pgptbl" or "sxe" or "macpict":
                Skip();
                break;
            case "formfield" or "moMath" or "moMathPara" or "mmath" or "moMathParaPr": break;
            default:
                if (name.Length > 1 && name[0] == 'm' && Equation(name)) break;
                if (_group.Unknown) Skip();
                break;
        }
    }

    /// <summary>Leaves out the rest of the group, but never of the whole document, where such a word has lost its braces.</summary>
    private void Skip()
    {
        if (!_group.Root) _tokens.Skip();
    }

    private static int Place(int? number) => Math.Clamp(number ?? 0, -1_000_000, 1_000_000);

    /// <summary>Starts an entry of a table in front, when the group is one.</summary>
    private bool Fresh(Then then)
    {
        if (_group.Kind != Kind.Silent || _group.Then != Then.Nothing) return false;
        _group.Then = then;
        return true;
    }

    /// <summary>Collects the text of this group as a value.</summary>
    private void Value(Then then) => (_group.Kind, _group.Then, _group.Value) = (Kind.Value, then, new());

    /// <summary>The type of the picture that is being read.</summary>
    private void Kindly(string type)
    {
        if (_group is { Kind: Kind.Bytes, Drawn: { } picture }) picture.Type = type;
    }

    /// <summary>Puts the text of this group elsewhere. It looks like nothing around it.</summary>
    private void Aside(RtfStory story, Then then)
    {
        (_group.Kind, _group.Then, _group.Story, _group.Look, _group.Paragraph) = (Kind.Text, then, story, default, default);
        (_group.Link, _group.Value, _group.Field, _group.Drawn, _group.Deleted, _group.Inner, _group.Font, _group.Tracked) = (null, null, null, null, false, false, _usualFont, default);
    }

    private void Printed(BlockRole role)
    {
        if (_group.Kind == Kind.Text) Aside(new(_context, _head, [], role), Then.Header); else Skip();
    }

    /// <summary>The number of a note in the text. Whether it is a footnote or an endnote stands only in the note, which follows.</summary>
    private void Reference()
    {
        if (_group.Kind != Kind.Text || _group.Story.Role == BlockRole.Footnote || _group.Deleted) return;
        var rest = _tokens.Rest;
        rest = rest[..Math.Min(rest.Length, 1_000)];
        var note = rest.IndexOf("\\footnote"u8);
        if (note < 0) return;
        _number = rest[(note + 9)..].TrimStart(" \r\n"u8).StartsWith("\\ftnalt"u8) ? ListNumbers.Roman(++_endnote) : ListNumbers.Plain(++_footnote);
        if (_group.Look.Hidden != true) _group.Story.Number(_number, false, Revised(false));
    }

    private void Note()
    {
        if (_group.Kind != Kind.Text || _group.Deleted || _group.Story.Role == BlockRole.Footnote) { Skip(); return; }
        var end = _tokens.Rest.TrimStart(" \r\n"u8).StartsWith("\\ftnalt"u8);
        Aside(new(_context, _head, end ? _endnotes : _footnotes, BlockRole.Footnote), Then.Note);
    }

    /// <summary>Does what the end of a group means. The group around it is the current one again.</summary>
    private void End(in Group closed)
    {
        var text = closed.Value?.ToString() ?? "";
        var trimmed = text.Trim();
        var said = trimmed.Length > 0 ? trimmed : null;
        switch (closed.Then)
        {
            case Then.Font: _head.EndFont(); break;
            case Then.Style:
                if (_style >= 0) _head.AddStyle(_style, trimmed.TrimEnd(';').TrimEnd(), _outline, closed.Look.Style, _below);
                break;
            case Then.LevelText: _levelText = text; break;
            case Then.Level when _group.Then == Then.List: _head.EndLevel(_listKind, _listStart, _levelText, _restarts, _legal); break;
            case Then.List: _head.EndList(_listId); break;
            case Then.Override:
                var list = ListNumbers.Plain(_override);
                _head.Numbering.Add(list, ListNumbers.Plain(_listId));
                foreach (var (level, start) in _starts) if (start >= 0) _head.Numbering.Start(list, level, start);
                _starts = [];
                break;
            case Then.Mark:
                if (_group is { Kind: Kind.Text, Deleted: false }) _group.Story.Mark(text);
                break;

            case Then.Authors: _authors = text.Split(';', StringSplitOptions.TrimEntries); break;
            case Then.Writer: _writer = said; break;
            case Then.Written when _remark is not null && int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var written): _remark.Date = Revision.When(written); break;
            case Then.Range when _remark is not null: _remark.Range = said; break;
            case Then.RangeStart or Then.RangeEnd when said is not null: _group.Story.Comment(closed.Then == Then.RangeStart ? MarkKind.From : MarkKind.To, said); break;
            case Then.Written or Then.Range or Then.RangeStart or Then.RangeEnd: break;

            case Then.Title: _info = _info with { Title = said ?? _info.Title }; break;
            case Then.Author: _info = _info with { Author = said ?? _info.Author }; break;
            case Then.Subject: _info = _info with { Subject = said ?? _info.Subject }; break;
            case Then.Remark: _info = _info with { Subject = _info.Subject ?? said }; break;
            case Then.Keywords: _info = _info with { Keywords = said ?? _info.Keywords }; break;
            case Then.Producer: _info = _info with { Producer = trimmed.TrimEnd(';') is { Length: > 0 } producer ? producer : _info.Producer }; break;
            case Then.Created: _info = _info with { Created = Date() ?? _info.Created }; break;
            case Then.Modified: _info = _info with { Modified = Date() ?? _info.Modified }; break;

            case Then.Code when closed.Field is { } field:
                if (text.Length <= LongestCode) field.Link = Links.OfField(text) ?? field.Link;
                if (trimmed.StartsWith("FORMCHECKBOX", StringComparison.OrdinalIgnoreCase) && field.Kind == Kind.Text)
                    _group.Story.Put((field.Now == 25 ? field.First : field.Now) == 1 ? "☒" : "☐", _group.Look, null, _group.Paragraph);
                if (trimmed.StartsWith("SYMBOL ", StringComparison.OrdinalIgnoreCase) && text.Length <= LongestCode && field.Kind == Kind.Text && !_group.Deleted)
                    if (Inserted(trimmed) is { } sign) { field.Said = true; _group.Story.Put(sign, _group.Look, _group.Link, _group.Paragraph); }
                    else _context.Warn(WarningKind.UnreadableText, "Signs of a font that has no letters are missing from the text.");
                break;
            case Then.Note:
                closed.Story.Finish(closed.Paragraph);
                _number = null;
                break;
            case Then.Comment or Then.Box: closed.Story.Finish(closed.Paragraph); break;
            case Then.Header:
                closed.Story.Finish(closed.Paragraph);
                // Every section has up to six of them, and most only repeat those before.
                var (blocks, to) = (closed.Story.Blocks, closed.Story.Role == BlockRole.PageHeader ? _headers : _footers);
                if (blocks.Count > 0 && _seen.Add(closed.Story.Role + string.Join('\n', blocks.Where(static b => b is not Trace).Select(static b => b is TextBlock line ? line.Text : b is Table table ? string.Join('\t', table.Cells.Select(static c => c.Text)) : "")))) to.AddRange(blocks);
                break;

            case Then.Name when closed.Drawn is { } drawn: drawn.Name = trimmed; break;
            case Then.Property when closed.Drawn is { } drawn: Property(drawn, trimmed); break;
            case Then.Picture: EndPicture(closed.Drawn!); break;
            case Then.Shape: EndShape(closed.Drawn!, closed.Story); break;
            case Then.Object: EndObject(closed.Drawn!); break;
            default: EndEquation(closed, trimmed); break;
        }
    }

    /// <summary>A sign that somebody inserted, which Word writes as a field without a result: <c>SYMBOL 183 \f "Symbol" \s 10</c>.</summary>
    private string? Inserted(string code)
    {
        var words = code.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isHex = words[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!int.TryParse(isHex ? words[1].AsSpan(2) : words[1], isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= ' ') return null;
        var font = code.IndexOf("\\f", StringComparison.Ordinal) is >= 0 and var at ? code[(at + 2)..].TrimStart() : "";
        font = font.StartsWith('"') ? font[1..].Split('"')[0] : font.Split(' ')[0];
        if (number < 256 && (font.Contains("Symbol", StringComparison.OrdinalIgnoreCase) || font.Contains("dings", StringComparison.OrdinalIgnoreCase))) return SignOf(number, font);
        if (number > 255 || words.Contains("\\u")) return number < 0xFFFE && !char.IsSurrogate((char)number) ? ((char)number).ToString() : null;
        return Charsets.Page(1252)!.GetString([(byte)number]);
    }

    // By the clock of the author; the file does not say where that was.
    private DateTimeOffset? Date() =>
        _year is > 1900 and < 3000 && _month is >= 1 and <= 12 && _day >= 1 && _day <= DateTime.DaysInMonth(_year, _month) && _hour is >= 0 and < 24 && _minute is >= 0 and < 60 ? new(_year, _month, _day, _hour, _minute, 0, TimeSpan.Zero) : null;
}
