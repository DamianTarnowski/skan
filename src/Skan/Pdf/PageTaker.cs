using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>
/// Writes a PDF that holds some pages of another: the pages and what they draw, and nothing else. Many programs give every page the fonts and pictures of all of them, and a field of a form leads to
/// all the others; whoever gets three pages should not find the rest in the file.
/// </summary>
internal sealed class PageTaker(PdfFile file, ReadContext context)
{
    // What does not change the look of a page: what the author's program kept for itself, scripts, files, and the way back into the rest of the document.
    private static readonly HashSet<string> LeftBehind = ["AA", "EF", "PieceInfo", "Metadata", "StructParent", "StructParents", "Thumb", "SeparationInfo", "JS"];

    private readonly MemoryStream _output = new();
    private readonly List<long> _places = [0];
    private readonly Dictionary<int, int> _numbers = []; // of the objects of the old file, in the new one
    private readonly Queue<(int From, int To)> _waiting = new();
    private readonly Dictionary<int, int> _pages = [];
    private readonly HashSet<int> _foreign = []; // pages that are not taken, and what is pinned to them
    private readonly ContentLexer _lexer = new(context);

    public byte[] Take(List<PdfPage> all, int[] numbers)
    {
        Text("%PDF-1.7\n%\u00E2\u00E3\u00CF\u00D3\n");
        int root = Reserve(), tree = Reserve();
        var kids = numbers.Select(_ => Reserve()).ToArray();
        for (var i = 0; i < numbers.Length; i++) if (all[numbers[i] - 1].Object is >= 0 and var old) _pages.TryAdd(old, kids[i]);
        FindForeign(all, numbers);
        for (var i = 0; i < numbers.Length; i++)
        {
            var page = all[numbers[i] - 1];
            Begin(kids[i]);
            Text(string.Create(CultureInfo.InvariantCulture, $"<</Type/Page/Parent {tree} 0 R/Rotate {page.Turns * 90}/MediaBox"));
            Value(new List<object?>(page.Box.Select(n => (object?)n)), 0);
            Text("/Resources");
            Resources(page.Resources, Used(page.Resources, [file.Contents(page, out _)]));
            foreach (var (key, value) in page.Dict.Items)
                if (key is "Contents" or "Annots" or "Group" or "UserUnit") Entry(key, value, 0);
            Text(">>\nendobj\n");
            Drain();
        }
        Begin(tree);
        Text($"<</Type/Pages/Count {kids.Length}/Kids[{string.Join(' ', kids.Select(k => $"{k} 0 R"))}]>>\nendobj\n");
        Begin(root);
        Text($"<</Type/Catalog/Pages {tree} 0 R");
        if (file.Root?["OCProperties"] is { } layers) Entry("OCProperties", layers, 0); // or layers that were switched off would be seen
        Text(">>\nendobj\n");
        Drain();
        var start = _output.Length;
        Text($"xref\n0 {_places.Count}\n0000000000 65535 f \n");
        for (var i = 1; i < _places.Count; i++) Text(string.Create(CultureInfo.InvariantCulture, $"{_places[i]:0000000000} 00000 n \n"));
        Text($"trailer\n<</Size {_places.Count}/Root {root} 0 R>>\nstartxref\n{start}\n%%EOF\n");
        return _output.ToArray();
    }

    private int Reserve()
    {
        _places.Add(0);
        return _places.Count - 1;
    }

    private void Begin(int number)
    {
        _places[number] = _output.Length;
        Text($"{number} 0 obj\n");
    }

    private void Drain()
    {
        while (_waiting.TryDequeue(out var next))
        {
            Begin(next.To);
            var value = file.Get(new Ref(next.From, 0));
            if (value is PdfStream stream)
            {
                var data = file.Raw(stream);
                Text("<<");
                var own = file.NameOf(stream.Dict["Subtype"]) == "Form" || file.IntOf(stream.Dict["PatternType"]) == 1 ? file.DictOf(stream.Dict["Resources"]) : null;
                foreach (var (key, item) in stream.Dict.Items) if (key != "Length" && !(key == "Resources" && own is not null)) Entry(key, item, 0);
                if (own is not null)
                {
                    Text("/Resources");
                    Resources(own, Used(own, [Segment(stream)]));
                }
                Text($"/Length {data.Length}>>\nstream\n");
                Bytes(data.Span);
                Text("\nendstream");
            }
            else Value(value, 0);
            Text("\nendobj\n");
        }
    }

    private void FindForeign(List<PdfPage> all, int[] numbers)
    {
        var taken = numbers.ToHashSet();
        for (var turn = 0; turn < 2; turn++)
            for (var i = 0; i < all.Count; i++)
            {
                if (taken.Contains(i + 1) != (turn == 1)) continue;
                Mark(all[i].Object);
                if (file.Get(all[i].Dict["Annots"]) is not List<object?> notes) continue;
                context.Work(notes.Count);
                foreach (var note in notes) if (note is Ref reference) Mark(reference.Number);

                void Mark(int number)
                {
                    if (turn == 1) _foreign.Remove(number);
                    else if (_foreign.Add(number)) context.Held(24);
                }
            }
    }

    private ArraySegment<byte> Segment(PdfStream stream) => PdfFile.Segment(file.Data(stream));

    private List<PdfStream> Drawings(Dict glyphs)
    {
        var output = new List<PdfStream>();
        foreach (var (_, value) in glyphs.Items) if (file.Get(value) is PdfStream glyph) output.Add(glyph);
        return output;
    }

    /// <summary>The names that something drawn uses, together with what it draws in turn, as far as that has no resources of its own.</summary>
    private HashSet<string> Used(Dict resources, List<ArraySegment<byte>> contents)
    {
        var names = new HashSet<string>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        while (contents.Count > 0)
        {
            foreach (var content in contents) Collect(content);
            contents.Clear();
            foreach (var kind in (ReadOnlySpan<string>)["XObject", "Pattern", "Font"])
            {
                if (file.DictOf(resources[kind]) is not { } group) continue;
                context.Work(group.Count);
                foreach (var (name, value) in group.Items)
                {
                    if (!names.Contains(name) || file.Get(value) is not { } one || !seen.Add(one)) continue;
                    if (one is PdfStream drawn && !drawn.Dict.Has("Resources") && file.NameOf(drawn.Dict["Subtype"]) != "Image") contents.Add(Segment(drawn));
                    else if (one is Dict font && !font.Has("Resources") && file.DictOf(font["CharProcs"]) is { } glyphs) contents.AddRange(Drawings(glyphs).Where(seen.Add).Select(Segment));
                }
            }
        }
        return names;

        void Collect(ArraySegment<byte> content)
        {
            _lexer.Start(content);
            while (_lexer.Next() is not 0 and var op)
            {
                foreach (var operand in _lexer.Operands) if (operand.Kind == OperandKind.Name) Add(PdfLexer.Unescape(_lexer.Bytes(operand)));
                if (op != Op.InlinePicture) continue;
                foreach (var (_, value) in _lexer.InlinePicture().Dict.Items)
                    foreach (var part in value as List<object?> ?? [value]) if (part is Name name) Add(name.Value);
            }
        }

        void Add(string name)
        {
            if (names.Add(name)) context.Held(40 + 2 * name.Length);
        }
    }

    private void Resources(Dict resources, HashSet<string> used)
    {
        Text("<<");
        foreach (var (kind, value) in resources.Items)
        {
            if (kind is not ("Font" or "XObject" or "ExtGState" or "Pattern" or "Shading" or "Properties" or "ColorSpace") || file.DictOf(value) is not { } group) continue;
            Key(kind);
            Text("<<");
            context.Work(group.Count);
            foreach (var (name, one) in group.Items)
            {
                if (!used.Contains(name) && !(kind == "ColorSpace" && name.StartsWith("Default", StringComparison.Ordinal))) continue;
                Key(name);
                Value(one, 1);
            }
            Text(">>");
        }
        Text(">>");
    }

    /// <summary>A field as it stands on the page: without the way to the rest of the form, but with what it has from there.</summary>
    private void Widget(Dict widget, int depth)
    {
        Text("<<");
        foreach (var (key, item) in widget.Items) if (key is not ("Parent" or "Kids") && !IsSignature(key, item)) Entry(key, item, depth + 1);
        foreach (var key in (ReadOnlySpan<string>)["FT", "Ff", "V", "DA", "Q", "Opt", "MaxLen", "T"])
        {
            var above = widget;
            for (var level = 0; level < 32 && above is not null && !above.Has(key); level++) above = file.DictOf(above["Parent"]);
            context.Work();
            if (above is not null && above != widget && above[key] is { } value && !IsSignature(key, value)) Entry(key, value, depth + 1);
        }
        Text(">>");

        bool IsSignature(string key, object? value) => key == "V" && file.Get(value) is Dict; // it signs the whole file, which this is not
    }

    private void Entry(string key, object? value, int depth)
    {
        if (LeftBehind.Contains(key)) return;
        Key(key);
        Value(value, depth);
    }

    private void Value(object? value, int depth)
    {
        context.Work();
        switch (value)
        {
            case bool b:
                Text(b ? " true" : " false");
                break;
            case double n:
                Text(" " + n.ToString("0.############", CultureInfo.InvariantCulture));
                break;
            case Name name:
                Key(name.Value);
                break;
            case byte[] text:
                Text("<" + Convert.ToHexString(text) + ">");
                break;
            case Ref reference:
                Reference(reference);
                break;
            case List<object?> list:
                Text("[");
                foreach (var item in list) Value(item, depth + 1);
                Text("]");
                break;
            case Dict dict when dict["S"] is Name { Value: "JavaScript" or "Launch" or "ImportData" or "SubmitForm" or "ResetForm" }:
                Text(" null");
                break;
            case Dict dict when dict["Subtype"] is Name { Value: "Widget" }:
                Widget(dict, depth);
                break;
            case Dict dict when dict["Subtype"] is Name { Value: "Type3" } && file.DictOf(dict["Resources"]) is { } own && file.DictOf(dict["CharProcs"]) is { } glyphs:
                Text("<<");
                foreach (var (key, item) in dict.Items) if (key != "Resources") Entry(key, item, depth + 1);
                Text("/Resources");
                Resources(own, Used(own, [.. Drawings(glyphs).Select(Segment)]));
                Text(">>");
                break;
            case Dict dict:
                Text("<<");
                foreach (var (key, item) in dict.Items) Entry(key, item, depth + 1);
                Text(">>");
                break;
            default:
                Text(" null");
                break;
        }
    }

    private void Reference(Ref reference)
    {
        if (!_pages.TryGetValue(reference.Number, out var number) && !_numbers.TryGetValue(reference.Number, out number)) // the number says what it is; the word that should may be missing
        {
            // A way back to a page that is not taken along, or to the whole tree, leads nowhere.
            var target = file.Get(reference);
            if (target is null || _foreign.Contains(reference.Number) || target is Dict dict && (dict["Type"] is Name { Value: "Page" or "Pages" or "Catalog" or "StructTreeRoot" or "StructElem" }
                || dict.Has("Kids") && (dict.Has("T") || dict.Has("FT")) && !(dict["Subtype"] is Name { Value: "Widget" })))
            {
                Text(" null");
                return;
            }
            _numbers[reference.Number] = number = Reserve();
            _waiting.Enqueue((reference.Number, number));
        }
        Text($" {number} 0 R");
    }

    private void Key(string name)
    {
        var to = new StringBuilder("/", name.Length + 1);
        foreach (var b in Encoding.Latin1.GetBytes(name)) if (b is > 0x20 and < 0x7F && !"()<>[]{}/%#".Contains((char)b)) to.Append((char)b); else to.Append(CultureInfo.InvariantCulture, $"#{b:X2}");
        Text(to.ToString());
    }

    private void Text(string text) => Bytes(Encoding.Latin1.GetBytes(text));

    private void Bytes(ReadOnlySpan<byte> bytes)
    {
        context.Unpacked(bytes.Length);
        if (_output.Length + bytes.Length > context.LargestPart) throw new ReadStopped(ReadRejection.TooLarge, $"The pages take more than {context.LargestPart} bytes.");
        _output.Write(bytes);
    }
}
