using Skan.Output;
using Skan.Reading;

namespace Skan;

/// <summary>A part of a document small enough to be searched for and shown to a model by itself.</summary>
/// <param name="Index">Its number, from 0.</param>
/// <param name="Text">The text as Markdown.</param>
public sealed record Chunk(int Index, string Text)
{
    /// <summary>The headings it lies under, from the outermost, as plain text. One it starts with is included. When small sections were joined, those of the first one.</summary>
    public IReadOnlyList<string> Headings { get; init => field = Listed<string>.Of(value); } = Listed<string>.Of([]);

    /// <summary>
    /// How the provision is cited that its new text starts with, such as "art. 39 ust. 6", also when "Art. 39" itself stands in a chunk before; null when there are no provisions in it. It is the largest
    /// one that lies in the chunk whole, or the smallest one that the chunk starts in the middle of. See <see cref="Document.Provisions"/>.
    /// </summary>
    public string? Address { get; init; }

    /// <summary>The same for the end of its text. Equal to <see cref="Address"/> when the chunk is one provision or a part of one.</summary>
    public string? LastAddress { get; init; }

    /// <summary>
    /// What its new text belongs to. In a mail this tells what the sender wrote (<see cref="BlockRole.Body"/>) from what is <see cref="BlockRole.Quoted"/> or <see cref="BlockRole.Forwarded"/> and from
    /// the <see cref="BlockRole.Signature"/>: these never share a chunk. Other parts, such as footnotes, may stand in one chunk with the text, and then it is <see cref="BlockRole.Body"/>.
    /// </summary>
    public BlockRole Role { get; init; }

    /// <summary>Whether any of its new text was recognised on a picture and not taken from the file: <see cref="Block.IsRecognized"/>.</summary>
    public bool IsRecognized { get; init; }

    /// <summary>
    /// What the numbers of the tables in it are to be multiplied by, when it is surely the same for all of them that have no unit of their own ("5 EUR", "12%"): 1000 under "w tys. zł" or "in thousands of euros". Worth giving to a model with the text, because
    /// the words that say so may stand in another chunk or only at the top of the page. 1 when nothing says so, and when it differs from column to column. See <see cref="Document.ScalesOf"/>.
    /// </summary>
    public decimal Scale { get; init; } = 1;

    /// <summary>How many tokens <see cref="Text"/> has, by <see cref="ChunkOptions.CountTokens"/>.</summary>
    public int Tokens { get; init; }

    /// <summary>
    /// How many characters at the start of <see cref="Text"/> are repeated from elsewhere: the address, the headings above and the <see cref="ChunkOptions.Overlap"/>. What follows is new,
    /// except for the header of a table that goes on.
    /// </summary>
    public int Repeated { get; init; }

    /// <summary>The page (slide, sheet) it starts on; null in formats without pages.</summary>
    public int? Page { get; init; }

    /// <summary>The page it ends on.</summary>
    public int? LastPage { get; init; }

    /// <summary>Where its new text is on the pages, to be shown to a person: about one area for each block. Empty in formats without places on a page.</summary>
    public IReadOnlyList<PageArea> Areas { get; init => field = Listed<PageArea>.Of(value); } = Listed<PageArea>.Of([]);

    /// <summary>Index in <see cref="Document.Blocks"/> of the block its new text starts in.</summary>
    public int FirstBlock { get; init; }

    /// <summary>Index in <see cref="Document.Blocks"/> of the block it ends in. A long block may go on in the next chunk.</summary>
    public int LastBlock { get; init; }
}

/// <summary>How <see cref="Document.Chunks"/> cuts.</summary>
public sealed record ChunkOptions
{
    /// <summary>The defaults: up to 512 tokens, sections under 64 tokens joined with the next one, no overlap, headings included.</summary>
    public static ChunkOptions Default { get; } = new();

    /// <summary>
    /// Most tokens in a chunk, everything repeated included. It is exceeded only when a single character does not fit.
    /// </summary>
    public int MaxTokens { get; init; } = 512;

    /// <summary>
    /// A new section starts a new chunk, unless the chunk before it would have fewer tokens than this. 0 never joins two sections. The last chunk may be smaller.
    /// </summary>
    public int MinTokens { get; init; } = 64;

    /// <summary>
    /// How many tokens from the end of a chunk to repeat at the start of the next, in whole sentences when they fit. Only where a text was cut because of its length: not
    /// where a section starts, and not in tables, whose header is repeated anyway.
    /// </summary>
    public int Overlap { get; init; }

    /// <summary>
    /// Whether <see cref="Chunk.Text"/> starts with the headings it lies under. A paragraph rarely says what it is about, so both search and a model do better with them.
    /// Outer headings are left out when all would take over a third of the chunk.
    /// </summary>
    public bool IncludeHeadings { get; init; } = true;

    /// <summary>
    /// Whether to cut a law or a contract between its provisions: an article or a section that fits in a chunk is not torn, and of a longer one no paragraph or point that fits. Such a chunk may
    /// stay shorter than <see cref="MinTokens"/>. Makes no difference in a document without <see cref="Document.Provisions"/>.
    /// </summary>
    public bool KeepProvisions { get; init; } = true;

    /// <summary>
    /// Whether <see cref="Chunk.Text"/> starts with a line that says which provisions follow: "art. 39 ust. 6 – art. 40". A model that has to say where it knows something from
    /// cannot tell it otherwise from a chunk that starts in the middle of an article.
    /// </summary>
    public bool IncludeAddress { get; init; }

    /// <summary>
    /// Counts the tokens of a text; give the tokenizer of your model here. It is called about once for each block (twice in a law or a contract) and twice for each chunk, always for short texts except in a very long block.
    /// The default is <see cref="EstimateTokens"/>.
    /// </summary>
    public Func<string, int> CountTokens { get; init; } = EstimateTokens;

    /// <summary>How to write the text of the chunks.</summary>
    public MarkdownOptions Markdown { get; init; } = MarkdownOptions.Default;

    /// <summary>
    /// Guesses the number of tokens from the script, the lengths of words and the language, without any tokenizer. Fitted to o200k_base (GPT-4o and later): on whole Polish and
    /// English texts it is mostly within a tenth of it, but a single chunk may have 15% more tokens than it says, and other tokenizers count differently.
    /// Where the limit is hard, give a real tokenizer or leave a margin.
    /// </summary>
    public static int EstimateTokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TokenEstimate.Of(text);
    }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(MinTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(Overlap);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Overlap, MaxTokens / 2);
        ArgumentNullException.ThrowIfNull(CountTokens);
        ArgumentNullException.ThrowIfNull(Markdown);
    }
}
