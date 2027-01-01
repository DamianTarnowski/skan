using Skan.Reading;

namespace Skan;

/// <summary>How an electronic signature is written in a file.</summary>
public enum SignatureKind
{
    /// <summary>In a signature field of a PDF.</summary>
    Pdf,
    /// <summary>CMS, also called PKCS #7: a .p7m or .p7s file, a signed mail, or such a file in an ASiC container (CAdES).</summary>
    Cms,
    /// <summary>In XML (XML-DSig, XAdES).</summary>
    Xml,
    /// <summary>Not of a person: a timestamp by which a service states when the file was there.</summary>
    Timestamp,
}

/// <summary>What a signature says it was made over, going by places and names alone. The contents are not compared with it.</summary>
public enum SignatureCoverage
{
    /// <summary>The file does not say it in a way that can be told without checking the signature, as in most XML, or says something that makes no sense. Never take it for "the whole file".</summary>
    Unknown,
    /// <summary>The whole file, or all files in the container.</summary>
    WholeFile,
    /// <summary>
    /// The file as it was before something was added to its end. That may be another signature, or data for checking this one, which is usual; it may also be other text than the one that was signed.
    /// </summary>
    EarlierVersion,
    /// <summary>Only a part: some of the files of a container, the text of a mail without its subject, sender and date, or no more than the signature of somebody else.</summary>
    PartOfFile,
}

/// <summary>
/// What a file claims about an electronic signature in it. <b>Skan does not check signatures.</b> It compares no sums and asks nobody about the certificate, so all of this may be made up: anyone can write
/// any name into a file. A program that has to rely on a signature must have it checked by one made for that.
/// </summary>
/// <param name="Kind">How the signature is written.</param>
public sealed record SignatureClaim(SignatureKind Kind)
{
    /// <summary>Who is said to have signed: the name in the certificate that comes with the signature or, when there is none in it, the name a PDF gives. Null when the file names nobody, or does not
    /// say clearly which of several certificates is meant.</summary>
    public string? ClaimedSigner { get; init; }

    /// <summary>The organisation in the same certificate.</summary>
    public string? ClaimedOrganization { get; init; }

    /// <summary>Who is said to have issued that certificate.</summary>
    public string? ClaimedIssuer { get; init; }

    /// <summary>When it was signed, by the clock of whoever signed; for a <see cref="SignatureKind.Timestamp"/>, the time it states.</summary>
    public DateTimeOffset? ClaimedDate { get; init; }

    /// <summary>The reason a PDF gives, such as "I agree to the terms".</summary>
    public string? Reason { get; init; }

    /// <summary>The place a PDF gives.</summary>
    public string? Location { get; init; }

    /// <summary>What it says it was made over. <see cref="SignatureCoverage.EarlierVersion"/> means that something was added to the file afterwards.</summary>
    public SignatureCoverage Coverage { get; init; }

    /// <summary>The page of a PDF on which the signature is shown; null when it is shown nowhere.</summary>
    public int? Page { get; init; }

    /// <summary>In a container of several files, the names of those it says it was made over, as in <see cref="Document.Attachments"/>.</summary>
    public IReadOnlyList<string> Files { get; init => field = Listed<string>.Of(value); } = Listed<string>.Of([]);
}
