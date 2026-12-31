using System.Globalization;
using System.Text;
using System.Xml;
using Skan.Reading;

namespace Skan.Office;

/// <summary>
/// A part of a package read as XML, once, from its start to its end, so that a large one never lies in memory as a whole. A loop over the children of an element looks like this:
/// <code>for (var at = xml.Enter(); xml.Next(at);) switch (xml.Name) { ... }</code>
/// The body may read a child, a part of it or nothing: Next goes over what is left. Names are compared without their namespaces, which differ between the dialects of one format.
/// Where the XML is broken, or nested too deep, the text ends with a warning and what was read before it stays.
/// </summary>
internal sealed class XmlPart : IDisposable
{
    /// <summary>How deep elements may lie. The readers call themselves once or twice for every level, so this is what keeps the stack whole.</summary>
    private const int MostDepth = 256;

    private readonly ReadContext _context;
    private readonly XmlReader _xml;
    private readonly XmlSource _source;
    private readonly char[] _buffer = new char[1024];
    private bool _broken;

    public XmlPart(Stream stream, ReadContext context)
    {
        _context = context;
        // No DTD and nothing fetched from outside: a document from a stranger does not get to name files of ours. The first bytes are read right here, to tell the encoding.
        try { _xml = XmlSource.Open(stream, context, DtdProcessing.Ignore, true, out _source); }
        catch (Exception e) when (e is XmlException or InvalidDataException)
        {
            stream.Dispose();
            _xml = XmlSource.Open(Stream.Null, context, DtdProcessing.Ignore, true, out _source);
            Break();
        }
    }

    /// <summary>Name of the element, without its prefix.</summary>
    public string Name => _xml.LocalName;

    /// <summary>Whether the last <see cref="NextNode"/> stopped at text and not at an element.</summary>
    public bool AtText { get; private set; }

    /// <summary>Value of an attribute without a prefix, or of whatever prefix when there is none such.</summary>
    public string? this[string name]
    {
        get
        {
            if (!_xml.HasAttributes) return null;
            string? value = null;
            for (var more = _xml.MoveToFirstAttribute(); more; more = _xml.MoveToNextAttribute())
            {
                if (_xml.LocalName != name || _xml.Prefix == "xmlns") continue;
                value = _xml.Value;
                if (_xml.Prefix.Length == 0) break;
            }
            _xml.MoveToElement();
            return value;
        }
    }

    /// <summary>Value of an attribute that must have a prefix, as r:id beside id.</summary>
    public string? Prefixed(string name)
    {
        string? value = null;
        for (var more = _xml.MoveToFirstAttribute(); more && value is null; more = _xml.MoveToNextAttribute())
            if (_xml.LocalName == name && _xml.Prefix is not ("" or "xmlns")) value = _xml.Value;
        _xml.MoveToElement();
        return value;
    }

    /// <summary>Three attributes at once, for elements of which there are millions.</summary>
    public (string?, string?, string?) Three(string first, string second, string third)
    {
        string? a = null, b = null, c = null;
        for (var more = _xml.MoveToFirstAttribute(); more; more = _xml.MoveToNextAttribute())
            if (_xml.Prefix.Length > 0) continue; // none that is asked for has one, but xmlns:r looks like r
            else if (_xml.LocalName == first) a = _xml.Value;
            else if (_xml.LocalName == second) b = _xml.Value;
            else if (_xml.LocalName == third) c = _xml.Value;
        _xml.MoveToElement();
        return (a, b, c);
    }

    /// <summary>As many attributes as there are names, for elements that would otherwise be asked for each on its own.</summary>
    public void Many(ReadOnlySpan<string> names, Span<string?> values)
    {
        for (var more = _xml.MoveToFirstAttribute(); more; more = _xml.MoveToNextAttribute())
            if (names.IndexOf(_xml.LocalName) is >= 0 and var at) values[at] = _xml.Value;
        _xml.MoveToElement();
    }

    public int? Int(string name) => int.TryParse(this[name], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>A place or a size, which may be longer than an int: what is far outside of a slide must not fall back to its corner.</summary>
    public long? Long(string name) => long.TryParse(this[name], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>The attribute "val", in which most properties of Office keep their value.</summary>
    public string? Val => this["val"];

    /// <summary>A property that is on when it is there and does not say otherwise.</summary>
    public bool On => Val is not ("0" or "false" or "off" or "none");

    public bool Is(string name) => this[name] is "1" or "true" or "on";

    /// <summary>Goes to the outermost element; false when there is none.</summary>
    public bool Root()
    {
        while (Move()) if (_xml.NodeType == XmlNodeType.Element) return true;
        return false;
    }

    /// <summary>Starts a loop over the children of this element.</summary>
    public int Enter()
    {
        // An element whose text was taken already leaves the reader at its end, and there is nothing in it any more.
        if (_xml.IsEmptyElement || _xml.NodeType != XmlNodeType.Element || _broken) return -1;
        if (_xml.Depth < MostDepth) return _xml.Depth;
        _context.Warn(WarningKind.LeftOut, $"What is nested deeper than {MostDepth} levels was left out.");
        return -1;
    }

    /// <summary>Goes to the next child element; false when there is none left.</summary>
    public bool Next(int parent)
    {
        while (parent >= 0 && Move())
        {
            if (_xml.Depth <= parent) return false;
            if (_xml.Depth == parent + 1 && _xml.NodeType == XmlNodeType.Element) return true;
        }
        return false;
    }

    /// <summary>Goes to the next child that is an element or a text, for formats that mix them.</summary>
    public bool NextNode(int parent)
    {
        while (parent >= 0 && Move())
        {
            if (_xml.Depth <= parent) return false;
            if (_xml.Depth != parent + 1) continue;
            AtText = IsText;
            if (AtText || _xml.NodeType == XmlNodeType.Element) return true;
        }
        return false;
    }

    private bool IsText => _xml.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace or XmlNodeType.CDATA;

    /// <summary>Appends the text of this element and of everything in it, or the text the reader stands at. Text that is not counted yet, because it may be used many times or never, still may not fill the memory.</summary>
    public void CopyText(StringBuilder to, bool count = true)
    {
        if (IsText) { Copy(to, count); return; }
        if (_xml.IsEmptyElement || _broken) return;
        var depth = _xml.Depth;
        while (Move() && _xml.Depth > depth) if (IsText) Copy(to, count);
    }

    // Piece by piece, so that a text of a hundred million characters is turned away before it takes the memory.
    private void Copy(StringBuilder to, bool count)
    {
        try
        {
            for (int n; (n = _xml.ReadValueChunk(_buffer, 0, _buffer.Length)) > 0; to.Append(_buffer, 0, n))
                if (count) _context.Characters(n);
                else if (to.Length + n > _context.LargestPart) throw new ReadStopped(ReadRejection.TooLarge, $"A text of the document has more than {_context.LargestPart} characters.");
        }
        catch (Exception e) when (e is XmlException or InvalidDataException) { Break(); }
    }

    /// <summary>The text of an element that holds a short value; null when it is empty.</summary>
    public string? Value()
    {
        var text = new StringBuilder();
        CopyText(text);
        return text.ToString().Trim() is { Length: > 0 } value ? value : null;
    }

    /// <summary>The text of an element that holds a short value, without making a string of it. Good until the next reading.</summary>
    public ReadOnlySpan<char> Short()
    {
        if (_xml.IsEmptyElement || _broken) return [];
        var depth = _xml.Depth;
        var length = 0;
        while (Move() && _xml.Depth > depth)
        {
            if (!IsText) continue;
            try
            {
                for (int n; (n = _xml.ReadValueChunk(_buffer, length, _buffer.Length - length)) > 0;)
                {
                    length += n;
                    if (length < _buffer.Length) continue;
                    var all = new StringBuilder().Append(_buffer, 0, length);
                    Copy(all, true);
                    while (Move() && _xml.Depth > depth) if (IsText) Copy(all, true);
                    return all.ToString();
                }
            }
            catch (Exception e) when (e is XmlException or InvalidDataException) { Break(); }
        }
        return _buffer.AsSpan(0, length);
    }

    /// <summary>Counts work done with what was read.</summary>
    public void Work(long steps) => _context.Work(steps);

    private bool Move()
    {
        if (_broken) return false;
        _context.Work();
        _source.Step();
        try
        {
            if (!_xml.Read()) return false;
            if (_xml.Depth <= XmlSource.MostDepth) return true;
            _broken = true;
            _context.Warn(WarningKind.LeftOut, $"The rest of a part was left out, because something in it is nested deeper than {XmlSource.MostDepth} levels.");
            return false;
        }
        catch (Exception e) when (e is XmlException or InvalidDataException)
        {
            Break();
            return false;
        }
    }

    private void Break()
    {
        _broken = true;
        _context.Warn(WarningKind.Damaged, "A part of the file is not valid XML; what comes after the damaged place is missing.");
    }

    public void Dispose() => _xml.Dispose();
}
