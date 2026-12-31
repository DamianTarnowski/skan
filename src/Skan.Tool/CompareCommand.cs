using System.Globalization;

namespace Skan.Tool;

/// <summary>Says what changed between two versions of a document.</summary>
internal static class CompareCommand
{
    private const string HelpText = """
        skan compare says what changed between two versions of a document, also between a Word file and a PDF.

          skan compare <older> <newer> [options]

          --json                 every difference with its place on both sides, as described in docs/compare.md
          --exact                also other quotation marks, dashes, ways to write a number, and numbers in front of paragraphs
          --headers              also what is printed at the top and bottom of the pages
          --comments             also comments
          --max-characters <n>   the most characters to write as Markdown (40000); places where numbers differ go first
          --password <password>  for encrypted files; or set SKAN_PASSWORD, which other users of the machine cannot see
          -o, --output <file>    writes there instead of the standard output, over a file that exists
          --help

        Without --json it writes a line for each changed place: <del> is only in the older document, <ins> only in the newer one.
        It ends with 0 when no difference was found, 1 when there are some, 2 when the command was wrong or a file could not be opened, 3 when a document was refused.
        Warnings say what could not be read, and so was not compared. They go to the standard error.

        """;

    public static async Task<int> RunAsync(string[] args)
    {
        using var output = new Output();
        var files = new List<string>();
        var (options, markdown, asJson, optionsEnded) = (new CompareOptions(), new ComparisonMarkdownOptions(), false, false);
        string? password = null, to = null;
        for (var i = 0; i < args.Length; i++)
        {
            var (name, value) = (args[i], (string?)null);
            if (optionsEnded || !name.StartsWith('-'))
            {
                files.Add(name);
                continue;
            }
            if (name.StartsWith("--", StringComparison.Ordinal) && name.IndexOf('=') is var sign and > 0) (name, value) = (name[..sign], name[(sign + 1)..]);
            if (name is "--max-characters" or "--password" or "--output" or "-o")
            {
                if (value is null && ++i < args.Length) value = args[i];
                if (string.IsNullOrEmpty(value)) return Wrong($"{name} needs a value.");
            }
            else if (value is not null) return Wrong($"{name} takes no value.");
            switch (name)
            {
                case "--": optionsEnded = true; break;
                case "--help" or "-h" or "-?": output.Write(HelpText); return Commands.Good;
                case "--json": asJson = true; break;
                case "--exact": options = options with { Exact = true }; break;
                case "--headers": options = options with { PageHeadersAndFooters = true }; break;
                case "--comments": options = options with { Comments = true }; break;
                case "--password": password = value; break;
                case "--output" or "-o": to = value; break;
                case "--max-characters":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var most) || most < 500) return Wrong("--max-characters takes a number from 500.");
                    markdown = markdown with { MaxCharacters = most };
                    break;
                default: return Wrong($"There is no option {name}.");
            }
        }
        if (files.Count != 2) return Wrong("Give the older and the newer document.");
        password ??= Environment.GetEnvironmentVariable("SKAN_PASSWORD") is { Length: > 0 } secret ? secret : null;
        try
        {
            var documents = new Document[2];
            for (var i = 0; i < 2; i++)
            {
                var which = i == 0 ? "The older document" : "The newer document";
                var result = await Document.ReadFileAsync(files[i], new() { Password = password }).ConfigureAwait(false);
                if (result is not ReadResult.Done { Document: var document })
                {
                    output.Say($"{which}: {((ReadResult.Rejected)result).Message}");
                    return Commands.Refused;
                }
                foreach (var warning in document.Warnings) output.Say($"{which}{(warning.Page is { } page ? $", page {page}" : "")}: {warning.Message}");
                if (document.Changes.Count > 0) output.Say($"{which} holds tracked changes that nobody has accepted yet. It is compared as if all were accepted; \"skan <file> --changes\" shows them.");
                if (document.Hidden.Count > 0) output.Say($"{which} holds text that people would not see. It is not compared; \"skan <file> --hidden\" shows it.");
                documents[i] = document;
            }
            var comparison = DocumentComparison.Compare(documents[0], documents[1], options);
            if (to is not null) output.ToFile(to);
            output.Write(asJson ? comparison.ToJson() + "\n" : comparison.ToMarkdown(markdown));
            return comparison.Differences.Count == 0 ? Commands.Good : Commands.NotFound;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException { ParamName: "path" })
        {
            output.Say(e.Message);
            return Commands.WrongUse;
        }

        int Wrong(string problem)
        {
            output.Say($"{problem} Try: skan compare --help");
            return Commands.WrongUse;
        }
    }
}
