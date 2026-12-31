using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace Skan.Values;

/// <summary>Months in Polish, English, German, French, Spanish, Italian and Czech, with their cases and what is usual to shorten them to. No two languages disagree about any of them.</summary>
internal static class MonthNames
{
    private const int Longest = 16;

    private static readonly FrozenDictionary<string, int> Known = Make(
        "styczen stycznia styczniu sty stycz january jan januar jan janner jan janvier janv enero ene gennaio gen leden ledna lednu led",
        "luty lutego lutym lut february feb februar feber fevrier fevr fev febrero febbraio unor unora unoru uno",
        "marzec marca marcu march mar marz mrz mars marzo brezen brezna breznu bre",
        "kwiecien kwietnia kwietniu kwi kwiec april apr avril avr abril abr aprile duben dubna dubnu dub",
        "maj maja maju may mai mayo maggio mag kveten kvetna kvetnu kve",
        "czerwiec czerwca czerwcu cze czerw june jun juni juin junio giugno giu cerven cervna cervnu cvn",
        "lipiec lipca lipcu lip july jul juli juillet juil julio luglio lug cervenec cervence cervenci cvc",
        "sierpien sierpnia sierpniu sie sierp august aug aout aou agosto ago srpen srpna srpnu srp",
        "wrzesien wrzesnia wrzesniu wrz wrzes september sept sep septembre septiembre setiembre settembre set zari zar",
        "pazdziernik pazdziernika pazdzierniku paz pazdz october oct oktober okt octobre octubre ottobre ott rijen rijna rijnu rij",
        "listopad listopada listopadzie listopadu lis november nov novembre noviembre",
        "grudzien grudnia grudniu gru grudz december dec dezember dez decembre diciembre dic dicembre prosinec prosince prosinci pro");

    private static readonly string[] Roman = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII"];

    /// <summary>The number of a month from its name; 0 when it is none. Accents may be missing, as they often are in a PDF.</summary>
    public static int Of(ReadOnlySpan<char> word)
    {
        if (word.IsEmpty || word.Length > Longest) return 0;
        Span<char> plain = stackalloc char[Longest];
        var length = 0;
        foreach (var c in word)
        {
            if (char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            plain[length++] = Plain(char.ToLowerInvariant(c));
        }
        if (Known.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(plain[..length], out var month)) return month;
        for (var i = 0; i < Roman.Length; i++) if (word.SequenceEqual(Roman[i])) return i + 1;
        return 0;
    }

    /// <summary>Whether it is a month only because it is a number: X. What stands around has to say more then.</summary>
    public static bool IsRoman(ReadOnlySpan<char> word) => word.Length <= 4 && !word.ContainsAnyExcept("IVX");

    private static char Plain(char c) => c switch
    {
        'ń' or 'ň' => 'n', 'ś' or 'š' => 's', 'ź' or 'ž' or 'ż' => 'z', 'ä' or 'á' or 'à' or 'â' => 'a', 'é' or 'ě' or 'è' or 'ê' => 'e', 'û' or 'ú' or 'ů' or 'ù' => 'u',
        'ř' => 'r', 'í' => 'i', 'č' => 'c', _ => c,
    };

    private static FrozenDictionary<string, int> Make(params string[] names)
    {
        var all = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < names.Length; i++) foreach (var name in names[i].Split(' ')) all[name] = i + 1;
        return all.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
