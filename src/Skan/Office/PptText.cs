using Skan.Reading;

namespace Skan.Office;

/// <summary>A text of a PowerPoint 97–2003 file with what is said about its paragraphs and letters ([MS-PPT], 2.9).</summary>
internal sealed class PptText
{
    public const int Header = 0x0F9F, Letters = 0x0FA0, Narrow = 0x0FA8, Styles = 0x0FA1, SlideNumber = 0x0FD8, DateTime = 0x0FF7, GenericDate = 0x0FF8, HeaderSign = 0x0FF9, FooterSign = 0x0FFA, WrittenDate = 0x1015,
        Action = 0x0FF2, ActionAtom = 0x0FF3, ActionRange = 0x0FDF, MoreStyles = 0x0FAC;

    /// <summary>What a paragraph says about itself; null for what its level says.</summary>
    public readonly record struct Paragraph(int End, int Level, bool? HasBullet);

    /// <summary>Letters that look the same.</summary>
    /// <param name="End">Where they end.</param>
    /// <param name="Look">How they look.</param>
    /// <param name="Colour">Their colour as the file has it: red, green and blue, and above them the number in the scheme of colours.</param>
    /// <param name="More">Which of sixteen groups they belong to; what is said about numbering is tied to those.</param>
    public readonly record struct Run(int End, Look Look, uint? Colour, int More);

    /// <summary>How a paragraph is numbered: the kind, and the first number.</summary>
    public readonly record struct Numbering(int Scheme, int First);

    public int Type { get; init; } = 4;
    public string Text { get; private set; } = "";
    public List<Paragraph> Paragraphs { get; } = [];
    public List<Run> Runs { get; } = [];
    /// <summary>Places where a sign stands for something else: a number of the slide, a date.</summary>
    public List<(int At, int Type)> Signs { get; } = [];
    public List<(int From, int To, uint Link)> Links { get; } = [];
    /// <summary>One for each run; empty when nothing is numbered.</summary>
    public List<Numbering?> Numbers { get; } = [];

    private uint _link;

    /// <summary>A text about which nothing else is known.</summary>
    public static PptText Plain(string text) => new() { Text = text };

    /// <summary>Takes a record that stands behind the header of the text. False when it is none of a text.</summary>
    public void Take(PptFile file, in PptFile.Record record, ReadContext context)
    {
        var body = file.Bytes(record);
        switch (record.Type)
        {
            case Letters or Narrow: Text = file.Text(record, record.Type == Narrow); break;
            case Styles: Read(body, context); break;
            case SlideNumber or DateTime or GenericDate or HeaderSign or FooterSign or WrittenDate:
                context.Held(24);
                Signs.Add((DocFile.I32(body, 0), record.Type));
                break;
            case Action when record.Instance == 0:
                _link = file.Find(record, ActionAtom) is { } atom && file.Bytes(atom) is { Length: >= 9 } action && action[8] == 4 ? DocFile.U32(action, 4) : 0;
                break;
            case ActionRange when record.Instance == 0 && _link != 0:
                context.Held(24);
                Links.Add((DocFile.I32(body, 0), DocFile.I32(body, 4), _link));
                break;
        }
    }

    private void Read(ReadOnlySpan<byte> body, ReadContext context)
    {
        var at = 0;
        // The end of the last paragraph counts as a letter, though it is not written.
        for (long place = 0, all = Text.Length + 1; place < all && at + 10 <= body.Length;)
        {
            context.Held(32);
            place += DocFile.U32(body, at);
            var level = DocFile.U16(body, at + 4);
            at += 6;
            Paragraphs.Add(new((int)Math.Min(place, int.MaxValue), Math.Min(level, 8), ParagraphLook(body, ref at)));
        }
        for (long place = 0, all = Text.Length + 1; place < all && at + 8 <= body.Length;)
        {
            context.Held(150);
            place += DocFile.U32(body, at);
            at += 4;
            var (look, colour, more) = LetterLook(body, ref at);
            Runs.Add(new((int)Math.Min(place, int.MaxValue), look, colour, more));
        }
    }

    /// <summary>Reads how a paragraph looks (2.9.20), of which only its bullet matters here.</summary>
    public static bool? ParagraphLook(ReadOnlySpan<byte> body, ref int at)
    {
        var masks = DocFile.U32(body, at);
        at += 4;
        bool? hasBullet = null;
        if ((masks & 0xF) != 0)
        {
            if ((masks & 1) != 0) hasBullet = (DocFile.U16(body, at) & 1) != 0;
            at += 2;
        }
        at += Size(masks, 0x80, 2) + Size(masks, 0x10, 2) + Size(masks, 0x40, 2) + Size(masks, 0x20, 4);
        foreach (var bit in (ReadOnlySpan<int>)[11, 12, 13, 14, 8, 10, 15]) at += Size(masks, 1u << bit, 2);
        if ((masks & 1 << 20) != 0) at += 2 + DocFile.U16(body, at) * 4; // tabs
        at += Size(masks, 1 << 16, 2) + Size(masks, 7 << 17, 2) + Size(masks, 1 << 21, 2);
        return hasBullet;
    }

    /// <summary>Reads how letters look (2.9.14).</summary>
    public static (Look Look, uint? Colour, int More) LetterLook(ReadOnlySpan<byte> body, ref int at)
    {
        var masks = DocFile.U32(body, at);
        at += 4;
        var look = default(Look);
        uint? colour = null;
        var more = 0;
        if ((masks & 0x3EB7) != 0)
        {
            var style = DocFile.U16(body, at);
            at += 2;
            if ((masks & 1) != 0) look.Bold = (style & 1) != 0;
            if ((masks & 2) != 0) look.Italic = (style & 2) != 0;
            more = style >> 10 & 15;
        }
        at += Size(masks, 1 << 16, 2) + Size(masks, 1 << 21, 2) + Size(masks, 1 << 22, 2) + Size(masks, 1 << 23, 2);
        if ((masks & 1 << 17) != 0) { look.Size = DocFile.U16(body, at); at += 2; }
        if ((masks & 1 << 18) != 0) { colour = DocFile.U32(body, at); at += 4; }
        if ((masks & 1 << 19) != 0)
        {
            look.Raised = (short)DocFile.U16(body, at) switch { > 0 => TextStyle.Superscript, < 0 => TextStyle.Subscript, _ => null };
            at += 2;
        }
        return (look, colour, more);
    }

    /// <summary>Reads what newer versions say about the paragraphs (2.9.67). Each entry is for letters in a row that are of one group; those of a group without an entry have none.</summary>
    public void Number(ReadOnlySpan<byte> body, ReadContext context)
    {
        if (Numbers.Count > 0 || Runs.Count == 0) return;
        var entries = new List<Numbering?>();
        for (var at = 0; at + 12 <= body.Length;)
        {
            context.Held(24);
            var masks = DocFile.U32(body, at);
            at += 4 + Size(masks, 1 << 23, 2);
            var isNumbered = false;
            Numbering? numbering = null;
            if ((masks & 1 << 25) != 0) { isNumbered = DocFile.U16(body, at) != 0; at += 2; }
            if ((masks & 1 << 24) != 0) { numbering = new(DocFile.U16(body, at), Math.Clamp(DocFile.U16(body, at + 2), 1, 32_767)); at += 4; }
            entries.Add(isNumbered ? numbering ?? new(3, 1) : null);
            masks = DocFile.U32(body, at);
            at += 4 + Size(masks, 1 << 20, 4);
            masks = DocFile.U32(body, at);
            at += 4 + Size(masks, 1, 2) + Size(masks, 2, 2) + Size(masks, 4, 2) + Size(masks, 1 << 6, 2) + Size(masks, 1 << 5, 4);
            if ((masks & 1 << 9) != 0) at += 4 + (int)Math.Min(DocFile.U32(body, at), 1_000_000) * 4;
        }
        var (entry, before) = (-1, -1);
        foreach (var run in Runs)
        {
            if (run.More != before)
            {
                entry++;
                while (entry < entries.Count && entry % 16 != run.More) entry++;
                before = run.More;
            }
            context.Held(12);
            Numbers.Add(entry < entries.Count ? entries[entry] : null);
        }
    }

    private static int Size(uint masks, uint bits, int size) => (masks & bits) != 0 ? size : 0;
}
