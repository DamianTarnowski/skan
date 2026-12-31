using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

internal enum OperandKind : byte { Number, String, Name, ArrayStart, ArrayEnd, Dict, Other }

/// <summary>Something in front of an operator. Strings and names are ranges of <see cref="ContentLexer.Bytes"/>.</summary>
internal readonly record struct Operand(OperandKind Kind, double Number = 0, int Start = 0, int Length = 0, Dict? Dict = null);

/// <summary>
/// Reads what a page draws: operands, then an operator. A page has tens of thousands of them, so unlike <see cref="PdfLexer"/> this makes no object for each: the operands of one
/// operator are overwritten by those of the next. The lexer itself is used again too, because a page may draw a small form a hundred thousand times.
/// </summary>
internal sealed class ContentLexer(ReadContext context)
{
    private const int MostOperands = 1 << 16;

    private byte[] _data = [];
    private readonly List<byte> _text = [];
    private byte[] _bytes = new byte[256];
    private Operand[] _operands = new Operand[64];
    private int _position, _end, _used;

    public int Count { get; private set; }

    /// <summary>Goes to the start of what a page or a form draws.</summary>
    public void Start(ArraySegment<byte> content)
    {
        (_data, _position, _end) = (content.Array ?? [], content.Offset, content.Offset + content.Count);
        (Count, _used) = (0, 0);
    }

    public ReadOnlySpan<Operand> Operands => _operands.AsSpan(0, Count);

    /// <summary>A number counted from the last operand, which is 1; 0 when there is none.</summary>
    public double Number(int fromEnd) => Count >= fromEnd && _operands[Count - fromEnd] is { Kind: OperandKind.Number, Number: var n } ? n : 0;

    /// <summary>A name counted from the last operand, which is 1.</summary>
    public string? Name(int fromEnd) => Count >= fromEnd && _operands[Count - fromEnd] is { Kind: OperandKind.Name } name ? PdfLexer.Unescape(Bytes(name)) : null;

    public ReadOnlySpan<byte> Bytes(Operand of) => _bytes.AsSpan(of.Start, of.Length);

    /// <summary>The next operator, its letters packed into a number (see <see cref="Op"/>), or 0 at the end.</summary>
    public int Next()
    {
        (Count, _used) = (0, 0);
        int depth = 0, begin = _position;
        while (true)
        {
            while (_position < _end && PdfLexer.IsSpace(_data[_position])) _position++;
            if (_position >= _end)
            {
                context.Work((_position - begin) / 32);
                return 0;
            }
            var b = _data[_position];
            switch (b)
            {
                case >= (byte)'0' and <= (byte)'9' or (byte)'-' or (byte)'.' or (byte)'+':
                    Add(new(OperandKind.Number, PdfLexer.ParseNumber(_data, ref _position, _end)));
                    break;
                case (byte)'(':
                    _text.Clear();
                    _position = PdfLexer.ReadString(_data, _position, _end, _text);
                    AddText(OperandKind.String);
                    break;
                case (byte)'<' when _position + 1 < _end && _data[_position + 1] == '<':
                    var lexer = new PdfLexer(_data, _position, _end, false, context);
                    Add(new(OperandKind.Dict, Dict: lexer.Next() as Dict));
                    _position = lexer.Position;
                    break;
                case (byte)'<':
                    _text.Clear();
                    _position = PdfLexer.ReadHex(_data, _position, _end, _text);
                    AddText(OperandKind.String);
                    break;
                case (byte)'/':
                    var start = ++_position;
                    while (_position < _end && PdfLexer.IsRegular(_data[_position])) _position++;
                    _text.Clear();
                    _text.AddRange(_data.AsSpan(start, Math.Min(_position - start, 512)));
                    AddText(OperandKind.Name);
                    break;
                case (byte)'[':
                    _position++;
                    depth++;
                    Add(new(OperandKind.ArrayStart));
                    break;
                case (byte)']':
                    _position++;
                    depth--;
                    Add(new(OperandKind.ArrayEnd));
                    break;
                case (byte)'%':
                    while (_position < _end && _data[_position] is not (10 or 13)) _position++;
                    break;
                case (byte)'>' or (byte)')' or (byte)'{' or (byte)'}':
                    _position++;
                    break;
                default:
                    var from = _position++;
                    while (_position < _end && PdfLexer.IsRegular(_data[_position])) _position++;
                    var word = _data.AsSpan(from, _position - from);
                    if (word.SequenceEqual("true"u8) || word.SequenceEqual("false"u8) || word.SequenceEqual("null"u8))
                    {
                        Add(new(OperandKind.Other));
                        break;
                    }
                    context.Work(1 + (_position - begin) / 32); // spaces and comments take time as well
                    var op = 0;
                    for (var i = 0; i < word.Length && i < 4; i++) op |= word[i] << (8 * i);
                    return word.Length <= 3 ? op : -1;
            }
        }
    }

    private void AddText(OperandKind kind)
    {
        if (_used + _text.Count > _bytes.Length) Array.Resize(ref _bytes, Math.Max(_bytes.Length * 2, _used + _text.Count));
        _text.CopyTo(_bytes, _used);
        Add(new(kind, 0, _used, _text.Count));
        _used += _text.Count;
        context.Work(_text.Count / 64);
    }

    private void Add(Operand operand)
    {
        if (Count == MostOperands) // nobody needs that many; keep the last ones, which are those that count
        {
            context.Work(MostOperands / 16);
            Array.Copy(_operands, MostOperands / 2, _operands, 0, MostOperands / 2);
            Count /= 2;
        }
        if (Count == _operands.Length) Array.Resize(ref _operands, Count * 2);
        _operands[Count++] = operand;
    }

    /// <summary>After BI: the dictionary of a picture that stands in the content itself, and its bytes, which this moves over.</summary>
    public (Dict Dict, ReadOnlyMemory<byte> Data) InlinePicture()
    {
        var dict = new Dict();
        var lexer = new PdfLexer(_data, _position, _end, false, context);
        while (true)
        {
            var key = lexer.Next();
            if (key == PdfLexer.End || key is Keyword { Value: "ID" }) break;
            if (key is not Skan.Pdf.Name name) continue;
            var value = lexer.Next();
            if (value == PdfLexer.End || value is Keyword { Value: "ID" }) break;
            dict[name.Value] = value;
        }
        var start = Math.Min(lexer.Position + 1, _end);
        // The length is not given. "EI" may also happen inside the bytes, so what follows must look like text.
        for (var at = start; ;)
        {
            var hit = _data.AsSpan(at, _end - at).IndexOf("EI"u8);
            context.Work(1 + Math.Max(0, hit) / 64);
            if (hit < 0)
            {
                _position = _end;
                return (dict, _data.AsMemory(start, _end - start));
            }
            at += hit + 2;
            if (at - 2 > start && !PdfLexer.IsSpace(_data[at - 3]) || at < _end && !PdfLexer.IsSpace(_data[at])) continue;
            var isText = true;
            for (var i = at; i < _end && i < at + 12; i++) isText &= _data[i] is >= 32 and < 127 or 9 or 10 or 13 or 0;
            if (!isText) continue;
            _position = at;
            return (dict, _data.AsMemory(start, Math.Max(0, at - 2 - start)));
        }
    }
}

/// <summary>Operators of a page (annex A), as <see cref="ContentLexer.Next"/> packs them.</summary>
internal static class Op
{
    public const int
        Save = 'q', Restore = 'Q', Matrix = 'c' | 'm' << 8, State = 'g' | 's' << 8, LineWidth = 'w',
        BeginText = 'B' | 'T' << 8, Font = 'T' | 'f' << 8, CharSpace = 'T' | 'c' << 8, WordSpace = 'T' | 'w' << 8, Scale = 'T' | 'z' << 8, Leading = 'T' | 'L' << 8, Rise = 'T' | 's' << 8,
        Mode = 'T' | 'r' << 8, Move = 'T' | 'd' << 8, MoveLeading = 'T' | 'D' << 8, TextMatrix = 'T' | 'm' << 8, NextLine = 'T' | '*' << 8,
        Show = 'T' | 'j' << 8, ShowMany = 'T' | 'J' << 8, ShowLine = '\'', ShowLineSpaced = '"',
        FillSpace = 'c' | 's' << 8, FillColour = 's' | 'c' << 8, FillColourNamed = 's' | 'c' << 8 | 'n' << 16, FillGrey = 'g', FillRgb = 'r' | 'g' << 8, FillCmyk = 'k',
        StrokeSpace = 'C' | 'S' << 8, StrokeColour = 'S' | 'C' << 8, StrokeColourNamed = 'S' | 'C' << 8 | 'N' << 16, StrokeGrey = 'G', StrokeRgb = 'R' | 'G' << 8, StrokeCmyk = 'K',
        Object = 'D' | 'o' << 8, InlinePicture = 'B' | 'I' << 8, Shade = 's' | 'h' << 8,
        BeginMark = 'B' | 'M' << 8 | 'C' << 16, BeginMarkWith = 'B' | 'D' << 8 | 'C' << 16, EndMark = 'E' | 'M' << 8 | 'C' << 16,
        PathMove = 'm', PathLine = 'l', PathCurve = 'c', PathCurveV = 'v', PathCurveY = 'y', PathClose = 'h', PathRectangle = 'r' | 'e' << 8,
        Stroke = 'S', CloseStroke = 's', Fill = 'f', FillOld = 'F', FillEvenOdd = 'f' | '*' << 8, FillStroke = 'B', FillStrokeEvenOdd = 'B' | '*' << 8,
        CloseFillStroke = 'b', CloseFillStrokeEvenOdd = 'b' | '*' << 8, PathEnd = 'n', Clip = 'W', ClipEvenOdd = 'W' | '*' << 8;
}
