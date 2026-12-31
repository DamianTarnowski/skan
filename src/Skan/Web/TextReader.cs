using Skan.Reading;

namespace Skan.Web;

/// <summary>Reads plain text and Markdown.</summary>
internal static class TextReader
{
    public static Document Read(ReadOnlyMemory<byte> data, ReadContext context)
    {
        var text = Charsets.Decode(data.Span, context.Options.Charset);
        var blocks = new List<Block>();
        if (Path.GetExtension(context.Options.FileName)?.ToLowerInvariant() is ".md" or ".markdown" or ".mdown" or ".mkd") new MarkdownText(text, blocks, context).Read();
        else Paragraphs(text, blocks, context);
        return new Document { Format = DocumentFormat.Text, Blocks = blocks, Info = new() { Title = blocks.OfType<Heading>().FirstOrDefault(h => h.Level == 1)?.Text } };
    }

    /// <summary>Paragraphs are parted by empty lines; the line breaks inside them are the author's.</summary>
    private static void Paragraphs(ReadOnlySpan<char> text, List<Block> to, ReadContext context)
    {
        var lines = new Lines(text);
        int start = -1, end = 0;
        while (lines.Next(out var line))
        {
            context.Work();
            if (!line.IsWhiteSpace())
            {
                if (start < 0) start = lines.Start;
                end = lines.Start + line.Length;
                if (!line.Contains('\f')) continue;
            }
            Flush(text);
        }
        Flush(text);

        void Flush(ReadOnlySpan<char> all)
        {
            if (start < 0) return;
            var paragraph = all[start..end].TrimEnd().ToString().Replace("\f", "").ReplaceLineEndings("\n");
            start = -1;
            context.Characters(paragraph.Length);
            to.Add(new Paragraph(paragraph));
        }
    }
}

/// <summary>Goes through the lines of a text, whatever ends them.</summary>
internal ref struct Lines(ReadOnlySpan<char> text)
{
    private readonly ReadOnlySpan<char> _text = text;
    private int _next;

    /// <summary>Where the last line begins.</summary>
    public int Start { get; private set; }

    public bool Next(out ReadOnlySpan<char> line)
    {
        line = default;
        if (_next >= _text.Length) return false;
        Start = _next;
        var rest = _text[_next..];
        var end = rest.IndexOfAny('\n', '\r');
        line = end < 0 ? rest : rest[..end];
        _next = end < 0 ? _text.Length : _next + end + (rest[end] == '\r' && end + 1 < rest.Length && rest[end + 1] == '\n' ? 2 : 1);
        return true;
    }
}
