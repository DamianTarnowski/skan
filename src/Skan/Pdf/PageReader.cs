using System.Runtime.InteropServices;
using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Follows what a page draws (clauses 8 and 9) and notes where the letters, lines, filled areas and pictures end up.</summary>
internal sealed class PageReader(PdfFile file, ReadContext context)
{
    private const int MostSaved = 512, MostForms = 24, MostMarks = 1 << 18, MostRules = 60_000, MostFills = 20_000, MostPictures = 20_000, MostPoints = 1 << 18, MostShapes = 1 << 21, MostAnnotations = 20_000;
    private const double Far = 1e7;
    private const int SmallForm = 1 << 16, FormsKept = 1 << 24;
    private const int MostGlyphs = 2_000_000;

    /// <summary>Room for glyphs that one page may leave to the next, so that one very full page does not hold its memory to the end.</summary>
    private const int MostKept = 1 << 15;

    private const int Unknown = -1;
    private static readonly string Unread = new('\uFFFD', 1); // stands for a letter that the font does not explain, until the mark around it does

    private enum Space : byte { Grey, Rgb, Cmyk, Tint, Other }

    private struct State
    {
        public Matrix Ctm;
        public PdfFont? Font;
        public double Size, CharSpace, WordSpace, Scale, Leading, Rise, LineWidth;
        public int Mode, Fill, Stroke;
        public Space FillSpace, StrokeSpace;
        public double Opacity, StrokeOpacity; // of what is filled, letters too, and of lines
        public bool IsBlended; // mixed with what is under it, as the mark of a highlighter
        public Bounds Clip; // what is drawn outside of it is not seen
        public bool IsRough; // the clip is of another shape than a rectangle, and what is known is only the rectangle around it

        /// <summary>The colour that is seen; not known when what lies under it shines through.</summary>
        public readonly int Seen => Opacity < 0.9 || IsBlended ? Unknown : Fill;
        public readonly int SeenStroke => StrokeOpacity < 0.9 || IsBlended ? Unknown : Stroke;
        public readonly bool IsFaint => Opacity <= 0.05;

        public static State At(Matrix ctm) => new() { Ctm = ctm, Size = 1, Scale = 1, LineWidth = 1, Opacity = 1, StrokeOpacity = 1, Clip = new(-1e9, -1e9, 1e9, 1e9) };
    }

    private readonly Dictionary<Dict, PdfFont> _fonts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStream, object?> _programs = new(ReferenceEqualityComparer.Instance);
    private readonly List<ContentLexer> _lexers = []; // one for each depth of forms
    private readonly Dictionary<PdfStream, ArraySegment<byte>> _formContents = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfStream> _open = new(ReferenceEqualityComparer.Instance);
    private readonly List<(double X, double Y, bool IsMove, bool IsCurve)> _path = [];
    private readonly State[] _saved = new State[MostSaved];
    private readonly HashSet<int> _hiddenLayers = HiddenLayers(file, context);
    private readonly Dictionary<Dict, bool> _groups = new(ReferenceEqualityComparer.Instance); // of layers, and whether they are hidden
    private int _savedCount, _forms, _kept, _mark, _hiddenDepth, _number, _meanings, _shapes;
    private bool _clips;
    private PageDrawing _page = new(0, 0);
    private State _s;
    private Matrix _tm = Matrix.One, _line = Matrix.One;

    private readonly record struct Open(byte[]? ActualText, int From, int Before, bool IsHidden);
    private readonly Stack<Open> _marks = [];

    /// <summary>What the page draws. It holds until the next page is read, which takes over its list of glyphs: that is by far the largest thing of a page.</summary>
    public PageDrawing Read(PdfPage page, int number)
    {
        _number = number;
        var unit = page.Unit;
        var (left, bottom, right, top) = (page.Box[0] * unit, page.Box[1] * unit, page.Box[2] * unit, page.Box[3] * unit);
        var isTurned = page.Turns % 2 == 1;
        var glyphs = _page.Glyphs.Capacity <= MostKept ? _page.Glyphs : [];
        glyphs.Clear();
        _shapes = 0;
        _page = isTurned ? new(top - bottom, right - left, glyphs) : new(right - left, top - bottom, glyphs);
        // From the units of the page, which grow upwards, to those of a reader, which grow downwards from the corner seen as the upper left one.
        var start = page.Turns switch
        {
            0 => new Matrix(unit, 0, 0, -unit, -left, top),
            1 => new Matrix(0, unit, unit, 0, -bottom, -left),
            2 => new Matrix(-unit, 0, 0, unit, right, -bottom),
            _ => new Matrix(0, -unit, -unit, 0, top, right),
        };
        (_s, _savedCount, _mark, _hiddenDepth, _meanings) = (State.At(start), 0, -1, 0, 0);
        _marks.Clear();
        var content = file.Contents(page, out var isWhole);
        if (!isWhole) context.Warn(WarningKind.LeftOut, "A part of what the page draws is missing or cannot be unpacked.", number);
        Run(content, page.Resources);
        if (file.Get(page.Dict["Annots"]) is List<object?> annotations)
            for (var i = 0; i < annotations.Count && i < MostAnnotations; i++) if (file.Get(annotations[i]) is Dict annotation) Annotate(annotation, start);
        if (_page.Fills.Count >= MostFills) context.Warn(WarningKind.LeftOut, "The page has so many painted areas that text which cannot be seen on them may have been taken for ordinary text.", number);
        return _page;
    }

    /// <summary>Layers that the document opens with switched off.</summary>
    private static HashSet<int> HiddenLayers(PdfFile file, ReadContext context)
    {
        var hidden = new HashSet<int>();
        var layers = file.DictOf(file.Root?["OCProperties"]);
        var settings = file.DictOf(layers?["D"]);
        if (file.NameOf(settings?["BaseState"]) == "OFF")
        {
            foreach (var number in Numbers(layers?["OCGs"])) hidden.Add(number);
            foreach (var number in Numbers(settings?["ON"])) hidden.Remove(number);
        }
        foreach (var number in Numbers(settings?["OFF"])) hidden.Add(number);
        return hidden;

        IEnumerable<int> Numbers(object? list)
        {
            if (file.Get(list) is not List<object?> all) yield break;
            context.Work(all.Count);
            foreach (var one in all) if (one is Ref r) yield return r.Number;
        }
    }

    private bool IsHiddenLayer(object? layer)
    {
        if (layer is Ref r && _hiddenLayers.Contains(r.Number)) return true;
        if (layer is null || file.DictOf(layer) is not { } group || file.NameOf(group["Type"]) != "OCMD") return false;
        if (_groups.TryGetValue(group, out var known)) return known;
        // A group of layers, and which of them have to be on for it to be seen (8.11.2.2).
        int on = 0, off = 0;
        foreach (var one in file.Get(group["OCGs"]) as List<object?> ?? [group["OCGs"]])
        {
            context.Work();
            if (one is not Ref member) continue;
            if (_hiddenLayers.Contains(member.Number)) off++; else on++;
        }
        return _groups[group] = file.NameOf(group["P"]) switch { "AllOn" => off > 0, "AnyOff" => on > 0 && off == 0, "AllOff" => on > 0, _ => off > 0 && on == 0 };
    }

    private void Annotate(Dict annotation, in Matrix start)
    {
        context.Work(4);
        var kind = file.NameOf(annotation["Subtype"]);
        var before = _page.Glyphs.Count;
        if ((file.IntOf(annotation["F"]) & 0x22) != 0 || kind == "Popup" || file.NumbersOf(annotation["Rect"], 4) is not { } r) return; // hidden, or shown only on a screen when asked
        var place = start.Around(r[0], r[1], r[2], r[3]);
        if (kind == "Link")
        {
            if (file.DictOf(annotation["A"]) is { } action && file.NameOf(action["S"]) == "URI" && Links.Safe(file.TextOf(action["URI"])) is { } address) _page.Links.Add(new(place, address));
            return;
        }
        if (kind == "Widget" && Inherited(annotation, "FT") is Name { Value: "Btn" } && (file.IntOf(Inherited(annotation, "Ff")) & PushButton) == 0)
        {
            Box(annotation, place);
            return;
        }
        var look = file.Get(file.DictOf(annotation["AP"])?["N"]);
        if (look is Dict states) look = file.Get(states[file.NameOf(annotation["AS"]) ?? "Off"]);
        if (look is PdfStream form && file.NumbersOf(form.Dict["BBox"], 4) is { } box)
        {
            // The box of the form, after its own matrix, is stretched over the place of the annotation (12.5.5).
            var m = MatrixOf(form.Dict["Matrix"]);
            var from = m.Around(box[0], box[1], box[2], box[3]);
            double x = from.Width > 0 ? Math.Abs(r[2] - r[0]) / from.Width : 1, y = from.Height > 0 ? Math.Abs(r[3] - r[1]) / from.Height : 1;
            _s = State.At(new Matrix(x, 0, 0, y, Math.Min(r[0], r[2]) - from.Left * x, Math.Min(r[1], r[3]) - from.Top * y) * start);
            Form(form, new Dict());
        }
        else if (kind == "Widget" && Inherited(annotation, "FT") is Name { Value: "Tx" or "Ch" } && file.TextOf(Inherited(annotation, "V")) is { } value)
        {
            // A field that was filled in by a program that left drawing it to the viewer.
            Write(value, place);
        }
        else if (kind == "FreeText" && file.TextOf(annotation["Contents"]) is { } note) Write(note, place);
        if (kind == "Widget" && _page.Glyphs.Count > before) _page.Fields.Add((before, _page.Glyphs.Count, place));
    }

    private const int PushButton = 1 << 16, RadioButton = 1 << 15; // 12.7.5.2.1

    /// <summary>A box to tick, or one of several that exclude each other. How it is drawn says nothing to a program, often not even a letter; whether it is ticked does.</summary>
    private void Box(Dict widget, Bounds place)
    {
        var state = file.NameOf(widget["AS"]);
        if (state is null && file.NameOf(Inherited(widget, "V")) is { } value)
        {
            // What was chosen of several that exclude each other is kept with all of them, so each has to have a look for it, or be the only one. A box to tick may be shown more than once.
            var states = file.Get(file.DictOf(widget["AP"])?["N"]) as Dict;
            var isOneOfMany = (file.IntOf(Inherited(widget, "Ff")) & RadioButton) != 0 && widget["V"] is null && file.Get(file.DictOf(widget["Parent"])?["Kids"]) is List<object?> { Count: > 1 };
            if (states is not null ? states[value] is not null : !isOneOfMany) state = value;
        }
        var size = Math.Clamp(place.Height * 0.8, 1.5, 14);
        var (middle, half) = ((place.Left + place.Right) / 2, Math.Min(place.Width, size) / 2);
        var before = _page.Glyphs.Count;
        _page.Glyphs.Add(new() { Text = state is null or "Off" ? "☐" : "☒", X0 = middle - half, X1 = middle + half, Y0 = (place.Top + place.Bottom) / 2 + size * 0.35, Y1 = (place.Top + place.Bottom) / 2 + size * 0.35, Size = size, Mark = -1 });
        _page.Fields.Add((before, before + 1, place));
    }

    /// <summary>Sets a text into a box, in letters as large as fit in, for want of anything that says how.</summary>
    private void Write(string text, Bounds place)
    {
        context.Characters(text.Length);
        var lineBreaks = text.AsSpan().Count('\n');
        var size = Math.Clamp(Math.Min(place.Height * 0.7 / (1 + lineBreaks), Math.Max(Math.Min(place.Height * 0.7, 2 * place.Width / text.Length), Math.Sqrt(place.Width * place.Height / (0.7 * text.Length)))), 1.5, 11);
        double x = place.Left + 2, y = place.Height < 2 * size ? place.Bottom - size * 0.3 : place.Top + size;
        for (var from = 0; from < text.Length;)
        {
            var end = from;
            while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
            context.Work();
            if (end > from)
            {
                var width = (end - from) * size / 2;
                if (x + width > place.Right && x > place.Left + 2) (x, y) = (place.Left + 2, y + 1.2 * size);
                _page.Glyphs.Add(new() { Text = text[from..end], X0 = x, X1 = x + width, Y0 = y, Y1 = y, Size = size, Mark = -1 });
                x += width + size / 2;
            }
            if (end < text.Length && text[end] == '\n') (x, y) = (place.Left + 2, y + 1.2 * size);
            from = end + 1;
        }
    }

    private object? Inherited(Dict? field, string key)
    {
        for (var i = 0; field is not null && i < 16; i++, field = file.DictOf(field["Parent"])) if (file.Get(field[key]) is { } value) return value;
        return null;
    }

    private Matrix MatrixOf(object? o) => file.NumbersOf(o, 6) is { } m ? new(m[0], m[1], m[2], m[3], m[4], m[5]) : Matrix.One;

    private void Form(PdfStream form, Dict outer)
    {
        if (_forms >= MostForms)
        {
            context.Warn(WarningKind.LeftOut, "Drawings lie in each other too deep; those inside were left out.");
            return;
        }
        if (IsHiddenLayer(form.Dict["OC"])) _hiddenDepth++;
        else if (!_open.Add(form)) return; // it draws itself
        _forms++;
        context.Work(200); // two forms that each draw the next one twice make millions out of a few lines
        var (state, tm, line, floor) = (_s, _tm, _line, _savedCount);
        _s.Ctm = MatrixOf(form.Dict["Matrix"]) * _s.Ctm;
        if (file.NumbersOf(form.Dict["BBox"], 4) is { } box && box[0] != box[2] && box[1] != box[3]) Clip(_s.Ctm.Around(box[0], box[1], box[2], box[3]), IsUpright(_s.Ctm));
        if (!_formContents.TryGetValue(form, out var content))
        {
            content = PdfFile.Segment(file.Data(form));
            if (content.Count <= SmallForm && _kept + content.Count <= FormsKept) // a letterhead is drawn on every page
            {
                _formContents[form] = content;
                _kept += content.Count;
            }
        }
        Run(content, file.DictOf(form.Dict["Resources"]) ?? outer);
        (_s, _tm, _line, _savedCount) = (state, tm, line, floor);
        _forms--;
        if (!_open.Remove(form)) _hiddenDepth--;
    }

    private void Run(ArraySegment<byte> content, Dict resources)
    {
        while (_lexers.Count <= _forms) _lexers.Add(new(context));
        var lexer = _lexers[_forms];
        lexer.Start(content);
        int saved = _savedCount, marks = _marks.Count;
        _clips = false;
        (double X, double Y) begin = default;
        double N(int fromEnd) => lexer.Number(fromEnd);
        object? Resource(string kind, string? name) => name is null ? null : file.DictOf(resources[kind])?[name];
        while (lexer.Next() is not 0 and var op)
        {
            switch (op)
            {
                case Op.Save:
                    if (_savedCount < MostSaved) _saved[_savedCount++] = _s;
                    break;
                case Op.Restore:
                    if (_savedCount > saved) _s = _saved[--_savedCount];
                    break;
                case Op.Matrix:
                    _s.Ctm = new Matrix(N(6), N(5), N(4), N(3), N(2), N(1)) * _s.Ctm;
                    break;
                case Op.LineWidth:
                    _s.LineWidth = N(1);
                    break;
                case Op.State:
                    if (file.DictOf(Resource("ExtGState", lexer.Name(1))) is { } settings) Set(settings);
                    break;

                case Op.BeginText:
                    _tm = _line = Matrix.One;
                    break;
                case Op.Font:
                    _s.Size = N(1);
                    _s.Font = FontOf(file.DictOf(Resource("Font", lexer.Name(2))));
                    break;
                case Op.CharSpace:
                    _s.CharSpace = N(1);
                    break;
                case Op.WordSpace:
                    _s.WordSpace = N(1);
                    break;
                case Op.Scale:
                    _s.Scale = N(1) / 100;
                    break;
                case Op.Leading:
                    _s.Leading = N(1);
                    break;
                case Op.Rise:
                    _s.Rise = N(1);
                    break;
                case Op.Mode:
                    _s.Mode = (int)N(1);
                    break;
                case Op.Move:
                    Advance(N(2), N(1));
                    break;
                case Op.MoveLeading:
                    _s.Leading = -N(1);
                    Advance(N(2), N(1));
                    break;
                case Op.TextMatrix:
                    _tm = _line = new(N(6), N(5), N(4), N(3), N(2), N(1));
                    break;
                case Op.NextLine:
                    Advance(0, -_s.Leading);
                    break;
                case Op.ShowLineSpaced:
                    _s.WordSpace = N(3);
                    _s.CharSpace = N(2);
                    goto case Op.ShowLine;
                case Op.ShowLine:
                    Advance(0, -_s.Leading);
                    goto case Op.Show;
                case Op.Show:
                    if (lexer.Count > 0 && lexer.Operands[^1] is { Kind: OperandKind.String } text) Show(lexer.Bytes(text));
                    break;
                case Op.ShowMany:
                    foreach (var part in lexer.Operands)
                        if (part.Kind == OperandKind.String) Show(lexer.Bytes(part));
                        else if (part.Kind == OperandKind.Number)
                        {
                            var shift = -part.Number / 1000 * _s.Size;
                            _tm = (_s.Font is { IsVertical: true } ? new Matrix(1, 0, 0, 1, 0, shift) : new Matrix(1, 0, 0, 1, shift * _s.Scale, 0)) * _tm;
                        }
                    break;

                case Op.FillGrey:
                    (_s.FillSpace, _s.Fill) = (Space.Grey, Grey(N(1)));
                    break;
                case Op.FillRgb:
                    (_s.FillSpace, _s.Fill) = (Space.Rgb, Rgb(N(3), N(2), N(1)));
                    break;
                case Op.FillCmyk:
                    (_s.FillSpace, _s.Fill) = (Space.Cmyk, Cmyk(N(4), N(3), N(2), N(1)));
                    break;
                case Op.FillSpace:
                    _s.FillSpace = SpaceOf(lexer.Name(1), resources);
                    _s.Fill = _s.FillSpace == Space.Other ? Unknown : 0;
                    break;
                case Op.FillColour or Op.FillColourNamed:
                    _s.Fill = Colour(_s.FillSpace, lexer);
                    break;
                case Op.StrokeGrey:
                    (_s.StrokeSpace, _s.Stroke) = (Space.Grey, Grey(N(1)));
                    break;
                case Op.StrokeRgb:
                    (_s.StrokeSpace, _s.Stroke) = (Space.Rgb, Rgb(N(3), N(2), N(1)));
                    break;
                case Op.StrokeCmyk:
                    (_s.StrokeSpace, _s.Stroke) = (Space.Cmyk, Cmyk(N(4), N(3), N(2), N(1)));
                    break;
                case Op.StrokeSpace:
                    _s.StrokeSpace = SpaceOf(lexer.Name(1), resources);
                    _s.Stroke = _s.StrokeSpace == Space.Other ? Unknown : 0;
                    break;
                case Op.StrokeColour or Op.StrokeColourNamed:
                    _s.Stroke = Colour(_s.StrokeSpace, lexer);
                    break;

                case Op.Object:
                    if (file.Get(Resource("XObject", lexer.Name(1))) is not PdfStream drawn)
                    {
                        context.Warn(WarningKind.LeftOut, "The page draws something that is not in the file.", _number);
                        break;
                    }
                    if (file.NameOf(drawn.Dict["Subtype"]) != "Image") Form(drawn, resources);
                    else if (!IsHiddenLayer(drawn.Dict["OC"])) Picture(drawn, drawn.Dict, default);
                    break;
                case Op.InlinePicture:
                    var (dict, data) = lexer.InlinePicture();
                    if (file.Get(dict["CS"] ?? dict["ColorSpace"]) is Name space && file.DictOf(resources["ColorSpace"])?[space.Value] is { } known) dict["CS"] = known;
                    Picture(null, dict, data);
                    break;
                case Op.Shade:
                    AddFill(new(0, 0, _page.Width, _page.Height), Unknown); // all that the clip lets through
                    break;

                case Op.BeginMark or Op.BeginMarkWith:
                    BeginMark(lexer, op == Op.BeginMark ? lexer.Name(1) : lexer.Name(2), op == Op.BeginMark ? null : lexer.Count > 0 && lexer.Operands[^1] is { Dict: { } direct } ? direct : Resource("Properties", lexer.Name(1)));
                    break;
                case Op.EndMark:
                    if (_marks.Count > marks) EndMark();
                    break;

                case Op.PathMove:
                    begin = _s.Ctm.At(N(2), N(1));
                    AddPoint(begin, isMove: true);
                    break;
                case Op.PathLine:
                    AddPoint(_s.Ctm.At(N(2), N(1)));
                    break;
                case Op.PathCurve or Op.PathCurveV or Op.PathCurveY:
                    var last = _s.Ctm.At(N(2), N(1));
                    if (_path.Count > 0)
                    {
                        var from = (_path[^1].X, _path[^1].Y);
                        Curve(from, op == Op.PathCurveV ? from : op == Op.PathCurveY ? _s.Ctm.At(N(4), N(3)) : _s.Ctm.At(N(6), N(5)), op == Op.PathCurveY ? last : _s.Ctm.At(N(4), N(3)), last);
                    }
                    AddPoint(last, isCurve: true);
                    break;
                case Op.PathClose:
                    AddPoint(begin);
                    break;
                case Op.PathRectangle:
                    double x = N(4), y = N(3), w = N(2), h = N(1);
                    begin = _s.Ctm.At(x, y);
                    AddPoint(begin, isMove: true);
                    AddPoint(_s.Ctm.At(x + w, y));
                    AddPoint(_s.Ctm.At(x + w, y + h));
                    AddPoint(_s.Ctm.At(x, y + h));
                    AddPoint(begin);
                    break;
                case Op.Stroke or Op.CloseStroke:
                    if (op == Op.CloseStroke && _path.Count > 0) AddPoint(begin);
                    Paint(false, true);
                    break;
                case Op.Fill or Op.FillOld or Op.FillEvenOdd:
                    Paint(true, false, op == Op.FillEvenOdd);
                    break;
                case Op.FillStroke or Op.FillStrokeEvenOdd or Op.CloseFillStroke or Op.CloseFillStrokeEvenOdd:
                    if (_path.Count > 0 && op is Op.CloseFillStroke or Op.CloseFillStrokeEvenOdd) AddPoint(begin);
                    Paint(true, true, op is Op.FillStrokeEvenOdd or Op.CloseFillStrokeEvenOdd);
                    break;
                case Op.Clip or Op.ClipEvenOdd:
                    _clips = true;
                    break;
                case Op.PathEnd:
                    EndPath();
                    break;
            }
        }
        while (_marks.Count > marks) EndMark();
        _clips = false;
        _path.Clear();
    }

    private void Set(Dict settings)
    {
        if (file.Get(settings["Font"]) is List<object?> { Count: >= 2 } font) (_s.Font, _s.Size) = (FontOf(file.DictOf(font[0])), file.NumberOf(font[1], 1));
        if (file.Get(settings["ca"]) is double opacity) _s.Opacity = opacity;
        if (file.Get(settings["CA"]) is double lines) _s.StrokeOpacity = lines;
        if (settings.Has("BM")) _s.IsBlended = (file.Get(settings["BM"]) is List<object?> { Count: > 0 } modes ? file.NameOf(modes[0]) : file.NameOf(settings["BM"])) is not ("Normal" or "Compatible" or null);
        if (settings.Has("SMask")) _s.IsBlended |= file.Get(settings["SMask"]) is Dict;
        if (file.Get(settings["LW"]) is double width) _s.LineWidth = width;
    }

    private void Advance(double x, double y) => _tm = _line = new Matrix(1, 0, 0, 1, x, y) * _line;

    private PdfFont? FontOf(Dict? font)
    {
        if (font is null) return null;
        if (!_fonts.TryGetValue(font, out var known)) _fonts[font] = known = new(file, font, _programs, context);
        return known;
    }

    private static double Unit(double v) => Math.Clamp(v, 0, 1);
    private static int Rgb(double r, double g, double b) => (int)(Unit(r) * 255) << 16 | (int)(Unit(g) * 255) << 8 | (int)(Unit(b) * 255);
    private static int Grey(double v) => Rgb(v, v, v);
    private static int Cmyk(double c, double m, double y, double k) => Rgb((1 - Unit(c)) * (1 - Unit(k)), (1 - Unit(m)) * (1 - Unit(k)), (1 - Unit(y)) * (1 - Unit(k)));

    private Space SpaceOf(string? name, Dict resources)
    {
        switch (name)
        {
            case null or "Pattern": return Space.Other;
            case "DeviceGray" or "CalGray" or "G": return Space.Grey;
            case "DeviceRGB" or "CalRGB" or "RGB": return Space.Rgb;
            case "DeviceCMYK" or "CMYK": return Space.Cmyk;
        }
        var space = file.Get(file.DictOf(resources["ColorSpace"])?[name]);
        if (space is Name other) return other.Value == name ? Space.Other : SpaceOf(other.Value, new Dict());
        if (space is not List<object?> { Count: > 0 } list) return Space.Other;
        return file.NameOf(list[0]) switch
        {
            "ICCBased" when list.Count > 1 => file.IntOf(file.DictOf(list[1])?["N"]) switch { 1 => Space.Grey, 3 => Space.Rgb, 4 => Space.Cmyk, _ => Space.Other },
            "CalGray" => Space.Grey,
            "CalRGB" => Space.Rgb,
            "Separation" or "DeviceN" => Space.Tint,
            _ => Space.Other,
        };
    }

    private static int Colour(Space space, ContentLexer lexer)
    {
        if (lexer.Count == 0 || lexer.Operands[^1].Kind != OperandKind.Number) return Unknown;
        double N(int fromEnd) => lexer.Number(fromEnd);
        switch (space)
        {
            case Space.Grey: return Grey(N(1));
            case Space.Rgb: return Rgb(N(3), N(2), N(1));
            case Space.Cmyk: return Cmyk(N(4), N(3), N(2), N(1));
            case Space.Tint: // no ink is white; how the inks look is not known, but it is not white
                double most = 0;
                for (var i = 1; i <= lexer.Count; i++) most = Math.Max(most, N(i));
                return most < 0.02 ? 0xFFFFFF : most > 0.98 ? 0x010101 : Unknown;
            default: return Unknown;
        }
    }

    private void BeginMark(ContentLexer lexer, string? tag, object? properties)
    {
        if (_marks.Count >= 4096 || _page.Marks.Count >= MostMarks) return;
        var isHidden = tag == "OC" && IsHiddenLayer(properties);
        if (isHidden) _hiddenDepth++;
        var dict = file.DictOf(properties);
        var meaning = file.Get(dict?["ActualText"]) as byte[];
        if (meaning is not null) _meanings++;
        _marks.Push(new(meaning, _page.Glyphs.Count, _mark, isHidden));
        var inArtifact = _mark >= 0 && _page.Marks[_mark].IsArtifact;
        if (tag == "Artifact") Mark(new(-1, true, file.NameOf(dict?["Subtype"]) ?? file.NameOf(dict?["Type"])));
        else if (!inArtifact && _forms == 0 && file.Get(dict?["MCID"]) is double and >= 0 and < int.MaxValue and var number) Mark(new((int)number, false, tag));

        void Mark(ContentMark mark)
        {
            _mark = _page.Marks.Count;
            _page.Marks.Add(mark);
        }
    }

    private void EndMark()
    {
        var mark = _marks.Pop();
        _mark = mark.Before;
        if (mark.IsHidden) _hiddenDepth--;
        if (mark.ActualText is null) return;
        _meanings--;
        if (mark.From >= _page.Glyphs.Count) return;
        // The file says what these glyphs mean together, for example that a hyphen is only there because the line ends.
        var glyphs = CollectionsMarshal.AsSpan(_page.Glyphs)[mark.From..];
        context.Work(1 + mark.ActualText.Length / 16);
        var text = PdfText.Decode(mark.ActualText).Trim('\u200B', '\uFEFF', '\0');
        context.Characters(text.Length);
        int characters = 0, silent = 0, drawn = 0;
        foreach (var c in text.EnumerateRunes())
        {
            characters++;
            if (IsSilent(c)) silent++;
        }
        foreach (ref readonly var g in glyphs) drawn += g.Text.Length;
        if (silent > 0 && characters != glyphs.Length)
        {
            // Nothing is drawn for them.
            text = string.Concat(text.EnumerateRunes().Where(static c => !IsSilent(c)));
            characters -= silent;
        }
        if (characters > 4 * drawn + 16)
        {
            // A word or two may be written out where an abbreviation or a sign is drawn, but not a story.
            Unseen(text, HiddenReason.NotDrawn);
            _page.Unreadable += _page.Glyphs.RemoveAll(g => ReferenceEquals(g.Text, Unread));
            return;
        }
        if (characters == glyphs.Length)
        {
            var i = 0;
            var kept = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                var glyph = glyphs[i++];
                if (IsSilent(rune)) continue;
                glyph.Text = rune.IsBmp ? ((char)rune.Value).ToString() : rune.ToString();
                glyphs[kept++] = glyph;
            }
            _page.Glyphs.RemoveRange(mark.From + kept, i - kept);
            return;
        }
        var (first, last) = (glyphs[0], glyphs[^1]);
        _page.Glyphs.RemoveRange(mark.From, glyphs.Length);
        if (text.Length == 0) return;
        if (Math.Abs(last.Y0 - first.Y0) >= first.Size || Math.Abs(last.X0 - first.X0) < 0.01 && Math.Abs(last.Y0 - first.Y0) < 0.01) last = first;
        // Each word gets its share of the way from the first glyph to the last.
        for (var at = 0; at < text.Length;)
        {
            var end = at;
            while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
            if (end > at)
            {
                double a = (double)at / text.Length, b = (double)end / text.Length;
                _page.Glyphs.Add(first with
                {
                    Text = text[at..end], X0 = first.X0 + (last.X1 - first.X0) * a, Y0 = first.Y0 + (last.Y1 - first.Y0) * a, X1 = first.X0 + (last.X1 - first.X0) * b, Y1 = first.Y0 + (last.Y1 - first.Y0) * b,
                });
                if (end < text.Length) _page.Glyphs.Add(_page.Glyphs[^1] with { Text = " ", X0 = _page.Glyphs[^1].X1, Y0 = _page.Glyphs[^1].Y1 });
            }
            at = end + 1;
        }
    }

    /// <summary>Signs for machines, such as the U+0007 that InDesign writes where the lines below are to begin.</summary>
    private static bool IsSilent(Rune c) => Rune.IsControl(c) && !Rune.IsWhiteSpace(c);

    private void Show(ReadOnlySpan<byte> s)
    {
        if (_s.Font is not { } font)
        {
            _page.Unreadable += s.Length;
            return;
        }
        var toPage = _tm * _s.Ctm;
        double width = _s.Size * _s.Scale, a = width * toPage.A, b = width * toPage.B, c = _s.Size * toPage.C, d = _s.Size * toPage.D;
        var (x, y) = toPage.At(0, _s.Rise);
        var size = Math.Sqrt(c * c + d * d) * font.Em;
        var isVertical = font.IsVertical;
        var angle = isVertical ? Angle(-c, -d) : Angle(a, b);
        // Filled, outlined, both or neither (9.3.6); from 4 on, what is drawn later is seen only through the letters.
        var mode = _s.Mode is >= 0 and <= 7 ? _s.Mode & 3 : 0;
        var isWindow = _s.Mode == 7;
        var isLine = mode == 1 || mode == 2 && _s.Seen >= 0xF0F0F0; // white letters with a dark outline are seen
        var isVisible = mode != 3 && !(isLine ? _s.StrokeOpacity <= 0.05 : _s.IsFaint);
        var colour = isLine ? _s.SeenStroke : _s.Seen;
        if (_s.Mode is >= 4 and <= 7) _s.IsRough = true;
        double riseX = 0.7 * c * font.Em, riseY = 0.7 * d * font.Em;
        double moved = 0;
        context.Work(s.Length);
        while (!s.IsEmpty)
        {
            s = s[font.Next(s, out var glyph)..];
            var advance = isVertical ? -_s.Size + _s.CharSpace : (glyph.Width * _s.Size + _s.CharSpace + (glyph.IsSpace ? _s.WordSpace : 0)) * _s.Scale;
            if (glyph.Text is null && _meanings == 0)
            {
                if (glyph.Width != 0 && isVisible) _page.Unreadable++;
            }
            else
            {
                var (x1, y1) = isVertical ? (x - c, y - d) : (x + a * glyph.Width, y + b * glyph.Width);
                if (size > 0.01 && double.IsFinite(x1 + y1 + size) && Math.Abs(x1) + Math.Abs(y1) < 1e6)
                {
                    var text = glyph.Text ?? Unread; // what it means is said by the mark around it
                    context.Characters(text.Length);
                    if (_page.Glyphs.Count >= MostGlyphs) throw new ReadStopped(ReadRejection.TooLarge, $"A page has more than {MostGlyphs} letters.");
                    _page.Glyphs.Add(new()
                    {
                        Text = text, X0 = x, Y0 = y, X1 = x1, Y1 = y1, Size = size, Font = font, Colour = colour, Mark = _mark, Angle = angle,
                        IsInvisible = !isVisible, IsWindow = isWindow, IsInHiddenLayer = _hiddenDepth > 0, IsCut = IsCut(x, y, x1, y1, riseX, riseY),
                    });
                }
                else if (glyph.Text is not null) Unseen(glyph.Text, size > 0.01 ? HiddenReason.OutsidePage : HiddenReason.TooSmall);
            }
            moved += advance;
            if (isVertical) (x, y) = (x + advance * toPage.C, y + advance * toPage.D);
            else (x, y) = (x + advance * toPage.A, y + advance * toPage.B);
        }
        _tm = (isVertical ? new Matrix(1, 0, 0, 1, 0, moved) : new Matrix(1, 0, 0, 1, moved, 0)) * _tm;

        static short Angle(double x, double y)
        {
            if (y == 0 && x > 0) return 0;
            var degrees = ((int)Math.Round(Math.Atan2(y, x) * 180 / Math.PI) + 360) % 360;
            return (short)(degrees % 90 is <= 2 or >= 88 ? (degrees + 2) / 90 * 90 % 360 : degrees);
        }
    }

    private void Unseen(string text, HiddenReason reason)
    {
        context.Characters(text.Length);
        if (!_page.Unseen.TryGetValue(reason, out var all)) _page.Unseen[reason] = all = new();
        if (reason == HiddenReason.NotDrawn && all.Length > 0) all.Append(' ');
        all.Append(text);
    }

    /// <summary>Whether a letter lies outside of the clip, but for a sliver.</summary>
    private bool IsCut(double x0, double y0, double x1, double y1, double riseX, double riseY)
    {
        double left = Math.Min(x0, x1) + Math.Min(0, riseX), right = Math.Max(x0, x1) + Math.Max(0, riseX), top = Math.Min(y0, y1) + Math.Min(0, riseY), bottom = Math.Max(y0, y1) + Math.Max(0, riseY);
        double width = 0.2 * (right - left), height = 0.2 * (bottom - top);
        return right - width < _s.Clip.Left || left + width > _s.Clip.Right || bottom - height < _s.Clip.Top || top + height > _s.Clip.Bottom;
    }

    private static bool IsUpright(in Matrix m) => Math.Abs(m.B) + Math.Abs(m.C) < 1e-6 * (Math.Abs(m.A) + Math.Abs(m.D)) || Math.Abs(m.A) + Math.Abs(m.D) < 1e-6 * (Math.Abs(m.B) + Math.Abs(m.C));

    private void Clip(Bounds to, bool isExact)
    {
        if (!double.IsFinite(to.Left + to.Top + to.Right + to.Bottom)) return;
        _s.Clip = Common(_s.Clip, to);
        _s.IsRough |= !isExact;
    }

    /// <summary>What two rectangles share; one without any width or height when they are apart.</summary>
    private static Bounds Common(Bounds a, Bounds b)
    {
        double left = Math.Max(a.Left, b.Left), top = Math.Max(a.Top, b.Top);
        return new(left, top, Math.Max(left, Math.Min(a.Right, b.Right)), Math.Max(top, Math.Min(a.Bottom, b.Bottom)));
    }

    /// <summary>Forgets the path, after making the clip of it when an operator before asked for that.</summary>
    private void EndPath()
    {
        if (_clips && _path.Count is > 0 and < MostPoints)
        {
            double x0 = double.MaxValue, y0 = x0, x1 = double.MinValue, y1 = x1;
            context.Work(_path.Count / 8);
            var isLevel = _path.Count is 4 or 5;
            for (var i = 0; i < _path.Count; i++)
            {
                var (x, y, isMove, isCurve) = _path[i];
                (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                isLevel &= !isCurve && isMove == (i == 0) && (i == 0 || Math.Abs(x - _path[i - 1].X) < 0.01 != Math.Abs(y - _path[i - 1].Y) < 0.01);
            }
            Clip(new(x0, y0, x1, y1), isLevel);
        }
        _clips = false;
        _path.Clear();
    }

    private void Picture(PdfStream? stream, Dict dict, ReadOnlyMemory<byte> inline)
    {
        if (_hiddenDepth > 0) return;
        var place = _s.Ctm.Around(0, 0, 1, 1);
        if (!double.IsFinite(place.Left + place.Top + place.Right + place.Bottom)) return;
        var seen = Common(place, _s.Clip);
        if (seen.Width * seen.Height > 0) place = seen;
        if (_page.Pictures.Count < MostPictures) _page.Pictures.Add(new(place, stream, dict, inline, _mark, _page.Glyphs.Count));
        else context.Warn(WarningKind.LeftOut, "The page has too many pictures; the last ones were left out.", _number);
        var isWhole = _s is { Opacity: >= 0.9, IsBlended: false } && IsUpright(_s.Ctm) && !dict.Has("SMask") && !dict.Has("Mask") && file.Get(dict["ImageMask"] ?? dict["IM"]) is not true;
        AddFill(place, Unknown, isWhole ? Cover.Picture : Cover.None);
    }

    private void AddFill(Bounds place, int colour, Cover cover = Cover.None, Shape? shape = null)
    {
        if (_page.Fills.Count >= MostFills) return;
        place = Common(place, _s.Clip);
        if (place.Width > 0 && place.Height > 0) _page.Fills.Add(new(place, colour, _page.Glyphs.Count, _s.IsRough ? Cover.None : cover) { Shape = shape });
    }

    private void AddPoint((double X, double Y) at, bool isMove = false, bool isCurve = false)
    {
        if (double.IsNaN(at.X + at.Y)) return;
        // What is far outside of the page stays there, near enough to count with.
        if (_path.Count < MostPoints) _path.Add((Math.Clamp(at.X, -Far, Far), Math.Clamp(at.Y, -Far, Far), isMove, isCurve));
        else context.Warn(WarningKind.LeftOut, "A figure on the page has too many points; what it covers may have been told wrongly.", _number);
    }

    /// <summary>Points along a curve, without its ends: these alone say little about where it runs and how much room it takes.</summary>
    private void Curve((double X, double Y) from, (double X, double Y) first, (double X, double Y) second, (double X, double Y) last)
    {
        var size = Math.Max(Math.Max(Math.Abs(first.X - from.X), Math.Abs(first.Y - from.Y)), Math.Max(Math.Max(Math.Abs(second.X - from.X), Math.Abs(second.Y - from.Y)), Math.Max(Math.Abs(last.X - from.X), Math.Abs(last.Y - from.Y))));
        var parts = size < 4 ? 2 : 8;
        context.Work(parts / 4);
        for (var i = 1; i < parts; i++)
        {
            double t = (double)i / parts, u = 1 - t, a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            AddPoint((a * from.X + b * first.X + c * second.X + d * last.X, a * from.Y + b * first.Y + c * second.Y + d * last.Y), isCurve: true);
        }
    }

    private static bool IsWhite(int colour) => colour != Unknown && (colour & 0xFEFEFE) == 0xFEFEFE;

    private Bounds? _ground; // the largest coloured area so far, on which white can be seen

    /// <summary>Keeps what of a path may be a line of a table, and what may lie under a text.</summary>
    private void Paint(bool fill, bool stroke, bool evenOdd = false)
    {
        if (_hiddenDepth > 0) EndPath();
        var thickness = _s.LineWidth * Math.Sqrt(Math.Abs(_s.Ctm.A * _s.Ctm.D - _s.Ctm.B * _s.Ctm.C));
        fill &= !_s.IsFaint;
        stroke &= _s.StrokeOpacity > 0.05;
        // What covers the text under it. A pattern may have holes.
        var over = _s is { Opacity: >= 0.9, IsBlended: false } && _s.FillSpace != Space.Other ? Cover.Paint : Cover.None;
        var isDark = !IsWhite(_s.Seen);
        var first = _page.Fills.Count;
        (Bounds Box, double Area, bool HasCurve)? outer = null; // the figure before, when it is still not known whether the next one is a hole in it
        Shape? shape = null; // those found in it so far
        var isOpen = false; // whether one of them runs the other way
        for (var i = 0; i < _path.Count;)
        {
            var end = i + 1;
            var hasCurve = false;
            var isSlanted = false;
            for (; end < _path.Count && !_path[end].IsMove; end++)
            {
                hasCurve |= _path[end].IsCurve;
                isSlanted |= Math.Abs(_path[end].X - _path[end - 1].X) > 0.5 && Math.Abs(_path[end].Y - _path[end - 1].Y) > 0.5;
            }
            context.Work((end - i) / 4);
            double x0 = double.MaxValue, y0 = x0, x1 = double.MinValue, y1 = x1, area = 0;
            for (var k = i; k < end; k++)
            {
                var (x, y, _, isCurve) = _path[k];
                var next = _path[k + 1 < end ? k + 1 : i];
                area += (x * next.Y - next.X * y) / 2;
                (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                if (!stroke || k == i || isCurve) continue;
                var (px, py) = (_path[k - 1].X, _path[k - 1].Y);
                if (Math.Abs(px - x) < 0.5 == Math.Abs(py - y) < 0.5) continue; // neither level nor upright, or a point
                if (thickness > 3) AddFill(new(Math.Min(px, x) - thickness / 2, Math.Min(py, y) - thickness / 2, Math.Max(px, x) + thickness / 2, Math.Max(py, y) + thickness / 2), _s.SeenStroke, _s.SeenStroke != Unknown ? Cover.Paint : Cover.None);
                else if (!IsWhite(_s.Stroke)) AddRule(px, py, x, y);
            }
            isSlanted |= fill && Math.Abs(_path[end - 1].X - _path[i].X) > 0.5 && Math.Abs(_path[end - 1].Y - _path[i].Y) > 0.5; // the side that closes it
            bool isFigure = fill && end - i >= 3, isLine = stroke && end - i >= 2;
            if ((isFigure || isLine) && Common(new(x0, y0, x1, y1), _s.Clip) is var shown && Math.Max(shown.Width, shown.Height) > 0.4
                && Math.Min(shown.Width, shown.Height) >= 0 && shown.Right > 0 && shown.Bottom > 0 && shown.Left < _page.Width && shown.Top < _page.Height
                && (isFigure && !IsWhite(_s.Seen) || isLine && !IsWhite(_s.SeenStroke) || _ground is { } ground && shown.Left >= ground.Left && shown.Right <= ground.Right && shown.Top >= ground.Top && shown.Bottom <= ground.Bottom))
            {
                if (isFigure && !IsWhite(_s.Seen) && shown.Width * shown.Height > Math.Max(0.1 * _page.Width * _page.Height, _ground is { } known ? known.Width * known.Height : 0)) _ground = shown;
                _page.Shapes++;
                if (hasCurve || isSlanted) _page.Curves++;
            }
            if (fill && end - i >= 3)
            {
                double w = x1 - x0, h = y1 - y0;
                var box = new Bounds(x0, y0, x1, y1);
                // A frame painted as a figure with a hole: what is inside it is not painted.
                if (outer is var (around, was, isRound) && x0 >= around.Left && x1 <= around.Right && y0 >= around.Top && y1 <= around.Bottom)
                {
                    var opens = evenOdd || Math.Sign(was) != Math.Sign(area);
                    // One that runs the same way lies on paint of its own colour, or paints a part of an opening again.
                    if (opens || isOpen || IsWhole(around, was))
                    {
                        if (opens && (!isRound || around.Width > 30 && around.Height > 10)) // and not a letter drawn as a figure
                        {
                            if (!isOpen) Frame(around);
                            if (x0 - around.Left > 3 || y0 - around.Top > 3) Frame(box);
                        }
                        isOpen |= opens;
                        shape ??= new(evenOdd, (int)Math.Clamp(Math.Round(was / (around.Width * around.Height)), -1000, 1000) is var times and not 0 ? times : Math.Sign(was));
                        if ((_shapes += end - i) <= MostShapes)
                        {
                            var edge = new (double X, double Y)[end - i];
                            for (var k = i; k < end; k++) edge[k - i] = (_path[k].X, _path[k].Y);
                            shape.Add(box, edge);
                        }
                        i = end;
                        continue;
                    }
                }
                Settle();
                if (h < 2.5 && w > 4 && !hasCurve) { if (isDark) AddRule(x0, (y0 + y1) / 2, x1, (y0 + y1) / 2); }
                else if (w < 2.5 && h > 4 && !hasCurve) { if (isDark) AddRule((x0 + x1) / 2, y0, (x0 + x1) / 2, y1); }
                else if (w <= 4 && h <= 2.5) { if (isDark && Math.Max(w, h) > 0.2 && _page.Dots.Count < MostRules) _page.Dots.Add(new(x0, y0, x1, y1)); }
                else if (w > 2.5 && h > 2.5)
                {
                    if (Math.Abs(area) > (hasCurve ? 0.9 : 0.5) * w * h) outer = (box, area, hasCurve);
                    else if (hasCurve) AddFill(box, _s.Seen == 0xFFFFFF ? Unknown : _s.Seen);
                    else if (isDark) // a thin figure that goes around, or an L
                        for (var k = i + 1; k < end; k++)
                            if (Math.Abs(_path[k].X - _path[k - 1].X) < 0.5 != Math.Abs(_path[k].Y - _path[k - 1].Y) < 0.5) AddRule(_path[k - 1].X, _path[k - 1].Y, _path[k].X, _path[k].Y);
                }
            }
            i = end;
        }
        Settle();
        if (_path.Count is >= 3 and < 2_400 && (fill || stroke)) Small();
        EndPath();

        static bool IsWhole(Bounds box, double area) => Math.Abs(area) > 0.9 * box.Width * box.Height;

        // A figure of the size of a letter that is no box.
        void Small()
        {
            double x0 = double.MaxValue, y0 = x0, x1 = double.MinValue, y1 = x1;
            var isBox = true;
            for (var i = 0; i < _path.Count; i++)
            {
                var (x, y, isMove, isCurve) = _path[i];
                (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                if (x1 - x0 > 40 || y1 - y0 > 40) return;
                isBox &= !isCurve && (isMove || i == 0 || Math.Abs(x - _path[i - 1].X) < 0.05 || Math.Abs(y - _path[i - 1].Y) < 0.05);
            }
            if (!isBox && _page.Figures.Count < MostFills && Common(new(x0, y0, x1, y1), _s.Clip) is { Width: > 0.4, Height: > 1 } seen) _page.Figures.Add(new(seen, fill ? _s.Seen : _s.SeenStroke, first, _page.Fills.Count));
        }

        void Settle()
        {
            if (shape is not null && (_shapes > MostShapes || _path.Count >= MostPoints))
            {
                // Better to take a text for covered, which is told, than to give out one that nobody sees.
                shape = null;
                context.Warn(WarningKind.LeftOut, "The page has frames with too many points; text that stands in them may have been taken for covered.", _number);
            }
            if (outer is var (box, area, isRound)) AddFill(box, isRound && _s.Seen == 0xFFFFFF ? Unknown : _s.Seen, IsWhole(box, area) ? over : Cover.None, isOpen ? shape : null);
            (outer, shape, isOpen) = (null, null, false);
        }

        void Frame(Bounds b)
        {
            if (!isDark) return;
            AddRule(b.Left, b.Top, b.Right, b.Top);
            AddRule(b.Left, b.Bottom, b.Right, b.Bottom);
            AddRule(b.Left, b.Top, b.Left, b.Bottom);
            AddRule(b.Right, b.Top, b.Right, b.Bottom);
        }
    }

    private void AddRule(double x0, double y0, double x1, double y1)
    {
        if (_page.Rules.Count < MostRules) _page.Rules.Add(new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1)));
    }
}
