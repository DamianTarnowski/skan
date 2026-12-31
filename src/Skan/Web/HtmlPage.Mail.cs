using Skan.Reading;

namespace Skan.Web;

/// <summary>What a mail program says with its marks about a part of the page.</summary>
internal enum MailMark : byte
{
    None,
    /// <summary>An older mail.</summary>
    Quoted,
    /// <summary>An older mail that is handed on.</summary>
    Forwarded,
    /// <summary>The signature.</summary>
    Signature,
    /// <summary>Set in from the margin: an older mail if the line above says so, and otherwise any quotation.</summary>
    SetIn,
    /// <summary>Holds older mails, but answers written between them too. What begins in it without an end of its own ends with it.</summary>
    Around,
    /// <summary>The block of names and dates above an older mail, which follows it without a mark.</summary>
    Head,
}

/// <summary>Blocks from one number up to another that a mail program marked.</summary>
internal readonly record struct MailRange(MailMark Mark, int From, int To);

internal sealed partial class HtmlPage
{
    private readonly int[] _marked = new int[(int)MailMark.Head + 1];
    private readonly List<MailRange> _parts = [];

    /// <summary>What was marked, by the place where it ends; of one mark in another of the same kind only the outer one.</summary>
    public IReadOnlyList<MailRange> Parts => _parts;

    private void StartMarked(HtmlTokens token, ref Element element)
    {
        // What lies in an older mail belongs to it, whatever it is.
        if (_marked[(int)MailMark.Quoted] + _marked[(int)MailMark.Forwarded] > 0 || _counts[(int)HtmlTag.Pre] > 0) return;
        var mark = MarkOf(token);
        if (mark == MailMark.None || _marked[(int)mark] > 0 || !element.Block && mark != MailMark.Quoted) return;
        Flush();
        FlushMark();
        (element.Mark, element.Part) = (mark, _blocks.Count + 1);
        _marked[(int)mark]++;
    }

    private void EndMarked(MailMark mark, int from)
    {
        Flush();
        _marked[(int)mark]--;
        if (_blocks.Count <= from) return;
        _context.Held(16);
        _parts.Add(new(mark, from, _blocks.Count));
    }

    /// <summary>Drops marks on blocks that are gone.</summary>
    private void Forget(int count)
    {
        for (; _parts.Count > 0 && _parts[^1] is var last && last.To > count; _context.Work())
        {
            _parts.RemoveAt(_parts.Count - 1);
            if (last.From >= count) continue;
            _parts.Add(last with { To = count });
            break;
        }
    }

    private void Finish(Grid grid)
    {
        // A mail and the older one below it in one table: a frame around both, or the text of one would be lost in the cells of the other.
        var first = _parts.Count;
        var parted = false;
        for (; first > 0 && _parts[first - 1].From >= grid.Start; first--)
        {
            _context.Work();
            parted |= _parts[first - 1].Mark is MailMark.Quoted or MailMark.Forwarded or MailMark.Signature or MailMark.Head;
        }
        var before = _blocks.Count;
        if (grid.Finish(_blocks, _context, parted)) _parts.RemoveRange(first, _parts.Count - first);
        else if (_blocks.Count > before)
            for (var i = first; i < _parts.Count; i++) _parts[i] = _parts[i] with { From = _parts[i].From + 1, To = _parts[i].To + 1 }; // the name of the table went in front
    }

    private static MailMark MarkOf(HtmlTokens token)
    {
        var quotes = token.Tag == HtmlTag.Blockquote;
        if (quotes && token.Raw(HtmlAttribute.Type).Trim().Equals("cite", StringComparison.OrdinalIgnoreCase)) return MailMark.Quoted;
        var found = MailMark.None;
        foreach (var attribute in (ReadOnlySpan<HtmlAttribute>)[HtmlAttribute.Class, HtmlAttribute.Id])
        {
            var names = token.Raw(attribute);
            foreach (var range in names.SplitAny(" \t\r\n\f"))
            {
                var name = names[range];
                while (name.StartsWith("x_")) name = name[2..]; // Outlook on the web renames what others wrote
                var mark = name switch
                {
                    "gmail_quote" => quotes ? MailMark.Quoted : MailMark.Around,
                    "gmail_quote_container" => MailMark.Around,
                    "protonmail_quote" or "tutanota_quote" or "zmail_extra" or "OLK_SRC_BODY_SECTION" or "mail-editor-reference-message-container" => MailMark.Quoted,
                    "moz-forward-container" => MailMark.Forwarded,
                    "divRplyFwdMsg" => MailMark.Head,
                    "gmail_signature" or "moz-signature" or "Signature" or "ms-outlook-mobile-signature" or "AppleMailSignature" or "protonmail_signature_block" or "yahoo-signature" or "mailbox_signature" => MailMark.Signature,
                    _ => name.EndsWith("yahoo_quoted") ? MailMark.Quoted : name.EndsWith("yahoo_signature") ? MailMark.Signature : MailMark.None,
                };
                if (mark != MailMark.None && (found == MailMark.None || mark is MailMark.Quoted or MailMark.Forwarded)) found = mark;
            }
        }
        if (found != MailMark.None || !quotes) return found;
        // A box without a line at its side is how Gmail and others set in a paragraph.
        var style = token.Raw(HtmlAttribute.Style);
        return style.Contains("border:none", StringComparison.OrdinalIgnoreCase) || style.Contains("border: none", StringComparison.OrdinalIgnoreCase) ? MailMark.None : MailMark.SetIn;
    }
}
