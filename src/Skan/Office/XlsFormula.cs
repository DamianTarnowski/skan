using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// Writes the formulas of an old or a binary Excel file as text. The file keeps them as a list of steps for a machine with a stack ([MS-XLS], 2.5.198, and [MS-XLSB], 2.5.98), so they are written anew, without the spaces somebody
/// may have put in. A formula with a step that is not known here, or that reaches into another file, gives null: no formula is better than a wrong one.
/// </summary>
internal sealed class XlsFormula(IFormulaBook book, ReadContext context)
{
    // The binary files of Excel 2007 have room for more rows and columns; otherwise the steps are the same.
    private readonly bool _isWide = book.IsWide;
    private readonly int _place = book.IsWide ? 6 : 4, _area = book.IsWide ? 12 : 8, _lastRow = book.IsWide ? 0xFFFFF : 0xFFFF, _lastColumn = book.IsWide ? 0x3FFF : 0xFF;

    /// <summary>The longest formula Excel takes.</summary>
    private const int Longest = 8_192;

    /// <summary>The longest name of a sheet, of a table or of anything else. A file may have longer ones, and a name that stands in every formula is copied for each of them.</summary>
    private const int LongestName = 255;

    private static readonly string[] Signs = ["+", "-", "*", "/", "^", "&", "<", "<=", "=", ">=", ">", "<>", " ", ",", ":"]; // steps 3 to 17

    // The results on the stack stand in one buffer, one after another, so a sum of a thousand parts is written once and not a thousand times.
    private readonly char[] _text = new char[Longest];
    private readonly List<int> _starts = [];
    private int _length;
    private bool _isFull;

    /// <summary>The formula of a cell, or null.</summary>
    /// <param name="steps">The steps.</param>
    /// <param name="after">What stands after them: the members of constant arrays.</param>
    /// <param name="row">Row of the cell, from 0; places in formulas shared by many cells are counted from it.</param>
    /// <param name="column">Its column, from 0.</param>
    /// <param name="sheet">Number of its sheet, from 1.</param>
    public string? Text(ReadOnlySpan<byte> steps, ReadOnlySpan<byte> after, int row, int column, int sheet)
    {
        if (!book.CanRead || steps.IsEmpty) return null;
        _starts.Clear();
        (_length, _isFull) = (0, false);
        for (var at = 0; at < steps.Length;)
        {
            context.Work(2);
            int step = steps[at++], size, from = _length;
            if (step >= 0x40) step = step & 0x1F | 0x20; // the same with another class of results
            var rest = steps[at..];
            bool isRight = true, isNew = true;
            switch (step)
            {
                case >= 0x03 and <= 0x11: (size, isNew, isRight) = (0, false, Around(2, "", Signs[step - 3], "")); break;
                case 0x12 or 0x13 or 0x14 or 0x15:
                    (size, isNew, isRight) = (0, false, Around(1, step switch { 0x12 => "+", 0x13 => "-", 0x15 => "(", _ => "" }, "", step switch { 0x14 => "%", 0x15 => ")", _ => "" }));
                    break;
                case 0x16: size = 0; break; // nothing, between two commas
                case 0x17:
                    if (rest.Length < 2) return null;
                    var wide = _isWide || (rest[1] & 1) != 0;
                    size = 2 + (_isWide ? XlsRecords.U16At(rest, 0) : rest[0]) * (wide ? 2 : 1);
                    if (rest.Length < size || size > 2 * Longest + 2) return null;
                    Add(Quoted((wide ? Encoding.Unicode : Encoding.Latin1).GetString(rest[2..size])));
                    break;
                case 0x18 when _isWide:
                    if (rest.Length < 13 || rest[0] != 0x19) return null;
                    size = 13;
                    isRight = Add(List(rest));
                    break;
                case 0x19:
                    if (rest.Length < 3) return null;
                    size = 3;
                    if ((rest[0] & 4) != 0) size += (XlsRecords.U16At(rest, 1) + 1) * 2; // where the choices start
                    isNew = false;
                    if ((rest[0] & 0x10) != 0) isRight = Around(1, "SUM(", "", ")"); // the others are spaces, and hints for the machine
                    break;
                case 0x1C: size = 1; isRight = rest.Length > 0 && Add(Error(rest[0])); break;
                case 0x1D: size = 1; if (rest.Length > 0) Add(rest[0] != 0 ? "TRUE" : "FALSE"); break;
                case 0x1E: size = 2; Add(XlsRecords.U16At(rest, 0)); break;
                case 0x1F:
                    if (rest.Length < 8) return null;
                    size = 8;
                    Add(Number(rest));
                    break;
                case 0x20: size = _isWide ? 14 : 7; isRight = Add(Array(ref after)); break;
                case 0x21:
                    var fix = Function(XlsRecords.U16At(rest, 0));
                    (size, isNew, isRight) = (2, false, fix.Arguments >= 0 && Call(fix.Arguments, fix.Name));
                    break;
                case 0x22:
                    if (rest.Length < 3) return null;
                    int count = rest[0] & 0x7F, number = XlsRecords.U16At(rest, 1);
                    (size, isNew) = (3, false);
                    isRight = number == 255 ? Call(count) : Function(number).Name is { Length: > 0 } known && Call(count, known);
                    break;
                case 0x23: size = 4; isRight = Add(NameOf(XlsRecords.U32At(rest, 0), sheet)); break;
                case 0x24 or 0x2C: size = _place; Place(RowAt(rest, 0), XlsRecords.U16At(rest, _place - 2), step == 0x2C); break;
                case 0x25 or 0x2D: size = _area; Area(rest, step == 0x2D); break;
                case 0x26 or 0x27 or 0x28:
                    // Says that the steps after it make an area that was worked out before; the rectangles stand after the steps.
                    if (step == 0x26) after = after[(int)Math.Min(after.Length, _isWide ? 4 + XlsRecords.U32At(after, 0) * 16L : 2 + XlsRecords.U16At(after, 0) * 8)..];
                    (size, isNew) = (6, false);
                    break;
                case 0x29: (size, isNew) = (2, false); break;
                case 0x2A: size = _place; Add("#REF!"); break;
                case 0x2B: size = _area; Add("#REF!"); break;
                case 0x39: size = 6; isRight = Add(Outside(rest)); break;
                case 0x3A:
                    size = 2 + _place;
                    isRight = Add(Sheet(rest));
                    Place(RowAt(rest, 2), XlsRecords.U16At(rest, _place), false);
                    break;
                case 0x3B:
                    size = 2 + _area;
                    isRight = Add(Sheet(rest));
                    if (rest.Length >= size) Area(rest[2..], false);
                    break;
                case 0x3C or 0x3D: size = 2 + (step == 0x3C ? _place : _area); isRight = Add(Sheet(rest)); Add("#REF!"); break;
                default: return null;
            }
            if (!isRight || _isFull || rest.Length < size) return null;
            if (isNew) _starts.Add(from);
            at += size;
        }
        return _starts.Count == 1 && _length > 0 ? string.Concat("=", _text.AsSpan(0, _length)) : null;

        void Place(int r, int c, bool isShared)
        {
            var (at, to) = (r, c & 0x3FFF);
            if (isShared)
            {
                if ((c & 0x8000) != 0) at = row + r & _lastRow; // r may be less than nothing
                if ((c & 0x4000) != 0) to = column + c & _lastColumn;
            }
            Column(to, c);
            Row(at, c);
        }

        void Area(ReadOnlySpan<byte> rest, bool isShared)
        {
            int top = RowAt(rest, 0), bottom = RowAt(rest, _area / 2 - 2), left = XlsRecords.U16At(rest, _area - 4), right = XlsRecords.U16At(rest, _area - 2);
            if (top == 0 && bottom == _lastRow && (!isShared || ((left | right) & 0x8000) == 0))
            {
                Column(isShared && (left & 0x4000) != 0 ? column + left & _lastColumn : left & 0x3FFF, left);
                Add(":");
                Column(isShared && (right & 0x4000) != 0 ? column + right & _lastColumn : right & 0x3FFF, right);
            }
            else if ((left & 0x3FFF) == 0 && (right & 0x3FFF) == _lastColumn && (!isShared || ((left | right) & 0x4000) == 0))
            {
                Row(isShared && (left & 0x8000) != 0 ? row + top & _lastRow : top, left);
                Add(":");
                Row(isShared && (right & 0x8000) != 0 ? row + bottom & _lastRow : bottom, right);
            }
            else
            {
                Place(top, left, isShared);
                Add(":");
                Place(bottom, right, isShared);
            }
        }
    }

    private int RowAt(ReadOnlySpan<byte> rest, int at) => _isWide ? (int)XlsRecords.U32At(rest, at) : XlsRecords.U16At(rest, at);

    // Two bits beside the column say whether the row and the column move with the cell.
    private void Row(int row, int flags)
    {
        if ((uint)row > (uint)_lastRow) { _isFull = true; return; } // there is no such row, so there is no formula
        if ((flags & 0x8000) == 0) Add("$");
        Add(row + 1);
    }

    private void Column(int column, int flags)
    {
        if ((flags & 0x4000) == 0) Add("$");
        Add(SheetCells.Letters(column + 1));
    }

    private bool Add(string? text)
    {
        if (text is null) return false;
        context.Work(text.Length / 16);
        if (text.Length > _text.Length - _length) _isFull = true;
        else
        {
            text.CopyTo(_text.AsSpan(_length));
            _length += text.Length;
        }
        return true;
    }

    private void Add(int number)
    {
        if (number.TryFormat(_text.AsSpan(_length), out var written, default, CultureInfo.InvariantCulture)) _length += written;
        else _isFull = true;
    }

    /// <summary>Makes one result of the last few, with something before, between and after them; false when there are not so many, or no room.</summary>
    private bool Around(int count, string before, string between, string end)
    {
        if (count > _starts.Count) return false;
        if (count == 0) _starts.Add(_length);
        var shift = before.Length + Math.Max(0, count - 1) * between.Length;
        if (shift + end.Length > _text.Length - _length) return false;
        var (first, stop, length) = (_starts.Count - Math.Max(1, count), _length, _length + shift);
        for (var i = _starts.Count - 1; i >= first && shift > 0; i--)
        {
            var start = _starts[i];
            context.Work((stop - start) / 32);
            System.Array.Copy(_text, start, _text, start + shift, stop - start);
            var sign = i == first ? before : between;
            sign.CopyTo(_text.AsSpan(start + shift - sign.Length));
            shift -= sign.Length;
            stop = start;
        }
        end.CopyTo(_text.AsSpan(length));
        _length = length + end.Length;
        if (count > 1) _starts.RemoveRange(first + 1, count - 1);
        return true;
    }

    private bool Call(int arguments, string name) => Around(arguments, name + "(", ",", ")");

    /// <summary>Calls a function of an add-in, or one newer than the file; its name lies under what it is given.</summary>
    private bool Call(int count)
    {
        if (count < 1 || count > _starts.Count) return false;
        var at = _starts.Count - count;
        var start = _starts[at];
        var end = count > 1 ? _starts[at + 1] : _length;
        if (end == start) return false;
        // The name is there already: what is missing is a bracket behind it, and the commas.
        if (count == 1) Add("()");
        else if (!Around(count - 1, "(", ",", ")")) return false;
        if (count > 1) _starts.RemoveAt(at + 1);
        foreach (var mark in (ReadOnlySpan<string>)["_xlfn.", "_xlws."])
        {
            if (!_text.AsSpan(start, _length - start).StartsWith(mark)) continue;
            System.Array.Copy(_text, start + 6, _text, start, _length - start - 6);
            _length -= 6;
        }
        return true;
    }

    /// <summary>A number as Excel has it in formulas: in plain digits as long as they take 21 letters at most, so 0.000015 and not 1.5E-05.</summary>
    private static string Number(ReadOnlySpan<byte> bytes)
    {
        const int longest = 21;
        var text = System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(bytes).ToString("R", CultureInfo.InvariantCulture);
        if (text.IndexOf('E') is var e && e < 0) return text;
        var power = int.Parse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var sign = text[0] == '-' ? "-" : "";
        var digits = text[sign.Length..e].Replace(".", "");
        if (power < 0) return 1 - power + digits.Length <= longest ? sign + "0." + new string('0', -power - 1) + digits : text;
        if (power >= longest) return text;
        return sign + (digits.Length > power + 1 ? digits.Insert(power + 1, ".") : digits.PadRight(power + 1, '0'));
    }

    private static string Quoted(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    /// <summary>A name of the workbook. One that belongs to another sheet stands after the name of that sheet.</summary>
    private string? NameOf(uint number, int sheet)
    {
        if (number < 1 || number > (uint)book.Names.Count || book.Names[(int)number - 1] is not ({ Length: > 0 } name, var own)) return null;
        if (name.Length > LongestName) return null;
        return own == 0 || own == sheet || own > book.SheetCount ? name : Quoted(own - 1, own - 1) is { } before ? before + name : null;
    }

    /// <summary>The name of a sheet in front of a place, or null when it lies in another file.</summary>
    private string? Sheet(ReadOnlySpan<byte> rest)
    {
        if (XlsRecords.U16At(rest, 0) is var number && number >= book.Reaches.Count) return null;
        var (source, first, last) = book.Reaches[number];
        if (source >= book.Sources.Count || !book.Sources[source].IsOwn) return null;
        if (first == 0xFFFF) return "#REF!";
        return first >= book.SheetCount || last >= book.SheetCount ? null : Quoted(first, last);
    }

    private string? Quoted(int first, int last)
    {
        if (book.SheetName(first).Length > LongestName || book.SheetName(last).Length > LongestName) return null;
        var name = first == last ? book.SheetName(first) : book.SheetName(first) + ":" + book.SheetName(last);
        return (first == last ? IsPlain(name) : IsPlain(book.SheetName(first)) && IsPlain(book.SheetName(last))) ? name + "!" : "'" + name.Replace("'", "''") + "'!";
    }

    /// <summary>Whether a name of a sheet needs no quotes, because nothing else could be meant by it.</summary>
    private static bool IsPlain(string name)
    {
        if (name.Length == 0 || char.IsAsciiDigit(name[0]) || name[0] == '.') return false;
        foreach (var c in name) if (!char.IsLetterOrDigit(c) && c is not ('_' or '.')) return false;
        if (!name.AsSpan().ContainsAnyExcept("RCrc0123456789")) return false; // R1C1, the other way to write a place
        var letters = name.AsSpan().IndexOfAnyInRange('0', '9');
        return letters is < 0 or > 3 || name.AsSpan(letters).ContainsAnyExceptInRange('0', '9') || name.AsSpan(0, letters).ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
    }

    /// <summary>A part of a table made as such in Excel ([MS-XLSB], 2.5.98.52): Sales[Amount], Sales[[#This Row],[Amount]].</summary>
    private string? List(ReadOnlySpan<byte> rest)
    {
        var bits = XlsRecords.U16At(rest, 3);
        if ((bits & 0x1000) != 0) return "#REF!";
        if ((bits & 0x2000) != 0 || book.Table(XlsRecords.U32At(rest, 5)) is not var (name, columns) || name.Length > LongestName) return null;
        string? rows = (bits >> 2 & 31) switch
        {
            0 or 4 => "", 1 => "[#All]", 2 => "[#Headers]", 6 => "[#Headers],[#Data]", 8 => "[#Totals]", 12 => "[#Data],[#Totals]", 16 => "[#This Row]", _ => null,
        };
        if (rows is null) return null;
        var count = bits & 3;
        if (count == 0) return name + (rows.Length == 0 ? "[]" : rows.Contains(',') ? "[" + rows + "]" : rows);
        int first = XlsRecords.U16At(rest, 9), last = count == 1 ? first : XlsRecords.U16At(rest, 11);
        if (count == 3 || first >= columns.Count || last >= columns.Count || columns[first].Length > LongestName || columns[last].Length > LongestName) return null;
        var range = count == 1 ? Column(columns[first]) : Column(columns[first]) + ":" + Column(columns[last]);
        // A name with a space at its end keeps brackets of its own.
        return rows.Length > 0 ? $"{name}[{rows},{range}]" : count == 1 && columns[first].AsSpan().Trim().Length == columns[first].Length ? name + range : $"{name}[{range}]";

        static string Column(string name)
        {
            var text = new StringBuilder("[");
            foreach (var c in name)
            {
                if (c is '[' or ']' or '#' or '\'') text.Append('\'');
                text.Append(c);
            }
            return text.Append(']').ToString();
        }
    }

    /// <summary>A name that belongs to one sheet, or a function of an add-in.</summary>
    private string? Outside(ReadOnlySpan<byte> rest)
    {
        if (XlsRecords.U16At(rest, 0) is var number && number >= book.Reaches.Count || book.Reaches[number].Source is var source && source >= book.Sources.Count) return null;
        var index = XlsRecords.U32At(rest, 2);
        var from = book.Sources[source];
        return from.IsOwn ? NameOf(index, 0) : from.IsAddIn && index >= 1 && index <= (uint)from.Names.Count && from.Names[(int)index - 1] is { Length: > 0 } name ? name : null;
    }

    /// <summary>An array written into the formula, such as {1,2;3,4}.</summary>
    private string? Array(ref ReadOnlySpan<byte> after)
    {
        if (after.Length < (_isWide ? 8 : 3)) return null;
        long columns = _isWide ? XlsRecords.U32At(after, 4) : after[0] + 1, rows = _isWide ? XlsRecords.U32At(after, 0) : XlsRecords.U16At(after, 1) + 1;
        if (columns is 0 or > 16_384 || rows == 0) return null;
        after = after[(_isWide ? 8 : 3)..];
        var text = new StringBuilder("{");
        for (long i = 0; i < rows * columns; i++)
        {
            context.Work();
            if (i > 0 && _isWide) text.Append(i % columns == 0 ? ';' : ',');
            if (_isWide)
            {
                context.Work((after.Length > 2 && after[0] == 1 ? XlsRecords.U16At(after, 1) : 0) / 8);
                if (text.Length > Longest || !Member(ref after, text)) return null;
                continue;
            }
            if (after.Length < 9 && !(after.Length >= 4 && after[0] == 2) || text.Length > Longest) return null;
            if (i > 0) text.Append(i % columns == 0 ? ';' : ',');
            var size = 9;
            switch (after[0])
            {
                case 0: break;
                case 1: text.Append(Number(after[1..])); break;
                case 2:
                    var wide = (after[3] & 1) != 0;
                    size = 4 + XlsRecords.U16At(after, 1) * (wide ? 2 : 1);
                    if (size > after.Length) return null;
                    text.Append(Quoted((wide ? Encoding.Unicode : Encoding.Latin1).GetString(after[4..size])));
                    break;
                case 4: text.Append(after[1] != 0 ? "TRUE" : "FALSE"); break;
                case 0x10: text.Append(Error(after[1])); break;
                default: return null;
            }
            context.Work(size / 16);
            after = after[size..];
        }
        return text.Append('}').ToString();
    }

    /// <summary>A member of an array in a binary file, where each takes only the room it needs (2.5.98.85).</summary>
    private static bool Member(ref ReadOnlySpan<byte> after, StringBuilder text)
    {
        if (after.Length < 2) return false;
        var size = after[0] switch { 0 => 9, 1 => 3 + XlsRecords.U16At(after, 1) * 2, 2 => 2, 4 => 5, _ => int.MaxValue };
        if (size > after.Length || size > 2 * Longest + 3) return false;
        switch (after[0])
        {
            case 0: text.Append(Number(after[1..])); break;
            case 1: text.Append(Quoted(Encoding.Unicode.GetString(after[3..size]))); break;
            case 2: text.Append(after[1] != 0 ? "TRUE" : "FALSE"); break;
            default: text.Append(Error(after[1])); break;
        }
        after = after[size..];
        return true;
    }

    /// <summary>What a cell shows for the number of an error; Excel has this word for those it does not know itself.</summary>
    public static string ErrorOfCell(int number) => Error(number) ?? "#UNKNOWN!";

    /// <summary>The errors by their numbers.</summary>
    public static string? Error(int number) => number switch
    {
        0 => "#NULL!", 7 => "#DIV/0!", 0x0F => "#VALUE!", 0x17 => "#REF!", 0x1D => "#NAME?", 0x24 => "#NUM!", 0x2A => "#N/A", 0x2B => "#GETTING_DATA", _ => null,
    };

    private static (string Name, int Arguments) Function(int number) => number < Functions.Length && Functions[number].Name is not null ? Functions[number] : ("", -1);

    private static readonly (string Name, int Arguments)[] Functions = Table();

    /// <summary>The functions by their numbers (2.5.198.17). A number after @ says where the count goes on; one after a colon is how many arguments a function always has.</summary>
    private static (string Name, int Arguments)[] Table()
    {
        const string list = """
            COUNT IF ISNA:1 ISERROR:1 SUM AVERAGE MIN MAX ROW COLUMN NA:0 NPV STDEV DOLLAR FIXED SIN:1 COS:1 TAN:1 ATAN:1 PI:0 SQRT:1 EXP:1 LN:1 LOG10:1 ABS:1 INT:1 SIGN:1 ROUND:2 LOOKUP INDEX REPT:2 MID:3 LEN:1 VALUE:1
            TRUE:0 FALSE:0 AND OR NOT:1 MOD:2 DCOUNT:3 DSUM:3 DAVERAGE:3 DMIN:3 DMAX:3 DSTDEV:3 VAR DVAR:3 TEXT:2 LINEST TREND LOGEST GROWTH
            @56 PV FV NPER PMT RATE MIRR:3 IRR RAND:0 MATCH DATE:3 TIME:3 DAY:1 MONTH:1 YEAR:1 WEEKDAY HOUR:1 MINUTE:1 SECOND:1 NOW:0 AREAS:1 ROWS:1 COLUMNS:1 OFFSET @82 SEARCH TRANSPOSE:1 @86 TYPE:1
            @97 ATAN2:2 ASIN:1 ACOS:1 CHOOSE HLOOKUP VLOOKUP @105 ISREF:1 @109 LOG @111 CHAR:1 LOWER:1 UPPER:1 PROPER:1 LEFT RIGHT EXACT:2 TRIM:1 REPLACE:4 SUBSTITUTE CODE:1
            @124 FIND CELL ISERR:1 ISTEXT:1 ISNUMBER:1 ISBLANK:1 T:1 N:1 @140 DATEVALUE:1 TIMEVALUE:1 SLN:3 SYD:4 DDB @148 INDIRECT @162 CLEAN:1 MDETERM:1 MINVERSE:1 MMULT:2 @167 IPMT PPMT COUNTA
            @183 PRODUCT FACT:1 @189 DPRODUCT:3 ISNONTEXT:1 @193 STDEVP VARP DSTDEVP:3 DVARP:3 TRUNC ISLOGICAL:1 DCOUNTA:3 @204 USDOLLAR FINDB SEARCHB REPLACEB:4 LEFTB RIGHTB MIDB:3 LENB:1 ROUNDUP:2 ROUNDDOWN:2 ASC:1 DBCS:1 RANK
            @219 ADDRESS DAYS360 TODAY:0 VDB @227 MEDIAN SUMPRODUCT SINH:1 COSH:1 TANH:1 ASINH:1 ACOSH:1 ATANH:1 DGET:3 @244 INFO:1 @247 DB @252 FREQUENCY:2 @261 ERROR.TYPE:1
            @269 AVEDEV BETADIST GAMMALN:1 BETAINV BINOMDIST:4 CHIDIST:2 CHIINV:2 COMBIN:2 CONFIDENCE:3 CRITBINOM:3 EVEN:1 EXPONDIST:3 FDIST:3 FINV:3 FISHER:1 FISHERINV:1 FLOOR:2 GAMMADIST:4 GAMMAINV:3 CEILING:2
            HYPGEOMDIST:4 LOGNORMDIST:3 LOGINV:3 NEGBINOMDIST:3 NORMDIST:4 NORMSDIST:1 NORMINV:3 NORMSINV:1 STANDARDIZE:3 ODD:1 PERMUT:2 POISSON:3 TDIST:3 WEIBULL:4 SUMXMY2:2 SUMX2MY2:2 SUMX2PY2:2 CHITEST:2 CORREL:2 COVAR:2
            FORECAST:3 FTEST:2 INTERCEPT:2 PEARSON:2 RSQ:2 STEYX:2 SLOPE:2 TTEST:4 PROB DEVSQ GEOMEAN HARMEAN SUMSQ KURT SKEW ZTEST LARGE:2 SMALL:2 QUARTILE:2 PERCENTILE:2 PERCENTRANK MODE TRIMMEAN:2 TINV:2
            @336 CONCATENATE POWER:2 @342 RADIANS:1 DEGREES:1 SUBTOTAL SUMIF COUNTIF:2 COUNTBLANK:1 @350 ISPMT:4 DATEDIF:3 DATESTRING:1 NUMBERSTRING:2 ROMAN @358 GETPIVOTDATA HYPERLINK PHONETIC:1 AVERAGEA MAXA MINA STDEVPA VARPA STDEVA VARA
            BAHTTEXT:1 THAIDAYOFWEEK:1 THAIDIGIT:1 THAIMONTHOFYEAR:1 THAINUMSOUND:1 THAINUMSTRING:1 THAISTRINGLENGTH:1 ISTHAIDIGIT:1 ROUNDBAHTDOWN:1 ROUNDBAHTUP:1 THAIYEAR:1 RTD CUBEVALUE CUBEMEMBER CUBEMEMBERPROPERTY:3
            CUBERANKEDMEMBER HEX2BIN HEX2DEC:1 HEX2OCT DEC2BIN DEC2HEX DEC2OCT OCT2BIN OCT2HEX OCT2DEC:1 BIN2DEC:1 BIN2OCT BIN2HEX IMSUB:2 IMDIV:2 IMPOWER:2 IMABS:1 IMSQRT:1 IMLN:1 IMLOG2:1 IMLOG10:1 IMSIN:1 IMCOS:1 IMEXP:1
            IMARGUMENT:1 IMCONJUGATE:1 IMAGINARY:1 IMREAL:1 COMPLEX IMSUM IMPRODUCT SERIESSUM:4 FACTDOUBLE:1 SQRTPI:1 QUOTIENT:2 DELTA GESTEP ISEVEN:1 ISODD:1 MROUND:2 ERF ERFC:1 BESSELJ:2 BESSELK:2 BESSELY:2 BESSELI:2 XIRR XNPV:3
            PRICEMAT YIELDMAT INTRATE RECEIVED DISC PRICEDISC YIELDDISC TBILLEQ:3 TBILLPRICE:3 TBILLYIELD:3 PRICE YIELD DOLLARDE:2 DOLLARFR:2 NOMINAL:2 EFFECT:2 CUMPRINC:6 CUMIPMT:6 EDATE:2 EOMONTH:2 YEARFRAC COUPDAYBS COUPDAYS
            COUPDAYSNC COUPNCD COUPNUM COUPPCD DURATION MDURATION ODDLPRICE ODDLYIELD ODDFPRICE ODDFYIELD RANDBETWEEN:2 WEEKNUM AMORDEGRC AMORLINC CONVERT:3 ACCRINT ACCRINTM WORKDAY NETWORKDAYS GCD MULTINOMIAL LCM FVSCHEDULE:2
            CUBEKPIMEMBER CUBESET CUBESETCOUNT:1 IFERROR:2 COUNTIFS SUMIFS AVERAGEIF AVERAGEIFS
            """;
        var functions = new (string, int)[485];
        var number = 0;
        foreach (var word in list.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (word[0] == '@') { number = int.Parse(word.AsSpan(1), CultureInfo.InvariantCulture); continue; }
            var colon = word.IndexOf(':');
            functions[number++] = colon < 0 ? (word, -1) : (word[..colon], word[colon + 1] - '0');
        }
        return functions;
    }
}
