using System.Text;
using System.Xml;
using Skan.Envelopes;
using Skan.Reading;

namespace Skan.Web;

/// <summary>An element of an XML file with what is in it, or, without a name, a piece of text between elements. Light, because a ledger has millions of them.</summary>
internal sealed class XmlNode(string name, XmlNode? parent)
{
    private XmlNode? _last;

    /// <summary>Its name without the prefix.</summary>
    public string Name { get; } = name;
    public XmlNode? Parent { get; } = parent;
    public XmlNode? First { get; private set; }
    public XmlNode? Next { get; private set; }
    public XmlNode? Previous { get; private set; }

    /// <summary>The text of an element that holds nothing else.</summary>
    public string Text { get; set; } = "";

    /// <summary>Whether words stand between its elements, as in a paragraph with a word in bold.</summary>
    public bool IsMixed => _hasWords && !_hasParts;

    private bool _hasWords, _hasParts, _hasNames; // _hasNames: an element in it is there for more than its look

    /// <summary>Whether there is a space or a line end between it and what comes next.</summary>
    public bool HasSpace { get; private set; }

    public (string Name, string Value)[] Attributes { get; init; } = [];

    public bool IsLeaf => First is null;

    public void Add(XmlNode child)
    {
        if (_last is null) First = child; else (_last.Next, child.Previous) = (child, _last);
        _last = child;
        _hasNames |= !child.IsLook;
    }

    /// <summary>To be called when it ends. One that holds several elements and no words of its own is more than a word set in another way, and what stands around it, however far out, is then no paragraph.</summary>
    public void Close()
    {
        if (_hasParts || !_hasWords && First is not null && First != _last && (_hasNames || !IsLook && Name != "a")) Parent?._hasParts = true;
    }

    /// <summary>Whether its name says no more than how the words in it look, as in many formats for texts.</summary>
    public bool IsLook => Name is "" or "b" or "i" or "u" or "s" or "em" or "strong" or "sub" or "sup" or "tt" or "span" or "hi" or "r" or "t";

    /// <summary>Takes the text that was read since the last element in it began or ended.</summary>
    public void Take(StringBuilder text, bool isEnd)
    {
        if (text.Length == 0) return;
        if (isEnd && _last is null) Text = text.ToString();
        else if (!Blank(text))
        {
            _hasWords = true;
            Add(new("", this) { Text = text.ToString() });
        }
        else _last?.HasSpace = true;
        text.Clear();
    }

    private static bool Blank(StringBuilder text)
    {
        foreach (var piece in text.GetChunks()) if (!piece.Span.IsWhiteSpace()) return false;
        return true;
    }
}

/// <summary>Reads an XML file into <see cref="XmlNode"/>s. Nothing is fetched from outside, and entities that a file defines itself are not filled in.</summary>
internal static class XmlTree
{
    /// <summary>How deep elements may lie: what writes the tree calls itself for every level.</summary>
    private const int MostDepth = 200;

    private const string Schemas = "http://www.w3.org/2001/XMLSchema-instance";

    /// <summary>An electronic signature that is being gone through. What it says of itself is no part of the text, but the thing that was signed may lie inside of it, in an element Object.</summary>
    private sealed class Signature(int depth)
    {
        public int Depth { get; } = depth;
        public int Object { get; set; } = -1; // how deep the object lies that is open
        public int Content { get; set; } = -1; // the same of an element in it that was signed
        public StringBuilder Text { get; } = new(); // of the object itself
    }

    /// <summary>The outermost element, or null when there is none, and what the signatures in the file say. A signature around the text gives way to what is in it.</summary>
    public static XmlNode? Read(ReadOnlyMemory<byte> data, ReadContext context, out List<SignatureClaim> claims)
    {
        XmlNode? root = null, open = null, around = null;
        var signatures = new XmlSignatures(context);
        var signed = new Stack<Signature>();
        var text = new StringBuilder(); // of the open element, since the last one in it began or ended
        try
        {
            using var xml = XmlSource.Open(new Pdf.ReadOnlyMemoryStream(data), context, DtdProcessing.Ignore, true, out var source);
            var skipped = int.MaxValue; // the depth of an element that is gone over
            while (true)
            {
                context.Work();
                source.Step();
                if (!xml.Read()) break;
                if (xml.Depth > XmlSource.MostDepth) throw new ReadStopped(ReadRejection.TooLarge, $"Elements of the document are nested deeper than {XmlSource.MostDepth} levels.");
                if (xml.Depth > skipped) continue;
                var isOver = xml.Depth == skipped && xml.NodeType == XmlNodeType.EndElement;
                skipped = int.MaxValue;
                if (isOver) continue;
                if (signed.TryPeek(out var signature) && signature.Content < 0 && !Holds(signature, xml, context))
                {
                    signatures.Take(xml);
                    if (xml.NodeType != XmlNodeType.EndElement) continue;
                    if (xml.Depth == signature.Object)
                    {
                        signature.Object = -1;
                        if (signature.Text.ToString() is var own && !string.IsNullOrWhiteSpace(own)) open!.Add(new("Object", open) { Text = own });
                        signature.Text.Clear();
                    }
                    else if (xml.Depth == signature.Depth) signed.Pop();
                    continue;
                }
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        open?.Take(text, false);
                        if (Leaves(xml, context))
                        {
                            if (!xml.IsEmptyElement) skipped = xml.Depth;
                            break;
                        }
                        context.Held(96);
                        var isEmpty = xml.IsEmptyElement;
                        if (XmlSignatures.IsSignature(xml))
                        {
                            signatures.Take(xml);
                            if (!isEmpty) signed.Push(new(xml.Depth));
                            if (root is null) root = open = around = new(xml.LocalName, null);
                            break;
                        }
                        if (signature is { Content: < 0 } && !isEmpty) signature.Content = xml.Depth;
                        var node = new XmlNode(xml.LocalName, open) { Attributes = Attributes(xml, context) };
                        open?.Add(node);
                        root ??= node;
                        if (!isEmpty) open = node;
                        break;
                    case XmlNodeType.EndElement when open is not null:
                        open.Take(text, true);
                        open.Close();
                        open = open.Parent;
                        if (signature?.Content == xml.Depth) signature.Content = -1;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when open is not null:
                        var value = xml.Value;
                        context.Held(value.Length * 2L);
                        text.Append(value);
                        break;
                }
            }
        }
        catch (Exception e) when (e is XmlException or InvalidDataException)
        {
            context.Warn(WarningKind.Damaged, "The file is not valid XML; what comes after the damaged place is missing.");
        }
        for (; open is not null; open = open.Parent) open.Take(text, true);
        claims = signatures.Claims().ConvertAll(c => c.Claim);
        if (around is null) return root;
        if (around.IsLeaf) context.Warn(WarningKind.LeftOut, "The file holds only an electronic signature. What was signed is another file.");
        return around.First is { Next: null } only ? only : around.IsLeaf ? null : around;
    }

    /// <summary>Whether the reader stands at something that was signed and lies in the signature. Goes into the objects of the signature, and takes the text that stands in them as it is.</summary>
    private static bool Holds(Signature signature, XmlReader xml, ReadContext context)
    {
        if (signature.Object < 0)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.Depth == signature.Depth + 1 && xml.LocalName == "Object" && xml.NamespaceURI == XmlSignatures.Space && !xml.IsEmptyElement) signature.Object = xml.Depth;
            return false;
        }
        if (xml.Depth != signature.Object + 1) return false;
        if (xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
        {
            var value = xml.Value;
            context.Held(value.Length * 2L);
            signature.Text.Append(value);
        }
        return xml.NodeType == XmlNodeType.Element && (xml.NamespaceURI != XmlSignatures.Space || XmlSignatures.IsSignature(xml)) && !xml.NamespaceURI.StartsWith("http://uri.etsi.org/", StringComparison.Ordinal);
    }

    /// <summary>Whether the element is one that is left out, with a warning.</summary>
    private static bool Leaves(XmlReader xml, ReadContext context)
    {
        if (xml.Depth >= MostDepth) context.Warn(WarningKind.LeftOut, $"What is nested deeper than {MostDepth} levels was left out.");
        else return false;
        return true;
    }

    private static (string, string)[] Attributes(XmlReader xml, ReadContext context)
    {
        if (!xml.HasAttributes) return [];
        var all = new List<(string, string)>();
        for (var more = xml.MoveToFirstAttribute(); more; more = xml.MoveToNextAttribute())
        {
            context.Work();
            // Where the schema lies and which prefixes are used says nothing about what the file is about.
            if (xml.Prefix == "xmlns" || xml.Name == "xmlns" || xml.NamespaceURI == Schemas || xml.Value.AsSpan().IsWhiteSpace()) continue;
            context.Held(48 + xml.Value.Length * 2L);
            all.Add((xml.LocalName, xml.Value));
        }
        xml.MoveToElement();
        return [.. all];
    }
}
