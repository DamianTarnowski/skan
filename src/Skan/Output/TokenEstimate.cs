using System.Collections.Frozen;

namespace Skan.Output;

/// <summary>
/// Guesses how many tokens a text has. Tokenizers keep frequent words whole and cut others into parts, so what matters is the script, the length of words, and whether
/// the language is one they know best. The numbers were fitted to o200k_base; tools/Tokens measures them again.
/// </summary>
internal static class TokenEstimate
{
    // Frequent words of the languages whose words are mostly single tokens: English, French, Spanish, German, Italian, Portuguese. Those that are also words of Polish or Czech are left out.
    private static readonly FrozenSet<string> Known = new[]
    {
        "the", "of", "and", "in", "is", "that", "for", "it", "was", "on", "with", "as", "by", "an", "be", "are", "from", "or", "this", "which", "not", "at", "have", "le", "la", "les", "des", "du",
        "et", "une", "que", "qui", "dans", "est", "pour", "el", "los", "las", "del", "y", "en", "un", "con", "por", "se", "der", "die", "das", "von", "den", "mit", "ist", "zu", "auf", "ein", "eine",
        "im", "di", "che", "il", "per", "non", "della", "uma", "com", "não", "de",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static int Of(string text)
    {
        var known = Known.GetAlternateLookup<ReadOnlySpan<char>>();
        double sum = 0, easy = 0, hard = 0;
        int words = 0, knownWords = 0;
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            var start = i++;
            if (char.IsLetter(c))
            {
                var highest = c;
                for (; i < text.Length && char.IsLetter(text[i]); i++) highest = (char)Math.Max(highest, text[i]);
                var length = i - start;
                if (highest < '\u0250')
                {
                    words++;
                    if (length < 6 && known.Contains(text.AsSpan(start, length))) knownWords++;
                    easy += 1.05 + Math.Max(0, length - 9) * 0.1 + (highest > '\x7F' ? 0.6 : 0);
                    hard += Math.Max(1, 0.32 * length + 0.1) + (highest > '\x7F' ? 0.42 : 0);
                }
                else sum += highest switch
                {
                    < '\u0400' => Math.Max(1, 0.45 * length), // Greek
                    < '\u0590' => Math.Max(1, 0.4 * length), // Cyrillic
                    < '\u0780' => Math.Max(1, 0.36 * length), // Hebrew, Arabic
                    >= '\u3040' and < '\uA000' => 0.88 * length, // Japanese, Chinese
                    >= '\uAC00' and < '\uD7A4' => 0.65 * length, // Korean
                    _ => length,
                };
            }
            else if (char.IsDigit(c))
            {
                while (i < text.Length && char.IsDigit(text[i])) i++;
                sum += (i - start + 2) / 3 + (start > 0 && text[start - 1] == ' ' ? 1 : 0);
            }
            else if (char.IsWhiteSpace(c))
            {
                var line = c == '\n';
                for (; i < text.Length && char.IsWhiteSpace(text[i]); i++) line |= text[i] == '\n';
                sum += line ? 0.6 : i - start > 1 ? 1 : 0;
            }
            else if (c < '\u2100')
            {
                // Marks in a row are mostly one token, but not a line of a hundred dots.
                while (i < text.Length && i - start < 16 && text[i] < '\u2100' && !char.IsLetterOrDigit(text[i]) && !char.IsWhiteSpace(text[i])) i++;
                sum++;
            }
            else sum++; // a half of an emoji, which has about two
        }
        // In a text of a known language every fifth word is one of these. In between, as in a heading or a mixed text, so is the guess.
        var share = words == 0 ? 0 : Math.Min(1, knownWords / (0.2 * words));
        return (int)Math.Ceiling(sum + share * easy + (1 - share) * hard);
    }
}
