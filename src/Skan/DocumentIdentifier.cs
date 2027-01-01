namespace Skan;

/// <summary>What a number identifies.</summary>
public enum IdentifierKind
{
    /// <summary>A bank account. One printed the Polish way, in 26 digits without a country, is given with its PL.</summary>
    Iban,
    /// <summary>A Polish tax number (NIP), ten digits.</summary>
    Nip,
    /// <summary>A Polish number of a business in the register of the statistical office (REGON), nine or fourteen digits.</summary>
    Regon,
    /// <summary>A Polish number of a person (PESEL), eleven digits. It tells the date of birth, so it is personal data.</summary>
    Pesel,
    /// <summary>A Polish number in the court register of companies (KRS), ten digits. It has no check digit.</summary>
    Krs,
    /// <summary>A Polish land and mortgage register (księga wieczysta), such as WA4M/00012345/6.</summary>
    LandRegister,
    /// <summary>The number that the Polish system of electronic invoices (KSeF) gave to an invoice.</summary>
    KsefInvoice,
    /// <summary>The VAT number of a business in another country of the European Union, with the letters of the country: DE136695976.</summary>
    VatNumber,
    /// <summary>A legal entity identifier (LEI, ISO 17442), twenty letters and digits.</summary>
    Lei,
    /// <summary>A security (ISIN, ISO 6166), twelve letters and digits.</summary>
    Isin,
}

/// <summary>A number in a document that stands for a company, a person, an account or the like. Given by <see cref="Document.Identifiers"/>.</summary>
/// <param name="Kind">What it identifies.</param>
/// <param name="Value">The number without spaces, hyphens and the like, its letters in capitals: PL61109010140000071219812874. A land register keeps its slashes and an invoice its hyphens.</param>
/// <param name="Place">Where it stands, and how it is written there.</param>
public sealed record DocumentIdentifier(IdentifierKind Kind, string Value, QuoteMatch Place)
{
    /// <summary>
    /// Whether its check digits are right. False means a mistake in the document (or in the reading of a scan): no such number was ever given out. True does not mean that it exists.
    /// Null for numbers that have no check digits, and for VAT numbers of countries whose rule is not public or not known here.
    /// </summary>
    public bool? IsValid { get; init; }

    /// <summary>Whether the words around it say what it is, such as "NIP:" before it or in the heading of its column. One that is not named was recognized by its form and by its check digits alone.</summary>
    public bool IsNamed { get; init; }
}
