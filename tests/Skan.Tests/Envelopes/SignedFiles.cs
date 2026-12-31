using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Skan.Tests.Pdf;

namespace Skan.Tests.Envelopes;

/// <summary>Writes signed files the way programs do, with certificates made up on the spot.</summary>
internal static class SignedFiles
{
    public static readonly DateTimeOffset Day = new(2026, 5, 4, 10, 20, 30, TimeSpan.Zero);

    public static X509Certificate2 Person(string subject = "CN=Anna Żółć, O=Zielony Ogród sp. z o.o., C=PL")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(Day.AddYears(-1), Day.AddYears(5));
    }

    /// <summary>A certificate that another one vouches for.</summary>
    public static X509Certificate2 Issued(X509Certificate2 office, string subject, byte number)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var issued = new CertificateRequest(subject, key, HashAlgorithmName.SHA256).Create(office.SubjectName, X509SignatureGenerator.CreateForECDsa(office.GetECDsaPrivateKey()!), Day.AddYears(-1), Day.AddYears(1), [number]);
        return issued.CopyWithPrivateKey(key);
    }

    public static X509Certificate2 Authority()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Centrum Zaufania Dąb, O=Dąb S.A.", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        return request.CreateSelfSigned(Day.AddYears(-1), Day.AddYears(5));
    }

    /// <summary>A signed message of CMS, whose signatures are real.</summary>
    /// <param name="content">What is signed.</param>
    /// <param name="isInside">Whether it lies in the message.</param>
    /// <param name="signers">Who signs.</param>
    /// <param name="byKey">Whether signers are named by the number of their key.</param>
    /// <param name="type">What kind of content it is.</param>
    /// <param name="others">Certificates that come along.</param>
    public static byte[] Cms(byte[] content, bool isInside, X509Certificate2[] signers, bool byKey = false, string type = "1.2.840.113549.1.7.1", X509Certificate2[]? others = null)
    {
        var to = new AsnWriter(AsnEncodingRules.DER);
        using (to.PushSequence())
        {
            to.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (to.PushSequence(new(TagClass.ContextSpecific, 0)))
            using (to.PushSequence())
            {
                to.WriteInteger(byKey ? 3 : 1);
                using (to.PushSetOf()) Sum(to);
                using (to.PushSequence())
                {
                    to.WriteObjectIdentifier(type);
                    if (isInside) using (to.PushSequence(new(TagClass.ContextSpecific, 0))) to.WriteOctetString(content);
                }
                using (to.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0))) foreach (var one in (others ?? []).Concat(signers)) to.WriteEncodedValue(one.RawData);
                using (to.PushSetOf()) foreach (var signer in signers) Signer(to, signer, content, byKey, type);
            }
        }
        return to.Encode();
    }

    private static void Sum(AsnWriter to)
    {
        using (to.PushSequence()) to.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
    }

    private static void Signer(AsnWriter to, X509Certificate2 signer, byte[] content, bool byKey, string type)
    {
        byte[] Attributes(Asn1Tag? tag)
        {
            var set = new AsnWriter(AsnEncodingRules.DER);
            using (set.PushSetOf(tag))
            {
                void Add(string identifier, Action<AsnWriter> value)
                {
                    using (set.PushSequence()) { set.WriteObjectIdentifier(identifier); using (set.PushSetOf()) value(set); }
                }
                Add("1.2.840.113549.1.9.3", w => w.WriteObjectIdentifier(type));
                Add("1.2.840.113549.1.9.4", w => w.WriteOctetString(SHA256.HashData(content)));
                Add("1.2.840.113549.1.9.5", w => w.WriteUtcTime(Day));
            }
            return set.Encode();
        }
        using (to.PushSequence())
        {
            to.WriteInteger(byKey ? 3 : 1);
            if (byKey) to.WriteOctetString(signer.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Single().SubjectKeyIdentifierBytes.Span, new(TagClass.ContextSpecific, 0));
            else using (to.PushSequence())
            {
                to.WriteEncodedValue(signer.IssuerName.RawData);
                to.WriteInteger(signer.SerialNumberBytes.Span);
            }
            Sum(to);
            to.WriteEncodedValue(Attributes(new(TagClass.ContextSpecific, 0)));
            using (to.PushSequence()) to.WriteObjectIdentifier("1.2.840.10045.4.3.2");
            using var key = signer.GetECDsaPrivateKey()!;
            to.WriteOctetString(key.SignData(Attributes(null), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        }
    }

    /// <summary>A timestamp as a service gives it.</summary>
    public static byte[] Timestamp(X509Certificate2 service, DateTimeOffset time)
    {
        var info = new AsnWriter(AsnEncodingRules.DER);
        using (info.PushSequence())
        {
            info.WriteInteger(1);
            info.WriteObjectIdentifier("1.2.3");
            using (info.PushSequence()) { Sum(info); info.WriteOctetString(new byte[32]); }
            info.WriteInteger(7);
            info.WriteGeneralizedTime(time);
        }
        return Cms(info.Encode(), true, [service], type: "1.2.840.113549.1.9.16.1.4");
    }

    public static string Pem(byte[] data) => $"-----BEGIN PKCS7-----\n{Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks)}\n-----END PKCS7-----\n";

    // ---- PDF ----

    private const int Room = 3_000;

    public static byte[] Page(string text) => PdfBuilder.OnePage(PdfBuilder.At(72, 700, text));

    /// <summary>Adds a signature to the end of a file, as programs do: what was there before stays as it is, to the last byte.</summary>
    public static byte[] Sign(byte[] pdf, X509Certificate2 signer, string more = "/Reason(Zgadzam si\\352)/Location(Gda\\361sk)/M(D:20260504122030+02'00')", bool isShown = true, bool isTimestamp = false)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var count = int.Parse(text[(text.LastIndexOf("/Size ", StringComparison.Ordinal) + 6)..].Split('/', ' ', '>')[0], CultureInfo.InvariantCulture);
        var before = text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Trim().Split('\n')[0];
        var older = text.LastIndexOf("/Fields[", StringComparison.Ordinal) is >= 0 and var fields ? text[(fields + 8)..text.IndexOf(']', fields)] : "";
        var pages = "2 0 R";
        var to = new StringBuilder(text);
        var places = new List<(int Number, int At)>();
        void Add(int number, string value)
        {
            places.Add((number, to.Length));
            to.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{value}\nendobj\n");
        }
        Add(1, $"<</Type/Catalog/Pages {pages}/AcroForm<</SigFlags 3/Fields[{older} {count} 0 R]>>>>");
        Add(count, $"<</Type/Annot/Subtype/Widget/FT/Sig/T(S{count})/V {count + 1} 0 R/Rect[{(isShown ? "50 50 200 100" : "0 0 0 0")}]>>");
        Add(count + 1, $"<</Type/{(isTimestamp ? "DocTimeStamp" : "Sig")}/Filter/Adobe.PPKLite/SubFilter/{(isTimestamp ? "ETSI.RFC3161" : "ETSI.CAdES.detached")}{more}/ByteRange[0 1111111111 2222222222 3333333333]/Contents<{new string('0', 2 * Room)}>>>");
        var table = to.Length;
        to.Append("xref\n");
        foreach (var (number, at) in places) to.Append(CultureInfo.InvariantCulture, $"{number} 1\n{at:0000000000} 00000 n \n");
        to.Append(CultureInfo.InvariantCulture, $"trailer\n<</Size {count + 2}/Root 1 0 R/Prev {before}>>\nstartxref\n{table}\n%%EOF\n");
        var gap = to.ToString().LastIndexOf("/Contents<", StringComparison.Ordinal) + 9;
        var end = gap + 2 * Room + 2;
        to.Replace("1111111111 2222222222 3333333333", string.Create(CultureInfo.InvariantCulture, $"{gap} {end} {to.Length - end}").PadRight(32), gap - 80, 80);
        var file = Encoding.Latin1.GetBytes(to.ToString());
        byte[] signed = [.. file.AsSpan(0, gap), .. file.AsSpan(end)];
        var signature = isTimestamp ? Timestamp(signer, Day.AddHours(1)) : Cms(signed, false, [signer]);
        Encoding.ASCII.GetBytes(Convert.ToHexStringLower(signature)).CopyTo(file, gap + 1);
        return file;
    }

    // ---- XML ----

    public static string Signature(X509Certificate2 signer, string references = "<ds:Reference URI=\"\"/>", string objects = "", string more = "", string? time = "2026-05-04T12:20:30+02:00") => $"""
        <ds:Signature xmlns:ds="http://www.w3.org/2000/09/xmldsig#" Id="S"><ds:SignedInfo>{references}<ds:Reference Type="http://uri.etsi.org/01903#SignedProperties" URI="#P"><ds:DigestValue>AAAA</ds:DigestValue></ds:Reference></ds:SignedInfo><ds:SignatureValue>AAAA</ds:SignatureValue>
        <ds:KeyInfo><ds:X509Data>{more}<ds:X509Certificate>{Convert.ToBase64String(signer.RawData, Base64FormattingOptions.InsertLineBreaks)}</ds:X509Certificate></ds:X509Data></ds:KeyInfo>{objects}
        <ds:Object><xades:QualifyingProperties xmlns:xades="http://uri.etsi.org/01903/v1.3.2#" Target="#S"><xades:SignedProperties Id="P"><xades:SignedSignatureProperties>{(time is null ? "" : $"<xades:SigningTime>{time}</xades:SigningTime>")}</xades:SignedSignatureProperties></xades:SignedProperties></xades:QualifyingProperties></ds:Object></ds:Signature>
        """;
}
