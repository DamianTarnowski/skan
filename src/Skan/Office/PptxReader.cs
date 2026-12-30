using Skan.Reading;

namespace Skan.Office;

internal static class PptxReader
{
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => throw ReadStopped.Unsupported("Not read yet.");
}
