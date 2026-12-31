using Skan.Reading;

namespace Skan.Envelopes;

/// <summary>An element of ASN.1 and where it lies.</summary>
/// <param name="Tag">Its first byte without the bit that says whether it holds others; -1 for the long tags, which nothing here uses.</param>
/// <param name="HoldsOthers">Whether it is made of other elements.</param>
/// <param name="Start">Where it begins.</param>
/// <param name="From">Where its contents begin.</param>
/// <param name="To">Where they end.</param>
/// <param name="End">Where the next element begins.</param>
internal readonly record struct BerItem(int Tag, bool HoldsOthers, int Start, int From, int To, int End)
{
    public const int Boolean = 1, Integer = 2, Octets = 4, Identifier = 6, Sequence = 16, Set = 17, First = 0x80, Second = 0x81, Fourth = 0x83;
}

/// <summary>
/// Reads the basic encoding rules of ASN.1 (X.690), of which DER is the strict kind. Nothing is unpacked ahead: an element is looked at when somebody asks for it, so how deep others lie does not matter.
/// </summary>
internal sealed class Ber(ReadOnlyMemory<byte> data, ReadContext context)
{
    /// <summary>Where elements end that do not say how long they are, by where their contents begin; -1 when they never do.</summary>
    private readonly Dictionary<int, int> _ends = [];

    public ReadOnlySpan<byte> Contents(BerItem item) => data.Span[item.From..item.To];

    public ReadOnlySpan<byte> Whole(BerItem item) => data.Span[item.Start..item.End];

    public bool Is(BerItem? item, ReadOnlySpan<byte> identifier) => item is { Tag: BerItem.Identifier } known && Contents(known).SequenceEqual(identifier);

    /// <summary>The element at a place; null when there is none, or when it goes over the end of what it lies in.</summary>
    public BerItem? At(int at, int end)
    {
        context.Work();
        if (Head(at, end) is not var (tag, holds, from, length) || IsEnd(at, end)) return null;
        if (length >= 0) return new(tag, holds, at, from, from + length, from + length);
        if (!_ends.TryGetValue(from, out var to)) to = Close(from, end);
        return to < 0 || to + 2 > end ? null : new(tag, holds, at, from, to, to + 2);
    }

    /// <summary>What an element is made of, one after another, until something is damaged.</summary>
    public IEnumerable<BerItem> Inside(BerItem? holder)
    {
        if (holder is not { HoldsOthers: true } item) yield break;
        for (var at = item.From; At(at, item.To) is { } next; at = next.End) yield return next;
    }

    public BerItem? Child(BerItem? holder, int tag)
    {
        foreach (var item in Inside(holder)) if (item.Tag == tag) return item;
        return null;
    }

    /// <summary>The bytes of an octet string. Programs that write as they read cut a long one into pieces, which may lie in one another.</summary>
    public byte[] Octets(BerItem item)
    {
        context.Unpacked(item.To - item.From);
        if (!item.HoldsOthers) return Contents(item).ToArray();
        var bytes = new byte[item.To - item.From];
        var length = 0;
        var open = new Stack<(int At, int End)>([(item.From, item.To)]);
        while (open.TryPop(out var rest))
        {
            if (At(rest.At, rest.End) is not { } piece)
            {
                if (rest.At < rest.End) context.Warn(WarningKind.Damaged, "What was signed is damaged; a part of it is missing.");
                continue;
            }
            open.Push((piece.End, rest.End));
            context.Held(8);
            if (piece.Tag != BerItem.Octets) continue;
            if (piece.HoldsOthers) { open.Push((piece.From, piece.To)); continue; }
            Contents(piece).CopyTo(bytes.AsSpan(length));
            length += piece.To - piece.From;
        }
        return bytes[..length];
    }

    /// <summary>Whether two zeros stand there, which end an element that did not say how long it is. Other ways to write an element without a kind and without contents are no such end.</summary>
    private bool IsEnd(int at, int end) => at + 2 <= end && data.Span[at] == 0 && data.Span[at + 1] == 0;

    /// <summary>The tag and the length, which is -1 when the element goes on until two zeros.</summary>
    private (int Tag, bool Holds, int From, int Length)? Head(int at, int end)
    {
        var d = data.Span[..end];
        if (at < 0 || at + 2 > end) return null;
        var holds = (d[at] & 0x20) != 0;
        var tag = d[at] & 0xDF;
        if ((d[at++] & 0x1F) == 0x1F)
        {
            tag = -1;
            var last = Math.Min(end, at + 5);
            while (at < last && d[at] >= 0x80) at++;
            if (at == last || ++at >= end) return null;
        }
        long length = d[at++];
        if (length == 0x80) return holds ? (tag, holds, at, -1) : null;
        if (length > 0x80)
        {
            var count = (int)length - 0x80;
            if (count > 8 || count > end - at) return null;
            length = 0;
            for (; count > 0; count--) if ((length = length << 8 | d[at++]) > int.MaxValue) return null;
        }
        return length > end - at ? null : (tag, holds, at, (int)length);
    }

    /// <summary>Finds the end of an element without a length, and of all such elements that lie in it one in another, so that none is gone over twice.</summary>
    private int Close(int from, int end)
    {
        var open = new Stack<int>([from]);
        for (var at = from; Head(at, end) is var (_, _, inside, length);)
        {
            context.Work();
            if (IsEnd(at, end))
            {
                _ends[open.Pop()] = at;
                at = inside;
                if (open.Count == 0) return _ends[from];
            }
            else if (length >= 0) at = inside + length;
            else
            {
                context.Held(40);
                open.Push(inside);
                at = inside;
            }
        }
        foreach (var never in open) _ends[never] = -1;
        return -1;
    }
}
