using System.Collections.Frozen;

namespace Skan.Units;

/// <summary>The words by which units are called.</summary>
internal static class UnitWords
{
    /// <summary>Words that start a unit, in capitals, with the way addresses write them.</summary>
    public static readonly FrozenDictionary<string, (ProvisionKind Kind, string Label)> Starts = new Dictionary<string, (ProvisionKind, string)>
    {
        ["ART"] = (ProvisionKind.Article, "art."), ["ARTYKUŁ"] = (ProvisionKind.Article, "art."), ["§"] = (ProvisionKind.Section, "§"), ["PARAGRAF"] = (ProvisionKind.Section, "§"),
        ["ODDZIAŁ"] = (ProvisionKind.Subchapter, "oddział"), ["ROZDZIAŁ"] = (ProvisionKind.Chapter, "rozdział"), ["DZIAŁ"] = (ProvisionKind.Division, "dział"), ["TYTUŁ"] = (ProvisionKind.Title, "tytuł"),
        ["KSIĘGA"] = (ProvisionKind.Book, "księga"), ["CZĘŚĆ"] = (ProvisionKind.Part, "część"), ["ZAŁĄCZNIK"] = (ProvisionKind.Annex, "załącznik nr"),
        ["ARTICLE"] = (ProvisionKind.Article, "Article"), ["SECTION"] = (ProvisionKind.Section, "Section"), ["CLAUSE"] = (ProvisionKind.Clause, "Clause"),
        ["PART"] = (ProvisionKind.Part, "Part"), ["BOOK"] = (ProvisionKind.Book, "Book"), ["TITLE"] = (ProvisionKind.Title, "Title"), ["DIVISION"] = (ProvisionKind.Division, "Division"),
        ["CHAPTER"] = (ProvisionKind.Chapter, "Chapter"), ["SUBCHAPTER"] = (ProvisionKind.Subchapter, "Subchapter"), ["SCHEDULE"] = (ProvisionKind.Annex, "Schedule"), ["ANNEX"] = (ProvisionKind.Annex, "Annex"),
        ["APPENDIX"] = (ProvisionKind.Annex, "Appendix"), ["EXHIBIT"] = (ProvisionKind.Annex, "Exhibit"), ["ATTACHMENT"] = (ProvisionKind.Annex, "Attachment"),
        ["ARTIKEL"] = (ProvisionKind.Article, "Artikel"), ["BUCH"] = (ProvisionKind.Book, "Buch"), ["TEIL"] = (ProvisionKind.Part, "Teil"), ["KAPITEL"] = (ProvisionKind.Chapter, "Kapitel"),
        ["ABSCHNITT"] = (ProvisionKind.Division, "Abschnitt"), ["TITEL"] = (ProvisionKind.Title, "Titel"), ["UNTERTITEL"] = (ProvisionKind.Subchapter, "Untertitel"), ["ANLAGE"] = (ProvisionKind.Annex, "Anlage"),
        ["ANHANG"] = (ProvisionKind.Annex, "Anhang"),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Numbers written as words.</summary>
    public static readonly FrozenDictionary<string, int> Ordinals = Numbered(
        ["PIERWSZA", "DRUGA", "TRZECIA", "CZWARTA", "PIĄTA", "SZÓSTA", "SIÓDMA", "ÓSMA", "DZIEWIĄTA", "DZIESIĄTA"], ["PIERWSZY", "DRUGI", "TRZECI", "CZWARTY", "PIĄTY", "SZÓSTY", "SIÓDMY", "ÓSMY", "DZIEWIĄTY", "DZIESIĄTY"],
        ["PIERWSZE", "DRUGIE", "TRZECIE", "CZWARTE", "PIĄTE", "SZÓSTE", "SIÓDME", "ÓSME", "DZIEWIĄTE", "DZIESIĄTE"], ["ONE", "TWO", "THREE", "FOUR", "FIVE", "SIX", "SEVEN", "EIGHT", "NINE", "TEN"]);

    /// <summary>Parts of a code that have a name and no number.</summary>
    public static readonly FrozenSet<string> Names = new[] { "OGÓLNA", "SZCZEGÓLNA", "WOJSKOWA" }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, Tongue> Common = new Dictionary<string, Tongue>
    {
        ["się"] = Tongue.Polish, ["oraz"] = Tongue.Polish, ["nie"] = Tongue.Polish, ["w"] = Tongue.Polish, ["z"] = Tongue.Polish, ["na"] = Tongue.Polish, ["do"] = Tongue.Polish, ["lub"] = Tongue.Polish, ["ust"] = Tongue.Polish,
        ["the"] = Tongue.English, ["of"] = Tongue.English, ["and"] = Tongue.English, ["to"] = Tongue.English, ["or"] = Tongue.English, ["shall"] = Tongue.English, ["by"] = Tongue.English, ["for"] = Tongue.English,
        ["der"] = Tongue.German, ["die"] = Tongue.German, ["und"] = Tongue.German, ["das"] = Tongue.German, ["den"] = Tongue.German, ["von"] = Tongue.German, ["ist"] = Tongue.German, ["nicht"] = Tongue.German, ["oder"] = Tongue.German,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Words that contracts are full of and other papers are not. Of 249 contracts each had at least 12 of them in a thousand words; of 289 other papers, among them annual reports, manuals and articles, all had fewer
    /// than 8 but for two of one page.
    /// </summary>
    private static readonly FrozenSet<string> OfContracts = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "hereby", "hereof", "herein", "hereunder", "hereto", "thereof", "whereas", "shall", "agreement", "agreements", "party", "parties",
        "umowa", "umowy", "umowie", "umowę", "umową", "strony", "stron", "stronom", "niniejszej", "niniejszą", "niniejsza", "zamawiający", "zamawiającego", "wykonawca", "wykonawcy", "zobowiązuje",
        "vertrag", "vertrages", "vertrags", "vertragspartei", "vertragsparteien", "vertragspartner", "parteien", "auftragnehmer", "auftraggeber", "hiermit", "vereinbarung");

    private const int LongestOfContracts = 16, Fewest = 10, InThousand = 10, FewestBesides = 3; // a list of what a machine "shall" do has no parties

    private static FrozenDictionary<string, int> Numbered(params string[][] lists) =>
        lists.SelectMany(l => l.Select((word, i) => (word, i))).ToFrozenDictionary(p => p.word, p => p.i + 1, StringComparer.Ordinal);

    private static readonly System.Buffers.SearchValues<char> PolishLetters = System.Buffers.SearchValues.Create("ąćęłńśźżĄĆĘŁŃŚŹŻ");

    /// <summary>The language by its commonest words, and whether it is a contract; the first hundred thousand characters tell enough.</summary>
    public static (Tongue Tongue, bool IsContract) Look(IReadOnlyList<Block> blocks)
    {
        Span<int> counts = stackalloc int[3];
        var words = Common.GetAlternateLookup<ReadOnlySpan<char>>();
        var ofContracts = OfContracts.GetAlternateLookup<ReadOnlySpan<char>>();
        var (left, all, legal, shall, polish) = (100_000, 0, 0, 0, 0);
        foreach (var block in blocks)
        {
            if (block is not TextBlock { Role: BlockRole.Body, Text: var text }) continue;
            for (var at = 0; at < text.Length && left > 0;)
            {
                var from = at;
                while (at < text.Length && char.IsLetter(text[at])) at++;
                if (at > from && at - from <= 5 && words.TryGetValue(text.AsSpan(from, at - from), out var tongue)) counts[(int)tongue]++;
                if (at > from) all++;
                if (at - from > 2 && text.AsSpan(from, at - from).IndexOfAny(PolishLetters) >= 0) polish++;
                if (at - from is >= 5 and <= LongestOfContracts && ofContracts.Contains(text.AsSpan(from, at - from)))
                {
                    legal++;
                    if (text.AsSpan(from, at - from).Equals("shall", StringComparison.OrdinalIgnoreCase)) shall++;
                }
                left -= at + 1 - from;
                at++;
            }
            if (left <= 0) break;
        }
        // A paper of a few lines may have few of the small words, and "to" is one in Polish too. The letters are not.
        if (polish > counts[0] && polish > counts[2]) counts[1] = Math.Max(counts[1], polish);
        return (counts[1] > counts[0] && counts[1] >= counts[2] ? Tongue.Polish : counts[2] > counts[0] ? Tongue.German : Tongue.English, legal >= Fewest && legal - shall >= FewestBesides && legal * 1000L >= (long)InThousand * all);
    }
}
