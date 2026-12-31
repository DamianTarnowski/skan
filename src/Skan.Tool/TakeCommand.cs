namespace Skan.Tool;

/// <summary>Takes pages out of a PDF into a new one.</summary>
internal static class TakeCommand
{
    public static async Task<int> RunAsync(Arguments arguments, Output output)
    {
        if (arguments.OutputPath is null && !Console.IsOutputRedirected)
        {
            output.Say("A PDF cannot be shown in a terminal. Say where to write it: -o pages.pdf");
            return Commands.WrongUse;
        }
        try
        {
            using var input = arguments.Path == "-" ? Console.OpenStandardInput() : new FileStream(arguments.Path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var result = PdfPages.Take(await BytesAsync(input).ConfigureAwait(false), arguments.Take, arguments.PasswordGiven);
            if (result is not PagesResult.Done { Data: var pdf })
            {
                output.Say(((PagesResult.Rejected)result).Message);
                return Commands.Refused;
            }
            if (arguments.OutputPath is not { } path) output.Write(pdf.Span);
            else if (!TryCreate(path, pdf.Span))
            {
                output.Say("There is already a file of this name, and it was left as it is. Choose another name for -o.");
                return Commands.WrongUse;
            }
            return Commands.Good;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException { ParamName: "path" })
        {
            output.Say(e.Message);
            return Commands.WrongUse;
        }
    }

    /// <summary>Writes a file that is not there yet. It may be the very document the pages come from, so nothing is written over.</summary>
    private static bool TryCreate(string path, ReadOnlySpan<byte> data)
    {
        FileStream file;
        try
        {
            file = new(path, FileMode.CreateNew, FileAccess.Write);
        }
        catch (IOException) when (Path.Exists(path))
        {
            return false;
        }
        using (file) file.Write(data);
        return true;
    }

    /// <summary>The whole input, but no more than one byte over what is accepted, which is enough to be turned away.</summary>
    private static async Task<ReadOnlyMemory<byte>> BytesAsync(Stream input)
    {
        var most = ReadLimits.Default.MaxBytes + 1L;
        using var all = new MemoryStream();
        var buffer = new byte[81_920];
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, most - all.Length))).ConfigureAwait(false)) > 0) all.Write(buffer, 0, read);
        return all.GetBuffer().AsMemory(0, (int)all.Length);
    }
}
