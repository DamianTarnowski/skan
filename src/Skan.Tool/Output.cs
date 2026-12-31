using System.Text;

namespace Skan.Tool;

/// <summary>
/// The standard output in UTF-8, whatever the machine is set to. The text of a stranger's document could hold commands for the terminal, which may rename its window or
/// worse, so when a person is looking they are taken out.
/// </summary>
internal sealed class Output : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly bool _toTerminal = !Console.IsOutputRedirected;
    private readonly Encoding? _before;
    private Stream? _stream;

    public Output()
    {
        // A Windows console keeps its encoding after the program ends, so it is put back.
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected && Console.IsErrorRedirected) return;
        try
        {
            _before = Console.OutputEncoding;
            Console.OutputEncoding = Utf8;
        }
        catch (IOException)
        {
            _before = null;
        }
    }

    /// <summary>Writes to a file from now on. It must not exist or it is written over, as with &gt;.</summary>
    public void ToFile(string path) => _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);

    public void Write(string text)
    {
        if (_stream is null && _toTerminal) text = Harmless(text);
        _stream ??= Console.OpenStandardOutput();
        // In parts, because a document may take a hundred megabytes.
        var buffer = new byte[Utf8.GetMaxByteCount(16_384)];
        var encoder = Utf8.GetEncoder();
        for (var at = 0; at < text.Length; at += 16_384)
        {
            var part = text.AsSpan(at, Math.Min(16_384, text.Length - at));
            _stream.Write(buffer, 0, encoder.GetBytes(part, buffer, at + part.Length == text.Length));
        }
        _stream.Flush();
    }

    /// <summary>Bytes that are no text, to the standard output.</summary>
    public void Write(ReadOnlySpan<byte> bytes)
    {
        _stream ??= Console.OpenStandardOutput();
        _stream.Write(bytes);
        _stream.Flush();
    }

    /// <summary>A line for the person, on the standard error.</summary>
    public void Say(string message)
    {
        using var error = Console.OpenStandardError();
        error.Write(Utf8.GetBytes($"skan: {Harmless(message)}\n"));
    }

    /// <summary>Without characters that steer a terminal.</summary>
    public static string Harmless(string text) => text.Any(Steers) ? string.Create(text.Length, text, (to, from) =>
    {
        for (var i = 0; i < to.Length; i++) to[i] = Steers(from[i]) ? '\uFFFD' : from[i];
    }) : text;

    private static bool Steers(char c) => c is < ' ' and not ('\n' or '\t') or >= '\x7F' and < '\xA0';

    public void Dispose()
    {
        _stream?.Dispose();
        if (_before is not null) Console.OutputEncoding = _before;
    }
}
