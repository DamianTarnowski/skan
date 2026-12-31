using System.Globalization;
using System.Text;

namespace Skan.Office;

/// <summary>
/// A number format of a sheet (ECMA-376, 18.8.31), such as <c>#,##0.00 "zł";[Red]-0.0%;"none";@</c>. Texts come out as in an Excel in English; a date whose order of day and month
/// depends on the computer it is opened on comes as 2026-12-31, because 1/2/2026 is a different day in Warsaw and in New York.
/// </summary>
internal sealed class NumberFormat
{
    private const int MostSections = 4, LongestCode = 1_024, MostDecimals = 30, DaysTo1904 = 1_462;

    private enum Kind { Literal, Digit, Point, Comma, Percent, Exponent, Slash, Text, General, Year, Month, Day, Hour, Minute, Second, Fraction, HalfDay, Hours, Minutes, Seconds }

    /// <summary>One sign of the format. Text is what is written as it stands, or for a placeholder the letters that stand for it.</summary>
    private readonly record struct Token(Kind Kind, string Text);

    private sealed class Section
    {
        public List<Token> Tokens { get; } = [];
        public string? Operator { get; set; }
        public double Limit { get; set; }
        public bool IsDate { get; set; }
        public bool HasDigits { get; set; }
        public bool HasText { get; set; }
        public bool IsGeneral { get; set; }

        // Of a section for numbers:
        public int Whole { get; set; }
        public int Decimals { get; set; }
        public int ExponentDigits { get; set; }
        public int Percents { get; set; }
        public int Thousands { get; set; }
        public bool Grouped { get; set; }
        public bool IsFraction { get; set; }
    }

    private static readonly string[] MonthNames = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
    private static readonly string[] DayNames = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    private readonly List<Section> _sections = [];
    private readonly StringBuilder _out = new();

    public static NumberFormat Plain { get; } = new("General");

    /// <summary>Whether numbers are shown as they are.</summary>
    public bool IsPlain { get; }

    /// <summary>How many signs the format has, all of which a number may go through.</summary>
    public int Length { get; }

    /// <summary>How often a text comes in what it is shown as: a format may be made of a thousand @.</summary>
    public int Repeats => ForText is { } section ? section.Tokens.Count(t => t.Kind == Kind.Text) : 1;

    private Section? ForText => _sections.Count == MostSections ? _sections[3] : _sections[^1].HasText ? _sections[^1] : null;

    public NumberFormat(string code)
    {
        if (code.Length > LongestCode) code = "General";
        Length = code.Length;
        for (var at = 0; at <= code.Length && _sections.Count < MostSections; at++) _sections.Add(Read(code, at, out at));
        IsPlain = _sections is [{ IsGeneral: true, Tokens.Count: 1 }];
    }

    /// <summary>The formats every Excel knows by number; those with a currency of the computer come without it.</summary>
    public static string OfNumber(int id) => id switch
    {
        1 => "0", 2 => "0.00", 3 => "#,##0", 4 => "#,##0.00", 5 or 6 or 41 or 42 => "#,##0;-#,##0", 7 or 8 or 43 or 44 => "#,##0.00;-#,##0.00",
        9 => "0%", 10 => "0.00%", 11 => "0.00E+00", 12 => "# ?/?", 13 => "# ??/??",
        15 => "d-mmm-yy", 16 => "d-mmm", 17 => "mmm-yy", 18 => "h:mm AM/PM", 19 => "h:mm:ss AM/PM", 20 => "h:mm", 21 => "h:mm:ss", 22 => "yyyy-mm-dd h:mm",
        14 or (>= 27 and <= 31) or 36 or (>= 50 and <= 54) or 57 or 58 => "yyyy-mm-dd",
        32 or 33 => "h:mm:ss", 34 or 35 or 55 or 56 => "yyyy-mm-dd",
        37 or 38 => "#,##0;(#,##0)", 39 or 40 => "#,##0.00;(#,##0.00)", 45 => "mm:ss", 46 => "[h]:mm:ss", 47 => "mm:ss.0", 48 => "##0.0E+0", 49 => "@",
        _ => "General",
    };

    /// <summary>A number without a format, in at most eleven signs, as a cell that is wide enough shows it.</summary>
    public static string General(double value)
    {
        if (!double.IsFinite(value)) return "#NUM!";
        var size = Math.Abs(value);
        if (value == Math.Floor(value) && size < 1e11) return ((long)value).ToString(CultureInfo.InvariantCulture);
        if (size is < 1e-9 or >= 1e11) return value.ToString("0.#####E+00", CultureInfo.InvariantCulture);
        var number = Digits15(value);
        // The digits before the point take their place away from those after it.
        var before = size < 10 ? 1 : (int)Math.Floor(Math.Log10(size)) + 1;
        var text = decimal.Round(number, Math.Max(0, 10 - before), MidpointRounding.AwayFromZero).ToString("0.##########", CultureInfo.InvariantCulture);
        return size >= 1e-4 || text.Length < 11 && decimal.Parse(text, CultureInfo.InvariantCulture) == number ? text : value.ToString("0.#####E+00", CultureInfo.InvariantCulture);
    }

    private static Section Read(string code, int start, out int end)
    {
        var section = new Section();
        var tokens = section.Tokens;
        var i = start;
        for (; i < code.Length && code[i] != ';'; i++)
        {
            var c = code[i];
            switch (c)
            {
                case '"':
                    var quote = code.IndexOf('"', i + 1);
                    if (quote < 0) quote = code.Length;
                    Literal(code[(i + 1)..quote]);
                    i = quote;
                    break;
                case '\\': if (++i < code.Length) Literal(code[i].ToString()); break;
                case '_' or '*': i++; break; // a space as wide as the letter that follows, and a letter that fills the cell
                case '[':
                    var close = code.IndexOf(']', i);
                    if (close < 0) close = code.Length;
                    Bracket(code[(i + 1)..close]);
                    i = close;
                    break;
                case '0' or '#' or '?': tokens.Add(new(Kind.Digit, c.ToString())); break;
                case '.': tokens.Add(new(Kind.Point, ".")); break;
                case ',': tokens.Add(new(Kind.Comma, ",")); break;
                case '%': tokens.Add(new(Kind.Percent, "%")); break;
                case '/': tokens.Add(new(Kind.Slash, "/")); break;
                case '@': tokens.Add(new(Kind.Text, "@")); break;
                case 'E' or 'e' when i + 1 < code.Length && code[i + 1] is '+' or '-': tokens.Add(new(Kind.Exponent, code[++i].ToString())); break;
                case var _ when Word("General") || Word("Standard"):
                    tokens.Add(new(Kind.General, ""));
                    i += Word("General") ? 6 : 7;
                    break;
                case var _ when Word("AM/PM"): tokens.Add(new(Kind.HalfDay, "AM/PM")); i += 4; break;
                case var _ when Word("A/P"): tokens.Add(new(Kind.HalfDay, "A/P")); i += 2; break;
                case 'y' or 'Y' or 'e' or 'E': Letters(Kind.Year); break;
                case 'm' or 'M': Letters(Kind.Month); break;
                case 'd' or 'D': Letters(Kind.Day); break;
                case 'h' or 'H': Letters(Kind.Hour); break;
                case 's' or 'S': Letters(Kind.Second); break;
                default: Literal(c.ToString()); break;
            }
        }
        end = Math.Min(i, code.Length);
        Settle(section);
        return section;

        bool Word(string word) => string.Compare(code, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;

        void Literal(string text) => tokens.Add(new(Kind.Literal, text));

        void Letters(Kind kind)
        {
            var from = i;
            while (i + 1 < code.Length && char.ToLowerInvariant(code[i + 1]) == char.ToLowerInvariant(code[from])) i++;
            tokens.Add(new(kind, code[from..(i + 1)]));
        }

        void Bracket(string inside)
        {
            if (inside.Length == 0) return;
            if (inside[0] == '$')
            {
                var dash = inside.IndexOf('-');
                // The two codes of the system, its long date and its time, are followed by a format to use when the system has none.
                if (inside.EndsWith("-F800", StringComparison.OrdinalIgnoreCase) || inside.EndsWith("-F400", StringComparison.OrdinalIgnoreCase)) return;
                Literal(dash < 0 ? inside[1..] : inside[1..dash]);
            }
            else if (inside[0] is '<' or '>' or '=')
            {
                var length = inside.Length > 1 && inside[1] is '=' or '>' ? 2 : 1;
                if (!double.TryParse(inside.AsSpan(length), NumberStyles.Float, CultureInfo.InvariantCulture, out var limit)) return;
                (section.Operator, section.Limit) = (inside[..length], limit);
            }
            else if (inside.AsSpan().Trim(char.ToLowerInvariant(inside[0])).Trim(char.ToUpperInvariant(inside[0])).IsEmpty)
                switch (char.ToLowerInvariant(inside[0]))
                {
                    case 'h': tokens.Add(new(Kind.Hours, inside)); break;
                    case 'm': tokens.Add(new(Kind.Minutes, inside)); break;
                    case 's': tokens.Add(new(Kind.Seconds, inside)); break;
                }
        }
    }

    /// <summary>The number with the 15 digits Excel keeps. The conversion of the framework is not used, because its versions do not round alike.</summary>
    private static decimal Digits15(double value) => value == Math.Floor(value) && Math.Abs(value) < 1e15 ? (long)value
        : decimal.Parse(value.ToString("E14", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Works out what a section is for and what its signs mean together.</summary>
    private static void Settle(Section section)
    {
        var tokens = section.Tokens;
        section.IsDate = tokens.Exists(t => t.Kind >= Kind.Year);
        section.HasDigits = tokens.Exists(t => t.Kind == Kind.Digit);
        section.HasText = tokens.Exists(t => t.Kind == Kind.Text);
        section.IsGeneral = tokens.Exists(t => t.Kind == Kind.General);
        if (section.IsDate) SettleDate(tokens);
        else if (section.HasDigits) SettleNumber(section);
    }

    private static void SettleDate(List<Token> tokens)
    {
        // An m is minutes right after hours or right before seconds, and a month everywhere else.
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != Kind.Month || tokens[i].Text.Length > 2) continue;
            var before = i == 0 ? -1 : tokens.FindLastIndex(i - 1, t => t.Kind >= Kind.Year && t.Kind != Kind.HalfDay);
            var after = tokens.FindIndex(i + 1, t => t.Kind >= Kind.Year && t.Kind != Kind.HalfDay);
            if (before >= 0 && tokens[before].Kind is Kind.Hour or Kind.Hours || after >= 0 && tokens[after].Kind is Kind.Second or Kind.Seconds) tokens[i] = tokens[i] with { Kind = Kind.Minute };
        }
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == Kind.Point && i > 0 && tokens[i - 1].Kind is Kind.Second or Kind.Seconds)
            {
                var zeros = 0;
                while (i + 1 < tokens.Count && tokens[i + 1] is { Kind: Kind.Digit, Text: "0" }) { tokens.RemoveAt(i + 1); zeros++; }
                if (zeros > 0) { tokens[i] = new(Kind.Fraction, new string('0', Math.Min(zeros, 3))); continue; }
            }
            if (tokens[i].Kind < Kind.General && tokens[i].Kind != Kind.Text) tokens[i] = tokens[i] with { Kind = Kind.Literal };
        }
    }

    private static void SettleNumber(Section section)
    {
        var tokens = section.Tokens;
        var point = tokens.FindIndex(t => t.Kind == Kind.Point);
        var exponent = tokens.FindIndex(t => t.Kind == Kind.Exponent);
        var slash = tokens.FindIndex(t => t.Kind == Kind.Slash);
        section.IsFraction = slash > 0 && point < 0 && exponent < 0 && tokens[..slash].Exists(t => t.Kind == Kind.Digit);
        section.Percents = tokens.Count(t => t.Kind == Kind.Percent);
        var last = tokens.FindLastIndex(t => t.Kind == Kind.Digit);
        for (var i = 0; i < tokens.Count; i++)
            switch (tokens[i].Kind)
            {
                case Kind.Digit when exponent >= 0 && i > exponent: section.ExponentDigits++; break;
                case Kind.Digit when point >= 0 && i > point: section.Decimals = Math.Min(section.Decimals + 1, MostDecimals); break;
                case Kind.Digit: section.Whole++; break;
                // A comma between digits groups them by thousands; right after the last one, or before the point, it divides by a thousand.
                case Kind.Comma:
                    var next = i + 1;
                    while (next < tokens.Count && tokens[next].Kind == Kind.Comma) next++;
                    var digitAfter = next < tokens.Count && tokens[next].Kind == Kind.Digit;
                    if (section.Whole + section.Decimals > 0 && (i > last || next < tokens.Count && tokens[next].Kind == Kind.Point)) section.Thousands++;
                    else if (section.Whole > 0 && digitAfter) section.Grouped = true;
                    break;
            }
    }

    /// <summary>A text in this format, which may put something around it.</summary>
    /// <param name="text">The text.</param>
    /// <param name="places">Takes where the text begins in the result, each time it stands there.</param>
    public string Text(string text, List<int>? places = null)
    {
        var section = ForText;
        if (section is null || section.Tokens is [{ Kind: Kind.Text }]) return text;
        _out.Clear();
        foreach (var token in section.Tokens)
            if (token.Kind == Kind.Text)
            {
                places?.Add(_out.Length);
                _out.Append(text);
            }
            else if (token.Kind != Kind.General) _out.Append(token.Text);
        var all = _out.ToString();
        var cut = all.Length - all.AsSpan().TrimStart().Length;
        for (var i = 0; i < places?.Count; i++) places[i] -= cut;
        return all.Trim();
    }

    /// <summary>A number as the sheet shows it. Empty when the format shows nothing.</summary>
    public string Text(double value, bool since1904)
    {
        if (IsPlain || !double.IsFinite(value)) return General(value);
        var section = Choose(value, out var signed);
        if (section is null) return General(value);
        if (section.IsDate) return Date(section, value, since1904, signed) ?? General(value);
        if (Math.Abs(value) * Math.Pow(100, section.Percents) >= double.MaxValue) return General(value); // more percent signs than any number bears
        _out.Clear();
        if (signed && value < 0) _out.Append('-');
        value = Math.Abs(value);
        if (section.HasDigits) Number(section, value);
        else foreach (var token in section.Tokens) _out.Append(token.Kind is Kind.General or Kind.Text ? General(value) : token.Text);
        return _out.ToString().Trim();
    }

    public bool IsDate(double value) => Choose(value, out _) is { IsDate: true };

    private Section? Choose(double value, out bool signed)
    {
        signed = true;
        if (_sections.Exists(s => s.Operator is not null))
        {
            foreach (var section in _sections)
                if (Fits(section, value)) { signed = section.Operator is not ("<" or "<=" or "=") || section.Limit > 0; return section; }
            return null;
        }
        // Positive; negative, which writes its own minus; zero; text.
        var numbers = _sections.Count == MostSections ? 3 : _sections.Count > 1 && _sections[^1] is { HasText: true, HasDigits: false } ? _sections.Count - 1 : _sections.Count;
        if (value < 0 && numbers > 1) { signed = false; return _sections[1]; }
        return value == 0 && numbers > 2 ? _sections[2] : _sections[0];
    }

    private static bool Fits(Section section, double value) => section.Operator switch
    {
        "<" => value < section.Limit, "<=" => value <= section.Limit, ">" => value > section.Limit, ">=" => value >= section.Limit,
        "=" => value == section.Limit, "<>" => value != section.Limit,
        _ => !section.HasText || section.HasDigits,
    };

    private void Number(Section section, double value)
    {
        if (section.Percents > 0) value *= Math.Pow(100, section.Percents); // in one step, as it was compared with the largest number
        for (var i = 0; i < section.Thousands; i++) value /= 1000;
        if (section.IsFraction) { Fraction(section, value); return; }
        var exponent = 0;
        if (section.ExponentDigits > 0 && value > 0)
        {
            var step = Math.Clamp(section.Whole, 1, 27);
            exponent = (int)Math.Floor(Math.Log10(value));
            exponent = step == 1 ? exponent : (int)Math.Floor((double)exponent / step) * step;
            value = exponent < -300 ? value * 1e300 / Math.Pow(10, exponent + 300) : value / Math.Pow(10, exponent); // the power itself may be smaller than any number
            // The same rounding as below: 9.995 is 1.00E+01 and not 10.00E+00.
            if (decimal.Round(Digits15(value), Math.Min(section.Decimals, 28), MidpointRounding.AwayFromZero) >= (decimal)Math.Pow(10, step)) (value, exponent) = (value / Math.Pow(10, step), exponent + step);
        }
        var digits = Fixed(value, section.Decimals);
        var point = digits.IndexOf('.');
        var (whole, rest) = point < 0 ? (digits, "") : (digits[..point], digits[(point + 1)..]);
        if (whole == "0") whole = "";
        int wholeSeen = 0, restSeen = 0;
        var part = 0; // 0 before the point, 1 after it, 2 in the exponent
        foreach (var token in section.Tokens)
            switch (token.Kind)
            {
                case Kind.Digit when part == 0:
                    var from = wholeSeen == 0 ? 0 : whole.Length - (section.Whole - wholeSeen);
                    wholeSeen++;
                    var to = whole.Length - (section.Whole - wholeSeen);
                    if (to <= 0) { if (token.Text == "0") Whole('0', section.Whole - wholeSeen); break; }
                    for (var i = Math.Max(0, from); i < to; i++) Whole(whole[i], whole.Length - 1 - i);
                    break;
                case Kind.Digit when part == 1:
                    if (restSeen >= rest.Length) break;
                    if (token.Text != "0" && rest.AsSpan(restSeen).Trim('0').IsEmpty) { restSeen++; break; }
                    _out.Append(rest[restSeen++]);
                    break;
                case Kind.Digit: break; // the exponent is written as a whole
                case Kind.Point when part == 0:
                    if (section.Whole == 0) _out.Append(whole);
                    part = 1;
                    _out.Append('.'); // also when nothing follows: in the format #.## a one is "1."
                    break;
                case Kind.Comma or Kind.General: break;
                case Kind.Exponent:
                    part = 2;
                    _out.Append('E').Append(exponent < 0 ? "-" : token.Text == "+" ? "+" : "").Append(Math.Abs(exponent).ToString(CultureInfo.InvariantCulture).PadLeft(Math.Min(section.ExponentDigits, 9), '0'));
                    break;
                case Kind.Text: break;
                default: _out.Append(token.Text); break;
            }

        void Whole(char digit, int after)
        {
            _out.Append(digit);
            if (section.Grouped && after > 0 && after % 3 == 0) _out.Append(',');
        }
    }

    /// <summary>A number with so many decimals. Through decimal, which keeps the 15 digits Excel does: 1.005 is 1.01 there, although the number behind it is a hair under. After them stand zeros.</summary>
    private static string Fixed(double value, int decimals)
    {
        if (value < 1e27) return decimal.Round(Digits15(value), Math.Min(decimals, 28), MidpointRounding.AwayFromZero).ToString("F" + decimals, CultureInfo.InvariantCulture);
        var written = value.ToString("E14", CultureInfo.InvariantCulture); // d.ddddddddddddddE+ddd
        return written[0] + written[2..16] + new string('0', int.Parse(written.AsSpan(17), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) - 14) + (decimals > 0 ? "." + new string('0', decimals) : "");
    }

    private void Fraction(Section section, double value)
    {
        var tokens = section.Tokens;
        var slash = tokens.FindIndex(t => t.Kind == Kind.Slash);
        // The denominator is either given as a number, or has as many digits as there are signs for it.
        var given = 0;
        var signs = 0;
        var i = slash + 1;
        for (; i < tokens.Count; i++)
            if (tokens[i] is { Kind: Kind.Digit, Text: "0" } && given is > 0 and < 100_000) given *= 10;
            else if (tokens[i].Kind == Kind.Digit) signs++;
            else if (tokens[i] is { Kind: Kind.Literal, Text: [>= '0' and <= '9' and var digit] } && given < 100_000) given = given * 10 + digit - '0';
            else break;
        var whole = Math.Floor(value);
        var rest = value - whole;
        long top = 0, bottom = 1;
        if (given > 0) (top, bottom) = ((long)Math.Round(rest * given, MidpointRounding.AwayFromZero), given);
        else
        {
            // The last step of the continued fraction that still fits. A better one may lie between two steps, but this is what Excel shows: 2.03 as 2 1/33 and not 2 2/67.
            var most = (long)Math.Pow(10, Math.Clamp(signs, 1, 9)) - 1;
            (top, bottom) = (0, 1);
            long topBefore = 1, bottomBefore = 0;
            for (var (left, steps) = (rest, 0); steps < 40 && left > 1e-12 && Math.Abs(rest - (double)top / bottom) > 1e-15; steps++)
            {
                var times = Math.Floor(1 / left);
                if (times * bottom + bottomBefore > most) break;
                (top, bottom, topBefore, bottomBefore) = ((long)times * top + topBefore, (long)times * bottom + bottomBefore, top, bottom);
                left = 1 / left - times;
            }
        }
        var first = tokens.FindIndex(t => t.Kind == Kind.Digit);
        for (var j = 0; j < first; j++) if (tokens[j].Kind == Kind.Literal) _out.Append(tokens[j].Text);
        // Without a place for whole numbers, as in ?/?, the fraction holds them too: 3/2.
        if (!tokens[first..slash].Exists(t => t.Kind != Kind.Digit) && whole < 1e9) _out.Append((long)whole * bottom + top).Append('/').Append(bottom);
        else
        {
            if (top == bottom) (whole, top) = (whole + 1, 0);
            if (whole > 0 || top == 0) _out.Append(Fixed(whole, 0));
            if (top > 0) _out.Append(whole > 0 ? " " : "").Append(top).Append('/').Append(bottom);
        }
        for (; i < tokens.Count; i++) if (tokens[i].Kind is Kind.Literal or Kind.Percent) _out.Append(tokens[i].Text);
    }

    private string? Date(Section section, double value, bool since1904, bool signed)
    {
        var tokens = section.Tokens;
        if (tokens.Exists(t => t.Kind is Kind.Hours or Kind.Minutes or Kind.Seconds))
        {
            if (Math.Abs(value) >= 1e9) return null;
        }
        else if (value < 0) return null;
        // Time is rounded to the smallest part that is shown, but minutes and hours never up, and neither is a day shown without its time.
        var step = !tokens.Exists(t => t.Kind >= Kind.Hour) ? 1 : tokens.Find(t => t.Kind == Kind.Fraction).Text is { } part ? Math.Pow(10, 3 - Math.Min(part.Length, 3)) : 1000;
        value = Math.CopySign(Math.Round(Math.Abs(value) * 86_400_000 / step, MidpointRounding.AwayFromZero) * step / 86_400_000, value);
        if (Moment(Math.Abs(value), since1904) is not { } date) return null;
        // Excel believes that 1900 had a 29 February, its day 60, so the days of the week before it are one behind. A time without a day is on the day 0 of January, a Saturday.
        var number = since1904 ? 61 : (long)Math.Round(Math.Abs(value) * 86_400_000) / 86_400_000;
        var (year, month, day, weekday) = number switch
        {
            0 => (1900, 1, 0, 6),
            60 => (1900, 2, 29, 3),
            < 60 => (date.Year, date.Month, date.Day, ((int)date.DayOfWeek + 6) % 7),
            _ => (date.Year, date.Month, date.Day, (int)date.DayOfWeek),
        };
        var total = Math.Round(Math.Abs(value) * 86_400_000) / 1000;
        var half = tokens.Exists(t => t.Kind == Kind.HalfDay);
        _out.Clear();
        if (signed && value < 0) _out.Append('-');
        foreach (var (kind, text) in tokens)
            switch (kind)
            {
                case Kind.Year: _out.Append(text.Length > 2 || text[0] is 'e' or 'E' ? year.ToString("0000", CultureInfo.InvariantCulture) : Two(year % 100)); break;
                case Kind.Month: _out.Append(text.Length switch { 1 => ListNumbers.Plain(month), 2 => Two(month), 3 => MonthNames[month - 1][..3], 5 => MonthNames[month - 1][..1], _ => MonthNames[month - 1] }); break;
                case Kind.Day: _out.Append(text.Length switch { 1 => ListNumbers.Plain(day), 2 => Two(day), 3 => DayNames[weekday][..3], _ => DayNames[weekday] }); break;
                case Kind.Hour:
                    var hour = half ? (date.Hour + 11) % 12 + 1 : date.Hour;
                    _out.Append(text.Length == 1 ? ListNumbers.Plain(hour) : Two(hour));
                    break;
                case Kind.Minute: _out.Append(text.Length == 1 ? ListNumbers.Plain(date.Minute) : Two(date.Minute)); break;
                case Kind.Second: _out.Append(text.Length == 1 ? ListNumbers.Plain(date.Second) : Two(date.Second)); break;
                case Kind.Fraction: _out.Append('.').Append(date.Millisecond.ToString("000", CultureInfo.InvariantCulture), 0, text.Length); break;
                case Kind.HalfDay: _out.Append(text == "A/P" ? date.Hour < 12 ? "A" : "P" : date.Hour < 12 ? "AM" : "PM"); break;
                case Kind.Hours: Elapsed(total / 3600, text); break;
                case Kind.Minutes: Elapsed(total / 60, text); break;
                case Kind.Seconds: Elapsed(total, text); break;
                case Kind.Text or Kind.General: break;
                default: _out.Append(text); break;
            }
        return _out.ToString().Trim();

        static string Two(int number) => number.ToString("00", CultureInfo.InvariantCulture);
        void Elapsed(double amount, string letters) => _out.Append(((long)Math.Floor(amount + 1e-9)).ToString(new string('0', Math.Min(letters.Length, 9)), CultureInfo.InvariantCulture));
    }

    /// <summary>The moment a number stands for, or null outside of the calendar of Excel (1900–9999).</summary>
    public static DateTime? Moment(double value, bool since1904)
    {
        if (value is not (>= 0 and < 2_958_466)) return null;
        var milliseconds = (long)Math.Round(value * 86_400_000);
        var days = milliseconds / 86_400_000;
        // Excel believes that 1900 was a leap year, so before its 29 February, day 60, the count is one behind.
        var start = since1904 ? new DateTime(1904, 1, 1) : days < 60 ? new DateTime(1899, 12, 31) : new DateTime(1899, 12, 30);
        return days > (DateTime.MaxValue - start).Days ? null : start.AddMilliseconds(milliseconds);
    }

    /// <summary>A date written out in the file (ISO 8601) as the number Excel would keep.</summary>
    public static double? OfIso(string text) => OfIso(text, false, out _);

    /// <summary>The same in a workbook that may count its days from 1904, and whether it is a time of no day.</summary>
    public static double? OfIso(string text, bool since1904, out bool isTime)
    {
        isTime = false;
        // What has no year would get that of today, and be another day tomorrow.
        var isDate = text.Length >= 7 && text[4] == '-' && !text.AsSpan(0, 4).ContainsAnyExceptInRange('0', '9');
        if (!isDate && !(text.Length >= 5 && text[2] == ':') || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal | DateTimeStyles.NoCurrentDateDefault, out var date)) return null;
        var days = (date - new DateTime(1899, 12, 30)).TotalDays;
        // Other programs count from this day, and write a time without a day as one of it, or of the next, which is the day 0 of Excel.
        var hasTime = text.Length > 10;
        isTime = !isDate || hasTime && days is >= 0 and < 1;
        if (isTime) return date.TimeOfDay.TotalDays;
        if (since1904) return days < DaysTo1904 ? null : days - DaysTo1904;
        return days < (hasTime ? 1 : 2) ? null : days < 61 ? days - 1 : days;
    }
}
