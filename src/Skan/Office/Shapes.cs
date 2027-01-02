using System.Globalization;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// Reads shapes of DrawingML: the slides of a presentation, and what floats over the cells of a sheet. Shapes come in the order of the file, which is the order a screen reader takes.
/// </summary>
internal sealed class Shapes(Package package, Embedded embedded, ReadContext context)
{
    private const double UnitsPerPoint = 12_700;

    /// <summary>Whether the paragraphs of each level have a bullet; null where it is not said.</summary>
    internal sealed class Levels
    {
        public bool?[] Bullets { get; } = new bool?[9];

        public Levels Over(Levels? below)
        {
            if (below is null) return this;
            var both = new Levels();
            for (var i = 0; i < 9; i++) both.Bullets[i] = Bullets[i] ?? below.Bullets[i];
            return both;
        }
    }

    /// <summary>A place for text that a slide takes from its layout, and the layout from its master.</summary>
    internal sealed record Placeholder(string Type, string? Index, Bounds? Bounds, Levels Levels);

    /// <summary>What a slide, a layout or a master paints on.</summary>
    internal sealed class Sheet
    {
        public Sheet? Below { get; init; }
        public string? Path { get; init; }
        public required Dictionary<string, Relation> Relations { get; init; }
        public int? Page { get; init; }
        public double Width { get; init; }
        public double Height { get; init; }
        /// <summary>Colour of the background; null when it is not said here.</summary>
        public int? Background { get; set; }
        /// <summary>The colours of the theme that are meant for paper and for text.</summary>
        public int Light { get; set; } = 0xFFFFFF;
        public int Dark { get; set; }
        /// <summary>The colours that shapes here call background and text. A dark design takes the two of the theme the other way round.</summary>
        public int Paper { get; set; } = 0xFFFFFF;
        public int Ink { get; set; }
        public List<Placeholder> Placeholders { get; } = [];
        /// <summary>Where something is painted that may lie behind text.</summary>
        public List<Bounds?> Painted { get; } = [];
        public Levels Body { get; set; } = new();
        public string? Title { get; set; }
        public List<Block> TitleBlocks { get; } = [];
        public List<Block> Blocks { get; } = [];

        public Placeholder? Find(string type, string? index, ReadContext context)
        {
            context.Work(Placeholders.Count);
            // By number first; a master has no numbers, so there by kind, and every kind of content is the body.
            var found = index is null ? null : Placeholders.Find(p => p.Index == index);
            return found ?? Placeholders.Find(p => p.Type == type || Kind(p.Type) == Kind(type));
        }

        private static string Kind(string type) => type switch { "ctrTitle" => "title", "title" or "dt" or "ftr" or "sldNum" or "hdr" => type, _ => "body" };
    }

    /// <summary>Turns places inside a group into places on the page.</summary>
    private readonly record struct Scale(double X, double Y, double Left, double Top)
    {
        public static Scale None { get; } = new(1, 1, 0, 0);
    }

    private readonly record struct Box(double Left, double Top, double Width, double Height, double ChildLeft, double ChildTop, double ChildWidth, double ChildHeight);

    /// <summary>What was said about a shape before its text.</summary>
    private sealed class Shape
    {
        public string? Description { get; set; }
        public bool Hidden { get; set; }
        public string? Placeholder { get; set; }
        public string? Index { get; set; }
        public Bounds? Bounds { get; set; }
        /// <summary>Colour of its own; null when there is none.</summary>
        public int? Fill { get; set; }
        public bool Painted { get; set; }
    }

    private Sheet _sheet = null!;
    private XmlPart _xml = null!;
    private bool _places, _clear; // the last colour cannot be seen through its transparency

    /// <summary>Reads the shapes under the current element into <see cref="Sheet.Blocks"/>.</summary>
    public void Read(XmlPart xml, Sheet sheet)
    {
        (_xml, _sheet) = (xml, sheet);
        Tree(Scale.None, false);
    }

    /// <summary>Reads the shape that the current element is.</summary>
    public void ReadOne(XmlPart xml, Sheet sheet)
    {
        (_xml, _sheet) = (xml, sheet);
        Single(Scale.None, false);
    }

    /// <summary>Reads the shapes of a layout or a master: their text is only a hint for the author, but the slides take their places and bullets.</summary>
    public void Places(XmlPart xml, Sheet sheet)
    {
        (_xml, _sheet, _places) = (xml, sheet, true);
        Tree(Scale.None, false);
        _places = false;
        sheet.Blocks.Clear();
    }

    private void Tree(Scale scale, bool hidden)
    {
        for (var at = _xml.Enter(); _xml.Next(at);) One(scale, hidden);
    }

    private void One(Scale scale, bool hidden)
    {
        switch (_xml.Name)
        {
            case "sp" or "cxnSp" or "pic" or "graphicFrame" or "contentPart": Single(scale, hidden); break;
            case "grpSp" or "wgp": Group(scale, hidden); break;
            case "AlternateContent":
                var found = false;
                for (var at = _xml.Enter(); _xml.Next(at);)
                {
                    if (found) continue;
                    var before = _sheet.Blocks.Count + _sheet.TitleBlocks.Count + context.TimesHidden;
                    Tree(scale, hidden);
                    found = _sheet.Blocks.Count + _sheet.TitleBlocks.Count + context.TimesHidden > before;
                }
                break;
            case "nvGrpSpPr" or "grpSpPr" or "extLst" or "clientData" or "from" or "to" or "pos" or "ext": break;
            default: Tree(scale, hidden); break;
        }
    }

    private void Group(Scale scale, bool hidden)
    {
        for (var at = _xml.Enter(); _xml.Next(at);)
            switch (_xml.Name)
            {
                case "nvGrpSpPr":
                    for (var inner = _xml.Enter(); _xml.Next(inner);) if (_xml.Name == "cNvPr") hidden |= _xml.Is("hidden");
                    break;
                case "grpSpPr":
                    for (var inner = _xml.Enter(); _xml.Next(inner);)
                        if (_xml.Name == "xfrm" && Place() is { ChildWidth: > 0, ChildHeight: > 0 } box)
                        {
                            double x = box.Width / box.ChildWidth, y = box.Height / box.ChildHeight;
                            scale = new(scale.X * x, scale.Y * y, scale.Left + scale.X * (box.Left - box.ChildLeft * x), scale.Top + scale.Y * (box.Top - box.ChildTop * y));
                        }
                    break;
                default: One(scale, hidden); break;
            }
    }

    private Box? Place()
    {
        double left = 0, top = 0, width = 0, height = 0, childLeft = 0, childTop = 0, childWidth = 0, childHeight = 0;
        var said = false;
        for (var at = _xml.Enter(); _xml.Next(at);)
            switch (_xml.Name)
            {
                case "off": (left, top, said) = (_xml.Long("x") ?? 0, _xml.Long("y") ?? 0, true); break;
                case "ext": (width, height) = (_xml.Long("cx") ?? 0, _xml.Long("cy") ?? 0); break;
                case "chOff": (childLeft, childTop) = (_xml.Long("x") ?? 0, _xml.Long("y") ?? 0); break;
                case "chExt": (childWidth, childHeight) = (_xml.Long("cx") ?? 0, _xml.Long("cy") ?? 0); break;
            }
        return said ? new(left, top, width, height, childLeft, childTop, childWidth, childHeight) : null;
    }

    private static Bounds? On(Box? box, Scale scale) => box is not { } b ? null : new(
        (scale.Left + b.Left * scale.X) / UnitsPerPoint, (scale.Top + b.Top * scale.Y) / UnitsPerPoint,
        (scale.Left + (b.Left + b.Width) * scale.X) / UnitsPerPoint, (scale.Top + (b.Top + b.Height) * scale.Y) / UnitsPerPoint);

    private void Single(Scale scale, bool hidden)
    {
        var shape = new Shape { Hidden = hidden };
        var kind = _xml.Name;
        Relation? picture = null;
        var count = _sheet.Blocks.Count;
        var empty = false;
        for (var at = _xml.Enter(); _xml.Next(at);)
            switch (_xml.Name)
            {
                case "nvSpPr" or "nvPicPr" or "nvGraphicFramePr" or "nvCxnSpPr" or "nvContentPartPr": Names(shape); break;
                case "xfrm": shape.Bounds = On(Place(), scale); break;
                case "spPr":
                    for (var inner = _xml.Enter(); _xml.Next(inner);)
                        switch (_xml.Name)
                        {
                            case "xfrm": shape.Bounds = On(Place(), scale); break;
                            case "solidFill": (shape.Fill, shape.Painted) = (Colour(), true); if (_clear) (shape.Fill, shape.Painted, empty) = (null, false, true); break;
                            case "gradFill" or "pattFill" or "grpFill" or "blipFill": (shape.Fill, shape.Painted) = (Look.Unknown, true); break;
                            case "noFill": (shape.Painted, empty) = (false, true); break;
                        }
                    break;
                case "style" when shape.Fill is null && !empty:
                    for (var inner = _xml.Enter(); _xml.Next(inner);)
                        if (_xml.Name == "fillRef" && _xml.Int("idx") is not 0) (shape.Fill, shape.Painted) = (Look.Unknown, true); // the theme fills it
                    break;
                case "blipFill":
                    for (var inner = _xml.Enter(); _xml.Next(inner);) if (_xml.Name == "blip") picture = Related(_xml.Prefixed("embed"));
                    break;
                case "txBody" when _places: Place(shape); break;
                case "txBody": Text(shape); break;
                case "graphic":
                    for (var inner = _xml.Enter(); _xml.Next(inner);) if (_xml.Name == "graphicData") Graphic(shape, scale);
                    break;
            }
        if (kind == "pic")
        {
            shape.Painted = true;
            Show(embedded.Picture(picture, shape.Description, _sheet.Page, bounds: shape.Bounds));
        }
        else if (shape.Description is not null && shape.Placeholder is null && _sheet.Blocks.Count == count) // a drawing that only says what it shows
            Show(embedded.Picture(null, shape.Description, _sheet.Page, bounds: shape.Bounds));
        if (shape.Painted) _sheet.Painted.Add(shape.Bounds);

        void Show(Picture made)
        {
            if (_places) return;
            var unseen = Unseen(shape);
            if (unseen is { } why && made.Description is { } text) context.Hide(text, why, _sheet.Page, shape.Bounds);
            if (unseen is null || context.KeepHidden) _sheet.Blocks.Add(made);
        }
    }

    private void Names(Shape shape)
    {
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name == "cNvPr")
            {
                shape.Hidden |= _xml.Is("hidden");
                if (_xml["descr"] is { } text && text.Trim() is { Length: > 0 } description) shape.Description = description;
            }
            else if (_xml.Name == "nvPr")
                for (var inner = _xml.Enter(); _xml.Next(inner);)
                    if (_xml.Name == "ph") (shape.Placeholder, shape.Index) = (_xml["type"] ?? "obj", _xml["idx"]);
    }

    private Relation? Related(string? id) => id is not null && _sheet.Relations.TryGetValue(id, out var relation) ? relation : null;

    /// <summary>The colour inside of the current element.</summary>
    private int Colour()
    {
        var colour = Look.Unknown;
        _clear = false;
        for (var at = _xml.Enter(); _xml.Next(at);)
        {
            colour = _xml.Name switch
            {
                "srgbClr" => Look.Rgb(_xml.Val) ?? Look.Unknown,
                "sysClr" => Look.Rgb(_xml["lastClr"]) ?? Look.Unknown,
                "schemeClr" => _xml.Val switch { "bg1" => _sheet.Paper, "tx1" => _sheet.Ink, "lt1" => _sheet.Light, "dk1" => _sheet.Dark, _ => Look.Unknown },
                _ => Look.Unknown,
            };
            for (var inner = _xml.Enter(); _xml.Next(inner);)
            {
                var alpha = _xml.Name == "alpha" ? Percent(_xml.Val) : null;
                if (alpha is >= 100) continue;
                colour = Look.Unknown; // changed by a tint or made transparent
                _clear |= alpha is <= 5;
            }
        }
        return colour;
    }

    /// <summary>Percent as Office writes them, in thousandths, or as the standard would like them, with a sign.</summary>
    private static double? Percent(string? text) => text is [.. var digits, '%'] ? double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) ? percent : null
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var thousandths) ? thousandths / 1000 : null;

    /// <summary>Reads the background of a slide, a layout or a master.</summary>
    public void Background(XmlPart xml, Sheet sheet)
    {
        (_xml, _sheet) = (xml, sheet);
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name == "bgRef") sheet.Background = _xml.Int("idx") is 1001 ? Colour() : Look.Unknown;
            else if (_xml.Name == "bgPr")
                for (var inner = _xml.Enter(); _xml.Next(inner);)
                    if (_xml.Name == "solidFill") sheet.Background = Colour();
                    else if (_xml.Name.EndsWith("Fill", StringComparison.Ordinal)) sheet.Background = Look.Unknown;
    }

    private void Graphic(Shape shape, Scale scale)
    {
        var hidden = Unseen(shape);
        for (var at = _xml.Enter(); _xml.Next(at);)
            switch (_xml.Name)
            {
                case "tbl": Table(shape, hidden); break;
                case "chart" or "relIds" when !_places:
                    var drawn = hidden is null ? _sheet.Blocks : [];
                    if (_xml.Name == "chart") embedded.Chart(Related(_xml.Prefixed("id")), drawn, _sheet.Page, bounds: shape.Bounds);
                    else embedded.Diagram(Related(_xml.Prefixed("dm")), drawn, _sheet.Page, bounds: shape.Bounds);
                    if (hidden is { } why) embedded.Conceal(drawn, why, _sheet.Blocks, _sheet.Page, shape.Bounds);
                    break;
                case "AlternateContent" or "oleObj": One(scale, shape.Hidden); break;
            }
    }

    private void Text(Shape shape)
    {
        var type = shape.Placeholder;
        var given = type is null ? null : _sheet.Below?.Find(type, shape.Index, context);
        shape.Bounds ??= given?.Bounds;
        if (type is "sldImg") return;
        var title = type is "title" or "ctrTitle";
        var role = type switch { "dt" or "ftr" or "sldNum" => BlockRole.PageFooter, "hdr" => BlockRole.PageHeader, _ => BlockRole.Body };
        var usual = type is null or "title" or "ctrTitle" or "dt" or "ftr" or "sldNum" or "hdr" ? null : given?.Levels;
        var hidden = Unseen(shape);
        var blocks = new List<Block>();
        Body(blocks, usual, Behind(shape), hidden, role, shape.Bounds, title);
        if (!title || blocks.Count == 0) { _sheet.Blocks.AddRange(blocks); return; }
        _sheet.Title ??= ((TextBlock)blocks[0]).Text;
        _sheet.TitleBlocks.AddRange(blocks);
    }

    private void Place(Shape shape)
    {
        if (shape.Placeholder is not { } type) return;
        var given = _sheet.Below?.Find(type, null, context);
        var levels = new Levels();
        for (var at = _xml.Enter(); _xml.Next(at);) if (_xml.Name == "lstStyle") levels = ListStyle(_xml);
        _sheet.Placeholders.Add(new(type, shape.Index, shape.Bounds ?? given?.Bounds, levels.Over(given?.Levels ?? _sheet.Body)));
    }

    private HiddenReason? Unseen(Shape shape) => shape.Hidden ? HiddenReason.Marked : Outside(shape.Bounds) ? HiddenReason.OutsidePage : null;

    private bool Outside(Bounds? bounds) => _sheet.Width > 0 && bounds is { } b && (b.Right <= 0 || b.Bottom <= 0 || b.Left >= _sheet.Width || b.Top >= _sheet.Height);

    /// <summary>The colour behind the text of a shape: its own, or that of the slide when nothing painted before lies under it.</summary>
    private int Behind(Shape shape)
    {
        if (shape.Painted) return shape.Fill ?? Look.Unknown;
        if (_sheet.Page is null || _sheet.Width == 0) return Look.Unknown;
        for (var sheet = _sheet; sheet is not null; sheet = sheet.Below)
        {
            context.Work(sheet.Painted.Count);
            foreach (var painted in sheet.Painted)
                if (painted is not { } p || shape.Bounds is not { } b || p.Left < b.Right && b.Left < p.Right && p.Top < b.Bottom && b.Top < p.Bottom) return Look.Unknown;
        }
        return _sheet.Background ?? _sheet.Below?.Background ?? _sheet.Below?.Below?.Background ?? 0xFFFFFF;
    }

    /// <summary>Reads paragraphs of DrawingML from a body of text.</summary>
    private void Body(List<Block> to, Levels? usual, int behind, HiddenReason? hidden, BlockRole role, Bounds? bounds, bool title = false)
    {
        var levels = usual ?? new Levels();
        var numbers = new (string Scheme, int First, int Last)?[9];
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name == "lstStyle") levels = ListStyle(_xml).Over(usual);
            else if (_xml.Name == "p") Paragraph(to, levels, numbers, behind, hidden, role, bounds, title);
    }

    public static Levels ListStyle(XmlPart xml)
    {
        var levels = new Levels();
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name is ['l', 'v', 'l', >= '1' and <= '9' and var digit, ..])
                for (var inner = xml.Enter(); xml.Next(inner);)
                    if (xml.Name is "buChar" or "buAutoNum" or "buBlip") levels.Bullets[digit - '1'] = true;
                    else if (xml.Name == "buNone") levels.Bullets[digit - '1'] = false;
        return levels;
    }

    private void Paragraph(List<Block> to, Levels levels, (string Scheme, int First, int Last)?[] numbers, int behind, HiddenReason? hidden, BlockRole role, Bounds? bounds, bool title)
    {
        var text = new TextBuilder();
        var unseen = new TextBuilder();
        var reason = HiddenReason.Marked;
        var level = 0;
        bool? bullet = null;
        (string Scheme, int First)? auto = null;
        Runs();
        if (unseen.Length > 0) context.Hide(unseen.Take().Text, reason, _sheet.Page, bounds);
        var (all, spans) = text.Take();
        if (all.Length == 0) return;
        context.Work(8);
        // Text of a lower number of level ends the counting on those below it.
        for (var i = auto is null ? level : level + 1; i < 9; i++) numbers[i] = null;
        string? mark = null;
        if (auto is { } own)
        {
            var next = numbers[level] is { } last && last.Scheme == own.Scheme && last.First == own.First ? last.Last + 1 : own.First;
            numbers[level] = (own.Scheme, own.First, next);
            mark = Number(own.Scheme, next);
        }
        to.Add(title ? new Heading(all.Replace('\n', ' '), 1) { Spans = spans, Page = _sheet.Page, Bounds = bounds, Role = role }
            : bullet ?? levels.Bullets[level] ?? false ? new ListItem(all) { Spans = spans, Level = level, Marker = mark, Page = _sheet.Page, Bounds = bounds, Role = role }
            : new Paragraph(all) { Spans = spans, Page = _sheet.Page, Bounds = bounds, Role = role });

        void Runs()
        {
            for (var at = _xml.Enter(); _xml.Next(at);)
                switch (_xml.Name)
                {
                    case "pPr":
                        level = Math.Clamp(_xml.Int("lvl") ?? 0, 0, 8);
                        for (var inner = _xml.Enter(); _xml.Next(inner);)
                            if (_xml.Name is "buChar" or "buBlip") bullet = true;
                            else if (_xml.Name == "buNone") bullet = false;
                            else if (_xml.Name == "buAutoNum") (bullet, auto) = (true, (_xml["type"] ?? "arabicPeriod", Math.Clamp(_xml.Int("startAt") ?? 1, 1, 32_767)));
                        break;
                    case "r" or "fld": Run(); break;
                    case "br": text.Text.Append('\n'); break;
                    case "tab": text.Text.Append('\t'); break;
                    case "oMath" or "oMathPara":
                        var equation = text.Length;
                        Equations.Write(_xml, text.Text, unseen.Text);
                        Judge(equation, default, null);
                        break;
                    case "endParaRPr": break;
                    case "AlternateContent":
                        var found = false;
                        for (var inner = _xml.Enter(); _xml.Next(inner);)
                        {
                            if (found) continue;
                            var before = (text.Length, unseen.Length, context.TimesHidden);
                            Runs();
                            found = (text.Length, unseen.Length, context.TimesHidden) != before;
                        }
                        break;
                    default: Runs(); break;
                }
        }

        void Run()
        {
            var look = default(Look);
            string? link = null;
            for (var at = _xml.Enter(); _xml.Next(at);)
                if (_xml.Name == "rPr") look = RunLook(out link);
                else if (_xml.Name == "t")
                {
                    var from = text.Length;
                    _xml.CopyText(text.Text);
                    Judge(from, look, link);
                }
        }

        void Judge(int from, Look look, string? link)
        {
            if (text.Length == from) return;
            if ((hidden ?? (look.Hidden == true ? HiddenReason.Invisible : look.Unseen(behind))) is { } why && !text.IsBlank(from))
            {
                if (unseen.Length > 0 && why != reason) context.Hide(unseen.Take().Text, reason, _sheet.Page, bounds);
                reason = why;
                unseen.Text.Append(text.Text, from, text.Length - from);
                if (!context.KeepHidden)
                {
                    text.Text.Length = from;
                    return;
                }
            }
            text.Mark(from, look.Style, link);
        }
    }

    private Look RunLook(out string? link)
    {
        var look = new Look { Bold = _xml.Is("b"), Italic = _xml.Is("i"), Strike = _xml["strike"] is "sngStrike" or "dblStrike", Size = _xml.Int("sz") / 100.0 };
        if (_xml.Int("baseline") is { } raised and not 0) look.Raised = raised > 0 ? TextStyle.Superscript : TextStyle.Subscript;
        link = null;
        var outlined = false;
        for (var at = _xml.Enter(); _xml.Next(at);)
            switch (_xml.Name)
            {
                case "ln":
                    for (var inner = _xml.Enter(); _xml.Next(inner);) if (_xml.Name.EndsWith("Fill", StringComparison.Ordinal)) outlined = _xml.Name != "noFill";
                    break;
                case "solidFill":
                    look.Colour = Colour();
                    if (_clear) look.Hidden = !outlined;
                    break;
                case "noFill": look.Hidden = !outlined; break;
                case "highlight": look.Behind = Colour(); break;
                case "hlinkClick" when Related(_xml.Prefixed("id")) is { External: true } target: link = Links.Safe(target.Target); break;
            }
        return look;
    }

    /// <summary>A number the way PowerPoint names its kinds: arabicPeriod is "1.", alphaLcParenR is "a)".</summary>
    internal static string Number(string scheme, int value)
    {
        var digits = scheme switch
        {
            _ when scheme.StartsWith("alphaLc", StringComparison.Ordinal) => ListNumbers.Letters(value),
            _ when scheme.StartsWith("alphaUc", StringComparison.Ordinal) => ListNumbers.Letters(value).ToUpperInvariant(),
            _ when scheme.StartsWith("romanLc", StringComparison.Ordinal) => ListNumbers.Roman(value),
            _ when scheme.StartsWith("romanUc", StringComparison.Ordinal) => ListNumbers.Roman(value).ToUpperInvariant(),
            _ => ListNumbers.Plain(value),
        };
        return scheme switch
        {
            _ when scheme.EndsWith("ParenBoth", StringComparison.Ordinal) => "(" + digits + ")",
            _ when scheme.EndsWith("ParenR", StringComparison.Ordinal) => digits + ")",
            _ when scheme.EndsWith("Plain", StringComparison.Ordinal) => digits,
            _ => digits + ".",
        };
    }

    private void Table(Shape shape, HiddenReason? hidden)
    {
        var table = new TableBuilder(context);
        var headers = 0;
        for (var at = _xml.Enter(); _xml.Next(at);)
            if (_xml.Name == "tblPr") headers = _xml.Is("firstRow") ? 1 : 0;
            else if (_xml.Name == "tr")
            {
                table.Row();
                for (var row = _xml.Enter(); _xml.Next(row);)
                {
                    if (_xml.Name != "tc") continue;
                    // The places a merged cell covers are written out as cells of their own.
                    if (_xml.Is("hMerge") || _xml.Is("vMerge")) { table.Skip(1); continue; }
                    int columns = Math.Clamp(_xml.Int("gridSpan") ?? 1, 1, 1_000), rows = _xml.Int("rowSpan") ?? 1;
                    var blocks = new List<Block>();
                    for (var cell = _xml.Enter(); _xml.Next(cell);)
                        if (_xml.Name == "txBody") Body(blocks, null, Look.Unknown, hidden, BlockRole.Body, shape.Bounds);
                    var (text, spans) = TableBuilder.Flat(blocks, context);
                    table.Add(text, spans, columns, rows, listed: true);
                }
            }
        if (table.Build(null, headers, _sheet.Page, bounds: shape.Bounds) is { } built) _sheet.Blocks.Add(built);
    }

    /// <summary>A sheet with nothing on it, which stands for a part of a package.</summary>
    public Sheet Open(string path, int? page, Sheet? below = null, double width = 0, double height = 0) => new()
    {
        Path = path, Relations = package.Relations(path), Page = page, Below = below, Width = width, Height = height,
        Light = below?.Light ?? 0xFFFFFF, Dark = below?.Dark ?? 0, Paper = below?.Paper ?? 0xFFFFFF, Ink = below?.Ink ?? 0, Body = below?.Body ?? new(),
    };
}
