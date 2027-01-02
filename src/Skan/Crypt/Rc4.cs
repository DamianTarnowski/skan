namespace Skan.Crypt;

/// <summary>The stream cipher of old files. It is written here because .NET does not have it.</summary>
internal sealed class Rc4
{
    private readonly byte[] _s = new byte[256];
    private int _i, _j;

    public Rc4(ReadOnlySpan<byte> key)
    {
        for (var i = 0; i < 256; i++) _s[i] = (byte)i;
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + _s[i] + key[i % key.Length]) & 255;
            (_s[i], _s[j]) = (_s[j], _s[i]);
        }
    }

    /// <summary>The next byte to mix with one of the file.</summary>
    public byte Next()
    {
        _i = (_i + 1) & 255;
        _j = (_j + _s[_i]) & 255;
        (_s[_i], _s[_j]) = (_s[_j], _s[_i]);
        return _s[(_s[_i] + _s[_j]) & 255];
    }

    public static byte[] Apply(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
    {
        var cipher = new Rc4(key);
        var output = new byte[data.Length];
        for (var n = 0; n < data.Length; n++) output[n] = (byte)(data[n] ^ cipher.Next());
        return output;
    }
}
