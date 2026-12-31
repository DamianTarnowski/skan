using System.Runtime.InteropServices;
using System.Text;
using Skan.Office;
using Skan.Reading;

namespace Skan.Mail;

/// <summary>The RTF of an Outlook mail. Most of it is a page wrapped into RTF ([MS-OXRTFEX]), which is unwrapped here; the rest is read as any other RTF.</summary>
internal sealed class RtfText
{
    private const int MostGroups = 10_000;

    private readonly ReadOnlyMemory<byte> _rtf;
    private readonly ReadContext _context;

    public RtfText(ReadOnlyMemory<byte> rtf, ReadContext context)
    {
        (_rtf, _context) = (rtf, context);
        var head = rtf.Span[..Math.Min(rtf.Length, 512)];
        IsHtml = head.IndexOf("\\fromhtml"u8) >= 0;
        IsPlain = head.IndexOf("\\fromtext"u8) >= 0;
    }

    /// <summary>Whether a page is wrapped in it.</summary>
    public bool IsHtml { get; }

    /// <summary>Whether it was made from plain text, which the mail has as well.</summary>
    public bool IsPlain { get; }

    public List<Block> Blocks() => RtfReader.OfMail(_rtf, _context);

    private struct Group
    {
        public bool Tag, Fonts, Unwrapped, Unknown;
        public int Font, Skip;
    }

    /// <summary>The page, or null when there is none.</summary>
    public string? Html()
    {
        if (!IsHtml) return null;
        var html = new StringBuilder();
        var tokens = new RtfTokens(_rtf, _context);
        var head = new RtfHead();
        var groups = new Stack<Group>();
        var group = new Group { Skip = 1 };
        var pending = new List<byte>(); // bytes of letters, decoded together because one letter may take two
        var left = 0; // characters still to be skipped after a Unicode one
        while (true)
            switch (tokens.Next())
            {
                case RtfToken.End:
                    Flush();
                    return html.ToString();
                case RtfToken.Open:
                    Flush();
                    if (groups.Count == MostGroups) throw ReadStopped.Damaged("The groups of the formatted text lie too deep in each other.");
                    groups.Push(group);
                    (group.Unknown, left) = (false, 0);
                    break;
                case RtfToken.Close:
                    Flush();
                    if (group.Fonts) head.EndFont();
                    if (groups.Count > 0) group = groups.Pop();
                    left = 0;
                    break;
                case RtfToken.Text:
                    var text = tokens.Bytes;
                    var skipped = Math.Min(left, text.Length);
                    left -= skipped;
                    if (!group.Fonts) CollectionsMarshal.SetCount(pending, pending.Count + text.Length - skipped);
                    if (!group.Fonts) text[skipped..].CopyTo(CollectionsMarshal.AsSpan(pending)[^(text.Length - skipped)..]);
                    break;
                case RtfToken.Byte:
                    if (left > 0) left--; else if (!group.Fonts) pending.Add(tokens.Bytes[0]);
                    break;
                case RtfToken.Sign:
                    if (tokens.Sign == '*') group.Unknown = true;
                    else if (tokens.Sign is '\r' or '\n') Say("\r\n");
                    else if (tokens.Sign is '~') Say("\u00A0");
                    else if (tokens.Sign is '_') Say("\u2011");
                    else if (tokens.Sign is '{' or '}' or '\\') { if (left > 0) left--; else pending.Add((byte)tokens.Sign); }
                    break;
                case RtfToken.Word:
                    Flush();
                    Word(tokens.Name, tokens.Number);
                    group.Unknown = false;
                    break;
            }

        void Word(ReadOnlySpan<char> name, int? number)
        {
            switch (name)
            {
                case "u" when number is { } code:
                    var letter = (char)(ushort)code;
                    if (left > 0) left--; else Put(new ReadOnlySpan<char>(in letter));
                    left = group.Skip;
                    break;
                case "uc": group.Skip = Math.Clamp(number ?? 1, 0, 10); break;
                case "ansicpg": head.Standard = Charsets.Page(number ?? 0) ?? head.Standard; break;
                case "fonttbl": group.Fonts = true; break;
                case "f":
                    if (group.Fonts) head.StartFont(number ?? 0);
                    group.Font = number ?? 0;
                    break;
                case "fcharset": if (group.Fonts) head.Charset(number ?? 0); break;
                case "htmltag": group.Tag = true; break;
                case "htmlrtf": group.Unwrapped = number != 0; break; // text that is there for programs that cannot read the page
                case "par" or "line": Say("\r\n"); break;
                case "tab": Say("\t"); break;
                case "lquote": Say("‘"); break;
                case "rquote": Say("’"); break;
                case "ldblquote": Say("“"); break;
                case "rdblquote": Say("”"); break;
                case "bullet": Say("•"); break;
                case "endash": Say("–"); break;
                case "emdash": Say("—"); break;
                case "colortbl" or "stylesheet" or "info" or "pict" or "object" or "header" or "footer" or "headerl" or "headerr" or "headerf" or "footerl" or "footerr" or "footerf" or "fldinst" or "listtable" or "mhtmltag" or "pntext":
                    tokens.Skip();
                    break;
                default: if (group.Unknown) tokens.Skip(); break;
            }
        }

        void Put(ReadOnlySpan<char> text)
        {
            if (!group.Fonts && (group.Tag || !group.Unwrapped)) html.Append(text);
        }

        void Say(ReadOnlySpan<char> text)
        {
            Flush();
            if (left > 0) left--; else Put(text);
        }

        void Flush()
        {
            if (pending.Count == 0) return;
            if (group.Tag || !group.Unwrapped) Put((head.FontOf(group.Font).Encoding ?? head.Standard).GetString(CollectionsMarshal.AsSpan(pending)));
            pending.Clear();
        }
    }
}
