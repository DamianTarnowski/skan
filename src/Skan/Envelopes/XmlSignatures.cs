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
        public bool HasMore { get; set; } // certificates that were not kept
        public string? Part { get; set; } // which of the parts of the signature itself is open
        public bool HasInfo { get; set; }
        public int Known { get; set; } // how many of the elements around the time are open, from the outermost on
        public bool IsFile { get; set; } // whether the last reference is over a whole file outside
        public string? Time { get; set; }
        public List<string> Files { get; } = [];
    }

    /// <summary>The elements in which XAdES keeps the time (ETSI EN 319 132-1, 5.2.1), from the outermost on. What was signed may hold other elements of these names.</summary>
    private static readonly string[] Around = ["Object", "QualifyingProperties", "SignedProperties", "SignedSignatureProperties"];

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
                    Enter(xml, within);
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
                else if (_wanted == "X509Certificate" && _value.Length > 0) ended.HasMore = true;
                _wanted = null;
                if (xml.Depth == ended.Depth) _open.Pop();
                break;
        }
    }

    /// <summary>Takes an element of a signature. Only at its own place does it speak for the signature: the same names may stand in what was signed, or in a list that nobody signed.</summary>
    private void Enter(XmlReader xml, One one)
    {
        var (level, name, isOwn) = (xml.Depth - one.Depth, xml.LocalName, xml.NamespaceURI == Space);
        if (level <= Around.Length)
            one.Known = !xml.IsEmptyElement && one.Known >= level - 1 && name == Around[level - 1] && (level == 1 ? isOwn : IsXades(xml)) ? level : Math.Min(one.Known, level - 1);
        if (level == 1)
        {
            one.Part = isOwn && !(name == "SignedInfo" && one.HasInfo) ? name : null; // a signature has one of them
            one.HasInfo |= one.Part == "SignedInfo";
        }
        else if (level == 2 && one.Part == "SignedInfo" && isOwn && name == "Reference")
        {
            // Without a name it is the file itself, and with a "#" a part of it.
            var target = xml.GetAttribute("URI") ?? "";
            one.IsFile = target.Length > 0 && !target.Contains('#');
            if (!one.IsFile) return;
            context.Held(60 + target.Length * 2L);
            one.Files.Add(Package.Resolve("", target));
        }
        else if (level == 4 && one is { Part: "SignedInfo", IsFile: true } && isOwn && name == "Transform")
        {
            // Another way to write the same XML changes nothing; anything else may pick a part of the file.
            if (xml.GetAttribute("Algorithm") is { } way && (way.Contains("xml-c14n", StringComparison.Ordinal) || way.Contains("xml-exc-c14n", StringComparison.Ordinal))) return;
            one.IsFile = false;
            one.Files.RemoveAt(one.Files.Count - 1);
        }
        else if (!xml.IsEmptyElement && (one.Part == "KeyInfo" && isOwn && name == "X509Certificate" || level == 5 && one is { Known: 4, Time: null } && name == "SigningTime" && IsXades(xml)))
        {
            if (name == "X509Certificate" && one.Certificates.Count == MostCertificates) { one.HasMore = true; return; }
            _wanted = name;
            _value.Clear();
        }
    }

    private static bool IsXades(XmlReader xml) => xml.NamespaceURI.StartsWith("http://uri.etsi.org/01903/", StringComparison.Ordinal);

    /// <summary>What all of them say, in the order in which they begin, and the files outside of the XML that each names.</summary>
    public List<(SignatureClaim Claim, List<string> Files)> Claims()
    {
        var claims = new List<(SignatureClaim, List<string>)>();
        foreach (var one in _all)
        {
            var certificates = new List<Certificate>();
            var isWhole = !one.HasMore;
            foreach (var text in one.Certificates)
                if (Certificate.Read(MimeText.FromBase64(Encoding.UTF8.GetBytes(text)), context) is not { } certificate) isWhole = false;
                else if (!certificates.Exists(certificate.IsSame)) certificates.Add(certificate);
            if (!isWhole) context.Warn(WarningKind.Damaged, "Not all certificates of a signature could be read, so it is not known who is said to have signed.");
            // Those of the offices that vouch for the signer may come along, and nothing says which one is whose. The one of the signer vouches for nobody; when that leaves none or several, no name is better than a wrong one.
            var own = isWhole && certificates.FindAll(c => !c.IsOffice && !certificates.Exists(o => o != c && o.IssuedBy.AsSpan().SequenceEqual(c.Subject))) is [var signer] ? signer : null;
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
