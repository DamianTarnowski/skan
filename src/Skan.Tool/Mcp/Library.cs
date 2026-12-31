using System.Globalization;
using System.Runtime.CompilerServices;

namespace Skan.Tool.Mcp;

/// <summary>Reads documents and keeps the last few, because an assistant reads one in parts and asks about it several times.</summary>
internal sealed class Library(Folders folders)
{
    private const int MostKept = 3, DeepestAttachment = 5;
    private const string CannotOpen = "The file cannot be opened. It may be in use, or this program may have no right to read it.";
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
            var (source, wrong) = await OpenAsync(real, attachment, password, cancel).ConfigureAwait(false);
            if (source is null) return (null, wrong);
            var result = await source(new() { Password = password }).ConfigureAwait(false);
            if (result is not ReadResult.Done { Document: var document }) return (null, Refusal(result));
            if (file.Length <= LargestKept) Keep(key, document);
            return (document, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, CannotOpen);
        }
    }

    /// <summary>
    /// Reads some pages with the bytes of their pictures, one page at a time, so that no more is unpacked than the caller goes on to ask for. These are not kept: a scanned book is large.
    /// </summary>
    public async IAsyncEnumerable<(int Page, Document? Document, string? Problem)> PicturesAsync(string path, string? attachment, string? password, IEnumerable<int> pages, [EnumeratorCancellation] CancellationToken cancel)
    {
        Source? source = null;
        foreach (var page in pages)
        {
            Document? document = null;
            string? problem;
            try
            {
                if (folders.Find(path, out problem) is { } real)
                {
                    if (source is null) (source, problem) = await OpenAsync(real, attachment, password, cancel).ConfigureAwait(false);
                    if (source is not null)
                    {
                        var result = await source(new() { Password = password, FirstPage = page, LastPage = page, PictureData = true, Words = false }).ConfigureAwait(false);
                        document = (result as ReadResult.Done)?.Document;
                        if (document is null) problem = Refusal(result);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = CannotOpen;
            }
            yield return (page, document, problem);
        }
    }

    /// <summary>Reads the document as often as it is asked, each time in another way.</summary>
    private delegate Task<ReadResult> Source(ReadOptions options);

    private static async Task<(Source? Source, string? Problem)> OpenAsync(string real, string? attachment, string? password, CancellationToken cancel)
    {
        Source source = options => Document.ReadFileAsync(real, options, null, cancel);
        var steps = attachment?.Split('/') ?? [];
        if (steps.Length > DeepestAttachment) return (null, $"Attachments are followed at most {DeepestAttachment} deep.");
        foreach (var step in steps)
        {
            var result = await source(new() { Password = password }).ConfigureAwait(false);
            if (result is not ReadResult.Done { Document: var outer }) return (null, Refusal(result));
            if (!int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1 || number > outer.Attachments.Count)
                return (null, $"There is no such attachment. The document has {outer.Attachments.Count}; list_attachments gives their numbers.");
            var inside = outer.Attachments[number - 1];
            source = options => Task.FromResult(inside.Read(options, null, cancel));
        }
        return (source, null);
    }

    private static string Refusal(ReadResult result)
    {
        var rejected = (ReadResult.Rejected)result;
        return rejected.Reason == ReadRejection.Password ? $"{rejected.Message} Ask the user for the password and pass it as \"password\"." : rejected.Message;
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
