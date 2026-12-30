using Skan.Reading;

namespace Skan.Pdf;

internal static class PdfReader
{
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => throw ReadStopped.Unsupported("Not read yet.");
}
