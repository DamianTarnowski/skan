using Skan.Reading;

namespace Skan.Office;

internal static class XlsxReader
{
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => throw ReadStopped.Unsupported("Not read yet.");
}
