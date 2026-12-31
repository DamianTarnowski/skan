using System.Text;

namespace Skan.Office;

/// <summary>Formulas that a sheet writes once for many cells.</summary>
internal static class XlsxFormula
{
    private const int LastColumn = SheetCells.LastColumn, LastRow = SheetCells.LastRow;

    /// <summary>The formula as it stands for a cell so many rows and columns away: every address without a dollar moves along.</summary>
    public static string Move(string formula, int rows, int columns)
    {
        var to = new StringBuilder(formula.Length + 8);
        for (var i = 0; i < formula.Length;)
        {
            var c = formula[i];
            if (c is '"' or '\'')
            {
                var end = formula.IndexOf(c, i + 1);
                end = end < 0 ? formula.Length : end + 1;
                to.Append(formula, i, end - i);
                i = end;
            }
            else if (c == '[')
            {
                // A column of a table, or another workbook: a name that looks like an address is none.
                var end = Bracketed(formula, i);
                to.Append(formula, i, end - i);
                i = end;
            }
            else if (Whole(formula, i, out var first, out var second, out var letters, out var whole))
            {
                One(first);
                to.Append(':');
                One(second);
                i += whole;

                void One((bool Fixed, int Number) side)
                {
                    var number = side.Fixed ? side.Number : side.Number + (letters ? columns : rows);
                    if (number < 1 || number > (letters ? LastColumn : LastRow)) { to.Append("#REF!"); return; }
                    to.Append(side.Fixed ? "$" : "");
                    if (letters) to.Append(SheetCells.Letters(number)); else to.Append(number);
                }
            }
            else if (Address(formula, i, out var fixedColumn, out var column, out var fixedRow, out var row, out var length))
            {
                if (!fixedColumn) column += columns;
                if (!fixedRow) row += rows;
                if (column is < 1 or > LastColumn || row is < 1 or > LastRow) to.Append("#REF!");
                else to.Append(fixedColumn ? "$" : "").Append(SheetCells.Letters(column)).Append(fixedRow ? "$" : "").Append(row);
                i += length;
            }
            else if (IsWord(c)) while (i < formula.Length && IsWord(formula[i])) to.Append(formula[i++]);
            else
            {
                to.Append(c);
                i++;
            }
        }
        return to.ToString();
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '$' or '\\';

    /// <summary>Where the brackets that open here are closed again. An apostrophe in them guards the sign after it.</summary>
    private static int Bracketed(string text, int at)
    {
        for (var depth = 0; at < text.Length; at++)
            if (text[at] == '\'') at++;
            else if (text[at] == '[') depth++;
            else if (text[at] == ']' && --depth == 0) return at + 1;
        return text.Length;
    }

    /// <summary>Whole columns or rows, as A:C or $1:2.</summary>
    private static bool Whole(string text, int at, out (bool Fixed, int Number) first, out (bool Fixed, int Number) second, out bool letters, out int length)
    {
        var i = at;
        (second, letters, length) = (default, false, 0);
        first = Side(out var named);
        if (first.Number == 0 || i == text.Length || text[i++] != ':') return false;
        second = Side(out letters);
        length = i - at;
        return second.Number > 0 && named == letters && (i == text.Length || !IsWord(text[i]) && text[i] is not ('(' or '!' or ':'));

        (bool, int) Side(out bool letters)
        {
            var isFixed = i < text.Length && text[i] == '$';
            if (isFixed) i++;
            var from = i;
            var number = 0;
            letters = i < text.Length && char.IsAsciiLetter(text[i]);
            if (letters) for (; i < text.Length && i - from < 3 && char.IsAsciiLetter(text[i]); i++) number = number * 26 + (text[i] | 32) - 'a' + 1;
            else for (; i < text.Length && i - from < 7 && char.IsAsciiDigit(text[i]); i++) number = number * 10 + text[i] - '0';
            return (isFixed, number <= (letters ? LastColumn : LastRow) ? number : 0);
        }
    }

    private static bool Address(string text, int at, out bool fixedColumn, out int column, out bool fixedRow, out int row, out int length)
    {
        var i = at;
        (column, row, length) = (0, 0, 0);
        fixedColumn = i < text.Length && text[i] == '$';
        if (fixedColumn) i++;
        var from = i;
        for (; i < text.Length && i - from < 3 && char.IsAsciiLetter(text[i]); i++) column = column * 26 + (text[i] | 32) - 'a' + 1;
        fixedRow = i < text.Length && text[i] == '$';
        if (i == from) return false;
        if (fixedRow) i++;
        from = i;
        for (; i < text.Length && i - from < 7 && char.IsAsciiDigit(text[i]); i++) row = row * 10 + text[i] - '0';
        length = i - at;
        if (i < text.Length && text[i] == ':')
        {
            // The first of several sheets, as in Q1:Q4!A1, is a name.
            var end = i + 1;
            while (end < text.Length && end - i < 40 && IsWord(text[end])) end++;
            if (end < text.Length && text[end] == '!') return false;
        }
        return i > from && row is > 0 and <= LastRow && column <= LastColumn && (i == text.Length || !IsWord(text[i]) && text[i] is not ('(' or '!'));
    }
}
