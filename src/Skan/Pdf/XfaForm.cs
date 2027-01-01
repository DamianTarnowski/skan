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

        var filled = new Filled(context);
        var isInGroup = false;
        Walk(all, context, new()
        {
            OnText = (names, text, _) =>
            {
                if (names.IndexOf("datasets") is var at && at >= 0 && at + 1 < names.Count && names[at + 1] == "data") filled.Add(names, at + 2, text.Trim());
            },
            OnStart = (name, attribute, part, isHidden) =>
            {
                if (name != "exclGroup") return;
                filled.Know(attribute, part, isHidden);
                isInGroup = true;
            },
            OnField = (field, part, isHidden) =>
            {
                if (!isInGroup) filled.Know(field, part, isHidden); // boxes that exclude each other have one value together, under the name of their group
            },
            OnEnd = name => isInGroup &= name != "exclGroup",
        });

        var output = new List<Block>();
        var captions = new Dictionary<string, string>();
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
            OnStart = (name, attribute, part, isHidden) =>
            {
                if (name == "items")
                {
                    if (columns.Count <= 4) columns.Add((attribute == "1", [])); // one more than are ever looked at, so that nothing goes into the last of them
                }
                else if (name == "checkButton") isBox = true;
                else if (name == "choiceList") isChoice = true;
                else if (name == "exclGroup") group = filled.Next(attribute, part, isHidden) ?? "";
            },
            OnField = (field, part, isHidden) =>
            {
                if (isBox)
                {
                    // The first thing that can be chosen means that the box is ticked. Of boxes that exclude each other, the group holds the one that is.
                    var on = columns.Count > 0 && columns[0].Items.Count > 0 ? columns[0].Items[0] : "1";
                    var now = group ?? filled.Next(field, part, isHidden);
                    if (caption is not null || now is not null) Say($"{(now == on ? "☒" : "☐")} {caption ?? field}", isHidden);
                }
                else
                {
                    var value = filled.Next(field, part, isHidden);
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
        foreach (var (name, more, isHidden) in filled.Rest()) Say(Joined(captions.GetValueOrDefault(name) ?? name, more), isHidden);
        context.Warn(WarningKind.NoPlaces, "The form is drawn by programs of Adobe only (XFA). Its texts and what was filled in are given without their places, and its page, which only says so, was left out.");
        return output;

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

    /// <summary>
    /// What was filled in, by the name of the field. Parts of a form that repeat give several values to one name, in their order. Where some fields of a name are hidden, a value goes to a visible one only when it is
    /// plain that it is meant for it.
    /// </summary>
    private sealed class Filled(ReadContext context)
    {
        private readonly Dictionary<string, Values> _values = [];
        private readonly List<string> _order = [];
        private readonly Dictionary<string, Fields> _fields = [];

        private sealed class Values
        {
            public List<(string Text, string Path)> All { get; } = [];
            public int Next { get; set; }

            /// <summary>The part of the form that each value belongs to, once somebody asks; null where none of the parts is its own.</summary>
            public List<Part?>? Parts { get; set; }
        }

        /// <summary>The fields of one name in one part of the form.</summary>
        private sealed class Part
        {
            public int Seen, Hidden, Values;
        }

        /// <summary>The fields of one name.</summary>
        private sealed class Fields
        {
            public Dictionary<string, Part> Parts { get; } = [];
            public bool IsSeen { get; set; }
            public bool IsHidden { get; set; }
        }

        /// <param name="names">The names of the elements around the value; the last is that of the field.</param>
        /// <param name="from">Where those begin that are parts of the form.</param>
        /// <param name="text">The value, also when it is empty: the next one belongs to the next field of this name.</param>
        public void Add(List<string> names, int from, string text)
        {
            var name = names[^1];
            if (!_values.TryGetValue(name, out var list))
            {
                _values[name] = list = new();
                _order.Add(name);
            }
            var path = string.Join('/', names.Take(names.Count - 1).Skip(from));
            context.Work(path.Length / 16);
            context.Held(2L * (text.Length + path.Length) + 90);
            list.All.Add((text, path));
        }

        /// <summary>Tells of a field of the form before any value is asked for.</summary>
        public void Know(string? field, string? part, bool isHidden)
        {
            if (field is null) return;
            context.Held(60);
            if (!_fields.TryGetValue(field, out var fields)) _fields[field] = fields = new();
            context.Work(1 + (part?.Length ?? 0) / 16);
            if (!fields.Parts.TryGetValue(part ?? "", out var own)) fields.Parts[part ?? ""] = own = new();
            if (isHidden) own.Hidden++; else own.Seen++;
            fields.IsSeen |= !isHidden;
            fields.IsHidden |= isHidden;
        }

        /// <summary>The value of a field; null when it has none or an empty one.</summary>
        public string? Next(string? field, string? part, bool isHidden)
        {
            if (field is null || !_values.TryGetValue(field, out var values)) return null;
            if (!_fields.TryGetValue(field, out var fields) || !fields.IsSeen || !fields.IsHidden)
                return values.Next < values.All.Count && values.All[values.Next++].Text is { Length: > 0 } text ? text : null;
            values.Parts ??= Divide(values.All, fields);
            context.Work(1 + (part?.Length ?? 0) / 16 + values.All.Count / 8);
            if (!fields.Parts.TryGetValue(part ?? "", out var own)) return null;
            if (!isHidden && own.Hidden > 0 && own.Values < own.Seen + own.Hidden) return null; // nobody knows which of them has none
            if (values.Parts.IndexOf(own) is var at && at < 0) return null;
            var found = values.All[at].Text;
            values.All.RemoveAt(at);
            values.Parts.RemoveAt(at);
            return found.Length > 0 ? found : null;
        }

        /// <summary>
        /// Tells for the values of one name in which part of the form each of them stands: the one of the same path, where the outermost names may differ, or else the only one whose innermost
        /// name is the same. A value outside of all parts belongs to the fields that stand in none.
        /// </summary>
        private List<Part?> Divide(List<(string Text, string Path)> values, Fields fields)
        {
            var (inner, last) = (new Dictionary<string, Part?>(), new Dictionary<string, Part?>()); // null where two parts would do
            foreach (var (path, part) in fields.Parts)
            {
                context.Work(1 + path.Length / 8);
                context.Held(4L * path.Length + 100);
                if (!inner.TryAdd(WithoutFirst(path), part)) inner[WithoutFirst(path)] = null;
                if (!last.TryAdd(Last(path), part)) last[Last(path)] = null;
            }
            var parts = new List<Part?>(values.Count);
            foreach (var (_, path) in values)
            {
                context.Work(1 + path.Length / 8);
                var part = fields.Parts.TryGetValue(path, out var own) ? own
                    : path.Contains('/') && inner.TryGetValue(WithoutFirst(path), out var same) ? same
                    : last.TryGetValue(Last(path), out var only) ? only
                    : fields.Parts.GetValueOrDefault("");
                parts.Add(part);
                if (part is not null) part.Values++;
            }
            return parts;

            static string WithoutFirst(string path) => path[(path.IndexOf('/') + 1)..];
            static string Last(string path) => path[(path.LastIndexOf('/') + 1)..];
        }

        /// <summary>What no field took. It is hidden when any field of its name is.</summary>
        public IEnumerable<(string Name, string Text, bool IsHidden)> Rest() =>
            from name in _order
            from value in _values[name].All.Skip(_values[name].Next)
            where value.Text.Length > 0
            select (name, value.Text, _fields.GetValueOrDefault(name)?.IsHidden == true);
    }

    /// <summary>What a walk through the XML tells.</summary>
    private sealed class Steps
    {
        /// <summary>The text of each innermost element, which may be empty, with the names of those around it, and whether it is there but not shown.</summary>
        public required Action<List<string>, string, bool> OnText { get; init; }

        /// <summary>The beginning of some elements of the template, with the one attribute that matters there, the part they stand in, and whether they are there but not shown. What was filled in may have elements of the same names.</summary>
        public Action<string, string?, string?, bool>? OnStart { get; init; }

        /// <summary>The end of each field, with its name, the names of the parts around it with a stroke between them, and whether it is there but not shown.</summary>
        public Action<string?, string?, bool>? OnField { get; init; }

        public Action<string>? OnEnd { get; init; }
    }

    private static void Walk(MemoryStream xml, ReadContext context, Steps steps)
    {
        xml.Position = 0;
        var names = new List<string>();
        Stack<string?> fields = new(), parts = new();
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
                        if (template > 0 && reader.LocalName == "subform" && !reader.IsEmptyElement) parts.Push(Inner(parts.FirstOrDefault(), reader.GetAttribute("name")));
                        var isShown = reader.GetAttribute("presence") is null or "visible";
                        if (template > 0 && reader.LocalName is "items" or "exclGroup" or "checkButton" or "choiceList") steps.OnStart?.Invoke(reader.LocalName, reader.GetAttribute(reader.LocalName == "items" ? "save" : "name"), parts.FirstOrDefault(), hidden > 0 || !isShown);
                        var isPicture = !reader.IsEmptyElement && reader.GetAttribute("contentType", "http://www.xfa.org/schema/xfa-data/1.0/")?.StartsWith("image/", StringComparison.Ordinal) == true;
                        if (reader.IsEmptyElement)
                        {
                            if (isField) steps.OnField?.Invoke(fields.Pop(), parts.FirstOrDefault(), hidden > 0 || !isShown);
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
                        if (template > 0 && names[^1] == "field" && fields.TryPop(out var field)) steps.OnField?.Invoke(field, parts.FirstOrDefault(), hidden > 0);
                        if (template > 0 && names[^1] == "subform") parts.TryPop(out _);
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

        string? Inner(string? part, string? name)
        {
            if (name is not { Length: > 0 }) return part;
            context.Held(2L * (name.Length + (part?.Length ?? 0)) + 40);
            return part is null ? name : $"{part}/{name}";
        }
    }
}
