using Skan.Reading;

namespace Skan.Web;

internal static class TextReader
{
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => throw ReadStopped.Unsupported("Not read yet.");
}
