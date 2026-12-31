using System.Runtime.CompilerServices;

namespace Skan.Tests;

internal static class Strict
{
    /// <summary>In tests a mistake in a reader must show up, and not pass for a damaged file.</summary>
    [ModuleInitializer]
    internal static void Set() => Skan.Reading.Readers.Strict = true;

    public static Document Read(byte[] data, ReadOptions? options = null, ReadLimits? limits = null) => Assert.IsType<ReadResult.Done>(Document.Read(data, options, limits)).Document;

    public static ReadRejection Refusal(byte[] data, ReadOptions? options = null, ReadLimits? limits = null) => Assert.IsType<ReadResult.Rejected>(Document.Read(data, options, limits)).Reason;
}
