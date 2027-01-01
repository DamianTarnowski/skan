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
    private const string Picture = "#picture"; // no element can be called so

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
            var piece = file.Data(part);
            context.Held(piece.Length);
            all.Write(piece.Span);
            if (all.Length > Largest) return null;
        }
        if (all.Length == 0) return null;
        context.Work(all.Length / 16);
        all = Mended(all, context);

        // What was filled in, by the name of the field. Parts of a form that repeat give several values to one name, in their order.
        var values = new Dictionary<string, Queue<string>>();
        var order = new List<string>();
        Walk(all, context, new()
        {
            OnText = (names, text, _) =>
            {
                if (names.IndexOf("datasets") is var at && (at < 0 || at + 1 >= names.Count || names[at + 1] != "data")) return;
                if (!values.TryGetValue(names[^1], out var list))
                {
                    values[names[^1]] = list = new();
                    order.Add(names[^1]);
                }
                context.Held(2L * text.Length + 50);
                list.Enqueue(text.Trim()); // also when it is empty: the next value belongs to the next field of this name
            },
        });

        var output = new List<Block>();
        var captions = new Dictionary<string, string>();
        var shown = new Dictionary<string, bool>(); // whether every field of this name is there for people to see
        string? caption = null, group = null;
        var (isBox, isChoice) = (false, false);
        List<(bool IsSaved, List<string> Items)> columns = []; // what can be chosen: as it is shown, and as it is kept
        Walk(all, context, new()
        {
            OnText = (names, text, isHidden) =>
            {
                text = text.Trim();
                if (names.IndexOf("template") is not (0 or 1)) return;
                if (names is [.., "items", _])
                {
                    if (columns.Count == 0 || columns.Count > 4) return;
                    context.Held(2L * text.Length + 50);
                    columns[^1].Items.Add(text);
                }
                if (text.Length == 0 || !names.Contains("value") || names.Contains("script") || names.Contains("items") || names.Contains("image")) return;
                if (names.Contains("caption")) caption = text;
                else if (names.Contains("draw")) Say(text, isHidden);
            },
            OnStart = (name, attribute) =>
            {
                if (name == "items")
                {
                    if (columns.Count <= 4) columns.Add((attribute == "1", [])); // one more than are ever looked at, so that nothing goes into the last of them
                }
                else if (name == "checkButton") isBox = true;
                else if (name == "choiceList") isChoice = true;
                else if (name == "exclGroup") group = attribute is not null && values.TryGetValue(attribute, out var chosen) && chosen.TryDequeue(out var one) ? one : "";
            },
            OnField = (field, isHidden) =>
            {
                if (field is not null) shown[field] = !isHidden && shown.GetValueOrDefault(field, true);
                if (isBox)
                {
                    // The first thing that can be chosen means that the box is ticked. Of boxes that exclude each other, the group holds the one that is.
                    var on = columns.Count > 0 && columns[0].Items.Count > 0 ? columns[0].Items[0] : "1";
                    var now = group ?? Next(field);
                    if (caption is not null || now is not null) Say($"{(now == on ? "☒" : "☐")} {caption ?? field}", isHidden);
                }
                else
                {
                    var value = Next(field);
                    if (isChoice && value is not null && columns.Count > 1 && columns.Find(c => c.IsSaved).Items is { } kept && columns.Find(c => !c.IsSaved).Items is { } shown && kept.Count == shown.Count && kept.IndexOf(value) is >= 0 and var at) value = shown[at];
                    context.Work(columns.Sum(c => c.Items.Count) / 8);
                    if (field is not null && caption is not null) captions.TryAdd(field, caption);
                    if (caption is not null || value is not null) Say(caption is null ? value! : value is null ? caption : Joined(caption, value), isHidden);
                }
                (caption, isBox, isChoice) = (null, false, false);
                columns.Clear();
            },
            OnEnd = name =>
            {
                if (name == "exclGroup") group = null;
            },
        });
        if (output.Count == 0) return null;
        // What was filled in more often than the form has fields, in a row that was added to it for example.
        foreach (var name in order) while (values[name].TryDequeue(out var more)) if (more.Length > 0) Say(Joined(captions.GetValueOrDefault(name) ?? name, more), !shown.GetValueOrDefault(name, true));
        context.Warn(WarningKind.NoPlaces, "The form is drawn by programs of Adobe only (XFA). Its texts and what was filled in are given without their places, and its page, which only says so, was left out.");
        return output;

        string? Next(string? field) => field is not null && values.TryGetValue(field, out var found) && found.TryDequeue(out var next) && next.Length > 0 ? next : null;

        static string Joined(string caption, string value) => $"{caption}{(caption[^1] is ':' or '?' ? "" : ":")} {value}";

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

    /// <summary>Adobe's own program writes "Smith &amp; Son" into the data without saying that the sign means itself, and no reader of XML goes on after that.</summary>
    private static MemoryStream Mended(MemoryStream xml, ReadContext context)
    {
        var data = xml.GetBuffer().AsSpan(0, (int)xml.Length);
        context.Work(data.Length / 64);
        if (data.Length < 4 || data[0] is 0 or 0xFE or 0xFF || data[1] == 0) return xml; // not one byte for a sign
        MemoryStream? output = null;
        var done = 0;
        for (var at = 0; at < data.Length;)
        {
            var next = data[at..].IndexOfAny((byte)'&', (byte)'<');
            if (next < 0) break;
            at += next;
            if (data[at] == '<')
            {
                if (data[at..].StartsWith("<![CDATA["u8)) at = data[at..].IndexOf("]]>"u8) is >= 0 and var end ? at + end : data.Length;
                else at++;
                continue;
            }
            var name = data.Slice(at + 1, Math.Min(10, data.Length - at - 1));
            var length = name.IndexOf((byte)';');
            at++;
            if (length > 0 && (name[0] == '#' || name.StartsWith("amp;"u8) || name.StartsWith("lt;"u8) || name.StartsWith("gt;"u8) || name.StartsWith("quot;"u8) || name.StartsWith("apos;"u8))) continue;
            output ??= new();
            context.Held(at - done + 4);
            output.Write(data[done..at]);
            output.Write("amp;"u8);
            done = at;
            if (output.Length > 2L * Largest) return xml;
        }
        if (output is null) return xml;
        output.Write(data[done..]);
        return output;
    }

    /// <summary>What a walk through the XML tells.</summary>
    private sealed class Steps
    {
        /// <summary>The text of each innermost element, which may be empty, with the names of those around it, and whether it is there but not shown.</summary>
        public required Action<List<string>, string, bool> OnText { get; init; }

        /// <summary>The beginning of some elements of the template, with the one attribute that matters there. What was filled in may have elements of the same names.</summary>
        public Action<string, string?>? OnStart { get; init; }

        /// <summary>The end of each field, with its name.</summary>
        public Action<string?, bool>? OnField { get; init; }

        public Action<string>? OnEnd { get; init; }
    }

    private static void Walk(MemoryStream xml, ReadContext context, Steps steps)
    {
        xml.Position = 0;
        var names = new List<string>();
        var fields = new Stack<string?>();
        var text = new StringBuilder();
        var isInnermost = false;
        var formatted = 0; // how deep the outermost element stands that only formats text
        var template = 0;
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
                        if (template == 0 && names.Count <= 1 && reader.LocalName == "template" && !reader.IsEmptyElement) template = names.Count + 1;
                        var isField = template > 0 && reader.LocalName == "field";
                        // Not by the name alone, because "a" and "b" may as well be fields of the form.
                        var isInline = formatted > 0 || reader.NamespaceURI == "http://www.w3.org/1999/xhtml" || names is [.., "exData"];
                        if (isField) fields.Push(reader.GetAttribute("name"));
                        var isShown = reader.GetAttribute("presence") is null or "visible";
                        if (template > 0 && reader.LocalName is "items" or "exclGroup" or "checkButton" or "choiceList") steps.OnStart?.Invoke(reader.LocalName, reader.GetAttribute(reader.LocalName == "items" ? "save" : "name"));
                        var isPicture = !reader.IsEmptyElement && reader.GetAttribute("contentType", "http://www.xfa.org/schema/xfa-data/1.0/")?.StartsWith("image/", StringComparison.Ordinal) == true;
                        if (reader.IsEmptyElement)
                        {
                            if (isField) steps.OnField?.Invoke(fields.Pop(), hidden > 0 || !isShown);
                            if (template > 0 && reader.LocalName == "exclGroup") steps.OnEnd?.Invoke("exclGroup");
                            if (isInline && reader.LocalName is "p" or "br") text.Append(' ');
                            if (isInline) break;
                            names.Add(reader.LocalName);
                            steps.OnText(names, "", hidden > 0 || !isShown);
                            names.RemoveAt(names.Count - 1);
                            isInnermost = false;
                            break;
                        }
                        names.Add(isPicture ? Picture : reader.LocalName);
                        if (hidden == 0 && !isShown) hidden = names.Count;
                        if (!isInline)
                        {
                            text.Clear();
                            isInnermost = true;
                        }
                        else if (formatted == 0) formatted = names.Count;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace:
                        text.Append(reader.Value);
                        break;
                    case XmlNodeType.EndElement when names.Count > 0:
                        if (formatted > 0) text.Append(names[^1] is "p" or "br" or "div" or "li" ? " " : "");
                        else
                        {
                            var said = text.ToString();
                            if (names[^1] != Picture && (isInnermost || !string.IsNullOrWhiteSpace(said))) steps.OnText(names, said, hidden > 0);
                            text.Clear();
                            isInnermost = false;
                        }
                        if (template > 0 && names[^1] == "field" && fields.TryPop(out var field)) steps.OnField?.Invoke(field, hidden > 0);
                        if (template > 0 && names[^1] == "exclGroup") steps.OnEnd?.Invoke("exclGroup");
                        if (names.Count == hidden) hidden = 0;
                        if (names.Count == formatted) formatted = 0;
                        if (names.Count == template) template = 0;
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
}
