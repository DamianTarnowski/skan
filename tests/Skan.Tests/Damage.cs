namespace Skan.Tests;

/// <summary>Damages good files in ways that happen: bytes changed, pieces cut out, doubled or moved. The same seed always gives the same damage.</summary>
internal static class Damage
{
    public static byte[] Do(byte[] good, int seed)
    {
        var random = new Random(seed);
        var bytes = (byte[])good.Clone();
        for (var hits = 1 << random.Next(0, 6); hits > 0; hits--)
        {
            if (bytes.Length < 16) break;
            var at = random.Next(bytes.Length);
            var length = Math.Min(1 << random.Next(0, 8), bytes.Length - at);
            switch (random.Next(7))
            {
                case 0: bytes[at] = (byte)random.Next(256); break;
                case 1: bytes[at] ^= (byte)(1 << random.Next(8)); break;
                case 2: random.NextBytes(bytes.AsSpan(at, length)); break;
                case 3: bytes = [.. bytes.AsSpan(0, at), .. bytes.AsSpan(at + length)]; break;
                case 4: bytes = [.. bytes.AsSpan(0, at + length), .. bytes.AsSpan(at)]; break;
                case 5: bytes.AsSpan(at, length).CopyTo(bytes.AsSpan(random.Next(bytes.Length - length + 1))); break;
                default: // numbers are what lengths, places and counts are made of
                    var digit = bytes.AsSpan(at).IndexOfAnyInRange((byte)'0', (byte)'9');
                    if (digit >= 0) bytes[at + digit] = (byte)('0' + random.Next(10));
                    break;
            }
        }
        return random.Next(12) == 0 ? bytes[..random.Next(bytes.Length)] : bytes;
    }
}
