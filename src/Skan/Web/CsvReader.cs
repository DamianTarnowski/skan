using System.Buffers;
using System.Text;
using Skan.Reading;

namespace Skan.Web;

/// <summary>
/// Reads values separated by commas, semicolons, tabs or bars (RFC 4180, with the liberties spreadsheets take). It works on the bytes as they are: the separators are ASCII in every encoding
/// that gets this far, so only the text of the cells is ever decoded.
/// </summary>
internal static class CsvReader
{
    private const int Sample = 64 * 1024, SampleRows = 50;

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var bytes = data.Span;
        var (encoding, mark) = Charsets.Recognise(bytes, context.Options.Charset);
        bytes = bytes[mark..];
        if (encoding is UnicodeEncoding or UTF32Encoding || !encoding.IsSingleByte && encoding.CodePage != 65001)
        {
            context.Unpacked(bytes.Length * 2L);
            bytes = Encoding.UTF8.GetBytes(encoding.GetString(bytes));
            encoding = Encoding.UTF8;
        }

        byte? named = null;
        if (bytes.Length > 4 && Encoding.ASCII.GetString(bytes[..4]).Equals("sep=", StringComparison.OrdinalIgnoreCase) && bytes[4] is not ((byte)'\r' or (byte)'\n' or (byte)'"') && (bytes.Length == 5 || bytes[5] is (byte)'\r' or (byte)'\n'))
        {
            // A line that tells Excel the separator is not a part of the table.
            named = bytes[4];
            bytes = bytes[5..];
            if (bytes.StartsWith("\r"u8)) bytes = bytes[1..];
            if (bytes.StartsWith("\n"u8)) bytes = bytes[1..];
        }
        var separator = named ?? Separator(bytes[..Math.Min(bytes.Length, Sample)], context.Options.FileName?.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) == true, context);
        var comma = separator != ',' ? DecimalSign(bytes[..Math.Min(bytes.Length, Sample)], separator) : '.';

        var cells = new List<TableCell>();
        var texts = new Texts(encoding);
        var rows = new Rows(bytes, separator);
        int row = 0, column = 0, width = 0;
        var numbers = new CsvNumbers(comma);
        while (rows.Next(out var field, out var ends))
        {
            context.Work();
            if (!field.IsEmpty && texts.Get(field, rows.IsQuoted, out var characters) is { } text)
            {
                context.Characters(text.Length);
                context.Work(8); // a cell weighs far more than its text
                context.Held(40); // more, really, but a file of ordinary cells that is not over the limit of bytes should pass
                cells.Add(new(row, column, text) { Number = numbers.Read(characters) });
                width = Math.Max(width, column + 1);
            }
            column++;
            if (!ends) continue;
            if (column > 1 || !field.IsEmpty) row++; // an empty line is not a row
            column = 0;
        }
        if (rows.IsBrokenOff) context.Warn(WarningKind.Damaged, "A quotation mark that begins a value is never closed; it was read as a part of the text.");
        var count = cells.Count == 0 ? 0 : cells[^1].Row + 1;
        return new Document { Format = DocumentFormat.Csv, Blocks = count == 0 ? [] : [new Table(count, width, cells) { HeaderRows = HasHeader(cells, width) ? 1 : 0 }] };
    }

    /// <summary>
    /// The separator with which most rows of the sample get the same number of fields. On a draw the semicolon wins, then the tab: where the semicolon separates, commas in every row are
    /// decimal, and hardly ever the other way round.
    /// </summary>
    private static byte Separator(ReadOnlySpan<byte> sample, bool tabs, ReadContext context)
    {
        if (tabs && sample.Contains((byte)'\t')) return (byte)'\t';
        byte best = 0, ragged = 0;
        var share = 0.0;
        var seen = new Dictionary<int, int>();
        foreach (var candidate in ";\t,|"u8)
        {
            seen.Clear();
            var rows = new Rows(sample, candidate);
            int fields = 0, count = 0;
            while (count < SampleRows && rows.Next(out var field, out var ends))
            {
                context.Work();
                fields++;
                if (!ends) continue;
                if (fields == 1 && field.IsEmpty) { fields = 0; continue; }
                count++;
                if (fields > 1) seen[fields] = seen.GetValueOrDefault(fields) + 1;
                fields = 0;
            }
            // One semicolon in one line of a list is not a separator.
            var most = seen.Count == 0 ? 0 : seen.Values.Max();
            if (ragged == 0 && count > 0 && seen.Values.Sum() == count) ragged = candidate;
            if (most < Math.Min(2, count) || (double)most / count <= share + 1e-9) continue;
            (best, share) = (candidate, (double)most / count);
        }
        return best != 0 ? best : ragged; // rows of different lengths, but the sign is in every one
    }

    /// <summary>The decimal sign of the file: 0 when the sample has none that could be nothing else.</summary>
    private static char DecimalSign(ReadOnlySpan<byte> sample, byte separator)
    {
        int commas = 0, points = 0;
        var rows = new Rows(sample, separator);
        while (rows.Next(out var field, out _))
        {
            field = field.Trim((byte)' ');
            if (field.IsEmpty || field.Length > 24 || field.TrimStart((byte)'-').ContainsAnyExcept("0123456789.,"u8)) continue;
            var sign = field.LastIndexOfAny((byte)'.', (byte)',');
            if (sign == field.Length - 1) continue; // "1." is the number of a row
            // "1.234" may be a thousand or a fraction; "1.23" and "0.234" are fractions.
            if (sign <= 0 || field[..sign].ContainsAny((byte)'.', (byte)',') || field.Length - sign == 4 && field.TrimStart((byte)'-')[0] != '0') continue;
            if (field[sign] == ',') commas++; else points++;
        }
        return commas > 0 == points > 0 ? '\0' : commas > 0 ? ',' : '.';
    }

    /// <summary>
    /// Whether the first row names the columns: every field in it is a different text and no number, and in some column everything below it is a number or a date.
    /// </summary>
    private static bool HasHeader(List<TableCell> cells, int width)
    {
        if (width < 2 || cells.Count <= width || cells[width - 1] is not { Row: 0 } last || last.Column != width - 1) return false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < width; i++)
            if (cells[i].Row != 0 || cells[i].Number is not null || LooksLikeValue(cells[i].Text) || !names.Add(cells[i].Text)) return false;
        var texts = new HashSet<int>();
        var values = new HashSet<int>();
        for (var i = width; i < cells.Count && cells[i].Row <= SampleRows; i++) (cells[i].Number is not null || LooksLikeValue(cells[i].Text) ? values : texts).Add(cells[i].Column);
        values.ExceptWith(texts);
        return values.Count > 0;
    }

    // Digits and signs only: a date, an hour, a sum, a telephone.
    private static bool LooksLikeValue(string text) => text.AsSpan().ContainsAnyInRange('0', '9') && !text.AsSpan().ContainsAnyExcept("0123456789.,:-+/% \u00A0T");

    /// <summary>Decodes cells, and gives the same string for a short text that comes again, as names of towns and units do.</summary>
    private sealed class Texts(Encoding encoding)
    {
        private readonly string?[] _known = new string?[1_024];
        private char[] _buffer = new char[256];

        public string? Get(ReadOnlySpan<byte> field, bool quoted, out ReadOnlySpan<char> characters)
        {
            var most = encoding.GetMaxCharCount(field.Length);
            if (_buffer.Length < most) _buffer = new char[Math.Max(most, _buffer.Length * 2)];
            var length = encoding.GetChars(field, _buffer);
            if (quoted && field.Contains((byte)'"')) length = Rows.Unquote(_buffer.AsSpan(0, length));
            characters = _buffer.AsSpan(0, length).Trim();
            if (characters.IsEmpty) return null;
            if (characters.Length > 16) return characters.ToString();
            var hash = 0u;
            foreach (var c in characters) hash = hash * 31 + c;
            ref var known = ref _known[(hash ^ hash >> 10) & 1_023];
            return known is not null && characters.SequenceEqual(known) ? known : known = characters.ToString();
        }
    }

    /// <summary>Goes through the fields of the file.</summary>
    private ref struct Rows(ReadOnlySpan<byte> bytes, byte separator)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private readonly SearchValues<byte> _ends = SearchValues.Create(separator == 0 ? "\r\n"u8 : [separator, (byte)'\r', (byte)'\n']);
        private int _at;
        private bool _more = true, _noQuotes;

        /// <summary>Whether the field stood in quotation marks; marks doubled in it are still doubled.</summary>
        public bool IsQuoted { get; private set; }

        public bool IsBrokenOff => _noQuotes;

        /// <summary>The next field, and whether it is the last one of its row.</summary>
        public bool Next(out ReadOnlySpan<byte> field, out bool ends)
        {
            field = default;
            (ends, IsQuoted) = (true, false);
            if (!_more || _at >= _bytes.Length) return _more = false;
            var rest = _bytes[_at..];
            if (!_noQuotes)
            {
                var start = rest[0] == ' ' ? rest.IndexOfAnyExcept((byte)' ') : 0; // spaces in front of a mark do not take away its meaning
                if (start >= 0 && rest[start] == '"')
                {
                    if (Closing(rest, start + 1) is { } close)
                    {
                        IsQuoted = true;
                        field = rest[(start + 1)..close];
                        ends = End(rest, close + 1 + rest[(close + 1)..].IndexOfAny(_ends) is var end && end > close ? end : rest.Length);
                        return true;
                    }
                    _noQuotes = true; // the rest of the file is not one value
                }
            }
            var next = rest.IndexOfAny(_ends);
            if (next < 0) next = rest.Length;
            field = rest[..next];
            ends = End(rest, next);
            return true;
        }

        private bool End(ReadOnlySpan<byte> rest, int end)
        {
            if (end >= rest.Length) { _at = _bytes.Length; _more = false; return true; }
            var last = rest[end] is (byte)'\r' or (byte)'\n';
            _at += end + (rest[end] == '\r' && end + 1 < rest.Length && rest[end + 1] == '\n' ? 2 : 1);
            return last;
        }

        /// <summary>The mark that closes a field: not doubled, and followed by the end of the field. Others are quotation marks somebody forgot to double.</summary>
        private readonly int? Closing(ReadOnlySpan<byte> rest, int at)
        {
            while (true)
            {
                var next = rest[at..].IndexOf((byte)'"');
                if (next < 0) return null;
                at += next + 1;
                if (at == rest.Length) return at - 1;
                if (rest[at] == '"') { at++; continue; }
                var after = at;
                while (after < rest.Length && rest[after] == ' ') after++;
                if (after == rest.Length || _ends.Contains(rest[after])) return at - 1;
                at = after;
            }
        }

        /// <summary>Turns doubled marks into single ones, in place.</summary>
        public static int Unquote(Span<char> text)
        {
            var length = 0;
            for (var i = 0; i < text.Length; i++)
            {
                text[length++] = text[i];
                if (text[i] == '"' && i + 1 < text.Length && text[i + 1] == '"') i++;
            }
            return length;
        }
    }
}

/// <summary>Numbers written so that they can be read in one way only.</summary>
/// <param name="point">The decimal sign of the file, or 0 when it is not known.</param>
internal readonly struct CsvNumbers(char point)
{
    private static ReadOnlySpan<double> PowersOfTen => [1, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15];

    /// <summary>The number, or null when it is none, or may be a code (it begins with a zero), or may mean two things ("1.234").</summary>
    public double? Read(ReadOnlySpan<char> text)
    {
        if (text.Length is 0 or > 24) return null;
        var body = text[0] == '-' ? text[1..] : text;
        if (body.IsEmpty || !char.IsAsciiDigit(body[0]) || !char.IsAsciiDigit(body[^1])) return null;
        var value = 0L;
        int digits = 0, groups = 0, sinceGroup = 0;
        var fraction = -1; // digits after the decimal sign
        foreach (var c in body)
        {
            if (char.IsAsciiDigit(c))
            {
                if (++digits > 15) return null;
                value = value * 10 + c - '0';
                if (fraction >= 0) fraction++; else sinceGroup++;
            }
            else if (c is ' ' or '\u00A0' or '\u202F' or '\'')
            {
                // Thousands: one to three digits in front of the first gap, three between gaps.
                if (fraction >= 0 || (groups == 0 ? sinceGroup > 3 : sinceGroup != 3)) return null;
                (groups, sinceGroup) = (groups + 1, 0);
            }
            else if (c is '.' or ',')
            {
                if (fraction >= 0 || point != '\0' && c != point || groups > 0 && sinceGroup != 3) return null;
                fraction = 0;
            }
            else return null;
        }
        if (groups > 1 && fraction < 0) return null; // "600 123 456" is as likely a telephone
        if (groups > 0 && fraction < 0 && sinceGroup != 3) return null;
        var whole = digits - Math.Max(0, fraction);
        if (body[0] == '0' && whole > 1) return null;
        if (point == '\0' && fraction == 3 && whole <= 3 && body[0] != '0') return null;
        // Both are whole numbers that a double holds exactly, so the division rounds as reading the text would.
        var number = fraction > 0 ? value / PowersOfTen[fraction] : value;
        return text[0] == '-' ? -number : number;
    }
}
