namespace Skan.Office;

/// <summary>Signs of the fonts Symbol and Wingdings, which files keep as numbers that mean nothing without the font.</summary>
internal static class Symbols
{
    /// <summary>The sign that people see, for the few that carry a meaning: boxes that are ticked or not, bullets and arrows.</summary>
    public static string? Text(int code) => (code & 0xFF) switch
    {
        0xA8 or 0x6F or 0x71 or 0x72 => "☐",
        0xFE or 0x52 => "☑",
        0xFD or 0xFB or 0x78 => "☒",
        0xFC => "✓",
        0xB7 or 0xA7 or 0x6C or 0x6E => "•",
        0xE0 or 0xE8 => "→",
        _ => null,
    };
}
