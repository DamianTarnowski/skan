using System.Buffers.Binary;
using System.Text;
using Skan.Reading;

namespace Skan.Mail;

/// <summary>Unpacks the RTF in which Outlook keeps texts ([MS-OXRTFCP]).</summary>
internal static class CompressedRtf
{
    // What the window holds before the first byte is written: words that nearly every RTF begins with.
    private const string Start = "{\\rtf1\\ansi\\mac\\deff0\\deftab720{\\fonttbl;}{\\f0\\fnil \\froman \\fswiss \\fmodern \\fscript \\fdecor MS Sans SerifSymbolArialTimes New RomanCourier{\\colortbl\\red0\\green0\\blue0\r\n\\par \\pard\\plain\\f0\\fs20\\b\\i\\u\\tab\\tx";
    private const int Window = 4_096;

    public static byte[] Unpack(ReadOnlySpan<byte> packed, ReadContext context)
    {
        if (packed.Length < 16) return [];
        var kind = BinaryPrimitives.ReadUInt32LittleEndian(packed[8..]);
        packed = packed[16..];
        if (kind == 0x414C454D) return packed.ToArray(); // "MELA": it is not packed at all
        if (kind != 0x75465A4C)
        {
            context.Warn(WarningKind.Damaged, "The formatted text of the mail cannot be unpacked.");
            return [];
        }
        // Two bytes give at most seventeen, so the size is known to be bearable before it is known.
        var most = (int)Math.Min(context.UnpackedLeft + 1, packed.Length * 9L);
        var to = new byte[most];
        Span<byte> window = stackalloc byte[Window];
        window.Clear();
        int length = 0, write = Encoding.ASCII.GetBytes(Start, window), at = 0;
        while (at < packed.Length)
        {
            int flags = packed[at++];
            for (var bit = 0; bit < 8 && at < packed.Length; bit++, flags >>= 1)
            {
                context.Work();
                if ((flags & 1) == 0) { if (!Put(packed[at++], window)) return Full(); continue; }
                if (at + 1 >= packed.Length) return Done();
                var pair = packed[at] << 8 | packed[at + 1];
                at += 2;
                var from = pair >> 4;
                if (from == write) return Done();
                for (var count = (pair & 15) + 2; count > 0; count--, from = (from + 1) % Window)
                    if (!Put(window[from], window)) return Full();
            }
        }
        return Done();

        bool Put(byte value, Span<byte> into)
        {
            if (length == to.Length) return false;
            to[length++] = into[write] = value;
            write = (write + 1) % Window;
            return true;
        }

        byte[] Full() { context.Unpacked(length + 1L); return Done(); }
        byte[] Done() { context.Unpacked(length); return to[..length]; }
    }
}
