using System.Text;
using System.Xml;
using Skan.Mail;
using Skan.Office;
using Skan.Reading;

namespace Skan.Envelopes;

/// <summary>Collects what signatures in XML (XML-DSig, XAdES) say about themselves, while somebody else goes through the file. One may lie in another, when somebody signed the signature of another.</summary>
internal sealed class XmlSignatures(ReadContext context)
{
    public const string Space = "http://www.w3.org/2000/09/xmldsig#";

    private const int MostSignatures = 1_000, MostCertificates = 16, LongestValue = 100_000;

    private sealed class One(int depth)
    {
        public int Depth { get; } = depth;
        public List<string> Certificates { get; } = [];
        public string? Time { get; set; }
        public List<string> Files { get; } = [];
    }

    private readonly List<One> _all = [];
    private readonly Stack<One> _open = [];
    private readonly StringBuilder _value = new();
    private readonly char[] _buffer = new char[1024];
    private string? _wanted; // the element whose text is being collected

    public static bool IsSignature(XmlReader xml) => xml.LocalName == "Signature" && xml.NamespaceURI == Space;

    /// <summary>Takes the node at which the reader stands: the beginning of a signature, its end, or anything between them.</summary>
    public void Take(XmlReader xml)
    {
        switch (xml.NodeType)
        {
            case XmlNodeType.Element:
                _wanted = null;
                if (IsSignature(xml))
                {
                    if (xml.IsEmptyElement) break;
                    context.Held(400);
                    var one = new One(xml.Depth);
                    _open.Push(one);
                    if (_all.Count < MostSignatures) _all.Add(one); else context.Warn(WarningKind.LeftOut, $"Only the first {MostSignatures} signatures of the file are listed.");
                }
                else if (_open.TryPeek(out var within))
                {
                    if (xml.LocalName == "Reference" && xml.NamespaceURI == Space)
                    {
                        // Without a name it is the file itself, and with a "#" a part of it.
                        if (xml.GetAttribute("URI") is { Length: > 0 } target && target[0] != '#')
                        {
                            context.Held(60 + target.Length * 2L);
                            within.Files.Add(Package.Resolve("", target));
                        }
                    }
                    else if (xml.LocalName is "X509Certificate" && within.Certificates.Count < MostCertificates || xml.LocalName is "SigningTime" && within.Time is null)
                    {
                        _wanted = xml.LocalName;
                        _value.Clear();
                    }
                }
                break;
            case XmlNodeType.Text or XmlNodeType.CDATA when _wanted is not null:
                for (int n; _value.Length <= LongestValue && (n = xml.ReadValueChunk(_buffer, 0, _buffer.Length)) > 0;) _value.Append(_buffer, 0, n);
                break;
            case XmlNodeType.EndElement when _open.TryPeek(out var ended):
                if (_wanted is not null && _value.Length is > 0 and <= LongestValue)
                {
                    context.Held(_value.Length * 2L);
                    if (_wanted == "SigningTime") ended.Time = _value.ToString(); else ended.Certificates.Add(_value.ToString());
                }
                _wanted = null;
                if (xml.Depth == ended.Depth) _open.Pop();
                break;
        }
    }

    /// <summary>What all of them say, in the order in which they begin, and the files outside of the XML that each names.</summary>
    public List<(SignatureClaim Claim, List<string> Files)> Claims()
    {
        var claims = new List<(SignatureClaim, List<string>)>();
        foreach (var one in _all)
        {
            var certificates = new List<Certificate>();
            foreach (var text in one.Certificates) if (Certificate.Read(MimeText.FromBase64(Encoding.UTF8.GetBytes(text)), context) is { } certificate) certificates.Add(certificate);
            // Those of the offices that vouch for the signer may come along. The one of the signer has vouched for nobody.
            var own = certificates.Find(c => !certificates.Exists(o => o != c && o.IssuedBy.AsSpan().SequenceEqual(c.Subject))) ?? certificates.FirstOrDefault();
            claims.Add((new(SignatureKind.Xml) { ClaimedSigner = own?.Name, ClaimedOrganization = own?.Organization, ClaimedIssuer = own?.Issuer, ClaimedDate = Package.Date(one.Time?.Trim()) }, one.Files));
        }
        return claims;
    }

    /// <summary>The signatures in a file that holds nothing else.</summary>
    public static List<(SignatureClaim Claim, List<string> Files)> Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var signatures = new XmlSignatures(context);
        try
        {
            using var xml = XmlSource.Open(new Pdf.ReadOnlyMemoryStream(data), context, DtdProcessing.Ignore, true, out var source);
            while (true)
            {
                context.Work();
                source.Step();
                if (!xml.Read()) break;
                if (xml.Depth > XmlSource.MostDepth) { SignedReader.Unreadable(context); break; }
                signatures.Take(xml);
            }
        }
        catch (Exception e) when (e is XmlException or InvalidDataException)
        {
            SignedReader.Unreadable(context);
        }
        return signatures.Claims();
    }
}
