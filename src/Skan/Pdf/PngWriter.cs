using System.Buffers.Binary;
using System.IO.Compression;

namespace Skan.Pdf;

/// <summary>Writes PNG (ISO/IEC 15948), the one format for pictures without loss that every program reads.</summary>
internal static class PngWriter
{
    private static readonly uint[] Crcs = MakeCrcs();

    /// <param name="rows">Rows of pixels, each beginning at a byte.</param>
    /// <param name="width">Pixels in a row.</param>
    /// <param name="height">Rows.</param>
    /// <param name="bits">Bits of a sample.</param>
    /// <param name="kind">0 grey, 2 red, green and blue, 3 a palette, 6 colours with transparency.</param>
    /// <param name="palette">Three bytes for each colour of a palette.</param>
    public static byte[] Write(ReadOnlySpan<byte> rows, int width, int height, int bits, byte kind, ReadOnlySpan<byte> palette = default)
    {
        var samples = kind switch { 2 => 3, 6 => 4, _ => 1 };
        var stride = (int)(((long)width * samples * bits + 7) / 8);
        using var output = new MemoryStream(Math.Max(256, rows.Length / 4));
        output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        (header[8], header[9]) = ((byte)bits, kind);
        Part(output, "IHDR"u8, header);
        if (kind == 3) Part(output, "PLTE"u8, palette);
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var isDeep = bits == 8 && kind != 3;
            var line = new byte[stride + 1];
            for (var y = 0; y < height; y++)
            {
                var row = rows.Slice(y * stride, stride);
                if (isDeep && y > 0) // each byte as the difference from the one above it, which packs photographs better
                {
                    line[0] = 2;
                    var above = rows.Slice((y - 1) * stride, stride);
                    for (var i = 0; i < stride; i++) line[i + 1] = (byte)(row[i] - above[i]);
                }
                else
                {
                    line[0] = 0;
                    row.CopyTo(line.AsSpan(1));
                }
                zip.Write(line);
            }
        }
        Part(output, "IDAT"u8, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        Part(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void Part(MemoryStream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(uint.MaxValue, type), data));
        output.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) crc = Crcs[(byte)(crc ^ b)] ^ crc >> 8;
        return crc;
    }

    private static uint[] MakeCrcs()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
