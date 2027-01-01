using System.Text;
using System.Text.Json;

namespace Skan.Answering;

/// <summary>Answers about the provisions of a law or a contract: what stands under an address, and which provisions there are.</summary>
internal static class Law
{
    public const int MostListed = 200, MostFound = 5, BeginningLength = 80, MostReferences = 30, MostTerms = 10, MeaningLength = 200;

    /// <summary>The provisions with an address, or what comes nearest to it.</summary>
    public static ToolResult Read(Document document, string address, int most, int first = 1)
    {
        var tree = document.Provisions();
        if (tree.Count == 0) return ToolResult.Problem("This document is not divided into provisions that could be recognised. Use find_quote or read_document.");
        var found = tree.Find(address);
        if (found.Count == 0) return ToolResult.Of(to => Nearest(to, document, tree, address));
        return ToolResult.Of(to =>
        {
            to.WriteStartObject();
            to.WriteStartArray("provisions");
            var room = most;
            var next = 0;
            foreach (var provision in found.Take(MostFound))
            {
                to.WriteStartObject();
                Name(to, provision);
                Introductions(to, document, provision);
                var text = provision.ToText();
                if (text.Length > room && provision.Children.Count > 0)
                {
                    // A chapter, or a very long article: its parts are named, to be asked for one by one.
                    to.WriteString("tooLong", "The text does not fit in one answer. Ask for its parts by their addresses.");
                    next = Math.Max(next, List(to, document, provision.Children, "parts", first));
                }
                else
                {
                    var shown = Json.Short(text, Math.Max(room, 1_000));
                    to.WriteString("text", shown);
                    if (shown != text) to.WriteString("cutOff", $"Only the first {shown.Length - 1} of {text.Length} characters are given. {(provision.Page is { } page ? $"read_document from page {page}" : "read_document")} returns all of it.");
                    room = Math.Max(0, room - shown.Length);
                    References(to, document, provision);
                    Terms(to, document, provision);
                }
                to.WriteEndObject();
            }
            to.WriteEndArray();
            if (found.Count > 1) to.WriteString("why", $"The address stands in the document {found.Count} times, for example also in an annex or in an act that is quoted. \"path\" tells them apart{(found.Count > MostFound ? $"; the first {MostFound} are given" : "")}.");
            to.WriteString("note", (next > 0 ? $"There are more parts: ask again with the same address and first={next}. " : "") + Answers.FromFile + Answers.Besides(document));
            to.WriteEndObject();
        });
    }

    /// <summary>The provisions down to articles and sections; only the chapters when there are too many of them.</summary>
    public static void Outline(Utf8JsonWriter to, Document document, int first)
    {
        var tree = document.Provisions();
        var articles = tree.All.Where(p => !p.IsQuoted && (p.Kind < ProvisionKind.Article || p.Parent is null || p.Parent.Kind < ProvisionKind.Article)).ToArray();
        to.WriteStartObject();
        to.WriteNumber("provisionCount", tree.Count);
        var more = List(to, document, articles, "outline", first);
        to.WriteString("note", tree.Count == 0 ? "This document is not divided into provisions that could be recognised."
            : (more > 0 ? $"There are more: ask again with first={more}. " : "") + "Ask again with an address to get the text of a provision. " + Answers.FromFile + Answers.Besides(document));
        to.WriteEndObject();
    }

    /// <summary>The address of the provision that holds a place, to be cited; also whose words it quotes.</summary>
    public static void At(Utf8JsonWriter to, ProvisionTree tree, QuoteMatch match)
    {
        if (tree.Count == 0 || tree.At(match) is not { } provision) return;
        to.WriteString("provision", Json.Short(provision.IsQuoted ? provision.Path : provision.Address, Answers.TitleLength));
    }

    /// <summary>Nothing has the address. Says how far it leads and what lies there, so that nobody has to guess.</summary>
    private static void Nearest(Utf8JsonWriter to, Document document, ProvisionTree tree, string address)
    {
        to.WriteStartObject();
        to.WriteBoolean("found", false);
        var words = address.Split((char[]?)null, 40, StringSplitOptions.RemoveEmptyEntries);
        for (var n = words.Length - 1; n > 0; n--)
        {
            if (tree.Find(string.Join(' ', words[..n])) is not [var nearest, ..]) continue;
            to.WriteStartObject("nearest");
            Name(to, nearest);
            to.WriteStartArray("parts");
            foreach (var part in nearest.Children.Take(MostListed)) to.WriteStringValue(Json.Short(part.Address, Answers.TitleLength));
            to.WriteEndArray();
            if (nearest.Children.Count > MostListed) to.WriteNumber("partsLeftOut", nearest.Children.Count - MostListed);
            to.WriteEndObject();
            break;
        }
        to.WriteString("note", "The document has no provision with this address. Do not cite it. Without an address this tool lists the provisions there are. " + Answers.FromFile + Answers.Besides(document));
        to.WriteEndObject();
    }

    private static void Name(Utf8JsonWriter to, Provision provision)
    {
        var (address, path) = (provision.Address, provision.Path);
        to.WriteString("address", Json.Short(address, Answers.TitleLength));
        if (path != address) to.WriteString("path", Json.Short(path, 2 * Answers.TitleLength));
        if (provision.IsQuoted) to.WriteBoolean("quotedFromAnotherAct", true);
        Answers.Text(to, "title", provision.Title);
        if (provision.Page is not { } page) return;
        to.WriteNumber("page", page);
        if (provision.LastPage is { } last && last != page) to.WriteNumber("lastPage", last);
    }

    /// <summary>What stands above a point and belongs to it: "The following are exempt:". Without it a point says nothing, or the opposite.</summary>
    private static void Introductions(Utf8JsonWriter to, Document document, Provision provision)
    {
        var above = new List<string>();
        for (var (part, whole) = (provision, provision.Parent); whole is not null && whole.Kind >= ProvisionKind.Article && above.Count < 6; (part, whole) = (whole, whole.Parent))
            if (Beginning(document, whole, 1_000) is { Length: > 0 } text) above.Add(text);
        if (above.Count == 0) return;
        above.Reverse();
        to.WriteStartArray("introducedBy");
        foreach (var text in above) to.WriteStringValue(text);
        to.WriteEndArray();
    }

    /// <summary>What a provision refers to and what refers to it, in this document: to be read too, since a law says "subject to art. 9" and a contract "except as provided in Section 5".</summary>
    private static void References(Utf8JsonWriter to, Document document, Provision provision)
    {
        // Each provision once: to find out how it is cited takes a search, and a contract may name its price section a thousand times.
        HashSet<Provision> refersTo = [], referredToBy = [];
        List<string> toNothing = [];
        foreach (var reference in document.References())
        {
            if (reference.From is not { } from) continue;
            var isInside = Holds(provision, from);
            if (reference.State == ReferenceState.Missing && isInside) toNothing.Add(reference.Address);
            if (reference.State != ReferenceState.Found) continue;
            foreach (var unit in reference.To)
                if (Holds(provision, unit)) { if (!isInside) referredToBy.Add(from); } else if (isInside) refersTo.Add(unit);
        }
        Write("refersTo", refersTo.Count, refersTo.Take(MostReferences).Select(Cited));
        var missing = toNothing.Distinct().ToArray();
        Write("refersToWhatIsNotHere", missing.Length, missing.Take(MostReferences));
        Write("referredToBy", referredToBy.Count, referredToBy.Take(MostReferences).Select(Cited));

        // An annex may have a § 3 of its own.
        string Cited(Provision unit) => unit.Path != unit.Address && document.Provisions().Find(unit.Address).Count > 1 ? unit.Path : unit.Address;

        void Write(string name, int count, IEnumerable<string> addresses)
        {
            if (count == 0) return;
            to.WriteStartArray(name);
            foreach (var address in addresses) to.WriteStringValue(Json.Short(address, 2 * Answers.TitleLength));
            to.WriteEndArray();
            if (count > MostReferences) to.WriteNumber(name + "LeftOut", count - MostReferences);
        }

        static bool Holds(Provision outer, Provision? inner)
        {
            while (inner is not null && inner != outer) inner = inner.Parent;
            return inner is not null;
        }
    }

    /// <summary>What the words of a provision mean that the document defines elsewhere. "The Keeper pays the Fee" says little to one who has not read the first page.</summary>
    private static void Terms(Utf8JsonWriter to, Document document, Provision provision)
    {
        var terms = document.TermsIn(provision);
        if (terms.Count == 0) return;
        to.WriteStartArray("definedTerms");
        foreach (var term in terms.Take(MostTerms))
        {
            to.WriteStartObject();
            to.WriteString("term", Json.Short(term.Name, Answers.TitleLength));
            if (term.Meaning.Length > 0) to.WriteString("meaning", Json.Short(term.Meaning, MeaningLength));
            if (term.From is { } from) to.WriteString("definedIn", Json.Short(from.Address, Answers.TitleLength));
            to.WriteEndObject();
        }
        to.WriteEndArray();
        if (terms.Count > MostTerms) to.WriteNumber("definedTermsLeftOut", terms.Count - MostTerms);
    }

    /// <summary>The words of a provision before its first part, in one line.</summary>
    private static string Beginning(Document document, Provision provision, int most)
    {
        var (lastBlock, end) = provision.Children is [var part, ..] ? (part.FirstBlock, part.Start) : (provision.LastBlock, provision.End);
        var text = new StringBuilder();
        for (var i = provision.FirstBlock; i <= lastBlock && i < document.Blocks.Count && text.Length <= most; i++)
        {
            if (document.Blocks[i] is not TextBlock { Role: BlockRole.Body } block) continue;
            var from = i == provision.FirstBlock ? Math.Min(provision.Start, block.Text.Length) : 0;
            var to = i == lastBlock ? Math.Clamp(end, from, block.Text.Length) : block.Text.Length;
            if (to > from) text.Append(text.Length > 0 ? " " : "").Append(block.Text, from, Math.Min(to - from, most + 1));
        }
        return Json.Short(text.ToString().ReplaceLineEndings(" ").Trim(), most);
    }

    /// <returns>Which one comes next when they did not all fit; otherwise 0.</returns>
    private static int List(Utf8JsonWriter to, Document document, IReadOnlyList<Provision> provisions, string name, int first)
    {
        to.WriteStartArray(name);
        for (var i = first - 1; i < Math.Min(provisions.Count, (long)first - 1 + MostListed); i++)
        {
            var provision = provisions[i];
            to.WriteStartObject();
            to.WriteString("address", Json.Short(provision.Address, Answers.TitleLength));
            if (provision.Page is { } page) to.WriteNumber("page", page);
            if (provision.Title is { } title) to.WriteString("title", Json.Short(title, Answers.TitleLength));
            else if (provision.Kind >= ProvisionKind.Article)
            {
                // "Art. 4." alone says nothing when its first paragraph follows at once.
                var begins = Beginning(document, provision, BeginningLength);
                if (begins.Length < 15 && provision.Children is [var part, ..]) begins = $"{begins} {Beginning(document, part, BeginningLength)}".Trim();
                to.WriteString("begins", begins);
            }
            to.WriteEndObject();
        }
        to.WriteEndArray();
        return first - 1L + MostListed < provisions.Count ? first + MostListed : 0;
    }
}
