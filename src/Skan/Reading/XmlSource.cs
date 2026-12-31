using System.Xml;

namespace Skan.Reading;

/// <summary>
/// The bytes an <see cref="XmlReader"/> reads. The reader has no limits for the size of an element, and keeps all its attributes and all names it ever met in memory: a file of a megabyte
/// may unpack to one element with twenty million attributes, which take gigabytes before the reader gives back a word. So what it takes for one step is watched here.
/// </summary>
internal sealed class XmlSource(Stream inner) : Stream
{
    /// <summary>How deep elements may lie before the reading ends. The reader keeps something for every level, also of those that nobody asks for.</summary>
    public const int MostDepth = 1 << 18;

    /// <summary>Every attribute has a sign of equality; no element has so many. In UTF-16 other letters hold the same byte, but not in such numbers without a step.</summary>
    private const int MostSigns = 1 << 18;

    private int _signs;

    /// <summary>A reader that fetches nothing from outside, and this source, which has to be told of every step.</summary>
    public static XmlReader Open(Stream stream, ReadContext context, DtdProcessing dtd, bool close, out XmlSource source)
    {
        source = new(stream);
        return XmlReader.Create(source, new() { DtdProcessing = dtd, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true, CloseInput = close, NameTable = new Names(context) });
    }

    /// <summary>Call it before every step of the reader.</summary>
    public void Step() => _signs = 0;

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        if ((_signs += buffer[..read].Count((byte)'=')) > MostSigns) throw new ReadStopped(ReadRejection.TooLarge, $"An element of the document has more than {MostSigns} attributes.");
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>The names of elements, attributes and namespaces, each kept once. A real part has a few hundred.</summary>
    private sealed class Names(ReadContext context) : NameTable
    {
        private int _free = 250_000; // bytes

        public override string Add(char[] key, int start, int len)
        {
            if (Get(key, start, len) is { } known) return known;
            Count(len);
            return base.Add(key, start, len);
        }

        public override string Add(string key)
        {
            if (Get(key) is { } known) return known;
            Count(key.Length);
            return base.Add(key);
        }

        private void Count(int length)
        {
            var size = 100 + length * 2;
            if (_free >= size) _free -= size; else context.Held(size);
        }
    }
}
