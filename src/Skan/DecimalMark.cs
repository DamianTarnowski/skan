namespace Skan;

/// <summary>Which mark stands before the decimals in the numbers of a document or a table: what decides whether "1,234" is more than a thousand or a little more than one.</summary>
public enum DecimalMark
{
    /// <summary>The numbers do not tell, or do not agree.</summary>
    Unknown,
    /// <summary>1.234,56 or 1 234,56.</summary>
    Comma,
    /// <summary>1,234.56.</summary>
    Point,
}
