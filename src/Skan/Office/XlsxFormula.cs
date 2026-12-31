using System.Text;

namespace Skan.Office;

/// <summary>Formulas that a sheet writes once for many cells.</summary>
internal static class XlsxFormula
{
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
            else if (Address(formula, i, out var fixedColumn, out var column, out var fixedRow, out var row, out var length))
            {
                if (!fixedColumn) column += columns;
                if (!fixedRow) row += rows;
                if (column < 1 || row < 1) to.Append("#REF!");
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
        return i > from && row > 0 && (i == text.Length || !IsWord(text[i]) && text[i] is not ('(' or '!'));
    }
}
