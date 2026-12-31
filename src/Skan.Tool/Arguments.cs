using System.Globalization;

namespace Skan.Tool;

/// <summary>What to write.</summary>
internal enum Shape { Markdown, Text, Json, Chunks, Hidden, Matches, Values, Records }

/// <summary>The command line, understood.</summary>
internal sealed record Arguments
{
    public string? Path { get; private init; }
    public Shape Shape { get; private init; }
    public bool AsJson { get; private init; }
    public int FirstPage { get; private init; } = 1;
    public int? LastPage { get; private init; }
    public string? Password { get; private init; }
    public string? AttachmentsTo { get; private init; }
    public string? Quote { get; private init; }
    public bool IgnoreCase { get; private init; }
    public bool Changes { get; private init; }
    public int MaxTokens { get; private init; } = 512;
    public int Overlap { get; private init; }
    public bool PageMarkers { get; private init; }
    public bool MailMarkers { get; private init; }
    public bool NoQuoted { get; private init; }
    public bool NoSignatures { get; private init; }
    /// <summary>Pages to take out into a new PDF, in this order; none when the document is to be read.</summary>
    public IReadOnlyList<int> Take { get; private init; } = [];

    public string? OutputPath { get; private init; }
    public bool Help { get; private init; }
    public bool Version { get; private init; }

    /// <summary>The password from the command line or, when there is none, from the environment.</summary>
    public string? PasswordGiven => Password ?? (Environment.GetEnvironmentVariable("SKAN_PASSWORD") is { Length: > 0 } password ? password : null);

    /// <summary>What is wrong with the command line; null when nothing is.</summary>
    public string? Problem { get; private init; }

    public const string HelpText = """
        skan reads a document and writes its text to the standard output, as Markdown unless told otherwise.

          skan <file> [options]        PDF, Word, Excel, PowerPoint, OpenDocument, RTF, EPUB, HTML, CSV, XML, mail, text
          skan - [options]             the same from the standard input
          skan <file.pdf> --take 2,5-7 -o pages.pdf
                                       these pages as a new, small PDF, for example those that need OCR
          skan compare <older> <newer> what changed between two versions; skan compare --help says more
          skan mcp [--root <folder>]   an MCP server for AI assistants, over standard input and output

        What to write
          --text                 plain text
          --json                 the whole document with its structure and places; with --find and --find-value, the places found
          --chunks               pieces for a search index, one JSON object in a line
          --find "<quotation>"   where a quotation stands: page, and rectangles in points from its top left corner
          --find-value <value>   where a number (1234.56, however it is printed) or a date (2026-12-31) stands
          --records              the rows of the tables with the names of their columns, one JSON object for each table
          --hidden               text in the file that people would not see

        How
          --pages 1-5            only these pages, slides or sheets (3, 3-7, 3-)
          --password <password>  for an encrypted file; or set SKAN_PASSWORD, which other users of the machine cannot see
          --changes              with Markdown: tracked changes and comments at their places, with who and when
          --page-markers         with Markdown and --chunks: a comment where each page starts
          --mail-markers         with Markdown: a comment where quoted or forwarded mails, a signature and new text start in a mail; with --chunks: on top of each that is not new text
          --no-quoted            with Markdown, --text and --chunks: without older mails that a mail quotes; forwarded ones stay
          --no-signatures        the same without the signatures of mails
          --max-tokens <n>       with --chunks: the most tokens in one (512), counted by an estimate
          --overlap <n>          with --chunks: tokens repeated from the one before (0)
          --ignore-case          with --find
          --attachments <folder> also saves the files inside the document there, never over an existing file
          -o, --output <file>    writes there instead of the standard output; a text replaces a file that exists, --take never does
          --help, --version

        The output is UTF-8. Warnings go to the standard error.
        It ends with 0 when the document was read, 1 when --find or --find-value found nothing, 2 when the command was wrong or a file could not be opened, 3 when the document was refused.

        """;

    public static Arguments Parse(ReadOnlySpan<string> args)
    {
        var made = new Arguments();
        Shape? shape = null;
        var optionsEnded = false;
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (optionsEnded || name == "-" || !name.StartsWith('-'))
            {
                if (made.Path is not null) return Wrong("Only one file can be read at a time.");
                if (name.Length == 0) return Wrong("The name of the file is empty.");
                made = made with { Path = name };
                continue;
            }
            string? value = null;
            if (name.StartsWith("--", StringComparison.Ordinal) && name.IndexOf('=') is var sign and > 0) (name, value) = (name[..sign], name[(sign + 1)..]);
            if (name is "--pages" or "--password" or "--find" or "--find-value" or "--max-tokens" or "--overlap" or "--attachments" or "--take" or "--output" or "-o")
            {
                if (value is null && ++i < args.Length) value = args[i];
                if (string.IsNullOrEmpty(value)) return Wrong($"{name} needs a value.");
            }
            else if (value is not null) return Wrong($"{name} takes no value.");
            switch (name)
            {
                case "--": optionsEnded = true; break;
                case "--help" or "-h" or "-?": return new() { Help = true };
                case "--version": return new() { Version = true };
                case "--text" when shape is null: shape = Shape.Text; break;
                case "--chunks" when shape is null: shape = Shape.Chunks; break;
                case "--hidden" when shape is null: shape = Shape.Hidden; break;
                case "--find" when shape is null: (shape, made) = (Shape.Matches, made with { Quote = value }); break;
                case "--find-value" when shape is null: (shape, made) = (Shape.Values, made with { Quote = value }); break;
                case "--records" when shape is null: shape = Shape.Records; break;
                case "--text" or "--chunks" or "--hidden" or "--find" or "--find-value" or "--records": return Wrong("Choose one of --text, --chunks, --records, --find, --find-value and --hidden.");
                case "--changes": made = made with { Changes = true }; break;
                case "--json": made = made with { AsJson = true }; break;
                case "--ignore-case": made = made with { IgnoreCase = true }; break;
                case "--page-markers": made = made with { PageMarkers = true }; break;
                case "--mail-markers": made = made with { MailMarkers = true }; break;
                case "--no-quoted": made = made with { NoQuoted = true }; break;
                case "--no-signatures": made = made with { NoSignatures = true }; break;
                case "--password": made = made with { Password = value }; break;
                case "--attachments": made = made with { AttachmentsTo = value }; break;
                case "--output" or "-o": made = made with { OutputPath = value }; break;
                case "--take":
                    if (!Chosen(value!, out var chosen)) return Wrong($"--take takes pages such as 2,5-7, at most {ReadLimits.Default.MaxPages} of them.");
                    made = made with { Take = chosen };
                    break;
                case "--pages":
                    if (!Pages(value!, out var first, out var last)) return Wrong("--pages takes one page or a range, such as 3, 3-7 or 3-.");
                    made = made with { FirstPage = first, LastPage = last };
                    break;
                case "--max-tokens" or "--overlap":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || name == "--max-tokens" && number < 1) return Wrong($"{name} takes a number.");
                    made = name == "--overlap" ? made with { Overlap = number } : made with { MaxTokens = number };
                    break;
                default: return Wrong($"There is no option {name}.");
            }
        }
        if (made.Path is null) return args.IsEmpty ? new() { Help = true } : Wrong("Which file? Give its name, or - for the standard input.");
        if (made.Take.Count > 0 && (shape is not null || made.AsJson || made.FirstPage > 1 || made.LastPage is not null || made.AttachmentsTo is not null))
            return Wrong("--take makes a PDF and does not read the text. It goes only with --password and --output.");
        if (made.Overlap > made.MaxTokens / 2) return Wrong("--overlap can be at most half of --max-tokens.");
        if (made.AsJson && shape is Shape.Text) return Wrong("Choose one of --text and --json.");
        if (made.Changes && (shape is not null || made.AsJson)) return Wrong("--changes goes with Markdown. With --json the changes are there anyway.");
        return made with { Shape = shape ?? (made.AsJson ? Shape.Json : Shape.Markdown) };
    }

    private static Arguments Wrong(string problem) => new() { Problem = problem };

    private static bool Chosen(string text, out List<int> pages)
    {
        pages = [];
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!Pages(part, out var first, out var last) || last is null && part.EndsWith('-')) return false;
            var end = last ?? first;
            if (end - first >= ReadLimits.Default.MaxPages - pages.Count) return false;
            for (var page = first; page <= end; page++) pages.Add(page);
        }
        return true;
    }

    private static bool Pages(string text, out int first, out int? last)
    {
        last = null;
        var dash = text.IndexOf('-');
        if (!Number(dash < 0 ? text : text[..dash], out first)) return false;
        if (dash == text.Length - 1) return true;
        if (!Number(text[(dash + 1)..], out var end) || end < first) return false;
        last = end;
        return true;

        static bool Number(string digits, out int number) => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
    }
}
