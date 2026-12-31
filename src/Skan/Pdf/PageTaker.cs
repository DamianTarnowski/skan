using System.Globalization;
using System.Text;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Writes a PDF that holds some pages of another: the pages and everything they refer to, and nothing else.</summary>
internal sealed class PageTaker(PdfFile file, ReadContext context)
{
    // What does not change the look of a page: what the author's program kept for itself, scripts, files, and the way back into the rest of the document.
    private static readonly HashSet<string> LeftBehind = ["AA", "EF", "PieceInfo", "Metadata", "StructParent", "StructParents", "Thumb", "SeparationInfo", "JS"];

    private readonly MemoryStream _output = new();
    private readonly List<long> _places = [0];
    private readonly Dictionary<int, int> _numbers = []; // of the objects of the old file, in the new one
    private readonly Queue<(int From, int To)> _waiting = new();
    private readonly Dictionary<int, int> _pages = [];

    public byte[] Take(List<PdfPage> all, int[] numbers)
    {
        Text("%PDF-1.7\n%\u00E2\u00E3\u00CF\u00D3\n");
        int root = Reserve(), tree = Reserve();
        var kids = numbers.Select(_ => Reserve()).ToArray();
        for (var i = 0; i < numbers.Length; i++) if (all[numbers[i] - 1].Object is >= 0 and var old) _pages.TryAdd(old, kids[i]);
        for (var i = 0; i < numbers.Length; i++)
        {
            var page = all[numbers[i] - 1];
            Begin(kids[i]);
            Text(string.Create(CultureInfo.InvariantCulture, $"<</Type/Page/Parent {tree} 0 R/Rotate {page.Turns * 90}/MediaBox"));
            Value(new List<object?>(page.Box.Select(n => (object?)n)), 0);
            Text("/Resources");
            Value(page.Resources, 0);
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
                foreach (var (key, item) in stream.Dict.Items) if (key != "Length") Entry(key, item, 0);
                Text($"/Length {data.Length}>>\nstream\n");
                Bytes(data.Span);
                Text("\nendstream");
            }
            else Value(value, 0);
            Text("\nendobj\n");
        }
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
            case Dict dict when dict["S"] is Name { Value: "JavaScript" or "Launch" or "ImportData" or "SubmitForm" }:
                Text(" null");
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
        if (!_pages.TryGetValue(reference.Number, out var number) && !_numbers.TryGetValue(reference.Number, out number))
        {
            // A way back to a page that is not taken along, or to the whole tree, leads nowhere.
            var target = file.Get(reference);
            if (target is null || target is Dict dict && dict["Type"] is Name { Value: "Page" or "Pages" or "Catalog" or "StructTreeRoot" or "StructElem" })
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
