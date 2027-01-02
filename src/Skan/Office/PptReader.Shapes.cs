using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>The shapes of a slide ([MS-ODRAW], 2.2.14) and their text.</summary>
internal sealed partial class PptReader
{
    private const int Deepest = 32;

    /// <summary>The kind of texts that are no title, no body and no notes.</summary>
    private const int Other = 4;

    /// <summary>What a text stands in, which tells what its letters are measured against.</summary>
    private enum Frame { Place, Box, Cell }

    /// <summary>Turns places inside a group into places on the slide.</summary>
    private readonly record struct Scale(double X, double Y, double Left, double Top)
    {
        public static Scale None { get; } = new(1, 1, 0, 0);
    }

    private readonly record struct Box(int Left, int Top, int Right, int Bottom);

    /// <summary>What was said about a shape.</summary>
    private sealed class Shape
    {
        public int Kind { get; set; }
        public int Flags { get; set; }
        public Box? Own { get; set; }
        public Box? Inside { get; set; }
        public Bounds? Bounds { get; set; }
        public int Picture { get; set; }
        public string? Description { get; set; }
        public string? Art { get; set; }
        public bool Hidden { get; set; }
        public bool IsTable { get; set; }
        public bool IsFromRight { get; set; }
        public int? FillKind { get; set; }
        public uint? Fill { get; set; }
        public bool? IsFilled { get; set; }
        public bool IsClear { get; set; }
        /// <summary>Whether what lies behind it shows through.</summary>
        public bool IsThin { get; set; }
        public int? Place { get; set; }
        public bool IsObject { get; set; }
        public PptFile.Record? Text { get; set; }
        public PptFile.Record? Numbers { get; set; }
        /// <summary>The shape as newer versions write it, for what this format has no place for.</summary>
        public PptFile.Record? Newer { get; set; }

        public bool IsGone => (Flags & 8) != 0;
        public bool IsPainted => IsFilled != false && !IsClear;
    }

    /// <summary>Reads the shapes of a slide into its blocks. Of a master only where it paints matters, since its text is a hint for the author.</summary>
    private void Draw(in PptFile.Record drawing, Sheet sheet, bool isMaster)
    {
        if (_file.Find(drawing, 0xF002) is not { } all) return;
        // The background comes behind the shapes but lies under them.
        if (sheet.Background is null && _file.Find(all, 0xF004) is { } background && Read(background, Scale.None) is var back)
            sheet.Background = back.IsFilled == false ? null : Painted(back, sheet);
        foreach (var record in _file.In(all)) if (record.Type == 0xF003) Group(record, Scale.None, false, 0, sheet, isMaster);
    }

    private void Group(in PptFile.Record group, Scale scale, bool hidden, int depth, Sheet sheet, bool isMaster)
    {
        if (depth == Deepest) { _context.Warn(WarningKind.LeftOut, "Groups of shapes lie too deep in each other; the innermost were left out.", sheet.Page); return; }
        var isFirst = true;
        foreach (var record in _file.In(group))
        {
            if (record.Type == 0xF004)
            {
                var shape = Read(record, scale);
                shape.Hidden |= hidden;
                if (isFirst)
                {
                    isFirst = false;
                    hidden = shape.Hidden;
                    if (shape.IsGone) return;
                    if (shape is { Own: { } own, Inside: { } inside } && inside.Right != inside.Left && inside.Bottom != inside.Top)
                    {
                        double x = ((double)own.Right - own.Left) / ((double)inside.Right - inside.Left), y = ((double)own.Bottom - own.Top) / ((double)inside.Bottom - inside.Top);
                        scale = new(scale.X * x, scale.Y * y, scale.Left + scale.X * (own.Left - inside.Left * x), scale.Top + scale.Y * (own.Top - inside.Top * y));
                    }
                    if (shape.IsTable && !isMaster) { Table(group, shape, scale, hidden, depth, sheet); return; }
                }
                else if (!shape.IsGone) Single(shape, sheet, isMaster);
            }
            else if (record.Type == 0xF003) Group(record, scale, hidden, depth + 1, sheet, isMaster);
        }
    }

    private Shape Read(in PptFile.Record record, Scale scale)
    {
        _context.Work(8);
        var shape = new Shape();
        foreach (var part in _file.In(record))
        {
            var body = _file.Bytes(part);
            switch (part.Type)
            {
                case 0xF00A: (shape.Kind, shape.Flags) = (part.Instance, DocFile.I32(body, 4)); break;
                case 0xF009: shape.Inside = new(DocFile.I32(body, 0), DocFile.I32(body, 4), DocFile.I32(body, 8), DocFile.I32(body, 12)); break;
                case 0xF00F: shape.Own = new(DocFile.I32(body, 0), DocFile.I32(body, 4), DocFile.I32(body, 8), DocFile.I32(body, 12)); break;
                case 0xF010:
                    shape.Own = body.Length >= 16 ? new(DocFile.I32(body, 4), DocFile.I32(body, 0), DocFile.I32(body, 8), DocFile.I32(body, 12))
                        : new((short)DocFile.U16(body, 2), (short)DocFile.U16(body, 0), (short)DocFile.U16(body, 4), (short)DocFile.U16(body, 6));
                    break;
                case 0xF00B or 0xF121 or 0xF122: Set(part, shape); break;
                case 0xF00D: shape.Text = part; break;
                case 0xF011: About(part, shape); break;
            }
        }
        if (shape.Own is { } o)
        {
            double left = scale.Left + o.Left * scale.X, right = scale.Left + o.Right * scale.X, top = scale.Top + o.Top * scale.Y, bottom = scale.Top + o.Bottom * scale.Y;
            // Groups within groups can stretch a place beyond every number.
            if (double.IsFinite(left + right + top + bottom)) shape.Bounds = new(Math.Min(left, right) / UnitsPerPoint, Math.Min(top, bottom) / UnitsPerPoint, Math.Max(left, right) / UnitsPerPoint, Math.Max(top, bottom) / UnitsPerPoint);
        }
        return shape;
    }

    /// <summary>Reads the list of properties of a shape ([MS-ODRAW], 2.2.9). The long values come after the list, in its order.</summary>
    private void Set(in PptFile.Record record, Shape shape)
    {
        const int longest = 100_000;
        var data = _file.Bytes(record);
        var count = record.Instance;
        var after = (long)count * 6;
        _context.Work(count);
        for (var i = 0; i < count && (i + 1) * 6 <= data.Length; i++)
        {
            int name = DocFile.U16(data, i * 6);
            var value = DocFile.U32(data, i * 6 + 2);
            switch (name & 0x3FFF)
            {
                case 0x0104 when (name & 0x8000) == 0: shape.Picture = (int)Math.Min(value, int.MaxValue); break;
                case 0x0180: shape.FillKind = (int)value; break;
                case 0x0181: shape.Fill = value; break;
                case 0x0182: (shape.IsClear, shape.IsThin) = (value <= 0x10000 / 20, value < 0x10000); break;
                case 0x01BF when (value & 0x100000) != 0: shape.IsFilled = (value & 0x10) != 0; break;
                case 0x039F: (shape.IsTable, shape.IsFromRight) = ((value & 1) != 0, (value & 4) != 0); break;
                case 0x03BF when (value & 0x20000) != 0: shape.Hidden = (value & 2) != 0; break;
                case 0x0381 when (name & 0x8000) != 0: shape.Description = Said(data) ?? shape.Description; break;
                case 0x03A9 when (name & 0x8000) != 0 && after + value <= data.Length: shape.Newer = new(0, 0, record.At + (int)after, (int)value); break;
                case 0x00C0 when (name & 0x8000) != 0: shape.Art = Said(data) ?? shape.Art; break;
            }
            if ((name & 0x8000) != 0) after += value;

            string? Said(ReadOnlySpan<byte> from)
            {
                if (after + value > from.Length) return null;
                if (value > longest) { _context.Warn(WarningKind.LeftOut, "The description of a shape is very long and was left out."); return null; }
                _context.Work(value / 8);
                return XlsbRecords.Clean(Encoding.Unicode.GetString(from.Slice((int)after, (int)value & ~1)), breaks: true).ReplaceLineEndings("\n").Replace('\v', '\n').Trim('\0', ' ', '\n') is { Length: > 0 } text ? text : null;
            }
        }
    }

    /// <summary>Reads what PowerPoint itself says about a shape (2.7.3).</summary>
    private void About(in PptFile.Record data, Shape shape)
    {
        foreach (var part in _file.In(data))
            switch (part.Type)
            {
                // The specification says that a shape with the position -1 is no place, but PowerPoint writes it for titles too and still takes them for titles.
                case 0x0BC3 when part.Length >= 5 && _file.Bytes(part)[4] is not 0 and var place: shape.Place = place; break;
                case HeaderPlace when part.Length > 0: shape.Place ??= _file.Bytes(part)[0]; break;
                case 0x0BC1: shape.IsObject = true; break;
                case Tags:
                    foreach (var tag in _file.In(part))
                        if (tag.Type == BinaryTag && _file.Find(tag, TagData) is { } blob && _file.Find(blob, PptText.MoreStyles) is { } numbers) shape.Numbers ??= numbers;
                    break;
            }
    }

    private void Single(Shape shape, Sheet sheet, bool isMaster)
    {
        if (isMaster)
        {
            if (shape.Place is { } place) sheet.Places.Add(place);
            if (!shape.IsPainted && shape.Picture == 0) return;
            _context.Held(40);
            sheet.Painted.Add(shape.Bounds); // also a place for text, whose colour the text on the slide then lies on
            return;
        }
        var isPicture = shape.Kind == 75 || shape.IsObject || (shape.Flags & 16) != 0;
        var unseen = Unseen(shape, sheet);
        int count = sheet.Blocks.Count, titles = sheet.TitleBlocks.Count;
        var text = Text(shape, sheet);
        if (text is { Text.Length: > 0 }) Put(text, shape, sheet, unseen);
        else if (isPicture && shape.Newer is { } newer) Newer(newer, shape, sheet, unseen);
        if (!isPicture && shape.Art is { } art)
        {
            _context.Characters(art.Length);
            if (unseen is { } why) _context.Hide(art, why, sheet.Page, shape.Bounds);
            if (unseen is null || _context.KeepHidden) sheet.Blocks.Add(new Paragraph(art) { Page = sheet.Page, Bounds = shape.Bounds });
        }
        if (isPicture && sheet.TitleBlocks.Count == titles && sheet.Blocks.Count == count
            || shape.Description is not null && shape.Place is null && (sheet.Blocks.Count == count || isPicture && text is { Text.Length: > 0 }))
        {
            _context.Held(300);
            if (unseen is { } why && shape.Description is { } description) _context.Hide(description, why, sheet.Page, shape.Bounds);
            if (unseen is null || _context.KeepHidden) sheet.Blocks.Add(DocDrawings.Made(shape.Description, isPicture ? Bytes(shape.Picture) : null, BlockRole.Body, _context) with { Page = sheet.Page, Bounds = shape.Bounds });
        }
        if (isPicture || shape.IsPainted) { _context.Held(40); sheet.Painted.Add(shape.Bounds); }
    }

    /// <summary>The bytes of a picture by its number, from 1, when pictures were asked for.</summary>
    private byte[]? Bytes(int number)
    {
        if (!_context.Options.PictureData || number < 1 || number > _store.Count) return null;
        if (!_pictures.TryGetValue(number, out var bytes)) _pictures[number] = bytes = _store[number - 1] is { } at ? _file.Picture(at) : null;
        return bytes;
    }

    private HiddenReason? Unseen(Shape shape, Sheet sheet) => shape.Hidden ? HiddenReason.Marked
        : !sheet.IsNotes && _width > 0 && shape.Bounds is { } b && (b.Right <= 0 || b.Bottom <= 0 || b.Left >= _width || b.Top >= _height) ? HiddenReason.OutsidePage : null;

    private static int Painted(Shape shape, Sheet sheet)
    {
        if (shape.FillKind == 9 && !shape.IsThin) return sheet.Background ?? Look.Unknown; // that of the slide
        if (shape.FillKind is > 0 || shape.IsThin || shape.Fill is not { } colour) return Look.Unknown;
        // A number in the scheme of colours has a mark of its own here.
        return (colour >> 24) switch { 0 => sheet.Colour(colour | 0xFE000000), 8 => sheet.Colour((colour & 255) << 24), _ => Look.Unknown };
    }

    /// <summary>The colour behind the text of a shape: its own, or that of the slide when nothing painted before lies under it.</summary>
    private int Behind(Shape shape, Sheet sheet)
    {
        if (shape.IsFilled == true && !shape.IsClear) return Painted(shape, sheet);
        // A place for text takes what it does not say from its master, and other shapes are filled unless they say that they are not.
        if (shape.IsPainted && shape.Place is null || sheet.IsNotes) return Look.Unknown;
        for (var under = sheet; under is not null; under = under.Below)
        {
            _context.Work(under.Painted.Count);
            foreach (var painted in under.Painted)
                if (painted is not { } p || shape.Bounds is not { } b || p.Left < b.Right && b.Left < p.Right && p.Top < b.Bottom && b.Top < p.Bottom) return Look.Unknown;
        }
        return sheet.Background ?? Look.Unknown;
    }

    /// <summary>The text of a shape, which for places such as the title may stand in the list of slides.</summary>
    private PptText? Text(Shape shape, Sheet sheet)
    {
        if (shape.Text is not { } box) return null;
        PptText? text = null;
        foreach (var record in _file.In(box))
            if (record.Type == 0x0F9E)
            {
                if (DocFile.U32(_file.Bytes(record), 0) is var number && number >= sheet.Texts.Count)
                {
                    _context.Warn(WarningKind.Damaged, "A shape shows a text that is not in the file.", sheet.Page);
                    return null;
                }
                text = sheet.Texts[(int)number];
                text.IsUsed = true;
                _context.Characters(text.Text.Length); // many shapes may point to one text
                break;
            }
            else if (record.Type == PptText.Header) text ??= new() { Type = DocFile.I32(_file.Bytes(record), 0) };
            else text?.Take(_file, record, _context);
        if (text is not null && shape.Numbers is { } numbers) text.Number(_file.Bytes(numbers), _context);
        return text;
    }

    /// <summary>
    /// Adds the text of a shape that this format does not know, such as a diagram or a title with new effects. In its place stands a picture of it, and next to that the shape is kept as newer versions
    /// write it, in a small package.
    /// </summary>
    private void Newer(in PptFile.Record place, Shape shape, Sheet sheet, HiddenReason? unseen)
    {
        try
        {
            _context.Work(place.Length / 8);
            var package = Package.Open(_file.Bytes(place).ToArray(), _context);
            var path = package.Has("drs/e2oDoc.xml") ? "drs/e2oDoc.xml" : "drs/shapexml.xml";
            using var xml = package.Xml(path);
            if (xml is null || !xml.Root()) return;
            var embedded = new Embedded(package, _context);
            var newer = new Shapes(package, embedded, _context);
            var paper = newer.Open(path, sheet.Page);
            paper.Background = Look.Unknown;
            newer.ReadOne(xml, paper);
            var isTitle = paper.TitleBlocks.Count > 0;
            List<Block> blocks = [.. paper.TitleBlocks.Concat(paper.Blocks).Where(b => b is not Picture).Select(b => b with { Bounds = shape.Bounds })];
            var to = isTitle ? sheet.TitleBlocks : sheet.Blocks;
            if (unseen is { } why) embedded.Conceal(blocks, why, to, sheet.Page, shape.Bounds);
            else to.AddRange(blocks);
            if (isTitle && (unseen is null || _context.KeepHidden)) sheet.Title ??= paper.Title;
        }
        catch (ReadStopped stopped) when (stopped.Reason != ReadRejection.TooLarge)
        {
            _context.Warn(WarningKind.Damaged, "The text of a shape that is shown as a picture cannot be read.", sheet.Page);
        }
    }

    private void Put(PptText text, Shape shape, Sheet sheet, HiddenReason? hidden)
    {
        if (shape.Place is 5 or 11 && sheet.IsNotes) return; // the picture of the slide on its notes
        var isTitle = shape.Place is 13 or 15 or 17; // a text of the kind of titles outside of their place is none, as in PowerPoint
        var role = shape.Place switch { 7 or 8 or 9 => BlockRole.PageFooter, 10 => BlockRole.PageHeader, _ => BlockRole.Body };
        if (shape.Place is >= 7 and <= 10 and var place) sheet.Places.Add(place);
        var blocks = new List<Block>();
        Body(text, blocks, sheet, Behind(shape, sheet), hidden, role, shape.Bounds, isTitle, shape.Place is null ? Frame.Box : Frame.Place);
        if (!isTitle || blocks.Count == 0) { sheet.Blocks.AddRange(blocks); return; }
        sheet.Title ??= ((TextBlock)blocks[0]).Text;
        sheet.TitleBlocks.AddRange(blocks);
    }

    /// <summary>Writes the paragraphs of a text.</summary>
    private void Body(PptText from, List<Block> to, Sheet sheet, int behind, HiddenReason? hidden, BlockRole role, Bounds? bounds, bool isTitle, Frame frame)
    {
        var all = from.Text;
        var levels = new (Usual Own, Usual Plain)?[9];
        var numbers = new (int Scheme, int First, int Last)?[9];
        _context.Work(from.Paragraphs.Count + from.Runs.Count + 4L * (from.Signs.Count + from.Links.Count)); // many shapes may show one text
        from.Signs.Sort();
        from.Links.Sort();
        int paragraph = 0, run = 0, link = 0, sign = 0;
        var text = new TextBuilder();
        var unseen = new TextBuilder();
        var reason = HiddenReason.Marked;
        for (var start = 0; start < all.Length;)
        {
            var end = all.IndexOf('\r', start);
            if (end < 0) end = all.Length;
            _context.Work(8 + (end - start) / 16);
            while (paragraph < from.Paragraphs.Count && from.Paragraphs[paragraph].End <= start) paragraph++;
            while (run < from.Runs.Count && from.Runs[run].End <= start) run++;
            var (level, hasBullet) = paragraph < from.Paragraphs.Count ? (from.Paragraphs[paragraph].Level, from.Paragraphs[paragraph].HasBullet) : (0, null);
            var numbering = run < from.Numbers.Count ? from.Numbers[run] : null;
            var (usual, plain) = levels[level] ??= (Level(from.Type, level, sheet), frame switch { Frame.Place => Level(from.Type, level, sheet), Frame.Cell => default, _ => Level(Other, level, sheet) });
            for (var at = start; at < end;)
            {
                while (run < from.Runs.Count && from.Runs[run].End <= at) run++;
                while (link < from.Links.Count && from.Links[link].To <= at) link++;
                while (sign < from.Signs.Count && from.Signs[sign].At < at) sign++;
                var stop = end;
                string? target = null;
                if (run < from.Runs.Count) stop = Math.Min(stop, from.Runs[run].End);
                if (link < from.Links.Count)
                    if (from.Links[link].From > at) stop = Math.Min(stop, from.Links[link].From);
                    else
                    {
                        stop = Math.Min(stop, from.Links[link].To);
                        target = _links.GetValueOrDefault(from.Links[link].Link);
                    }
                var place = text.Length;
                if (sign < from.Signs.Count && from.Signs[sign].At == at)
                {
                    var meant = Meant(from.Signs[sign].Type, sheet);
                    _context.Characters(meant?.Length ?? 0);
                    text.Text.Append(meant);
                    stop = at + 1;
                }
                else
                {
                    if (sign < from.Signs.Count) stop = Math.Min(stop, from.Signs[sign].At);
                    text.Text.Append(all, at, stop - at).Replace('\v', '\n', place, stop - at);
                }
                var look = default(Look);
                if (run < from.Runs.Count)
                {
                    look = from.Runs[run].Look;
                    if (from.Runs[run].Colour is { } colour) look.Colour = sheet.Colour(colour);
                }
                _context.Work(4);
                _context.Held(50);
                // Only what stands out from the rest is told, as for .pptx. In a table nothing else tells which cells are headers.
                look.Bold ??= usual.Bold;
                look.Italic ??= usual.Italic;
                if (look.Bold == plain.Bold) look.Bold = null;
                if (look.Italic == plain.Italic) look.Italic = null;
                Judge(place, look, target);
                at = stop;
            }
            Finish(level, hasBullet ?? usual.HasBullet ?? false, numbering);
            start = end + 1;
        }

        void Judge(int place, Look look, string? target)
        {
            if (text.Length == place) return;
            if ((hidden ?? look.Unseen(behind)) is { } why && !text.IsBlank(place))
            {
                if (unseen.Length > 0 && why != reason) _context.Hide(unseen.Take().Text, reason, sheet.Page, bounds);
                reason = why;
                unseen.Text.Append(text.Text, place, text.Length - place);
                if (!_context.KeepHidden)
                {
                    text.Text.Length = place;
                    return;
                }
            }
            text.Mark(place, look.Style, target);
        }

        void Finish(int level, bool isItem, PptText.Numbering? numbering)
        {
            if (unseen.Length > 0) _context.Hide(unseen.Take().Text, reason, sheet.Page, bounds);
            var (said, spans) = text.Take();
            if (said.Length == 0) return;
            _context.Held(200);
            if (!isItem) numbering = null;
            // Text of a lower number of level ends the counting on those below it.
            for (var i = numbering is null ? level : level + 1; i < 9; i++) numbers[i] = null;
            string? mark = null;
            if (numbering is { } own)
            {
                var next = numbers[level] is { } last && last.Scheme == own.Scheme && last.First == own.First ? last.Last + 1 : own.First;
                numbers[level] = (own.Scheme, own.First, next);
                mark = Shapes.Number(Scheme(own.Scheme), next);
            }
            to.Add(isTitle ? new Heading(said.Replace('\n', ' '), 1) { Spans = spans, Page = sheet.Page, Bounds = bounds, Role = role }
                : isItem ? new ListItem(said) { Spans = spans, Level = level, Marker = mark, Page = sheet.Page, Bounds = bounds, Role = role }
                : new Paragraph(said) { Spans = spans, Page = sheet.Page, Bounds = bounds, Role = role });
        }
    }

    /// <summary>What a sign in a text stands for. The date of today is not given, since a file says the same on every day.</summary>
    private static string? Meant(int sign, Sheet sheet) => sign switch
    {
        PptText.SlideNumber => ListNumbers.Plain(sheet.Number), 
        PptText.HeaderSign when sheet.Around is { } around && (around.Flags & 16) != 0 => around.Header,
        PptText.FooterSign when sheet.Around is { } around && (around.Flags & 32) != 0 => around.Footer,
        PptText.GenericDate when sheet.Around is { } around && (around.Flags & 5) == 5 => around.Date,
        _ => null,
    };

    /// <summary>What a level of a kind of text is like, by the master of the slide or by the file. What is not said about a level is said about the one above it.</summary>
    private Usual Level(int type, int level, Sheet sheet)
    {
        var found = default(Usual);
        ReadOnlySpan<int> kinds = [type, type switch { 5 or 7 or 8 => 1, 6 => 0, _ => type }];
        // Masters have a style for texts that are no place of theirs too, but PowerPoint goes by that of the file.
        if (type != Other)
            for (var at = sheet.Below; at is not null; at = at.Below)
                foreach (var kind in kinds) Look(at.Levels, kind);
        foreach (var kind in kinds) Look(_usual, kind);
        return found;

        void Look(Dictionary<int, Usual[]> from, int kind)
        {
            if (from.TryGetValue(kind, out var levels)) for (var i = level; i >= 0; i--) found = found.Over(levels[i]);
        }
    }

    /// <summary>The name that newer files have for a way to number (2.13.27).</summary>
    private static string Scheme(int number) => number switch
    {
        0 => "alphaLcPeriod", 1 => "alphaUcPeriod", 2 => "arabicParenR", 4 => "romanLcParenBoth", 5 => "romanLcParenR", 6 => "romanLcPeriod", 7 => "romanUcPeriod", 8 => "alphaLcParenBoth", 9 => "alphaLcParenR",
        10 => "alphaUcParenBoth", 11 => "alphaUcParenR", 12 => "arabicParenBoth", 13 => "arabicPlain", 14 => "romanUcParenBoth", 15 => "romanUcParenR",
        16 or 18 or 19 or 20 or 21 or 26 or 28 => "arabicPlain", 31 or 34 or 39 => "arabicParenR", 32 or 35 => "arabicParenBoth", _ => "arabicPeriod",
    };

    /// <summary>Reads a table: a group whose shapes are the cells, and lines between them. Which row and column a cell stands in is told only by its place.</summary>
    private void Table(in PptFile.Record group, Shape table, Scale scale, bool hidden, int depth, Sheet sheet)
    {
        var cells = new List<(Box Place, Shape Shape, int Number)>();
        var others = new List<(PptFile.Record Record, Shape? Shape)>();
        foreach (var record in _file.In(group))
        {
            if (record.Type == 0xF003) others.Add((record, null));
            if (record.Type != 0xF004) continue;
            var shape = Read(record, scale);
            if (shape.Inside is not null || shape.IsGone) continue;
            _context.Held(200);
            shape.Hidden |= hidden;
            if (shape.Own is { } own && own.Right != own.Left && own.Bottom != own.Top && (shape.Flags & 0x100) == 0 && shape.Kind is not (20 or 75) && !shape.IsObject)
            {
                own = new(Math.Min(own.Left, own.Right), Math.Min(own.Top, own.Bottom), Math.Max(own.Left, own.Right), Math.Max(own.Top, own.Bottom));
                // Of a table from right to left the first column is the one on the right.
                if (table.IsFromRight) own = own with { Left = ~own.Right, Right = ~own.Left };
                cells.Add((own, shape, cells.Count));
            }
            else others.Add((record, shape));
        }
        List<int> lefts = Edges(c => c.Left), tops = Edges(c => c.Top);
        _context.Work((long)lefts.Count * tops.Count * 4);
        cells.Sort((a, b) => a.Place.Top != b.Place.Top ? a.Place.Top.CompareTo(b.Place.Top) : a.Place.Left != b.Place.Left ? a.Place.Left.CompareTo(b.Place.Left) : a.Number.CompareTo(b.Number));
        var unseen = hidden ? HiddenReason.Marked : Unseen(table, sheet);
        var built = new TableBuilder(_context);
        var under = new List<Block>();
        var covered = new int[lefts.Count]; // up to which row each column is taken
        var next = 0;
        for (var row = 0; row < tops.Count; row++)
        {
            built.Row();
            for (var column = 0; column < lefts.Count;)
            {
                if (next < cells.Count && cells[next].Place.Top == tops[row] && cells[next].Place.Left == lefts[column] && covered[column] > row)
                {
                    // It lies on another cell.
                    if (Text(cells[next].Shape, sheet) is { } loose) Body(loose, under, sheet, Look.Unknown, cells[next].Shape.Hidden ? HiddenReason.Marked : unseen, BlockRole.Body, table.Bounds, false, Frame.Cell);
                    next++;
                    continue;
                }
                if (covered[column] > row || next == cells.Count || cells[next].Place.Top != tops[row] || cells[next].Place.Left != lefts[column])
                {
                    built.Skip(1);
                    column++;
                    continue;
                }
                var (place, _, _) = cells[next];
                // Two shapes in one place make one cell.
                var blocks = new List<Block>();
                for (; next < cells.Count && cells[next].Place.Top == place.Top && cells[next].Place.Left == place.Left; next++)
                    if (Text(cells[next].Shape, sheet) is { } text) Body(text, blocks, sheet, Look.Unknown, cells[next].Shape.Hidden ? HiddenReason.Marked : unseen, BlockRole.Body, table.Bounds, false, Frame.Cell);
                int columns = Math.Max(1, Count(lefts, place.Right) - column), rows = Math.Max(1, Count(tops, place.Bottom) - row);
                for (var i = column; i < column + columns; i++) columns = covered[i] > row ? i - column : columns;
                for (var i = column; i < column + columns; i++) covered[i] = row + rows;
                var (said, spans) = TableBuilder.Flat(blocks, _context);
                built.Add(said, spans, columns, rows, listed: true);
                for (var i = 1; i < columns; i++) built.Skip(1);
                column += columns;
            }
        }
        if (built.Build(null, 0, sheet.Page, bounds: table.Bounds) is { } made) sheet.Blocks.Add(made);
        sheet.Blocks.AddRange(under);
        // What is no cell comes after the table: pictures, groups, and shapes without a size.
        foreach (var (record, shape) in others)
            if (shape is not null) Single(shape, sheet, false);
            else Group(record, scale, hidden, depth + 1, sheet, false);

        List<int> Edges(Func<Box, int> of)
        {
            var edges = cells.Select(c => of(c.Place)).Distinct().ToList();
            edges.Sort();
            return edges;
        }

        // How many edges lie before a place.
        static int Count(List<int> edges, int place) => edges.BinarySearch(place) is var at && at >= 0 ? at : ~at;
    }
}
