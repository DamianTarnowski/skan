using System.Text;

namespace Skan.Office;

/// <summary>
/// The numbers Word puts in front of paragraphs. They are not in the text: the file only says which list a paragraph belongs to, and they have to be counted.
/// Lists made from one definition go on counting together; one that says where to start does so when it is first used.
/// </summary>
internal sealed class DocxNumbering
{
    private const int Levels = 9;

    /// <summary>Longest text of a level. Word allows a few dozen signs, and one of millions would be written anew for every paragraph.</summary>
    private const int LongestText = 200;

    private sealed record Level(int Start, string Format, string Text, string? Style, int? Restart, bool Legal);

    private sealed class Definition
    {
        public Level?[] Levels { get; } = new Level?[DocxNumbering.Levels];
        public int?[] Counts { get; } = new int?[DocxNumbering.Levels];
        public string? TakenFrom { get; set; }
    }

    private sealed class Instance(string definition)
    {
        public string Definition { get; } = definition;
        public Level?[] Levels { get; } = new Level?[DocxNumbering.Levels];
        public int?[] Starts { get; } = new int?[DocxNumbering.Levels];
        public bool Used { get; set; }
    }

    private readonly Dictionary<string, Definition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Instance> _instances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _defines = new(StringComparer.Ordinal);

    public static DocxNumbering Read(XmlPart? xml, DocxStyles styles)
    {
        var numbering = new DocxNumbering();
        if (xml is null || !xml.Root()) return numbering;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "abstractNum" && xml["abstractNumId"] is { } definition) numbering.Define(definition, xml);
            else if (xml.Name == "num" && xml["numId"] is { } list) numbering.Add(list, xml);
        foreach (var (style, list) in styles.Lists)
            if (numbering._instances.TryGetValue(list, out var instance)) numbering._defines.TryAdd(style, instance.Definition);
        return numbering;
    }

    /// <summary>Adds one level of a definition from a file that is not XML. In the text, %1 to %9 stand for the numbers of the levels.</summary>
    public void Define(string id, int level, int start, string format, string text, int? restart, bool legal)
    {
        if (!_definitions.TryGetValue(id, out var definition)) _definitions[id] = definition = new();
        if (level is >= 0 and < Levels) definition.Levels[level] = new(start, format, Short(text), null, restart, legal);
    }

    /// <summary>Gives a definition another name.</summary>
    public void Define(string id, string same)
    {
        if (_definitions.TryGetValue(same, out var definition)) _definitions.TryAdd(id, definition);
    }

    /// <summary>Adds a list that is numbered as its definition says.</summary>
    public void Add(string id, string definition) => _instances.TryAdd(id, new(definition));

    /// <summary>Lets a list start from a number of its own.</summary>
    public void Start(string id, int level, int start)
    {
        if (level is >= 0 and < Levels && _instances.TryGetValue(id, out var instance)) instance.Starts[level] = start;
    }

    private void Define(string id, XmlPart xml)
    {
        var definition = new Definition();
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "lvl": ReadLevel(xml, definition.Levels); break;
                case "numStyleLink": definition.TakenFrom = xml.Val; break;
                case "styleLink" when xml.Val is { } style: _defines.TryAdd(style, id); break;
            }
        _definitions.TryAdd(id, definition);
    }

    private void Add(string id, XmlPart xml)
    {
        Instance? instance = null;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "abstractNumId" && xml.Val is { } definition) instance = new(definition);
            else if (xml.Name == "lvlOverride" && instance is not null)
            {
                var level = xml.Int("ilvl");
                for (var inner = xml.Enter(); xml.Next(inner);)
                    if (xml.Name == "startOverride" && level is >= 0 and < Levels) instance.Starts[level.Value] = xml.Int("val");
                    else if (xml.Name == "lvl") ReadLevel(xml, instance.Levels);
            }
        if (instance is not null) _instances.TryAdd(id, instance);
    }

    private static void ReadLevel(XmlPart xml, Level?[] to)
    {
        if (xml.Int("ilvl") is not (>= 0 and < Levels and var index)) return;
        var level = new Level(1, "decimal", "", null, null, false);
        for (var at = xml.Enter(); xml.Next(at);)
            level = xml.Name switch
            {
                "start" => level with { Start = xml.Int("val") ?? 1 },
                "numFmt" => level with { Format = xml.Val ?? "decimal" },
                "lvlText" => level with { Text = Short(xml.Val ?? "") },
                "pStyle" => level with { Style = xml.Val },
                "lvlRestart" => level with { Restart = xml.Int("val") },
                "isLgl" => level with { Legal = xml.On },
                _ => level,
            };
        to[index] = level;
    }

    private static string Short(string text) => text.Length > LongestText ? text[..LongestText] : text;

    private Definition? DefinitionOf(Instance instance)
    {
        if (!_definitions.TryGetValue(instance.Definition, out var definition)) return null;
        return definition.TakenFrom is { } style && _defines.TryGetValue(style, out var other) && _definitions.TryGetValue(other, out var target) ? target : definition;
    }

    /// <summary>The level of a list that a style of paragraphs is tied to.</summary>
    public int? LevelOf(string list, string? style)
    {
        if (style is null || !_instances.TryGetValue(list, out var instance) || DefinitionOf(instance) is not { } definition) return null;
        var level = Array.FindIndex(definition.Levels, l => l?.Style == style);
        return level < 0 ? null : level;
    }

    /// <summary>Counts one more paragraph of a list. Bullet: true with no mark; false when the paragraph gets nothing in front.</summary>
    /// <param name="list">The list.</param>
    /// <param name="level">The level in it, from 0.</param>
    /// <param name="mark">What stands in front of the paragraph.</param>
    /// <param name="written">False for a paragraph that is only counted, because it is empty.</param>
    public bool Next(string list, int level, out string? mark, bool written = true)
    {
        mark = null;
        if (level is < 0 or >= Levels || !_instances.TryGetValue(list, out var instance) || DefinitionOf(instance) is not { } definition) return false;
        if ((instance.Levels[level] ?? definition.Levels[level]) is not { } own) return false;
        var counts = definition.Counts;
        if (!instance.Used)
        {
            instance.Used = true;
            var first = Array.FindIndex(instance.Starts, s => s is not null);
            if (first >= 0) Array.Clear(counts, first, Levels - first);
        }
        counts[level] = counts[level] + 1 ?? Start(level);
        // A level starts anew after any higher one, or only after the one it names; 0 is never.
        for (var deeper = level + 1; deeper < Levels; deeper++)
            if ((instance.Levels[deeper] ?? definition.Levels[deeper])?.Restart is not { } after || after > level) counts[deeper] = null;
        if (own.Format == "bullet" || !written) return true;
        var text = new StringBuilder();
        for (var i = 0; i < own.Text.Length; i++)
        {
            if (own.Text[i] == '%' && i + 1 < own.Text.Length && own.Text[i + 1] is >= '1' and <= '9')
            {
                var named = own.Text[++i] - '1';
                var format = (instance.Levels[named] ?? definition.Levels[named])?.Format ?? "decimal";
                text.Append(Format(counts[named] ?? Start(named), own.Legal && named != level ? "decimal" : format));
            }
            else text.Append(own.Text[i]);
        }
        mark = text.ToString().Trim();
        return mark.Length > 0;

        int Start(int l) => instance.Starts[l] ?? (instance.Levels[l] ?? definition.Levels[l])?.Start ?? 1;
    }

    internal static string Format(int value, string format) => format switch
    {
        "none" => "",
        "decimalZero" => value is >= 0 and < 10 ? "0" + ListNumbers.Plain(value) : ListNumbers.Plain(value),
        "lowerLetter" => ListNumbers.Letters(value),
        "upperLetter" => ListNumbers.Letters(value).ToUpperInvariant(),
        "lowerRoman" => ListNumbers.Roman(value),
        "upperRoman" => ListNumbers.Roman(value).ToUpperInvariant(),
        "ordinal" => ListNumbers.Plain(value) + (value % 100 is >= 11 and <= 13 ? "th" : (value % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" }),
        _ => ListNumbers.Plain(value),
    };
}
