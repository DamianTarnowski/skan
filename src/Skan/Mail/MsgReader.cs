using Skan.Reading;

namespace Skan.Mail;

internal static class MsgReader
{
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context) => throw ReadStopped.Unsupported("Not read yet.");
}
