namespace Skan.DataIngestion;

/// <summary>A file was turned away. Skan itself answers with <see cref="ReadResult.Rejected"/>; a pipeline of Microsoft.Extensions.DataIngestion expects an exception.</summary>
/// <param name="reason">Why, for the program.</param>
/// <param name="message">Why, for the log and for a person. Holds nothing from the file.</param>
public sealed class DocumentRejectedException(ReadRejection reason, string message) : Exception(message)
{
    /// <summary>Why, for the program.</summary>
    public ReadRejection Reason { get; } = reason;
}
