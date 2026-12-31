using System.Text;
using System.Xml;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>
/// Forms that a program draws from a description in XML (XFA, once of Adobe). The pages of such a file only say "Please wait", so the texts, the names of the fields and what was filled in come from the XML, without places.
/// </summary>
internal static class XfaForm
{
    private const int Largest = 64 << 20;

    /// <summary>The blocks of the form, or null when the file is an ordinary one, or its description cannot be read and the page that stands in for it is all there is.</summary>
    public static List<Block>? Blocks(PdfFile file, ReadContext context)
    {
        if (file.Get(file.Root?["NeedsRendering"]) is not true) return null;
        var blocks = file.DictOf(file.Root?["AcroForm"]) is { } form ? Read(form, file, context) : null;
        if (blocks is null) context.Warn(WarningKind.LeftOut, "The form is drawn by programs of Adobe only (XFA), and its description could not be read. What the form says and what was filled in is missing; the text is that of a page which only says so.");
        return blocks;
    }

    private static List<Block>? Read(Dict form, PdfFile file, ReadContext context)
    {
        // The XML is one stream, or cut into named parts, of which some only open or close the outermost element.
        var parts = file.Get(form["XFA"]) switch
        {
            PdfStream one => [one],
            List<object?> many => many.Take(1000).Select(file.Get).OfType<PdfStream>().ToList(),
            _ => [],
        };
        var all = new MemoryStream();
        foreach (var part in parts)
        {
            all.Write(file.Data(part).Span);
            if (all.Length > Largest) return null;
        }
        if (all.Length == 0) return null;
        context.Work(all.Length / 16);
        var values = new Dictionary<string, Queue<string>>();
        Walk(all, context, (names, text, _) =>
        {
            if (names.Contains("datasets")) Add(values, names[^1], text);
        });
        var output = new List<Block>();
        string? caption = null;
        Walk(all, context, (names, text, isHidden) =>
        {
            if (!names.Contains("template") || !names.Contains("value") || names.Contains("script") || names.Contains("items") || names.Contains("image")) return;
            text = text.Trim();
            if (text.Length == 0) return;
            if (names.Contains("caption")) caption = text;
            else if (names.Contains("draw")) Say(text, isHidden);
        }, (field, isHidden) =>
        {
            var value = field is not null && values.TryGetValue(field, out var found) && found.TryDequeue(out var next) ? next : null;
            if (caption is not null || value is not null) Say(caption is null ? value! : value is null ? caption : $"{caption}{(caption[^1] is ':' or '?' ? "" : ":")} {value}", isHidden);
            caption = null;
        });
        if (output.Count == 0) return null;
        context.Warn(WarningKind.LeftOut, "The form is drawn by programs of Adobe only (XFA). Its texts and what was filled in are given without their places, and its page, which only says so, was left out.");
        return output;

        void Say(string text, bool isHidden)
        {
            text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            context.Characters(text.Length);
            if (isHidden)
            {
                context.Hide(text, HiddenReason.Marked, 1);
                if (!context.KeepHidden) return;
            }
            output.Add(new Paragraph(text) { Page = 1 });
        }
    }

    private static void Add(Dictionary<string, Queue<string>> values, string name, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!values.TryGetValue(name, out var list)) values[name] = list = new();
        list.Enqueue(text.Trim());
    }

    /// <summary>Calls <paramref name="onText"/> for the text of each innermost element with the names of those around it, and <paramref name="onField"/> at the end of each field.</summary>
    private static void Walk(MemoryStream xml, ReadContext context, Action<List<string>, string, bool> onText, Action<string?, bool>? onField = null)
    {
        xml.Position = 0;
        var names = new List<string>();
        var fields = new Stack<string?>();
        var text = new StringBuilder();
        var hidden = 0; // how deep the outermost part stands that is there but not shown
        try
        {
            using var reader = XmlSource.Open(xml, context, DtdProcessing.Prohibit, false, out var source);
            while (reader.Read())
            {
                source.Step();
                context.Work(1 + names.Count / 8);
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        if (names.Count > 200)
                        {
                            context.Warn(WarningKind.LeftOut, "Parts of the form that lie too deep in other parts were left out.");
                            return;
                        }
                        var isField = reader.LocalName == "field";
                        if (isField) fields.Push(reader.GetAttribute("name"));
                        var isShown = reader.GetAttribute("presence") is null or "visible";
                        if (reader.IsEmptyElement)
                        {
                            if (isField) onField?.Invoke(fields.Pop(), hidden > 0 || !isShown);
                            if (reader.LocalName is "p" or "br") text.Append(' ');
                            break;
                        }
                        names.Add(reader.LocalName);
                        if (hidden == 0 && !isShown) hidden = names.Count;
                        if (!IsInline(reader.LocalName)) text.Clear();
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace:
                        text.Append(reader.Value);
                        break;
                    case XmlNodeType.EndElement when names.Count > 0:
                        if (IsInline(names[^1])) text.Append(names[^1] == "p" ? " " : "");
                        else
                        {
                            if (text.Length > 0) onText(names, text.ToString(), hidden > 0);
                            text.Clear();
                        }
                        if (names[^1] == "field" && fields.TryPop(out var field)) onField?.Invoke(field, hidden > 0);
                        if (names.Count == hidden) hidden = 0;
                        names.RemoveAt(names.Count - 1);
                        break;
                }
            }
        }
        catch (XmlException)
        {
            // What came before the damage is kept.
            context.Warn(WarningKind.Damaged, "The description of the form is damaged. What comes after the damage is missing.");
        }
    }

    /// <summary>Elements of formatted text, which go on the text around them.</summary>
    private static bool IsInline(string name) => name is "p" or "span" or "b" or "i" or "a" or "sup" or "sub" or "body" or "html";
}
