namespace Skan.Office;

/// <summary>What the steps of a formula name by number.</summary>
internal interface IFormulaBook
{
    /// <summary>Whether places take as many bytes as in the binary files of Excel 2007 and later.</summary>
    bool IsWide { get; }

    /// <summary>Whether the steps are written in a way that is known.</summary>
    bool CanRead { get; }

    /// <summary>The names of the workbook, as formulas count them, each with the number of the sheet it belongs to, or 0.</summary>
    List<(string Text, int Sheet)> Names { get; }

    List<XlsBook.Source> Sources { get; }

    /// <summary>For each number that formulas use for sheets: the source, and the first and the last sheet in it.</summary>
    List<(int Source, int First, int Last)> Reaches { get; }

    int SheetCount { get; }

    string SheetName(int index);

    /// <summary>A table made as such in Excel, by its number: its name and those of its columns; null when there is none.</summary>
    (string Name, List<string> Columns)? Table(uint number);
}
