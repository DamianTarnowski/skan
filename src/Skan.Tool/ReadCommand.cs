using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Skan.Tool;

/// <summary>Reads one document and writes what was asked for.</summary>
internal static class ReadCommand
{
    public static async Task<int> RunAsync(Arguments arguments, Output output)
    {
        var options = new ReadOptions
        {
            FirstPage = arguments.FirstPage,
            LastPage = arguments.LastPage,
            Password = arguments.PasswordGiven,
            Words = arguments.Shape is Shape.Json or Shape.Matches or Shape.Values or Shape.Chunks,
        };
        try
        {
            ReadResult result;
            if (arguments.Path == "-")
            {
                using var input = Console.OpenStandardInput();
                result = await Document.ReadAsync(input, options).ConfigureAwait(false);
            }
            else result = await Document.ReadFileAsync(arguments.Path!, options).ConfigureAwait(false);
            if (result is not ReadResult.Done { Document: var document })
            {
                output.Say(((ReadResult.Rejected)result).Message);
                return Commands.Refused;
            }
            foreach (var warning in document.Warnings) output.Say(warning.Page is { } page && !warning.Message.Contains("age ") ? $"Page {page}: {warning.Message}" : warning.Message);
            if (document is { Format: DocumentFormat.Signed, Attachments.Count: > 0 } && arguments is { AttachmentsTo: null, AsJson: false }) output.Say("The file holds others that were signed. Use --attachments to save them.");
            if (arguments.AttachmentsTo is { } folder)
                foreach (var line in AttachmentFiles.Save(document, folder)) output.Say(line);
            if (arguments.OutputPath is { } path) output.ToFile(path);
            return Write(document, arguments, output);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException { ParamName: "path" })
        {
            output.Say(e.Message);
            return Commands.WrongUse;
        }
    }

    private static int Write(Document document, Arguments arguments, Output output)
    {
        var markdown = new MarkdownOptions { PageMarkers = arguments.PageMarkers, MailMarkers = arguments.MailMarkers, QuotedMails = !arguments.NoQuoted, Signatures = !arguments.NoSignatures, Changes = arguments.Changes };
        switch (arguments.Shape)
        {
            case Shape.Text: output.Write(document.ToText(new() { QuotedMails = !arguments.NoQuoted, Signatures = !arguments.NoSignatures })); break;
            case Shape.Json: output.Write(document.ToJson() + "\n"); break;
            case Shape.Chunks:
                foreach (var chunk in document.Chunks(new() { MaxTokens = arguments.MaxTokens, Overlap = arguments.Overlap, Markdown = markdown })) output.Write(Json.Line(w => Json.Write(w, chunk)) + "\n");
                break;
            case Shape.Hidden:
                foreach (var hidden in document.Hidden)
                    output.Write(arguments.AsJson ? Json.Line(w => Json.Write(w, hidden)) + "\n" : $"{(hidden.Page is { } page ? $"page {page}, " : "")}{Json.Name(hidden.Reason)}: {hidden.Text.ReplaceLineEndings(" ")}\n");
                break;
            case Shape.Matches:
                var matches = document.Locate(arguments.Quote!, new() { IgnoreCase = arguments.IgnoreCase });
                foreach (var match in matches) output.Write(arguments.AsJson ? Json.Line(w => Json.Write(w, match)) + "\n" : Described(match));
                if (matches.Count > 0) break;
                output.Say(document.Hidden.Count > 0 && new Document { Format = document.Format, Blocks = [.. document.Hidden.Select(h => new Paragraph(h.Text))] }.Locate(arguments.Quote!, new() { IgnoreCase = arguments.IgnoreCase }).Count > 0
                    ? "The quotation is only in text that people would not see. See --hidden." : "The quotation is not in the document.");
                return Commands.NotFound;
            case Shape.Values:
                if (Checks.Find(document, arguments.Quote!) is not { } places)
                {
                    output.Say(Checks.HowToWrite);
                    return Commands.WrongUse;
                }
                foreach (var place in places) output.Write(arguments.AsJson ? Json.Line(w => Json.Write(w, place)) + "\n" : Described(place));
                if (places.Count > 0) break;
                output.Say("The value is not in the document.");
                return Commands.NotFound;
            case Shape.Records:
                foreach (var (index, table) in document.Blocks.OfType<Table>().Index()) output.Write(Json.Line(w => Checks.Rows(w, document, table, index + 1)) + "\n");
                break;
            default: output.Write(document.ToMarkdown(markdown)); break;
        }
        return Commands.Good;
    }

    private static string Described(QuoteMatch match)
    {
        var to = new StringBuilder();
        if (match.Page is { } page) to.Append(CultureInfo.InvariantCulture, $"page {page}{(match.LastPage is { } last && last != page ? $"-{last}" : "")}, ");
        to.Append(Json.Name(match.Kind)).Append(": ").Append(match.Text.ReplaceLineEndings(" ")).Append('\n');
        foreach (var area in match.Areas)
            to.Append(CultureInfo.InvariantCulture, $"    page {area.Page}: left {area.Bounds.Left:0.#}, top {area.Bounds.Top:0.#}, right {area.Bounds.Right:0.#}, bottom {area.Bounds.Bottom:0.#}\n");
        return to.ToString();
    }
}
