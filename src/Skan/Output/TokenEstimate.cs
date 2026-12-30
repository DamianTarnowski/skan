namespace Skan.Output;

internal static class TokenEstimate
{
    public static int Of(string text) => (text.Length + 3) / 4;
}
