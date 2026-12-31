using System.Buffers.Binary;
using System.IO.Compression;

namespace Skan.Tests.Pdf;

/// <summary>A reader of PNG that knows as much as the tests need, written apart from the writer it checks. Gives red, green and blue of each pixel.</summary>
internal static class PngPixels
{
    public static byte[] Read(byte[] png)
    {
        int width = 0, height = 0, bits = 0, kind = 0;
        byte[] palette = [];
        var packed = new MemoryStream();
        for (var at = 8; at < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            var data = png.AsSpan(at + 8, length);
            switch (System.Text.Encoding.ASCII.GetString(png, at + 4, 4))
            {
                case "IHDR": (width, height, bits, kind) = (BinaryPrimitives.ReadInt32BigEndian(data), BinaryPrimitives.ReadInt32BigEndian(data[4..]), data[8], data[9]); break;
                case "PLTE": palette = data.ToArray(); break;
                case "IDAT": packed.Write(data); break;
            }
            at += length + 12;
        }
        packed.Position = 0;
        var raw = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionMode.Decompress)) zip.CopyTo(raw);
        var bytes = raw.ToArray();
        var samples = kind switch { 2 => 3, 6 => 4, _ => 1 };
        var stride = (width * samples * bits + 7) / 8;
        var output = new List<byte>();
        var above = new byte[stride];
        for (var y = 0; y < height; y++)
        {
            var row = bytes.AsSpan(y * (stride + 1) + 1, stride).ToArray();
            if (bytes[y * (stride + 1)] == 2) for (var i = 0; i < stride; i++) row[i] += above[i];
            for (var x = 0; x < width; x++)
            {
                if (samples > 1) output.AddRange(row.AsSpan(x * samples, 3));
                else
                {
                    var value = row[x * bits / 8] >> 8 - bits - x * bits % 8 & (1 << bits) - 1;
                    if (kind == 3) output.AddRange(palette.AsSpan(3 * value, 3));
                    else output.AddRange(Enumerable.Repeat((byte)(value * 255 / ((1 << bits) - 1)), 3));
                }
            }
            above = row;
        }
        return [.. output];
    }
}
