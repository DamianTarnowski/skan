using System.Globalization;

namespace Skan.Tool.Mcp;

/// <summary>Reads documents and keeps the last few, because an assistant reads one in parts and asks about it several times.</summary>
internal sealed class Library(Folders folders)
{
    private const int MostKept = 3, DeepestAttachment = 5;
    private const long LargestKept = 32 * 1024 * 1024;

    private readonly record struct Key(string Path, long Length, DateTime Changed, string? Password, string? Attachment);

    private readonly LinkedList<(Key Key, Document Document)> _kept = [];
    private readonly Lock _lock = new();

    /// <summary>The document, or the reason there is none.</summary>
    /// <param name="path">Its path, not checked yet.</param>
    /// <param name="attachment">A file inside it: "2" is the second attachment, "2/1" the first one of that.</param>
    /// <param name="password">Password of the file.</param>
    /// <param name="cancel">Stops the reading.</param>
    public async Task<(Document? Document, string? Problem)> ReadAsync(string path, string? attachment, string? password, CancellationToken cancel)
    {
        if (folders.Find(path, out var problem) is not { } real) return (null, problem);
        try
        {
            var file = new FileInfo(real);
            var key = new Key(real, file.Length, file.LastWriteTimeUtc, password, attachment);
            if (Known(key) is { } known) return (known, null);
            var options = new ReadOptions { Password = password };
            var result = await Document.ReadFileAsync(real, options, null, cancel).ConfigureAwait(false);
            var steps = attachment?.Split('/') ?? [];
            if (steps.Length > DeepestAttachment) return (null, $"Attachments are followed at most {DeepestAttachment} deep.");
            foreach (var step in steps)
            {
                if (result is not ReadResult.Done { Document: var outer }) break;
                if (!int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1 || number > outer.Attachments.Count)
                    return (null, $"There is no such attachment. The document has {outer.Attachments.Count}; list_attachments gives their numbers.");
                result = outer.Attachments[number - 1].Read(options, null, cancel);
            }
            if (result is not ReadResult.Done { Document: var document })
            {
                var rejected = (ReadResult.Rejected)result;
                return (null, rejected.Reason == ReadRejection.Password ? $"{rejected.Message} Ask the user for the password and pass it as \"password\"." : rejected.Message);
            }
            if (file.Length <= LargestKept) Keep(key, document);
            return (document, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, "The file cannot be opened. It may be in use, or this program may have no right to read it.");
        }
    }

    private Document? Known(Key key)
    {
        lock (_lock)
        {
            for (var node = _kept.First; node is not null; node = node.Next)
            {
                if (node.Value.Key != key) continue;
                _kept.Remove(node);
                _kept.AddFirst(node);
                return node.Value.Document;
            }
            return null;
        }
    }

    private void Keep(Key key, Document document)
    {
        lock (_lock)
        {
            _kept.AddFirst((key, document));
            if (_kept.Count > MostKept) _kept.RemoveLast();
        }
    }
}
