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
        var most = (int)Math.Min(context.UnpackedLeft, context.LargestPart);
        var to = new byte[Math.Min(most, 1 << 14)];
        Span<byte> window = stackalloc byte[Window];
        window.Clear();
        int length = 0, write = Encoding.ASCII.GetBytes(Start, window), at = 0;
        while (at < packed.Length)
        {
            int flags = packed[at++];
            for (var bit = 0; bit < 8 && at < packed.Length; bit++, flags >>= 1)
            {
                context.Work();
                if ((flags & 1) == 0) { Put(packed[at++], window); continue; }
                if (at + 1 >= packed.Length) return Done();
                var pair = packed[at] << 8 | packed[at + 1];
                at += 2;
                var from = pair >> 4;
                if (from == write) return Done();
                for (var count = (pair & 15) + 2; count > 0; count--, from = (from + 1) % Window)
                    Put(window[from], window);
            }
        }
        return Done();

        void Put(byte value, Span<byte> into)
        {
            if (length == to.Length)
            {
                if (length == most) throw new ReadStopped(ReadRejection.TooLarge, $"The formatted text of the mail takes more than {most} bytes when unpacked.");
                Array.Resize(ref to, (int)Math.Min(most, length * 2L));
            }
            to[length++] = into[write] = value;
            write = (write + 1) % Window;
        }

        byte[] Done()
        {
            context.Unpacked(length);
            Array.Resize(ref to, length);
            return to;
        }
    }
}
