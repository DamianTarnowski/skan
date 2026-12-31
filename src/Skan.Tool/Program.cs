using Skan.Tool;
using Skan.Tool.Mcp;

return await Commands.RunAsync(args);

namespace Skan.Tool
{
    /// <summary>What the program was asked to do.</summary>
    internal static class Commands
    {
        public const int Good = 0, NotFound = 1, WrongUse = 2, Refused = 3;

        public static async Task<int> RunAsync(string[] args)
        {
            if (args is ["mcp", .. var rest]) return await McpCommand.RunAsync(rest).ConfigureAwait(false);
            if (args is ["compare", .. var two]) return await CompareCommand.RunAsync(two).ConfigureAwait(false);
            using var output = new Output();
            switch (Arguments.Parse(args))
            {
                case { Problem: { } problem }:
                    output.Say($"{problem} Try: skan --help");
                    return WrongUse;
                case { Help: true }:
                    output.Write(Arguments.HelpText);
                    return Good;
                case { Version: true }:
                    output.Write(AppVersion.Text + "\n");
                    return Good;
                case { Take.Count: > 0 } arguments:
                    return await TakeCommand.RunAsync(arguments, output).ConfigureAwait(false);
                case var arguments:
                    return await ReadCommand.RunAsync(arguments, output).ConfigureAwait(false);
            }
        }
    }
}
