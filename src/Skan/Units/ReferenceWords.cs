using System.Collections.Frozen;

namespace Skan.Units;

/// <summary>The words that references are made of.</summary>
internal static class ReferenceWords
{
    /// <summary>What may stand as the number after a word.</summary>
    [Flags]
    public enum Form : byte { Digits = 1, Letters = 2, Roman = 4, Capital = 8, Brackets = 16, Ordinal = 32 }

    /// <summary>A word such as "ust.", which units it may mean, how deep these lie and how addresses write it.</summary>
    public sealed record UnitWord(string Start, bool IsStart, int Kinds, int Rank, Form Form, string Label);

    public const int SentenceRank = 50, BracketRank = 20;

    private static int Of(ProvisionKind kind) => 1 << (int)kind;

    private static readonly int Small = Of(ProvisionKind.Clause) | Of(ProvisionKind.Paragraph) | Of(ProvisionKind.Point) | Of(ProvisionKind.Letter) | Of(ProvisionKind.Item);
    public static readonly int Bracket = Small;

    private static UnitWord Unit(string start, bool isStart, ProvisionKind kind, Form form, string label, int more = 0) => new(start, isStart, Of(kind) | more, (int)kind, form, label);

    private static readonly UnitWord Section = Unit("§", false, ProvisionKind.Section, Form.Digits, "§"), Article = Unit("art", false, ProvisionKind.Article, Form.Digits | Form.Roman, "art.");

    public static readonly UnitWord[] Polish =
    [
        Article, Unit("artyku", true, ProvisionKind.Article, Form.Digits | Form.Roman, "art."), Section, Unit("paragraf", true, ProvisionKind.Section, Form.Digits, "§"),
        Unit("ust", false, ProvisionKind.Paragraph, Form.Digits, "ust.", Of(ProvisionKind.Clause)), Unit("ustęp", true, ProvisionKind.Paragraph, Form.Digits, "ust.", Of(ProvisionKind.Clause)),
        Unit("pkt", false, ProvisionKind.Point, Form.Digits, "pkt", Of(ProvisionKind.Clause)), Unit("punk", true, ProvisionKind.Point, Form.Digits, "pkt", Of(ProvisionKind.Clause)),
        Unit("lit", false, ProvisionKind.Letter, Form.Letters, "lit."), Unit("liter", true, ProvisionKind.Letter, Form.Letters, "lit."),
        Unit("tiret", false, ProvisionKind.Indent, Form.Digits | Form.Ordinal, "tiret"),
        new("zd", false, 0, SentenceRank, Form.Digits | Form.Ordinal, ""), new("zdani", true, 0, SentenceRank, Form.Digits | Form.Ordinal, ""), new("akapi", true, 0, SentenceRank, Form.Digits | Form.Ordinal, ""),
        Unit("załącznik", true, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "załącznik nr"), Unit("zał", false, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "załącznik nr"),
        Unit("rozdzia", true, ProvisionKind.Chapter, Form.Digits | Form.Roman, "rozdział"), Unit("oddzia", true, ProvisionKind.Subchapter, Form.Digits | Form.Roman, "oddział"),
        Unit("dział", false, ProvisionKind.Division, Form.Digits | Form.Roman, "dział"), Unit("działu", false, ProvisionKind.Division, Form.Digits | Form.Roman, "dział"), Unit("dziale", false, ProvisionKind.Division, Form.Digits | Form.Roman, "dział"),
        Unit("działem", false, ProvisionKind.Division, Form.Digits | Form.Roman, "dział"), Unit("tytuł", true, ProvisionKind.Title, Form.Roman, "tytuł"),
    ];

    public static readonly UnitWord[] German =
    [
        Section, new("art", false, Of(ProvisionKind.Article), (int)ProvisionKind.Article, Form.Digits, "Art."), Unit("artikel", true, ProvisionKind.Article, Form.Digits | Form.Roman, "Art."),
        Unit("abs", false, ProvisionKind.Paragraph, Form.Digits | Form.Brackets, "Abs."), Unit("absatz", true, ProvisionKind.Paragraph, Form.Digits | Form.Brackets, "Abs."), Unit("absätze", true, ProvisionKind.Paragraph, Form.Digits | Form.Brackets, "Abs."),
        Unit("nr", false, ProvisionKind.Point, Form.Digits, "Nr."), Unit("nummer", true, ProvisionKind.Point, Form.Digits, "Nr."),
        Unit("lit", false, ProvisionKind.Letter, Form.Letters, "Buchst."), Unit("buchst", true, ProvisionKind.Letter, Form.Letters, "Buchst."),
        Unit("ziffer", true, ProvisionKind.Clause, Form.Digits, "Ziffer", Of(ProvisionKind.Point)), Unit("ziff", false, ProvisionKind.Clause, Form.Digits, "Ziffer", Of(ProvisionKind.Point)),
        new("satz", false, 0, SentenceRank, Form.Digits, ""), new("sätze", true, 0, SentenceRank, Form.Digits, ""), new("unterabs", true, 0, SentenceRank, Form.Digits, ""),
        Unit("anlage", true, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "Anlage"), Unit("anhang", true, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "Anhang"),
        Unit("kapitel", true, ProvisionKind.Chapter, Form.Digits | Form.Roman, "Kapitel"), Unit("abschnitt", true, ProvisionKind.Division, Form.Digits | Form.Roman, "Abschnitt"),
    ];

    private static readonly int Named = Of(ProvisionKind.Section) | Of(ProvisionKind.Subchapter) | Of(ProvisionKind.Clause);

    public static readonly UnitWord[] English =
    [
        Unit("section", true, ProvisionKind.Section, Form.Digits, "Section", Named), Unit("sec", false, ProvisionKind.Section, Form.Digits, "Section", Named), Unit("§", false, ProvisionKind.Section, Form.Digits, "Section", Named),
        Unit("article", true, ProvisionKind.Article, Form.Digits | Form.Roman, "Article"), Unit("art", false, ProvisionKind.Article, Form.Digits | Form.Roman, "Article"),
        Unit("clause", true, ProvisionKind.Clause, Form.Digits | Form.Brackets, "Clause", Of(ProvisionKind.Section) | Of(ProvisionKind.Paragraph) | Small),
        Unit("paragraph", true, ProvisionKind.Paragraph, Form.Digits | Form.Brackets, "Paragraph", Of(ProvisionKind.Section) | Small), Unit("subsection", true, ProvisionKind.Paragraph, Form.Brackets | Form.Digits, "", Small),
        Unit("subparagraph", true, ProvisionKind.Point, Form.Brackets, "", Small), Unit("subclause", true, ProvisionKind.Point, Form.Brackets, "", Small), Unit("item", true, ProvisionKind.Point, Form.Brackets, "", Small),
        Unit("schedule", true, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "Schedule"), Unit("annex", true, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "Annex"),
        Unit("appendix", true, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "Appendix"), Unit("exhibit", true, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "Exhibit"),
        Unit("attachment", true, ProvisionKind.Annex, Form.Digits | Form.Roman | Form.Capital, "Attachment"), Unit("chapter", false, ProvisionKind.Chapter, Form.Digits | Form.Roman, "Chapter"),
    ];

    /// <summary>What joins two references: nothing that matters for a list, or the two ends of a range.</summary>
    public static readonly FrozenDictionary<string, bool> Links = new Dictionary<string, bool>
    {
        ["i"] = false, ["oraz"] = false, ["lub"] = false, ["albo"] = false, ["bądź"] = false, ["ani"] = false, ["czy"] = false, ["także"] = false, ["również"] = false, ["względnie"] = false, ["jak"] = false, ["a"] = false,
        ["and"] = false, ["or"] = false, ["nor"] = false, ["and/or"] = false, ["&"] = false, ["as"] = false, ["well"] = false, ["both"] = false, ["either"] = false, ["through"] = true, ["to"] = true,
        ["und"] = false, ["oder"] = false, ["sowie"] = false, ["bzw"] = false, ["bis"] = true,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Words that join provisions that are applied together, and so are mostly of one act.</summary>
    public static readonly string[] Together = ["w związku z", "w zw. z", "w zw z", "in conjunction with", "in Verbindung mit", "i.V.m.", "i. V. m."];

    /// <summary>Words that may stand between a link and the next unit: "w ust. 1 lub w ust. 3".</summary>
    public static readonly FrozenSet<string> Before = FrozenSet.Create(StringComparer.Ordinal, "w", "z", "we", "ze", "in", "of", "under", "with", "to", "the", "nach", "gemäß", "den", "der", "des", "dem");

    /// <summary>What a number counts when it is not the number of a provision: "§ 5 i 30 dni".</summary>
    public static readonly FrozenSet<string> Counted = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "dni", "dzień", "dnia", "dniach", "dniowy", "miesiąc", "miesiące", "miesięcy", "miesiąca", "lat", "lata", "rok", "roku", "tygodni", "tygodnie", "godzin", "godziny", "minut", "zł", "złotych", "pln", "eur", "euro", "usd", "szt", "sztuk", "procent", "proc", "egzemplarzach",
        "egzemplarze", "kg", "km", "m", "mln", "tys",
        "days", "day", "months", "month", "years", "year", "weeks", "week", "hours", "hour", "minutes", "percent", "per", "business", "calendar", "working", "consecutive", "dollars", "units", "copies", "times", "million", "thousand",
        "tage", "tagen", "monate", "monaten", "monats", "jahre", "jahren", "wochen", "stunden", "prozent", "werktage", "werktagen", "kalendertage", "kalendertagen");

    /// <summary>What a document may be, and what may be named behind a reference.</summary>
    public enum Paper : byte { None, Act, Ordinance, Contract, Resolution, Statute, Rules, Decision, Amendment, Other }

    private static readonly (string Start, Paper Paper)[] PolishPapers =
    [
        ("ustaw", Paper.Act), ("rozporządz", Paper.Ordinance), ("umow", Paper.Contract), ("umów", Paper.Contract), ("porozumieni", Paper.Contract), ("kontrakt", Paper.Contract), ("uchwał", Paper.Resolution), ("statut", Paper.Statute),
        ("regulamin", Paper.Rules), ("decyzj", Paper.Decision), ("wyrok", Paper.Decision), ("postanowieni", Paper.Decision), ("zarządze", Paper.Other), ("aneks", Paper.Amendment), ("dyrektyw", Paper.Other), ("konwencj", Paper.Other), ("kodeks", Paper.Other),
        ("prawa", Paper.Other), ("ordynacj", Paper.Other), ("konstytucj", Paper.Other), ("traktat", Paper.Other), ("układ", Paper.Other), ("specyfikacj", Paper.Other), ("obwieszcze", Paper.Other), ("wytycznych", Paper.Other), ("dekret", Paper.Other),
        ("karty", Paper.Other), ("instrukcj", Paper.Other), ("warunków", Paper.Other), ("protoko", Paper.Other), ("ofert", Paper.Other), ("wniosk", Paper.Other), ("owu", Paper.Other), ("komunikat", Paper.Other),
    ];

    private static readonly (string End, Paper Paper)[] GermanPapers =
    [
        ("vertrag", Paper.Contract), ("vertrages", Paper.Contract), ("vertrags", Paper.Contract), ("vereinbarung", Paper.Contract), ("gesetz", Paper.Act), ("gesetzes", Paper.Act), ("gesetzbuch", Paper.Other), ("gesetzbuches", Paper.Other),
        ("gesetzbuchs", Paper.Other), ("verordnung", Paper.Ordinance), ("ordnung", Paper.Other), ("satzung", Paper.Statute), ("richtlinie", Paper.Other), ("bedingungen", Paper.Rules), ("grundgesetzes", Paper.Other),
    ];

    private static readonly FrozenDictionary<string, Paper> EnglishPapers = new Dictionary<string, Paper>(StringComparer.OrdinalIgnoreCase)
    {
        ["Agreement"] = Paper.Contract, ["Contract"] = Paper.Contract, ["Lease"] = Paper.Contract, ["License"] = Paper.Contract, ["Licence"] = Paper.Contract, ["Deed"] = Paper.Contract, ["Indenture"] = Paper.Contract, ["Guaranty"] = Paper.Contract,
        ["Guarantee"] = Paper.Contract, ["Note"] = Paper.Contract, ["Warrant"] = Paper.Contract, ["Undertaking"] = Paper.Contract, ["Terms"] = Paper.Contract, ["Act"] = Paper.Act, ["Amendment"] = Paper.Amendment, ["Addendum"] = Paper.Amendment,
        ["Supplement"] = Paper.Amendment, ["Plan"] = Paper.Rules, ["Policy"] = Paper.Rules, ["Code"] = Paper.Other, ["Law"] = Paper.Other, ["Laws"] = Paper.Other, ["Rules"] = Paper.Other, ["Rule"] = Paper.Other, ["Regulation"] = Paper.Ordinance,
        ["Regulations"] = Paper.Other, ["Statute"] = Paper.Other, ["Statutes"] = Paper.Other, ["Ordinance"] = Paper.Other, ["Treaty"] = Paper.Other, ["Directive"] = Paper.Other, ["Convention"] = Paper.Other, ["Constitution"] = Paper.Other,
        ["Charter"] = Paper.Other, ["Bylaws"] = Paper.Statute, ["By-laws"] = Paper.Statute, ["Certificate"] = Paper.Other, ["GDPR"] = Paper.Other, ["UCC"] = Paper.Other, ["Order"] = Paper.Other, ["Statement"] = Paper.Other, ["Schedule"] = Paper.Other,
        ["Memorandum"] = Paper.Other, ["Guidelines"] = Paper.Other, ["Standards"] = Paper.Other, ["Manual"] = Paper.Other, ["SOW"] = Paper.Other, ["Procedures"] = Paper.Other, ["Articles"] = Paper.Other,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a word names; <see cref="Paper.None"/> for all others.</summary>
    public static Paper PaperOf(ReadOnlySpan<char> word, Tongue tongue)
    {
        if (word.Length is < 3 or > 40) return Paper.None;
        switch (tongue)
        {
            case Tongue.English:
                return EnglishPapers.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(word, out var paper) ? paper : Paper.None;
            case Tongue.Polish:
                foreach (var (start, known) in PolishPapers)
                    if (word.Length <= start.Length + 5 && word.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return known;
                return Paper.None;
            default:
                if (!char.IsUpper(word[0])) return Paper.None;
                foreach (var (end, known) in GermanPapers)
                    if (word.EndsWith(end, StringComparison.OrdinalIgnoreCase)) return word.Length == end.Length || known is Paper.Contract ? known : Paper.Other;
                return Paper.None;
        }
    }

    /// <summary>What a Polish contract can be of, by the beginnings of the words: "umowy najmu", "umowy ramowej".</summary>
    public static readonly string[] ContractKinds =
    [
        "najm", "dzierżaw", "sprzedaż", "zleceni", "dzieł", "pożycz", "kredyt", "leasing", "dostaw", "przedwstępn", "ramow", "główn", "spółk", "ubezpieczeni", "konsorcjum", "podwykonawcz", "przewoz", "przewóz", "przechowani", "agencyjn", "licencyjn", "serwisow", "poręczeni",
        "gwarancj", "cesji", "cesja", "faktoring", "powierzeni", "dewelopersk", "rezerwacyjn", "użyczeni", "darowizn", "zamian", "współprac", "partnersk", "inwestycyjn", "dystrybucyjn", "kompleksow", "abonenck", "rachunk",
    ];

    /// <summary>The beginning of a word by which contracts are told apart; null for other words.</summary>
    public static string? KindOfContract(ReadOnlySpan<char> word)
    {
        foreach (var kind in ContractKinds)
            if (word.Length >= kind.Length && word.Length <= kind.Length + 5 && word.StartsWith(kind, StringComparison.OrdinalIgnoreCase)) return kind;
        return null;
    }

    /// <summary>"Mietvertrag" of "Mietvertrags"; null for "Vertrag" and for what is no contract.</summary>
    public static string? CompoundOf(string word)
    {
        foreach (var end in (ReadOnlySpan<string>)["vertrag", "vereinbarung"])
            if (word.LastIndexOf(end, StringComparison.OrdinalIgnoreCase) is > 0 and var at && word.Length <= at + end.Length + 2) return word[..(at + end.Length)];
        return null;
    }

    /// <summary>Words that say that the paper behind them is this one, or the one that was named before.</summary>
    public static readonly FrozenSet<string> This = FrozenSet.Create(StringComparer.Ordinal, "niniejszej", "niniejszego", "niniejszych", "niniejszym", "this", "these", "dieses", "dieser", "diesem", "diesen", "vorliegenden", "vorstehenden");

    /// <summary>Words that may stand before the name of a paper and say nothing about it.</summary>
    public static readonly FrozenSet<string> Filling = FrozenSet.Create(StringComparer.Ordinal,
        "tej", "tego", "ww", "postanowień", "wyżej", "wymienionej", "wymienionego", "wskazanej", "wskazanego", "powołanej", "powołanego", "cytowanej", "cytowanego", "przedmiotowej", "przedmiotowego", "powyższej", "powyższego", "obowiązującej", "wzoru", "projektu", "przepisów", "ogólnych",
        "szczególnych", "the", "such", "said", "that", "certain", "applicable", "related", "relevant", "foregoing", "aforementioned", "each", "any", "des", "der", "obigen", "genannten", "zmienianej", "zmienianego", "uchylanej", "wspomnianej");

    /// <summary>Words that say that the provision is in this paper.</summary>
    public static readonly FrozenSet<string> Here = FrozenSet.Create(StringComparer.Ordinal, "hereof", "herein", "hereto", "hereunder", "above", "below", "hereinabove", "hereinbelow", "powyżej", "poniżej", "oben", "unten", "vorstehend", "nachstehend");

    /// <summary>Words that say that it is in the paper named before.</summary>
    public static readonly FrozenSet<string> There = FrozenSet.Create(StringComparer.Ordinal, "thereof", "therein", "thereto", "thereunder");

    /// <summary>Words that end the name of an act, because a sentence goes on with them.</summary>
    public static readonly FrozenSet<string> Ends = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "stosuje", "stosują", "wprowadza", "wprowadzono", "poprzez", "stanowiącego", "stanowiącej", "stanowiących", "tj", "jest", "są", "nie", "może", "mogą", "otrzymuje", "otrzymują", "dodaje", "uchyla", "skreśla", "wchodzi", "wchodzą", "podlega", "podlegają", "lub", "oraz", "albo", "a", "zwana", "zwanej", "zwanego", "dalej", "ma", "mają", "należy",
        "przysługuje", "został", "została", "zostały", "zostaje", "pozostaje", "pozostają", "wydaje", "wydane", "wydanych", "określa", "określają", "stanowi", "stanowią", "jeżeli", "który", "która", "które", "których", "się", "będzie", "będą", "przewiduje",
        "zachowują", "zachowuje", "ust", "art", "pkt", "ist", "sind", "wird", "werden", "gilt", "gelten", "oder", "hat", "haben", "findet", "finden", "bleibt", "bleiben", "nicht", "kann", "können", "soll", "darf");

    /// <summary>Words with which the name of a code is over, for it is short: "Kodeksu karnego za".</summary>
    public static readonly FrozenSet<string> AfterCodes = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "za", "w", "z", "na", "do", "od", "przez", "dla", "po", "przy", "i", "ze", "we", "gdy", "jak", "lecz", "ale", "bez", "pod", "przed", "jako", "podmiot", "sąd", "strony", "wykonawca", "zamawiający");
}
