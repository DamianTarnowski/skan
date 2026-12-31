namespace Skan.Tool.Mcp;

/// <summary>Starts the server: <c>skan mcp --root folder</c>.</summary>
internal static class McpCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        using var output = new Output();
        var roots = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--help" or "-h")
            {
                output.Write(HelpText);
                return Commands.Good;
            }
            var value = args[i].StartsWith("--root=", StringComparison.Ordinal) ? args[i][7..] : args[i] == "--root" && i + 1 < args.Length ? args[++i] : null;
            if (string.IsNullOrEmpty(value))
            {
                output.Say($"skan mcp takes only --root <folder>, once or more. Try: skan mcp --help");
                return Commands.WrongUse;
            }
            roots.Add(value);
        }
        Folders folders;
        try
        {
            folders = new(roots.Count > 0 ? roots : [Environment.CurrentDirectory]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            output.Say(e.Message);
            return Commands.WrongUse;
        }
        using var input = Console.OpenStandardInput();
        using var answers = Console.OpenStandardOutput();
        // Nothing but messages of the protocol may reach the standard output.
        Console.SetOut(TextWriter.Null);
        await new McpServer(new Tools(folders), folders, output.Say).RunAsync(input, answers).ConfigureAwait(false);
        return Commands.Good;
    }

    private const string HelpText = """
        skan mcp is a server of the Model Context Protocol over standard input and output. An AI assistant starts it and reads documents with it.

          skan mcp [--root <folder>]...

        It reads only files in the given folders, or in the current one when none is given. It writes nothing and does not use the network.
        In the settings of the assistant:

          { "mcpServers": { "skan": { "command": "dnx", "args": ["-y", "Skan.Tool", "mcp", "--root", "/path/to/documents"] } } }

        """;
}
