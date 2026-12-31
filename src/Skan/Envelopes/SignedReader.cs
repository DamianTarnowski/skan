using Skan.Mail;
using Skan.Office;
using Skan.Reading;
using Skan.Web;

namespace Skan.Envelopes;

/// <summary>Opens files that hold others together with their signatures: CMS (.p7m, .p7s) and the containers of ETSI EN 319 162 (.asice, .asics, .sce). What was signed becomes an attachment.</summary>
internal static class SignedReader
{
    private const string OnlySignature = "The file holds only an electronic signature. What was signed is another file.";

    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => data.Span.StartsWith("PK"u8) ? Container(data, context) : Message(data, context);

    // ---- CMS ----

    private static Document Message(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var plain = Cms.Plain(data, context);
        if (Cms.Open(plain, context, withContent: true) is not { } message) throw ReadStopped.Damaged("The signed file is damaged.");
        if (message.Content is null && message.Signatures.Count == 0) throw ReadStopped.Unsupported("The file holds certificates, but neither a document nor a signature.");
        if (message.Content is null) context.Warn(WarningKind.LeftOut, OnlySignature);
        return new()
        {
            Format = DocumentFormat.Signed, Attachments = message.Content is { } content ? [new(Name(context.Options.FileName, content), content)] : [],
            Signatures = message.Content is null ? message.Signatures : message.Signatures.ConvertAll(s => s with { Coverage = SignatureCoverage.WholeFile }),
        };
    }

    /// <summary>The name of what lies inside: that of the file without its last ending, as "contract.pdf" in "contract.pdf.p7m".</summary>
    private static string Name(string? outer, byte[] content)
    {
        var name = FileNames.Clean(outer) ?? "document";
        if (Path.GetExtension(name).ToLowerInvariant() is ".p7m" or ".p7s" or ".p7" or ".pk7" or ".pkcs7" or ".sig" or ".pem" or ".cms") name = name[..name.LastIndexOf('.')];
        if (name.Length == 0) name = "document";
        if (Path.GetExtension(name).Length is > 1 and <= 6) return name;
        // A mail that was saved from its signed part begins with the headers of that part alone.
        var start = System.Text.Encoding.ASCII.GetString(content, 0, Math.Min(content.Length, 9));
        return name + (start.Equals("Content-T", StringComparison.OrdinalIgnoreCase) ? ".eml" : XmlFileReader.Ending(content) ?? "");
    }

    // ---- ASiC ----

    private static Document Container(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var package = Package.Open(data, context);
        var names = new Dictionary<string, string>(StringComparer.Ordinal); // of the files that may be signed, by their paths
        var attachments = new List<Attachment>();
        var claims = new List<SignatureClaim>();
        foreach (var path in package.Paths)
        {
            context.Work();
            if (path.EndsWith('/') || path == "mimetype" || IsMeta(path)) continue;
            var name = names[path] = FileNames.Clean(path) ?? FileNames.For(null, names.Count + 1);
            if (package.Bytes(path) is { } bytes) attachments.Add(new(name, bytes));
        }
        var lists = new Dictionary<string, List<string>>(StringComparer.Ordinal); // which files the signatures that are no XML are over
        foreach (var path in package.Paths)
            if (IsMeta(path) && path.Contains("manifest", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) Manifest(package, path, lists, context);
        foreach (var path in package.Paths)
        {
            context.Work();
            if (!IsMeta(path)) continue;
            var file = path[9..].ToLowerInvariant();
            if (file.EndsWith(".xml", StringComparison.Ordinal) && file.Contains("signature", StringComparison.Ordinal))
            {
                if (package.Bytes(path) is not { } bytes) continue;
                foreach (var (claim, files) in XmlSignatures.Read(bytes, context)) Add(claim, files);
            }
            else if (file.EndsWith(".p7s", StringComparison.Ordinal) || file.EndsWith(".tst", StringComparison.Ordinal))
            {
                if (package.Bytes(path) is not { } bytes) continue;
                if (Cms.Open(Cms.Plain(bytes, context), context) is not { } message) { Unreadable(context); continue; }
                foreach (var claim in message.Signatures) Add(claim, lists.GetValueOrDefault(path) ?? (names.Count == 1 ? [.. names.Keys] : []));
            }
        }
        if (attachments.Count == 0) context.Warn(WarningKind.LeftOut, OnlySignature);
        return new() { Format = DocumentFormat.Signed, Attachments = attachments, Signatures = claims };

        void Add(SignatureClaim claim, List<string> files)
        {
            var known = files.Where(names.ContainsKey).ToHashSet(StringComparer.Ordinal);
            if (files.Exists(f => !names.ContainsKey(f) && !IsMeta(f))) context.Warn(WarningKind.Damaged, "A signature is said to be over a file that is not in the container.");
            context.Held(known.Count * 16L);
            claims.Add(claim with
            {
                Files = [.. known.Select(f => names[f])],
                Coverage = known.Count == 0 ? SignatureCoverage.Unknown : known.Count == names.Count ? SignatureCoverage.WholeFile : SignatureCoverage.PartOfFile,
            });
        }
    }

    public static void Unreadable(ReadContext context) => context.Warn(WarningKind.Damaged, "An electronic signature in the file could not be read, so it is not known whose it is.");

    private static bool IsMeta(string path) => path.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads which files a signature is over, where it cannot say so itself (EN 319 162-1, A.4).</summary>
    private static void Manifest(Package package, string path, Dictionary<string, List<string>> lists, ReadContext context)
    {
        using var xml = package.Xml(path);
        if (xml is null || !xml.Root()) return;
        string? signature = null;
        var files = new List<string>();
        for (var at = xml.Enter(); xml.Next(at);)
        {
            if (xml["URI"] is not { Length: > 0 } target) continue;
            context.Held(60 + target.Length * 2L);
            if (xml.Name == "SigReference") signature = Package.Resolve("", target);
            else if (xml.Name == "DataObjectReference") files.Add(Package.Resolve("", target));
        }
        if (signature is not null) lists.TryAdd(signature, files);
    }

    /// <summary>Whether the parts of a ZIP file are those of a container of signatures.</summary>
    public static bool IsContainer(IReadOnlyCollection<string> parts) => parts.Any(p => p.StartsWith("meta-inf/", StringComparison.Ordinal)
        && (p.EndsWith(".xml", StringComparison.Ordinal) && (p.AsSpan(9).StartsWith("signature") || p.AsSpan(9).StartsWith("asicmanifest")) || p.AsSpan(9).StartsWith("signature") && p.EndsWith(".p7s", StringComparison.Ordinal) || p is "meta-inf/timestamp.tst"));
}
