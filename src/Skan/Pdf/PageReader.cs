using System.Runtime.InteropServices;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Follows what a page draws (clauses 8 and 9) and notes where the letters, lines, filled areas and pictures end up.</summary>
internal sealed class PageReader(PdfFile file, ReadContext context)
{
    private const int MostSaved = 512, MostForms = 24, MostMarks = 1 << 18, MostRules = 60_000, MostFills = 20_000, MostPictures = 20_000, MostPoints = 1 << 18, MostAnnotations = 20_000;
    private const int SmallForm = 1 << 16, FormsKept = 1 << 24;
    private const int Unknown = -1;

    private enum Space : byte { Grey, Rgb, Cmyk, Tint, Other }

    private struct State
    {
        public Matrix Ctm;
        public PdfFont? Font;
        public double Size, CharSpace, WordSpace, Scale, Leading, Rise, LineWidth;
        public int Mode, Fill, Stroke;
        public Space FillSpace, StrokeSpace;
        public double Opacity; // of what is filled, letters too

        /// <summary>The colour that is seen; not known when what lies under it shines through.</summary>
        public readonly int Seen => Opacity < 0.9 ? Unknown : Fill;
        public readonly bool IsFaint => Opacity < 0.02;

        public static State At(Matrix ctm) => new() { Ctm = ctm, Size = 1, Scale = 1, LineWidth = 1, Opacity = 1 };
    }

    private readonly Dictionary<Dict, PdfFont> _fonts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfStream, Func<int, string?>?> _programs = new(ReferenceEqualityComparer.Instance);
    private readonly List<ContentLexer> _lexers = []; // one for each depth of forms
    private readonly Dictionary<PdfStream, ArraySegment<byte>> _formContents = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfStream> _open = new(ReferenceEqualityComparer.Instance);
    private readonly List<(double X, double Y, bool IsMove, bool IsCurve)> _path = [];
    private readonly State[] _saved = new State[MostSaved];
    private readonly HashSet<int> _hiddenLayers = HiddenLayers(file);
    private int _savedCount, _forms, _kept, _mark, _hiddenDepth;
    private PageDrawing _page = new(0, 0);
    private State _s;
    private Matrix _tm = Matrix.One, _line = Matrix.One;

    private readonly record struct Open(string? ActualText, int From, int Before, bool IsHidden);
    private readonly Stack<Open> _marks = [];

    public PageDrawing Read(PdfPage page)
    {
        var (left, bottom, right, top) = (page.Box[0], page.Box[1], page.Box[2], page.Box[3]);
        var isTurned = page.Turns % 2 == 1;
        _page = isTurned ? new(top - bottom, right - left) : new(right - left, top - bottom);
        // From the units of the page, which grow upwards, to those of a reader, which grow downwards from the corner seen as the upper left one.
        var start = page.Turns switch
        {
            0 => new Matrix(1, 0, 0, -1, -left, top),
            1 => new Matrix(0, 1, 1, 0, -bottom, -left),
            2 => new Matrix(-1, 0, 0, 1, right, -bottom),
            _ => new Matrix(0, -1, -1, 0, top, right),
        };
        (_s, _savedCount, _mark, _hiddenDepth) = (State.At(start), 0, -1, 0);
        _marks.Clear();
        Run(file.Contents(page), page.Resources);
        if (file.Get(page.Dict["Annots"]) is List<object?> annotations)
            for (var i = 0; i < annotations.Count && i < MostAnnotations; i++) if (file.Get(annotations[i]) is Dict annotation) Annotate(annotation, start);
        return _page;
    }

    /// <summary>Layers that the document opens with switched off.</summary>
    private static HashSet<int> HiddenLayers(PdfFile file)
    {
        var hidden = new HashSet<int>();
        var settings = file.DictOf(file.DictOf(file.Root?["OCProperties"])?["D"]);
        if (file.Get(settings?["OFF"]) is List<object?> off) foreach (var layer in off) if (layer is Ref r) hidden.Add(r.Number);
        return hidden;
    }

    private bool IsHiddenLayer(object? layer) => _hiddenLayers.Count > 0 && layer is Ref r && _hiddenLayers.Contains(r.Number);

    private void Annotate(Dict annotation, in Matrix start)
    {
        context.Work(4);
        var kind = file.NameOf(annotation["Subtype"]);
        if ((file.IntOf(annotation["F"]) & 0x22) != 0 || kind == "Popup" || file.NumbersOf(annotation["Rect"], 4) is not { } r) return; // hidden, or shown only on a screen when asked
        var place = start.Around(r[0], r[1], r[2], r[3]);
        if (kind == "Link")
        {
            if (file.DictOf(annotation["A"]) is { } action && file.NameOf(action["S"]) == "URI" && Links.Safe(file.TextOf(action["URI"])) is { } address) _page.Links.Add(new(place, address));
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
            context.Characters(value.Length);
            var size = Math.Clamp(place.Height * 0.7, 4, 11);
            var width = Math.Min(size / 2, (place.Width - 2) / Math.Max(1, value.Length));
            foreach (var word in value.AsSpan().SplitAny(' ', '\t', '\r', '\n', '\u00A0'))
            {
                var (from, length) = word.GetOffsetAndLength(value.Length);
                if (length == 0) continue;
                var x = place.Left + 2 + from * width;
                context.Work();
                _page.Glyphs.Add(new() { Text = value.Substring(from, length), X0 = x, X1 = x + length * width, Y0 = place.Bottom - size * 0.3, Y1 = place.Bottom - size * 0.3, Size = size, Mark = -1 });
            }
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
                    if (file.Get(Resource("XObject", lexer.Name(1))) is not PdfStream drawn) break;
                    if (file.NameOf(drawn.Dict["Subtype"]) != "Image") Form(drawn, resources);
                    else if (!IsHiddenLayer(drawn.Dict["OC"])) Picture(drawn, drawn.Dict, default);
                    break;
                case Op.InlinePicture:
                    var (dict, data) = lexer.InlinePicture();
                    if (file.Get(dict["CS"] ?? dict["ColorSpace"]) is Name space && file.DictOf(resources["ColorSpace"])?[space.Value] is { } known) dict["CS"] = known;
                    Picture(null, dict, data);
                    break;
                case Op.Shade:
                    AddFill(new(0, 0, _page.Width, _page.Height), Unknown); // within a clip that is not followed, so it may be anywhere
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
                    AddPoint(_s.Ctm.At(N(2), N(1)), isCurve: true);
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
                case Op.PathEnd:
                    _path.Clear();
                    break;
            }
        }
        while (_marks.Count > marks) EndMark();
        _path.Clear();
    }

    private void Set(Dict settings)
    {
        if (file.Get(settings["Font"]) is List<object?> { Count: >= 2 } font) (_s.Font, _s.Size) = (FontOf(file.DictOf(font[0])), file.NumberOf(font[1], 1));
        if (file.Get(settings["ca"]) is double opacity) _s.Opacity = opacity;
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
        _marks.Push(new(file.Get(dict?["ActualText"]) is byte[] actual ? PdfText.Decode(actual) : null, _page.Glyphs.Count, _mark, isHidden));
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
        if (mark.ActualText is null || mark.From >= _page.Glyphs.Count) return;
        // The file says what these glyphs mean together, for example that a hyphen is only there because the line ends.
        var glyphs = CollectionsMarshal.AsSpan(_page.Glyphs)[mark.From..];
        var text = mark.ActualText.Trim('\u200B', '\uFEFF', '\0');
        context.Characters(text.Length);
        if (text.Length == glyphs.Length)
        {
            for (var i = 0; i < text.Length; i++) glyphs[i].Text = text[i].ToString();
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
        var isVisible = _s.Mode is not 3 && !_s.IsFaint;
        double moved = 0;
        context.Work(s.Length);
        while (!s.IsEmpty)
        {
            s = s[font.Next(s, out var glyph)..];
            var advance = isVertical ? -_s.Size + _s.CharSpace : (glyph.Width * _s.Size + _s.CharSpace + (glyph.IsSpace ? _s.WordSpace : 0)) * _s.Scale;
            if (glyph.Text is null)
            {
                if (glyph.Width != 0 && isVisible) _page.Unreadable++;
            }
            else
            {
                var (x1, y1) = isVertical ? (x - c, y - d) : (x + a * glyph.Width, y + b * glyph.Width);
                if (size > 0.01 && double.IsFinite(x1 + y1 + size) && Math.Abs(x1) + Math.Abs(y1) < 1e6)
                {
                    context.Characters(glyph.Text.Length);
                    _page.Glyphs.Add(new()
                    {
                        Text = glyph.Text, X0 = x, Y0 = y, X1 = x1, Y1 = y1, Size = size, Font = font, Colour = _s.Seen, Mark = _mark, Angle = angle, IsInvisible = !isVisible, IsInHiddenLayer = _hiddenDepth > 0,
                    });
                }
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

    private void Picture(PdfStream? stream, Dict dict, ReadOnlyMemory<byte> inline)
    {
        if (_hiddenDepth > 0 || _page.Pictures.Count >= MostPictures) return;
        var place = _s.Ctm.Around(0, 0, 1, 1);
        _page.Pictures.Add(new(place, stream, dict, inline, _mark, _page.Glyphs.Count));
        AddFill(place, Unknown);
    }

    private void AddFill(Bounds place, int colour)
    {
        if (_page.Fills.Count < MostFills) _page.Fills.Add(new(place, colour, _page.Glyphs.Count));
    }

    private void AddPoint((double X, double Y) at, bool isMove = false, bool isCurve = false)
    {
        if (_path.Count < MostPoints) _path.Add((at.X, at.Y, isMove, isCurve));
    }

    /// <summary>Keeps what of a path may be a line of a table, and what may lie under a text.</summary>
    private void Paint(bool fill, bool stroke, bool evenOdd = false)
    {
        if (_hiddenDepth > 0) _path.Clear();
        var thickness = _s.LineWidth * Math.Sqrt(Math.Abs(_s.Ctm.A * _s.Ctm.D - _s.Ctm.B * _s.Ctm.C));
        fill &= !_s.IsFaint;
        var isDark = _s.Seen is Unknown or < 0xFEFEFE;
        (Bounds Box, double Area)? outer = null; // the figure before, when it is still not known whether the next one is a hole in it
        for (var i = 0; i < _path.Count;)
        {
            var end = i + 1;
            var hasCurve = false;
            for (; end < _path.Count && !_path[end].IsMove; end++) hasCurve |= _path[end].IsCurve;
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
                if (thickness > 3) AddFill(new(Math.Min(px, x) - thickness / 2, Math.Min(py, y) - thickness / 2, Math.Max(px, x) + thickness / 2, Math.Max(py, y) + thickness / 2), _s.Stroke);
                else if (_s.Stroke is Unknown or < 0xFEFEFE) AddRule(px, py, x, y);
            }
            if (fill && end - i >= 3)
            {
                double w = x1 - x0, h = y1 - y0;
                var box = new Bounds(x0, y0, x1, y1);
                // A frame painted as a figure with a hole: what is inside it is not painted.
                if (outer is var (around, was) && x0 >= around.Left && x1 <= around.Right && y0 >= around.Top && y1 <= around.Bottom && (evenOdd || Math.Sign(was) != Math.Sign(area)))
                {
                    Frame(around);
                    if (x0 - around.Left > 3 || y0 - around.Top > 3) Frame(box);
                    outer = null;
                    i = end;
                    continue;
                }
                Settle();
                if (h < 2.5 && w > 4 && !hasCurve) { if (isDark) AddRule(x0, (y0 + y1) / 2, x1, (y0 + y1) / 2); }
                else if (w < 2.5 && h > 4 && !hasCurve) { if (isDark) AddRule((x0 + x1) / 2, y0, (x0 + x1) / 2, y1); }
                else if (w > 2.5 && h > 2.5)
                {
                    if (hasCurve) AddFill(box, _s.Seen == 0xFFFFFF ? Unknown : _s.Seen);
                    else if (Math.Abs(area) > 0.5 * w * h) outer = (box, area);
                    else if (isDark) // a thin figure that goes around, or an L
                        for (var k = i + 1; k < end; k++)
                            if (Math.Abs(_path[k].X - _path[k - 1].X) < 0.5 != Math.Abs(_path[k].Y - _path[k - 1].Y) < 0.5) AddRule(_path[k - 1].X, _path[k - 1].Y, _path[k].X, _path[k].Y);
                }
            }
            i = end;
        }
        Settle();
        _path.Clear();

        void Settle()
        {
            if (outer is var (box, _)) AddFill(box, _s.Seen);
            outer = null;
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
