using System.Text;
using Skan.Reading;
using Skan.Web;

namespace Skan.Mail;

/// <summary>
/// The text of the RTF in an Outlook mail. Most of it is a page wrapped into RTF ([MS-OXRTFEX]), which is unwrapped again; the rest gives paragraphs and tables.
/// </summary>
internal sealed class RtfText
{
    private const int MostGroups = 10_000;

    private readonly byte[] _rtf;
    private readonly ReadContext _context;

    public RtfText(byte[] rtf, ReadContext context)
    {
        (_rtf, _context) = (rtf, context);
        var head = rtf.AsSpan(0, Math.Min(rtf.Length, 512));
        IsHtml = head.IndexOf("\\fromhtml"u8) >= 0;
        IsPlain = head.IndexOf("\\fromtext"u8) >= 0;
    }

    /// <summary>Whether a page is wrapped in it.</summary>
    public bool IsHtml { get; }

    /// <summary>Whether it was made from plain text, which the mail has as well.</summary>
    public bool IsPlain { get; }

    /// <summary>The page, or null when there is none.</summary>
    public string? Html()
    {
        if (!IsHtml) return null;
        var page = new Page();
        Walk(page);
        return page.Html.ToString();
    }

    public List<Block> Blocks()
    {
        var paragraphs = new Paragraphs(_context);
        Walk(paragraphs);
        paragraphs.End();
        return paragraphs.Blocks;
    }

    /// <summary>What a group is for. Only its text counts, unless it is a list of fonts or a tag of the wrapped page.</summary>
    private enum Place : byte { Text, Fonts, Tag, Skipped }

    private struct Group
    {
        public Place Place;
        public bool Unwrapped, Hidden;
        public int Font, Skip;
        public TextStyle Style;
    }

    private abstract class Writer
    {
        public abstract void Text(ReadOnlySpan<char> text, in Group group);
        public virtual void Word(ReadOnlySpan<byte> word, int? number, ref Group group) { }
    }

    private sealed class Page : Writer
    {
        public StringBuilder Html { get; } = new();

        // Text marked "htmlrtf" is there for programs that cannot read the page.
        public override void Text(ReadOnlySpan<char> text, in Group group)
        {
            if (group.Place == Place.Tag || !group.Unwrapped) Html.Append(text);
        }
    }

    private sealed class Paragraphs(ReadContext context) : Writer
    {
        private readonly InlineText _text = new(), _hidden = new();
        private readonly List<TableCell> _cells = [];
        private int _row, _column, _width;
        private bool _inTable;

        public List<Block> Blocks { get; } = [];

        public override void Text(ReadOnlySpan<char> text, in Group group)
        {
            if (group.Hidden) { _hidden.Append(text); if (!context.KeepHidden) return; }
            if (text is "\n") _text.Line();
            else if (text is "\t") _text.Space();
            else _text.Append(text, group.Style);
        }

        public override void Word(ReadOnlySpan<byte> word, int? number, ref Group group)
        {
            if (word.SequenceEqual("par"u8) || word.SequenceEqual("sect"u8) || word.SequenceEqual("page"u8)) { if (_inTable) _text.Line(); else Flush(); }
            else if (word.SequenceEqual("pard"u8)) _inTable = false;
            else if (word.SequenceEqual("intbl"u8)) _inTable = true;
            else if (word.SequenceEqual("cell"u8))
            {
                var (text, spans) = _text.Take();
                context.Characters(text.Length);
                if (text.Length > 0) _cells.Add(new(_row, _column, text) { Spans = spans });
                _width = Math.Max(_width, ++_column);
            }
            else if (word.SequenceEqual("row"u8)) (_row, _column) = (_row + 1, 0);
        }

        public void End()
        {
            Flush();
            Table();
            if (_hidden.IsEmpty) return;
            var text = _hidden.Take().Text;
            context.Characters(text.Length);
            context.Hide(text, HiddenReason.Marked);
        }

        private void Flush()
        {
            if (_text.IsEmpty) return;
            if (_column == 0) Table(); // text after the last row, not in the middle of one
            var (text, spans) = _text.Take();
            if (text.Length == 0) return;
            context.Characters(text.Length);
            Blocks.Add(new Paragraph(text) { Spans = spans });
        }

        private void Table()
        {
            if (_cells.Count > 0) Blocks.Add(new Table(_column > 0 ? _row + 1 : _row, _width, _cells.ToArray()));
            _cells.Clear();
            (_row, _column, _width) = (0, 0, 0);
        }
    }

    private void Walk(Writer to)
    {
        var groups = new Stack<Group>();
        var group = new Group { Skip = 1 };
        var fonts = new Dictionary<int, Encoding>();
        var standard = Charsets.Page(1252)!;
        var pending = new List<byte>(); // bytes of letters, decoded together because one letter may take two
        var left = 0; // characters still to be skipped after a Unicode one
        var unknown = false; // after \*, which marks a group that may be skipped
        for (var at = 0; at < _rtf.Length;)
        {
            _context.Work();
            var b = _rtf[at++];
            switch (b)
            {
                case (byte)'{':
                    Flush();
                    if (groups.Count == MostGroups) throw ReadStopped.Damaged("The groups of the formatted text lie too deep in each other.");
                    groups.Push(group);
                    left = 0;
                    continue;
                case (byte)'}':
                    Flush();
                    if (groups.Count > 0) group = groups.Pop();
                    left = 0;
                    continue;
                case (byte)'\r' or (byte)'\n' or 0: continue;
                case (byte)'\\' when at < _rtf.Length: break;
                default:
                    if (left > 0) left--; else if (group.Place is Place.Text or Place.Tag) pending.Add(b);
                    continue;
            }

            b = _rtf[at];
            if (!char.IsAsciiLetter((char)b))
            {
                at++;
                if (b == '\'' && at + 1 < _rtf.Length && char.IsAsciiHexDigit((char)_rtf[at]) && char.IsAsciiHexDigit((char)_rtf[at + 1]))
                {
                    if (left > 0) left--; else if (group.Place is Place.Text or Place.Tag) pending.Add(Convert.ToByte(Encoding.ASCII.GetString(_rtf, at, 2), 16));
                    at += 2;
                }
                else if (b == '*') unknown = true;
                else if (left > 0) left--;
                else if (b is (byte)'{' or (byte)'}' or (byte)'\\') pending.Add(b);
                else if (b == '~') Say("\u00A0");
                else if (b == '_') Say("\u2011");
                else if (b is (byte)'\r' or (byte)'\n') Break();
                continue;
            }
            var from = at;
            while (at < _rtf.Length && at - from < 32 && char.IsAsciiLetter((char)_rtf[at])) at++;
            var word = _rtf.AsSpan(from, at - from);
            int? number = null;
            var sign = at < _rtf.Length && _rtf[at] == '-';
            if (at + (sign ? 1 : 0) < _rtf.Length && char.IsAsciiDigit((char)_rtf[at + (sign ? 1 : 0)]))
            {
                if (sign) at++;
                var value = 0;
                for (; at < _rtf.Length && char.IsAsciiDigit((char)_rtf[at]); at++) value = value > 100_000_000 ? value : value * 10 + _rtf[at] - '0';
                number = sign ? -value : value;
            }
            if (at < _rtf.Length && _rtf[at] == ' ') at++;
            Do(word, number, ref at);
            unknown = false;
        }
        Flush();

        void Do(ReadOnlySpan<byte> word, int? number, ref int at)
        {
            switch (word.Length > 12 ? "" : Encoding.ASCII.GetString(word))
            {
                case "u" when number is { } code:
                    Flush();
                    if (left > 0) left--;
                    else if (group.Place is Place.Text or Place.Tag) SayOne((char)(ushort)code);
                    left = group.Skip;
                    return;
                case "uc": group.Skip = Math.Clamp(number ?? 1, 0, 10); return;
                case "bin": at = (int)Math.Min(_rtf.Length, at + (long)Math.Max(0, number ?? 0)); return;
                case "ansicpg": standard = Charsets.Page(number ?? 0) ?? standard; return;
                case "fonttbl": group.Place = Place.Fonts; return;
                case "f": Flush(); group.Font = number ?? 0; return;
                case "fcharset":
                    if (group.Place == Place.Fonts && CodePage(number ?? 0) is { } page) fonts[group.Font] = page;
                    return;
                case "htmltag": group.Place = to is Page && group.Place != Place.Skipped ? Place.Tag : Place.Skipped; return;
                case "htmlrtf": Flush(); group.Unwrapped = number != 0; return;
                case "colortbl" or "stylesheet" or "info" or "pict" or "object" or "header" or "footer" or "headerl" or "headerr" or "headerf" or "footerl" or "footerr" or "footerf" or "fldinst" or "listtable" or "mhtmltag" or "pntext":
                    group.Place = Place.Skipped;
                    return;
                case "par" or "line": Flush(); Break(word.SequenceEqual("par"u8)); return;
                case "tab": Flush(); Say("\t"); return;
                case "lquote": Say("‘"); return;
                case "rquote": Say("’"); return;
                case "ldblquote": Say("“"); return;
                case "rdblquote": Say("”"); return;
                case "bullet": Say("•"); return;
                case "endash": Say("–"); return;
                case "emdash": Say("—"); return;
                case "plain": Flush(); (group.Style, group.Hidden) = (TextStyle.None, false); return;
                case "b": Style(TextStyle.Bold); return;
                case "i": Style(TextStyle.Italic); return;
                case "strike": Style(TextStyle.Strikethrough); return;
                case "super": Style(TextStyle.Superscript); return;
                case "sub": Style(TextStyle.Subscript); return;
                case "nosupersub": Flush(); group.Style &= ~(TextStyle.Superscript | TextStyle.Subscript); return;
                case "v": Flush(); group.Hidden = number != 0; return;
                default:
                    if (unknown) { group.Place = Place.Skipped; return; }
                    Flush();
                    if (group.Place == Place.Text) to.Word(word, number, ref group);
                    return;
            }

            void Style(TextStyle style)
            {
                Flush();
                group.Style = number == 0 ? group.Style & ~style : group.Style | style;
            }
        }

        void Break(bool paragraph = true)
        {
            if (group.Place == Place.Tag || to is Page) Say("\r\n");
            else if (group.Place == Place.Text) { if (paragraph) to.Word("par"u8, null, ref group); else to.Text("\n", group); }
        }

        void Say(ReadOnlySpan<char> text)
        {
            Flush();
            if (left > 0) left--;
            else if (group.Place is Place.Text or Place.Tag) to.Text(text, group);
        }

        void SayOne(char c) => to.Text(new ReadOnlySpan<char>(in c), group);

        void Flush()
        {
            if (pending.Count == 0) return;
            to.Text((fonts.GetValueOrDefault(group.Font) ?? standard).GetString(pending.ToArray()), group);
            pending.Clear();
        }
    }

    /// <summary>The code page of a font by its number in Windows.</summary>
    private static Encoding? CodePage(int charset) => charset switch
    {
        0 => Charsets.Page(1252), 128 => Charsets.Page(932), 129 => Charsets.Page(949), 134 => Charsets.Page(936), 136 => Charsets.Page(950), 161 => Charsets.Page(1253), 162 => Charsets.Page(1254), 163 => Charsets.Page(1258),
        177 => Charsets.Page(1255), 178 => Charsets.Page(1256), 186 => Charsets.Page(1257), 204 => Charsets.Page(1251), 222 => Charsets.Page(874), 238 => Charsets.Page(1250),
        _ => null,
    };
}
