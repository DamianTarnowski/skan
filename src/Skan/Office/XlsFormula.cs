using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// Writes the formulas of an old Excel file as text. The file keeps them as a list of steps for a machine with a stack ([MS-XLS], 2.5.198), so they are written anew, without the spaces somebody
/// may have put in. A formula with a step that is not known here, or that reaches into another file, gives null: no formula is better than a wrong one.
/// </summary>
internal sealed class XlsFormula(XlsBook book, ReadContext context)
{
    /// <summary>The longest formula Excel takes.</summary>
    private const int Longest = 8_192;

    private static readonly string[] Signs = ["+", "-", "*", "/", "^", "&", "<", "<=", "=", ">=", ">", "<>", " ", ",", ":"]; // steps 3 to 17

    private readonly List<string> _stack = [];

    /// <summary>The formula of a cell, or null.</summary>
    /// <param name="steps">The steps.</param>
    /// <param name="after">What stands after them: the members of constant arrays.</param>
    /// <param name="row">Row of the cell, from 0; places in formulas shared by many cells are counted from it.</param>
    /// <param name="column">Its column, from 0.</param>
    /// <param name="sheet">Number of its sheet, from 1.</param>
    public string? Text(ReadOnlySpan<byte> steps, ReadOnlySpan<byte> after, int row, int column, int sheet)
    {
        if (book.IsOld || steps.IsEmpty) return null;
        _stack.Clear();
        for (var at = 0; at < steps.Length;)
        {
            int step = steps[at++], size;
            if (step >= 0x40) step = step & 0x1F | 0x20; // the same with another class of results
            var rest = steps[at..];
            string? made;
            switch (step)
            {
                case >= 0x03 and <= 0x11:
                    if (_stack.Count < 2) return null;
                    (size, made) = (0, Join(2, "", Signs[step - 3], ""));
                    break;
                case 0x12 or 0x13 or 0x14 or 0x15:
                    if (_stack.Count < 1) return null;
                    var last = Pop();
                    (size, made) = (0, step switch { 0x12 => "+" + last, 0x13 => "-" + last, 0x14 => last + "%", _ => "(" + last + ")" });
                    break;
                case 0x16: (size, made) = (0, ""); break;
                case 0x17:
                    if (rest.Length < 2) return null;
                    var wide = (rest[1] & 1) != 0;
                    size = 2 + rest[0] * (wide ? 2 : 1);
                    if (rest.Length < size) return null;
                    made = Quoted((wide ? Encoding.Unicode : Encoding.Latin1).GetString(rest[2..size]));
                    break;
                case 0x19:
                    if (rest.Length < 3) return null;
                    size = 3;
                    if ((rest[0] & 4) != 0) size += (XlsRecords.U16At(rest, 1) + 1) * 2; // where the choices start
                    if ((rest[0] & 0x10) == 0) { at += size; continue; } // spaces, and hints for the machine
                    if (_stack.Count < 1) return null;
                    made = "SUM(" + Pop() + ")";
                    break;
                case 0x1C: (size, made) = (1, rest.Length > 0 ? Error(rest[0]) : null); break;
                case 0x1D: (size, made) = (1, rest.Length > 0 ? rest[0] != 0 ? "TRUE" : "FALSE" : null); break;
                case 0x1E: (size, made) = (2, ListNumbers.Plain(XlsRecords.U16At(rest, 0))); break;
                case 0x1F:
                    if (rest.Length < 8) return null;
                    (size, made) = (8, Number(rest));
                    break;
                case 0x20: (size, made) = (7, Array(ref after)); break;
                case 0x21:
                    var fix = Function(XlsRecords.U16At(rest, 0));
                    if (fix.Arguments < 0 || _stack.Count < fix.Arguments) return null;
                    (size, made) = (2, Join(fix.Arguments, fix.Name + "(", ",", ")"));
                    break;
                case 0x22:
                    if (rest.Length < 3) return null;
                    int count = rest[0] & 0x7F, number = XlsRecords.U16At(rest, 1);
                    if (_stack.Count < count) return null;
                    size = 3;
                    if (number == 255)
                    {
                        // A function of an add-in, or one newer than the file; its name lies under what it is given.
                        if (count < 1 || _stack[^count] is not { Length: > 0 } name) return null;
                        if (name.StartsWith("_xlfn.", StringComparison.Ordinal)) name = name[6..];
                        made = Join(count - 1, name + "(", ",", ")");
                        if (made is not null) Pop();
                    }
                    else made = Function(number).Name is { Length: > 0 } known ? Join(count, known + "(", ",", ")") : null;
                    break;
                case 0x23: (size, made) = (4, NameOf(XlsRecords.U32At(rest, 0), sheet)); break;
                case 0x24 or 0x2C: (size, made) = (4, Place(XlsRecords.U16At(rest, 0), XlsRecords.U16At(rest, 2), step == 0x2C)); break;
                case 0x25 or 0x2D: (size, made) = (8, Area(rest, step == 0x2D)); break;
                case 0x26 or 0x27 or 0x28:
                    // Says that the steps after it make an area that was worked out before; the rectangles stand after the steps.
                    if (step == 0x26) after = after[Math.Min(after.Length, 2 + XlsRecords.U16At(after, 0) * 8)..];
                    at += 6;
                    continue;
                case 0x29: at += 2; continue;
                case 0x2A: (size, made) = (4, "#REF!"); break;
                case 0x2B: (size, made) = (8, "#REF!"); break;
                case 0x39: (size, made) = (6, Outside(rest)); break;
                case 0x3A: (size, made) = (6, Sheet(rest) is { } one ? one + Place(XlsRecords.U16At(rest, 2), XlsRecords.U16At(rest, 4), false) : null); break;
                case 0x3B: (size, made) = (10, rest.Length >= 10 && Sheet(rest) is { } sheets ? sheets + Area(rest[2..], false) : null); break;
                case 0x3C or 0x3D: (size, made) = (step == 0x3C ? 6 : 10, Sheet(rest) is { } gone ? gone + "#REF!" : null); break;
                default: return null;
            }
            if (made is null || made.Length > Longest || rest.Length < size) return null;
            context.Work(1 + made.Length / 16);
            _stack.Add(made);
            at += size;
        }
        return _stack.Count == 1 && _stack[0].Length > 0 ? "=" + _stack[0] : null;

        string Place(int r, int c, bool isShared)
        {
            var (at, to) = (r, c & 0x3FFF);
            if (isShared)
            {
                if ((c & 0x8000) != 0) at = row + r & 0xFFFF;
                if ((c & 0x4000) != 0) to = column + c & 0xFF;
            }
            return Column(to, c) + Row(at, c);
        }

        string? Area(ReadOnlySpan<byte> rest, bool isShared)
        {
            if (rest.Length < 8) return null;
            int top = XlsRecords.U16At(rest, 0), bottom = XlsRecords.U16At(rest, 2), left = XlsRecords.U16At(rest, 4), right = XlsRecords.U16At(rest, 6);
            if (isShared) return Place(top, left, true) + ":" + Place(bottom, right, true);
            if (top == 0 && bottom == 0xFFFF) return Column(left & 0x3FFF, left) + ":" + Column(right & 0x3FFF, right);
            if ((left & 0x3FFF) == 0 && (right & 0x3FFF) == 0xFF) return Row(top, left) + ":" + Row(bottom, right);
            return Place(top, left, false) + ":" + Place(bottom, right, false);
        }
    }

    // Two bits beside the column say whether the row and the column move with the cell.
    private static string Row(int row, int flags) => ((flags & 0x8000) != 0 ? "" : "$") + ListNumbers.Plain(row + 1);
    private static string Column(int column, int flags) => ((flags & 0x4000) != 0 ? "" : "$") + SheetCells.Letters(column + 1);

    private static string Number(ReadOnlySpan<byte> bytes) => System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(bytes).ToString("R", CultureInfo.InvariantCulture);

    private static string Quoted(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    /// <summary>A name of the workbook. One that belongs to another sheet stands after the name of that sheet.</summary>
    private string? NameOf(uint number, int sheet)
    {
        if (number < 1 || number > (uint)book.Names.Count || book.Names[(int)number - 1] is not ({ Length: > 0 } name, var own)) return null;
        return own == 0 || own == sheet || own > book.Sheets.Count ? name : Quoted(own - 1, own - 1) + name;
    }

    private string Pop()
    {
        var top = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        return top;
    }

    /// <summary>Puts the last few results together; null when it gets too long.</summary>
    private string? Join(int count, string before, string between, string end)
    {
        var from = _stack.Count - count;
        var length = 0L;
        for (var i = from; i < _stack.Count; i++) length += _stack[i].Length;
        if (length > Longest) return null;
        var made = before + string.Join(between, _stack.GetRange(from, count)) + end;
        _stack.RemoveRange(from, count);
        return made;
    }

    /// <summary>The name of a sheet in front of a place, or null when it lies in another file.</summary>
    private string? Sheet(ReadOnlySpan<byte> rest)
    {
        if (XlsRecords.U16At(rest, 0) is var number && number >= book.Reaches.Count) return null;
        var (source, first, last) = book.Reaches[number];
        if (source >= book.Sources.Count || !book.Sources[source].IsOwn) return null;
        if (first == 0xFFFF) return "#REF!";
        return first >= book.Sheets.Count || last >= book.Sheets.Count ? null : Quoted(first, last);
    }

    private string Quoted(int first, int last)
    {
        var name = first == last ? book.Sheets[first].Name : book.Sheets[first].Name + ":" + book.Sheets[last].Name;
        return (first == last ? IsPlain(name) : IsPlain(book.Sheets[first].Name) && IsPlain(book.Sheets[last].Name)) ? name + "!" : "'" + name.Replace("'", "''") + "'!";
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
        if (after.Length < 3) return null;
        int columns = after[0] + 1, rows = XlsRecords.U16At(after, 1) + 1;
        after = after[3..];
        var text = new StringBuilder("{");
        for (var i = 0; i < (long)rows * columns; i++)
        {
            context.Work();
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
            after = after[size..];
        }
        return text.Append('}').ToString();
    }

    /// <summary>What a cell shows for the number of an error.</summary>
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
            @219 ADDRESS DAYS360 TODAY:0 VDB @227 MEDIAN SUMPRODUCT SINH:1 COSH:1 TANH:1 ASINH:1 ACOSH:1 ATANH:1 DGET:3 @244 INFO @247 DB @252 FREQUENCY:2 @261 ERROR.TYPE:1
            @269 AVEDEV BETADIST GAMMALN:1 BETAINV BINOMDIST:4 CHIDIST:2 CHIINV:2 COMBIN:2 CONFIDENCE:3 CRITBINOM:3 EVEN:1 EXPONDIST:3 FDIST:3 FINV:3 FISHER:1 FISHERINV:1 FLOOR:2 GAMMADIST:4 GAMMAINV:3 CEILING:2
            HYPGEOMDIST:4 LOGNORMDIST:3 LOGINV:3 NEGBINOMDIST:3 NORMDIST:4 NORMSDIST:1 NORMINV:3 NORMSINV:1 STANDARDIZE:3 ODD:1 PERMUT:2 POISSON:3 TDIST:3 WEIBULL:4 SUMXMY2:2 SUMX2MY2:2 SUMX2PY2:2 CHITEST:2 CORREL:2 COVAR:2
            FORECAST:3 FTEST:2 INTERCEPT:2 PEARSON:2 RSQ:2 STEYX:2 SLOPE:2 TTEST:4 PROB DEVSQ GEOMEAN HARMEAN SUMSQ KURT SKEW ZTEST LARGE:2 SMALL:2 QUARTILE:2 PERCENTILE:2 PERCENTRANK MODE TRIMMEAN:2 TINV:2
            @336 CONCATENATE POWER:2 @342 RADIANS:1 DEGREES:1 SUBTOTAL SUMIF COUNTIF:2 COUNTBLANK:1 @350 ISPMT:4 DATEDIF:3 DATESTRING:1 NUMBERSTRING:2 ROMAN @358 GETPIVOTDATA HYPERLINK PHONETIC:1 AVERAGEA MAXA MINA STDEVPA VARPA STDEVA VARA
            BAHTTEXT:1
            """;
        var functions = new (string, int)[369];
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
