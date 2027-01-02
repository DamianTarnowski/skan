namespace Skan.Reading;

/// <summary>Ends the reading of a file with a refusal. Never leaves the library.</summary>
internal sealed class ReadStopped(ReadRejection reason, string message) : Exception(message)
{
    public ReadRejection Reason { get; } = reason;

    public static ReadStopped Damaged(string message) => new(ReadRejection.Damaged, message);
    public static ReadStopped Unsupported(string message) => new(ReadRejection.Unsupported, message);
}

/// <summary>What one reading may cost and what it has found. Everything that grows with the file goes through here, so no file can cost more than <see cref="ReadLimits"/> say.</summary>
internal sealed class ReadContext(ReadOptions options, ReadLimits limits, CancellationToken cancellation)
{
    private const int MostWarnings = 1_000, MostHidden = 10_000;

    private HashSet<(WarningKind, string, int?)> _said = [];
    private long _work = limits.MaxWork, _unpacked = limits.MaxUnpackedBytes, _held = limits.MaxUnpackedBytes, _look = 1 << 16;
    private int _characters = limits.MaxCharacters;

    public ReadOptions Options { get; } = options;
    public ReadLimits Limits { get; } = limits;
    public List<Warning> Warnings { get; private set; } = [];
    public List<HiddenText> Hidden { get; private set; } = [];

    /// <summary>How many bytes may still be unpacked. A reader that unpacks asks for no more than this, and counts what it got with <see cref="Unpacked"/>.</summary>
    public long UnpackedLeft => _unpacked;

    /// <summary>The most bytes one packed part may take, so that a single one cannot fill the memory.</summary>
    public int LargestPart => (int)Math.Min(Limits.MaxUnpackedBytes / 4, Array.MaxLength / 2);

    /// <summary>Counts work: call it in every loop whose length the file decides.</summary>
    public void Work(long steps = 1)
    {
        _work -= steps;
        if (_work < 0) throw new ReadStopped(ReadRejection.TooLarge, $"The document takes more than {Limits.MaxWork} steps of work.");
        if ((_look -= steps) > 0) return;
        _look = 1 << 16;
        cancellation.ThrowIfCancellationRequested();
    }

    /// <summary>Counts bytes that came out of something packed.</summary>
    public void Unpacked(long bytes)
    {
        _unpacked -= bytes;
        if (_unpacked < 0) throw new ReadStopped(ReadRejection.TooLarge, $"The document takes more than {Limits.MaxUnpackedBytes} bytes when unpacked.");
        cancellation.ThrowIfCancellationRequested();
    }

    /// <summary>Counts, roughly, the memory of what is made out of the file and kept until the end: objects, tables of widths, maps. A few bytes in a file can stand for a large object.</summary>
    public void Held(long bytes)
    {
        _held -= bytes;
        if (_held < 0) throw new ReadStopped(ReadRejection.TooLarge, $"What the document is made of takes more than {Limits.MaxUnpackedBytes} bytes.");
    }

    /// <summary>
    /// Counts cells that the file writes once and has stand in many places, before any of them is made: a few bytes can ask for a million rows. Such a cell counts for more than it
    /// takes, so that a small file never gets near what a large one may. One whole column of a sheet filled with the same value still passes.
    /// </summary>
    public void Copies(long cells, long characters)
    {
        Held(Math.Min(cells, long.MaxValue / 1000) * 400);
        Characters((int)Math.Min(characters, int.MaxValue));
    }

    /// <summary>Counts characters of the text, also those that are only a copy of others (a shared string used by many cells).</summary>
    public void Characters(int count)
    {
        _characters -= count;
        if (_characters < 0) throw new ReadStopped(ReadRejection.TooLarge, $"The text has more than {Limits.MaxCharacters} characters.");
    }

    /// <summary>Turns away a document with too many pages, slides or sheets to read.</summary>
    public void Pages(int count)
    {
        var read = Math.Min(count, Options.LastPage ?? int.MaxValue) - Options.FirstPage + 1;
        if (read > Limits.MaxPages) throw new ReadStopped(ReadRejection.TooLarge, $"{read} pages are over the limit of {Limits.MaxPages}.");
    }

    /// <summary>Notes something about the document, once however often it happens. The message must not quote the file.</summary>
    public void Warn(WarningKind kind, string message, int? page = null)
    {
        if (Warnings.Count < MostWarnings && _said.Add((kind, message, page))) Warnings.Add(new(kind, message) { Page = page });
    }

    /// <summary>How often something was hidden so far, for readers that ask whether a stretch of the file held anything at all.</summary>
    public int TimesHidden { get; private set; }

    /// <summary>Notes text that people would not see. The caller leaves it out of the blocks unless <see cref="KeepHidden"/>.</summary>
    public void Hide(string text, HiddenReason reason, int? page = null, Bounds? bounds = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        TimesHidden++;
        if (Hidden.Count < MostHidden) Hidden.Add(new(text, reason) { Page = page, Bounds = bounds });
        Warn(WarningKind.HiddenText, "There is text that people looking at the document would not see.", page);
    }

    /// <summary>
    /// Reads a document that lies in this one, with the same limits, so that documents in documents cost no more than one. It gets its own warnings and its own hidden text.
    /// The warnings are also said of the whole file, once each.
    /// </summary>
    public Document Inside(Func<Document> read)
    {
        var (said, warnings, hidden) = (_said, Warnings, Hidden);
        (_said, Warnings, Hidden) = ([], [], []);
        Document document;
        try
        {
            document = read() with { Warnings = Warnings, Hidden = Hidden };
        }
        finally
        {
            (_said, Warnings, Hidden) = (said, warnings, hidden);
        }
        foreach (var warning in document.Warnings) Warn(warning.Kind, warning.Message, warning.Page);
        return document;
    }

    /// <summary>Set when something had to be decrypted, with a password or without one.</summary>
    public bool WasEncrypted { get; set; }

    public bool KeepHidden => Options.HiddenText == HiddenTextMode.Keep;
}
