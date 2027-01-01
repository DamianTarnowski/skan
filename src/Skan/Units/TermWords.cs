namespace Skan.Units;

/// <summary>The words by which contracts and acts give a meaning to others, in Polish, English and German.</summary>
internal static class TermWords
{
    /// <summary>What may stand between an opening bracket or "hereinafter" and the name that is given: "(each, a “Party” and collectively, the “Parties”)".</summary>
    public static readonly HashSet<string> Light = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "each", "every", "such", "as", "to", "collectively", "together", "individually", "jointly", "severally", "with", "and", "or", "also", "sometimes", "referred", "called", "known", "hereinafter", "hereafter", "herein",
        "hereunder", "being", "this", "these", "respectively", "in", "either", "any", "all", "both", "other", "is", "are", "be", "will", "shall", "may", "for", "short", "singly", "separately", "defined", "designated", "collective", "one", "them", "of", "hereby", "simply", "agreement", "contract",
        "dalej", "niniejszej", "niniejszego", "niniejszym", "określani", "określaną", "określanym", "określanego", "określanej", "określanych", "określanymi", "łącznie", "razem", "także", "również", "też", "jako", "w", "treści", "dalszej", "części", "umowy", "umowie", "i", "oraz", "lub", "albo", "bądź", "każda", "każdy", "każde", "z", "nich", "osobna", "osobno", "określana", "określany", "określane", "ustawy", "ustawie", "wspólnie", "będzie", "będą", "skrócie", "skrót", "są", "zaś", "strony", "indywidualnie", "oddzielnie", "odrębnie", "pojedynczo",
        "im", "folgenden", "nachfolgend", "nachstehend", "künftig", "fortan", "kurz", "auch", "genannt", "bezeichnet", "als", "gemeinsam", "einzeln", "der", "die", "das", "den", "dem", "weiteren", "und", "oder", "jeweils", "zusammen",
    };

    /// <summary>Of these one is enough, without a bracket: "hereinafter the “Lessor”".</summary>
    public static readonly HashSet<string> Strong = new(StringComparer.OrdinalIgnoreCase)
    {
        "hereinafter", "hereafter", "referred", "called", "collectively", "dalej", "folgenden", "nachfolgend", "nachstehend", "künftig", "fortan", "weiteren",
    };

    /// <summary>Of the light ones those that are the end of a sentence too: "… w ramach niniejszej umowy, zwanych dalej „Utworami”".</summary>
    public static readonly HashSet<string> Papers = new(StringComparer.OrdinalIgnoreCase) { "umowy", "umowie", "niniejszej", "niniejszego", "niniejszym", "ustawy", "ustawie", "strony", "części", "treści", "agreement", "contract" };

    /// <summary>A name with one of these is for several that stand before it.</summary>
    public static readonly HashSet<string> Together = new(StringComparer.OrdinalIgnoreCase) { "collectively", "together", "jointly", "łącznie", "razem", "wspólnie", "gemeinsam", "zusammen" };

    /// <summary>"zwany", "zwana", "zwanymi", "nazwane" …</summary>
    public static bool IsNamed(ReadOnlySpan<char> word) => word.Length is >= 5 and <= 9 && (word.Length <= 7 && word.StartsWith("zwan", StringComparison.OrdinalIgnoreCase) || word.StartsWith("nazwan", StringComparison.OrdinalIgnoreCase));

    /// <summary>What follows a term and says what it means.</summary>
    public static readonly string[] Means =
    [
        "means", "mean", "shall mean", "will mean", "shall have the", "has the", "have the", "shall have the respective", "is defined", "are defined", "shall be defined", "refers to", "refer to", "shall refer to", "shall include", "includes", "include", "shall be deemed to mean", "shall collectively mean", "collectively means",
        "oznacza", "oznaczają", "oznaczać będzie", "należy przez to rozumieć", "należy rozumieć", "rozumie się przez to", "rozumie się", "rozumiemy", "strony rozumieją",
        "bedeutet", "bedeuten", "bezeichnet", "bezeichnen", "meint", "umfasst", "hat die", "haben die",
    ];

    /// <summary>Of these only where the words before speak of a term: "the term “Sponsor” is".</summary>
    public static readonly string[] Is = ["is", "are", "shall be", "ist", "sind", "to refer to", "to mean", "to describe", "to denote", "to include"];

    /// <summary>A line with one of these that ends with a colon introduces a list of definitions, and so does a heading.</summary>
    public static readonly string[] Lists =
    [
        "ilekroć", "mowa o", "mowa jest o", "określenia oznaczają", "pojęcia oznaczają", "definicj", "słownik", "słowniczek", "rozumieć", "rozumie się", "znaczenie", "definitions", "defined terms", "following meaning", "meanings", "shall mean", "begriffsbestimmung", "definitionen", "begriffe", "bedeutung",
    ];

    /// <summary>Small words inside a name that is written with capital letters: "Date of Delivery".</summary>
    public static readonly HashSet<string> Inside = new(StringComparer.Ordinal) { "of", "and", "the", "or", "to", "for", "in", "on", "by", "with", "a", "an", "&", "i", "oraz", "w", "z", "na", "do", "o", "und", "der", "des" };

    /// <summary>With these a sentence starts, and no name: "This means that …".</summary>
    public static readonly HashSet<string> Starts = new(StringComparer.OrdinalIgnoreCase)
    {
        "this", "that", "it", "which", "these", "those", "what", "nothing", "each", "such", "neither", "no", "if", "where", "by", "to", "co", "nie", "powyższe", "dies", "das", "es", "was", "if", "unless", "any",
    };

    // The ends that a word may have in other places. Only the languages that the library reads provisions in.

    public static readonly HashSet<string> PolishEnds = new(StringComparer.Ordinal)
    {
        "", "a", "ą", "e", "ę", "i", "o", "u", "y", "ów", "om", "ami", "ach", "owi", "owie", "em", "iem", "ie", "ią", "ię", "ia", "io", "iu", "ii", "ej", "ego", "emu", "ym", "ymi", "ych", "im", "imi", "ich", "iej", "iego", "iemu", "iom", "iami", "iach", "mi", "m", "ją", "ję", "ji", "ja", "je",
    };

    public static readonly HashSet<string> GermanEnds = new(StringComparer.Ordinal) { "", "s", "es", "e", "en", "er", "n", "em", "ern", "ns" };

    public static readonly HashSet<string> EnglishEnds = new(StringComparer.Ordinal) { "", "s", "es", "y", "ies" };
}
