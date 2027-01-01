using System.Globalization;
using System.Text;

namespace Skan.Answering;

/// <summary>
/// Finds the pieces of a document that have the most to do with some words, by how rare the words are in it (BM25). No index and no model: a document is searched in the time it takes to read its
/// text once, and the same words always give the same pieces.
/// </summary>
internal static class Search
{
    public const int PieceLength = 1_800, MostWords = 60;
    /// <summary>Words are compared by their beginning, for languages that change the end of a word: "umowy", "umowie", "umową".</summary>
    private const int Beginning = 6;

    /// <summary>The best pieces, the best one first, as many as fit in so many characters and at least one. Empty when none has any of the words.</summary>
    public static IReadOnlyList<Chunk> Best(Document document, string words, int most)
    {
        var asked = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var word in Words(words))
            if (asked.Count < MostWords) asked.TryAdd(word, asked.Count);
        if (asked.Count == 0) return [];
        var pieces = document.Chunks(new() { MaxTokens = PieceLength, MinTokens = PieceLength / 8, CountTokens = t => t.Length, IncludeAddress = true });
        var counts = new int[pieces.Count][];
        var lengths = new int[pieces.Count];
        var holding = new int[asked.Count];
        for (var i = 0; i < pieces.Count; i++)
        {
            var count = counts[i] = new int[asked.Count];
            foreach (var word in Words(pieces[i].Text))
            {
                lengths[i]++;
                if (asked.TryGetValue(word, out var index) && count[index]++ == 0) holding[index]++;
            }
        }
        var average = Math.Max(1, lengths.Sum(l => (double)l) / Math.Max(1, lengths.Length));
        var scores = new double[pieces.Count];
        for (var i = 0; i < pieces.Count; i++)
            for (var w = 0; w < holding.Length; w++)
                if (counts[i][w] is > 0 and var n)
                    scores[i] += Math.Log(1 + (pieces.Count - holding[w] + 0.5) / (holding[w] + 0.5)) * n * 2.2 / (n + 1.2 * (0.25 + 0.75 * lengths[i] / average));
        var best = new List<Chunk>();
        var used = 0;
        foreach (var i in Enumerable.Range(0, pieces.Count).Where(i => scores[i] > 0).OrderByDescending(i => scores[i]).ThenBy(i => i))
        {
            if (best.Count > 0 && used + pieces[i].Text.Length > most) break;
            best.Add(pieces[i]);
            used += pieces[i].Text.Length;
        }
        return best;
    }

    /// <summary>Whether there is a word in it that can be looked for.</summary>
    public static bool HasWords(string text) => Words(text).Any();

    /// <summary>The words of a text, small and without accents, cut to their beginning; a single letter is none, but a figure is. Where words are not parted by spaces, each sign counts as one.</summary>
    private static IEnumerable<string> Words(string text)
    {
        var word = new StringBuilder(Beginning);
        var (length, digits) = (0, true);
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && length > 0 && text[i] >= '\u0300' && char.GetUnicodeCategory(text[i]) == UnicodeCategory.NonSpacingMark) continue; // an accent typed on its own
            var isWhole = i < text.Length && text[i] is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF';
            if (i < text.Length && !isWhole && char.IsLetterOrDigit(text[i]))
            {
                length++;
                if (!char.IsAsciiDigit(text[i])) digits = false;
                if (word.Length < Beginning) word.Append(Plain(char.ToLowerInvariant(text[i])));
                continue;
            }
            if (length > 1 || length > 0 && digits) yield return word.ToString();
            if (isWhole) yield return text[i].ToString();
            word.Clear();
            (length, digits) = (0, true);
        }
    }

    /// <summary>A letter without its accent, for the languages of Europe written in Latin letters. A question is often typed without them.</summary>
    private static char Plain(char letter) => letter switch
    {
        < 'ß' => letter,
        'ą' or 'à' or 'á' or 'â' or 'ã' or 'ä' or 'å' or 'ă' or 'ā' => 'a',
        'ć' or 'ç' or 'č' => 'c',
        'ď' or 'đ' => 'd',
        'ę' or 'è' or 'é' or 'ê' or 'ë' or 'ě' or 'ė' or 'ē' => 'e',
        'ğ' or 'ģ' => 'g',
        'ì' or 'í' or 'î' or 'ï' or 'ī' or 'į' or 'ı' => 'i',
        'ł' or 'ľ' or 'ĺ' or 'ļ' => 'l',
        'ń' or 'ñ' or 'ň' or 'ņ' => 'n',
        'ó' or 'ò' or 'ô' or 'õ' or 'ö' or 'ő' or 'ø' => 'o',
        'ř' or 'ŕ' => 'r',
        'ś' or 'š' or 'ş' or 'ș' or 'ß' => 's',
        'ť' or 'ţ' or 'ț' => 't',
        'ù' or 'ú' or 'û' or 'ü' or 'ů' or 'ű' or 'ū' or 'ų' => 'u',
        'ý' or 'ÿ' => 'y',
        'ź' or 'ż' or 'ž' => 'z',
        _ => letter,
    };

    /// <summary>Where a piece stands, for the line above it.</summary>
    public static string Place(Chunk piece)
    {
        var to = new StringBuilder();
        if (piece.Page is { } page) to.Append(CultureInfo.InvariantCulture, $"page {page}{(piece.LastPage is { } last && last != page ? $" to {last}" : "")}");
        if (to.Length == 0) to.Append(CultureInfo.InvariantCulture, $"piece {piece.Index + 1}");
        if (piece.Scale != 1) to.Append(CultureInfo.InvariantCulture, $", numbers in its table that have no unit of their own are to be multiplied by {piece.Scale:0}");
        return to.ToString();
    }
}
