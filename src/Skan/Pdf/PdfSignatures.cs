using Skan.Envelopes;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>What the signature fields of a PDF say (12.7.5.5, 12.8). Nothing is checked but how much of the file each says it was made over.</summary>
internal static class PdfSignatures
{
    private const int MostSignatures = 1_000, MostFields = 1 << 18, MostLevels = 100;

    /// <summary>The signatures in the order in which they were added to the file, as far as it can be told.</summary>
    public static List<SignatureClaim> Read(PdfFile file, List<PdfPage> pages, ReadContext context)
    {
        var found = new Dictionary<Dict, int?>(ReferenceEqualityComparer.Instance); // with the page on which each is shown
        foreach (var field in Fields(file, context)) Note(field, null);
        for (var i = 0; i < pages.Count; i++)
        {
            if (file.Get(pages[i].Dict["Annots"]) is not List<object?> annotations) continue;
            context.Work(annotations.Count);
            foreach (var one in annotations)
                if (file.Get(one) is Dict widget && file.NameOf(widget["Subtype"]) == "Widget") Note(widget, file.NumbersOf(widget["Rect"], 4) is { } r && r[0] != r[2] && r[1] != r[3] ? i + 1 : null);
        }
        var opened = new Dictionary<byte[], SignatureClaim?>(ReferenceEqualityComparer.Instance); // many fields may share one long message
        return [.. found.Select(f => Claim(file, f.Key, f.Value, opened, context)).OrderBy(c => c.End).Select(c => c.Claim)];

        void Note(Dict field, int? page)
        {
            // Kind and value may stand at any field above (12.7.3.1).
            object? kind = null, value = null;
            var level = 0;
            for (var at = field; at is not null && (kind is null || value is null) && level < MostLevels; at = file.DictOf(at["Parent"]), level++)
            {
                context.Work();
                kind ??= at["FT"];
                value ??= at["V"];
            }
            if (level == MostLevels) context.Warn(WarningKind.LeftOut, $"Fields that lie more than {MostLevels} levels deep were not looked at for signatures.");
            if (file.NameOf(kind) != "Sig" || file.Get(value) is not Dict signature || !signature.Has("Contents") && !signature.Has("ByteRange")) return;
            if (found.TryGetValue(signature, out var known)) found[signature] = known ?? page;
            else if (found.Count < MostSignatures) found[signature] = page;
            else context.Warn(WarningKind.LeftOut, $"Only the first {MostSignatures} signatures of the file are listed.");
        }
    }

    private static IEnumerable<Dict> Fields(PdfFile file, ReadContext context)
    {
        if (file.Get(file.DictOf(file.Root?["AcroForm"])?["Fields"]) is not List<object?> fields) yield break;
        var seen = new HashSet<Dict>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(List<object?> Kids, int Next)>([(fields, 0)]);
        while (stack.TryPop(out var top) && seen.Count < MostFields)
        {
            context.Work();
            if (top.Next >= top.Kids.Count) continue;
            stack.Push(top with { Next = top.Next + 1 });
            if (file.Get(top.Kids[top.Next]) is not Dict field || !seen.Add(field)) continue;
            yield return field;
            if (file.Get(field["Kids"]) is List<object?> kids) stack.Push((kids, 0));
        }
    }

    private static (SignatureClaim Claim, int End) Claim(PdfFile file, Dict signature, int? page, Dictionary<byte[], SignatureClaim?> opened, ReadContext context)
    {
        var contents = file.Get(signature["Contents"]) as byte[];
        var (coverage, end) = Coverage(file, signature, contents, context);
        SignatureClaim? said = null;
        if (contents is not null && !opened.TryGetValue(contents, out said))
        {
            if (Cms.KindOf(contents) == CmsKind.Signed)
                if (Cms.Open(contents, context) is { } message) said = message.Signatures.FirstOrDefault(); else SignedReader.Unreadable(context);
            opened[contents] = said;
        }
        if (said is null && (file.Get(signature["Cert"]) is List<object?> { Count: > 0 } chain ? file.Get(chain[0]) : file.Get(signature["Cert"])) is byte[] bytes && Certificate.Read(bytes, context) is { } certificate)
            said = new(SignatureKind.Pdf) { ClaimedSigner = certificate.Name, ClaimedOrganization = certificate.Organization, ClaimedIssuer = certificate.Issuer };
        var isTimestamp = said?.Kind == SignatureKind.Timestamp || file.NameOf(signature["Type"]) == "DocTimeStamp";
        return (new(isTimestamp ? SignatureKind.Timestamp : SignatureKind.Pdf)
        {
            ClaimedSigner = said?.ClaimedSigner ?? Certificate.Tidy(file.TextOf(signature["Name"])), ClaimedOrganization = said?.ClaimedOrganization, ClaimedIssuer = said?.ClaimedIssuer,
            ClaimedDate = (isTimestamp ? said?.ClaimedDate : null) ?? PdfCatalogue.Date(file.TextOf(signature["M"])) ?? said?.ClaimedDate,
            Reason = Certificate.Tidy(file.TextOf(signature["Reason"])), Location = Certificate.Tidy(file.TextOf(signature["Location"])), Coverage = coverage, Page = page,
        }, end);
    }

    /// <summary>
    /// How much of the file a signature says it was made over: all but the place where its own bytes stand. Anything else in the place that is left out could be changed without a trace, so then nothing is
    /// said to be covered.
    /// </summary>
    private static (SignatureCoverage Coverage, int End) Coverage(PdfFile file, Dict signature, byte[]? contents, ReadContext context)
    {
        var d = file.Bytes;
        if (contents is null or [] || file.Get(signature["ByteRange"]) is not List<object?> { Count: 4 } || file.NumbersOf(signature["ByteRange"], 4) is not [0, var first, var second, var rest]) return (SignatureCoverage.Unknown, int.MaxValue);
        if (!(first > 0 && second > first && rest >= 0 && second + rest <= d.Length) || first % 1 != 0 || second % 1 != 0 || rest % 1 != 0) return (SignatureCoverage.Unknown, int.MaxValue);
        int from = (int)first, to = (int)second, end = (int)(second + rest);
        if (!IsPlaceOf(contents, d, from, to, context)) return (SignatureCoverage.Unknown, int.MaxValue);
        // Some programs end a file with an empty line or fill it up with zeros.
        var after = d[end..].IndexOfAnyExcept(" \t\r\n\0"u8);
        context.Work(1 + (after < 0 ? d.Length - end : after) / 16);
        return (after < 0 ? SignatureCoverage.WholeFile : SignatureCoverage.EarlierVersion, end);
    }

    /// <summary>Whether nothing but the bytes of the signature stands there, in the entry that holds them. The brackets around them may be signed or not.</summary>
    private static bool IsPlaceOf(byte[] contents, ReadOnlySpan<byte> d, int from, int to, ReadContext context)
    {
        if (d[from] == '<') from++;
        if (d[to - 1] == '>') to--;
        if (to <= from || d[from - 1] != '<' || to >= d.Length || d[to] != '>') return false;
        var before = d[..(from - 1)];
        before = before[Math.Max(0, before.Length - 100)..].TrimEnd(" \t\r\n\f\0"u8);
        if (!before.EndsWith("/Contents"u8)) return false;
        context.Work(1 + (to - from) / 4);
        var count = 0; // of half bytes
        foreach (var letter in d[from..to])
        {
            var value = letter switch { >= (byte)'0' and <= (byte)'9' => letter - '0', >= (byte)'a' and <= (byte)'f' => letter - 'a' + 10, >= (byte)'A' and <= (byte)'F' => letter - 'A' + 10, _ => -1 };
            if (value < 0)
            {
                if (letter is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0) continue;
                return false;
            }
            if (count / 2 >= contents.Length || (count % 2 == 0 ? contents[count / 2] >> 4 : contents[count / 2] & 15) != value) return false;
            count++;
        }
        return (count + 1) / 2 == contents.Length;
    }
}
