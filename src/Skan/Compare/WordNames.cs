using System.Globalization;

namespace Skan.Compare;

/// <summary>Numbers that stand for the words of both documents, so that comparing two words is comparing two integers.</summary>
internal sealed class WordNames
{
    /// <summary>First character of the key of a number, a date and an account, which no word has.</summary>
    public const char Number = '#', Date = '@';
    /// <summary>In an exact comparison: parts what a number is worth from how it is written.</summary>
    public const char Written = '|';
    /// <summary>After <see cref="Number"/> or <see cref="Date"/>: it can be read in two ways, so what follows is how it is written and not what it is worth. 1.234 is not 1,2340.</summary>
    public const char Unsure = '?';

    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private readonly List<string> _keys = [];
    private readonly List<byte> _weights = [];

    public int Of(ReadOnlySpan<char> key)
    {
        var known = _ids.GetAlternateLookup<ReadOnlySpan<char>>();
        if (known.TryGetValue(key, out var id)) return id;
        var own = key.ToString();
        _ids.Add(own, id = _keys.Count);
        _keys.Add(own);
        _weights.Add(WeightOf(own));
        return id;
    }

    public string Key(int id) => _keys[id];

    /// <summary>How much two texts have in common when both have this word: much for a long word or a number, little for "of", nothing for a comma.</summary>
    public int Weight(int id) => _weights[id];

    private static byte WeightOf(string key)
    {
        if (key[0] is Number or Date && key.Length > 1) return 4;
        var letters = 0;
        foreach (var c in key)
            if (char.IsAsciiDigit(c)) return 4;
            else if (char.IsLetter(c) && ++letters >= 4) return 4;
        return letters == 0 ? char.GetUnicodeCategory(key[0]) == UnicodeCategory.OtherLetter ? (byte)2 : (byte)0 : (byte)1;
    }

    /// <summary>What the number or the date in a word says; null when there is no digit in it.</summary>
    public string? Value(int id)
    {
        var key = _keys[id];
        if (key.Length > 1 && key[0] is Number or Date)
        {
            var end = key.AsSpan().IndexOfAny('~', Written); // "~" parts a date from the name of its month
            return end < 0 ? key : key[..end];
        }
        return key.AsSpan().ContainsAnyInRange('0', '9') ? key : null;
    }
}
