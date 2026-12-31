namespace Skan;

/// <summary>A place to show on a page, for example to mark a quotation on its picture.</summary>
/// <param name="Page">The page, from 1.</param>
/// <param name="Bounds">Where on it.</param>
public readonly record struct PageArea(int Page, Bounds Bounds);
