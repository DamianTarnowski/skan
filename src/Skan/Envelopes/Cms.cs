using System.Buffers.Text;
using System.Text;
using Skan.Mail;
using Skan.Reading;

namespace Skan.Envelopes;

/// <summary>What a file of CMS is, as its first bytes say.</summary>
internal enum CmsKind { None, Signed, Encrypted, Other }

/// <summary>A signed message of CMS (RFC 5652), which PKCS #7 was before (RFC 2315): what was signed, when it lies inside, and what the signatures say. Nothing is checked.</summary>
/// <param name="Content">What was signed, when it lies inside and was asked for.</param>
/// <param name="HoldsContent">Whether something lies inside, so that the signatures are over that and not over another file. A timestamp is always over another.</param>
/// <param name="Signatures">What they say. The coverage is known only of those that are over another signature.</param>
internal sealed record Cms(byte[]? Content, bool HoldsContent, List<SignatureClaim> Signatures)
{
    /// <summary>The signatures with what those cover that are over the content, and not over the signature of somebody else.</summary>
    public List<SignatureClaim> Over(SignatureCoverage coverage) => Signatures.ConvertAll(s => s.Coverage == SignatureCoverage.Unknown ? s with { Coverage = coverage } : s);

    public const string Encrypted = "The file is encrypted for its recipient; open it with the program that has the key, and save what is inside.";

    private const int MostCertificates = 256, MostSignatures = 256, MostAttributes = 200;

    // 1.2.840.113549.1.7 with its kinds, 1.2.840.113549.1.9 with its attributes, and 1.2.840.113549.1.9.16.1 with the kinds that came later.
    private static ReadOnlySpan<byte> Kinds => [0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07];
    private static ReadOnlySpan<byte> Attributes => [0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x09];
    private static ReadOnlySpan<byte> Later => [0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x09, 0x10, 0x01];
    private static ReadOnlySpan<byte> SignedData => [0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x07, 0x02];
    private static ReadOnlySpan<byte> TimestampInfo => [0x2A, 0x86, 0x48, 0x86, 0xF7, 0x0D, 0x01, 0x09, 0x10, 0x01, 0x04];

    /// <summary>What the bytes are, or the letters of Base64 that stand for them.</summary>
    public static CmsKind KindOf(ReadOnlySpan<byte> file)
    {
        if (file.StartsWith("0"u8)) return Told(file);
        file = file[..Math.Min(file.Length, 1024)].TrimStart("\uFEFF \t\r\n"u8);
        if (file.StartsWith("-----BEGIN "u8))
        {
            var line = file[11..];
            if (line.IndexOf("-----"u8) is not (> 0 and < 40 and var end)) return CmsKind.None;
            file = line[(end + 5)..].TrimStart(" \t\r\n"u8);
        }
        if (!file.StartsWith("MI"u8)) return CmsKind.None;
        Span<byte> letters = stackalloc byte[40], bytes = stackalloc byte[30];
        var count = 0;
        foreach (var letter in file)
        {
            if (count == letters.Length) break;
            if (letter is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')) letters[count++] = letter;
        }
        Base64.DecodeFromUtf8(letters[..(count / 4 * 4)], bytes, out _, out var length);
        return Told(bytes[..length]);

        static CmsKind Told(ReadOnlySpan<byte> d)
        {
            if (d.Length < 20 || d[0] != 0x30) return CmsKind.None;
            d = d[(d[1] <= 0x80 ? 2 : 2 + Math.Min(d[1] - 0x80, 8))..];
            if (d.Length < 11 || d[0] != BerItem.Identifier || d[1] is not (9 or 11)) return CmsKind.None;
            d = d[2..];
            if (d.StartsWith(Kinds)) return d[8] switch { 2 => CmsKind.Signed, 3 or 4 or 6 => CmsKind.Encrypted, 1 or 5 => CmsKind.Other, _ => CmsKind.None };
            return d.Length > 10 && d.StartsWith(Later) ? d[10] switch { 23 => CmsKind.Encrypted, 9 => CmsKind.Other, _ => CmsKind.None } : CmsKind.None;
        }
    }

    /// <summary>The bytes of a file that may be written in Base64, with the lines of PEM around it or without them.</summary>
    public static ReadOnlyMemory<byte> Plain(ReadOnlyMemory<byte> file, ReadContext context)
    {
        if (file.Span.StartsWith("0"u8)) return file;
        var text = file.Span.TrimStart("\uFEFF \t\r\n"u8);
        if (text.StartsWith("-----BEGIN "u8))
        {
            text = text[11..];
            if (text.IndexOf("-----"u8) is not (>= 0 and var line)) return default;
            text = text[(line + 5)..];
            if (text.IndexOf("-----END"u8) is >= 0 and var end) text = text[..end];
        }
        context.Unpacked(text.Length);
        context.Work(text.Length / 16);
        return MimeText.FromBase64(text);
    }

    /// <summary>Opens a signed message; null when it is damaged, or no signed one.</summary>
    /// <param name="data">Its bytes, after which others may follow.</param>
    /// <param name="context">What it may cost.</param>
    /// <param name="withContent">Whether what was signed is wanted.</param>
    public static Cms? Open(ReadOnlyMemory<byte> data, ReadContext context, bool withContent = false)
    {
        var ber = new Ber(data, context);
        var parts = ber.Inside(ber.At(0, data.Length)).Take(2).ToArray();
        if (parts is not [var kind, var packed] || !ber.Is(kind, SignedData) || ber.Child(packed, BerItem.Sequence) is not { } message) return null;
        BerItem? signed = null, signers = null;
        var certificates = new List<Certificate>();
        foreach (var part in ber.Inside(message))
        {
            if (signed is null) { if (part.Tag == BerItem.Sequence) signed = part; continue; } // the version and the names of the sums come before it
            if (part.Tag == BerItem.Set) signers = part;
            if (part.Tag != BerItem.First) continue;
            foreach (var item in ber.Inside(part))
            {
                if (certificates.Count == MostCertificates) break; // of all such parts together
                if (Certificate.Read(ber, item) is not { } certificate) continue;
                context.Held(certificate.Size);
                certificates.Add(certificate);
            }
        }
        if (signed is null) return null;
        var isTimestamp = ber.Is(ber.Child(signed, BerItem.Identifier), TimestampInfo);
        var holder = ber.Child(signed, BerItem.First);
        var content = ber.Child(holder, BerItem.Octets);
        if (holder is not null && content is null) context.Warn(WarningKind.LeftOut, "What was signed is not a file but data of a program; it was left out.");
        var claims = new List<SignatureClaim>();
        foreach (var signer in ber.Inside(signers))
        {
            if (claims.Count >= MostSignatures) { context.Warn(WarningKind.LeftOut, $"Of the signatures over one file only the first {MostSignatures} are listed."); break; }
            if (Claim(ber, signer, certificates, context) is not { } claim) continue;
            claims.Add(isTimestamp ? claim with { Kind = SignatureKind.Timestamp, ClaimedDate = Stated(content, ber, context) ?? claim.ClaimedDate } : claim);
            foreach (var attribute in ber.Inside(ber.Inside(signer).LastOrDefault(p => p.Tag == BerItem.Second)).Take(MostAttributes))
                if (ber.Is(ber.Child(attribute, BerItem.Identifier), [.. Attributes, 6])) // somebody signed the signature of another
                    foreach (var second in ber.Inside(ber.Child(attribute, BerItem.Set)))
                        if (claims.Count < MostSignatures && Claim(ber, second, certificates, context) is { } countersigned) claims.Add(countersigned with { Coverage = SignatureCoverage.PartOfFile });
        }
        return new(withContent && !isTimestamp && content is { } wanted ? ber.Octets(wanted) : null, !isTimestamp && holder is not null, claims);
    }

    private static SignatureClaim? Claim(Ber ber, BerItem signer, List<Certificate> certificates, ReadContext context)
    {
        // Version, who, the kind of the sum, attributes that are signed, the kind of the signature, the signature, attributes that are not.
        var parts = ber.Inside(signer).Take(8).ToArray();
        if (parts.Length < 5 || parts[0].Tag != BerItem.Integer) return null;
        Certificate? own = null;
        string? issuer = null;
        context.Held(400);
        context.Work(1 + certificates.Count * (1L + (parts[1].End - parts[1].Start) / 16));
        if (parts[1].Tag == BerItem.First) own = Only(certificates.FindAll(c => c.Key is { Length: > 0 } key && ber.Contents(parts[1]).SequenceEqual(key)));
        else if (ber.Inside(parts[1]).Take(2).ToArray() is [var by, var number])
        {
            own = Only(certificates.FindAll(c => c.Number.Length > 0 && ber.Contents(number).SequenceEqual(c.Number) && ber.Whole(by).SequenceEqual(c.IssuedBy)));
            var (name, office) = Certificate.Owner(ber, by);
            issuer = name ?? office;
        }
        DateTimeOffset? date = null;
        if (parts[3].Tag == BerItem.First)
            foreach (var attribute in ber.Inside(parts[3]).Take(MostAttributes))
                if (ber.Is(ber.Child(attribute, BerItem.Identifier), [.. Attributes, 5])) date = Certificate.Time(ber, ber.Inside(ber.Child(attribute, BerItem.Set)).Select(t => (BerItem?)t).FirstOrDefault());
        return new(SignatureKind.Cms) { ClaimedSigner = own?.Name, ClaimedOrganization = own?.Organization, ClaimedIssuer = own?.Issuer ?? issuer, ClaimedDate = date };
    }

    /// <summary>The first of them, when all name the same owner; null when they do not, because then nobody can tell without checking who it was.</summary>
    private static Certificate? Only(List<Certificate> found) =>
        found is [var first, ..] && found.TrueForAll(f => f.Subject.AsSpan().SequenceEqual(first.Subject) && f.IssuedBy.AsSpan().SequenceEqual(first.IssuedBy)) ? first : null;

    /// <summary>The time in a timestamp (RFC 3161).</summary>
    private static DateTimeOffset? Stated(BerItem? content, Ber ber, ReadContext context)
    {
        if (content is not { } item || item.To - item.From > 1 << 16) return null;
        var data = ber.Octets(item);
        var inside = new Ber(data, context);
        return Certificate.Time(inside, inside.Child(inside.At(0, data.Length), 24));
    }
}
