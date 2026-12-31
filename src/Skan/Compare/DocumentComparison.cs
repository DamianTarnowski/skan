using Skan.Compare;

namespace Skan;

/// <summary>
/// What differs between two versions of a document, also when one is a Word file and the other a PDF: for a program, for a person who is going to sign, and for a language model.
/// <para>The words are compared, in the order in which people read them. Where lines, pages and paragraphs end, how words are divided, which quotation marks and dashes are used, what is
/// printed on every page and which numbers a program put in front of paragraphs is not a difference; <see cref="CompareOptions"/> changes some of that. The look of the text, pictures,
/// formulas behind the cells of a sheet, text that people would not see (<see cref="Document.Hidden"/>) and tracked changes (<see cref="Document.Changes"/>) are not compared, and what
/// could not be read cannot be: look at <see cref="OlderWarnings"/> and <see cref="NewerWarnings"/> before saying that two documents are the same.</para>
/// </summary>
public sealed partial record DocumentComparison
{
    private DocumentComparison() { }

    /// <summary>The differences, in the order of the newer document. What was removed stands where it was.</summary>
    public IReadOnlyList<Difference> Differences { get; private init; } = [];

    /// <summary>How many more there are than <see cref="CompareOptions.MaxDifferences"/>.</summary>
    public int Omitted { get; private init; }

    /// <summary>
    /// Whether some parts were compared only roughly, because the documents are too long and too different for <see cref="CompareOptions.MaxWork"/>. Nothing is missing then, but a text may be
    /// given as removed and added though only some words of it differ, or it was moved.
    /// </summary>
    public bool IsRough { get; private init; }

    /// <summary>How much of the text both documents have, from 0 to 1. Far below a half they are hardly two versions of one document.</summary>
    public double Likeness { get; private init; }

    /// <summary>How many paragraphs have only another number in front of them, as after one was put in. They are not among the <see cref="Differences"/> unless <see cref="CompareOptions.Exact"/> asks for them.</summary>
    public int Renumbered { get; private init; }

    /// <summary>What could not be read in the older document, and so was not compared.</summary>
    public IReadOnlyList<Warning> OlderWarnings { get; private init; } = [];

    /// <summary>What could not be read in the newer document, and so was not compared.</summary>
    public IReadOnlyList<Warning> NewerWarnings { get; private init; } = [];

    /// <summary>Compares two versions of a document.</summary>
    /// <param name="older">The older one.</param>
    /// <param name="newer">The newer one.</param>
    /// <param name="options">What counts as a difference, and how much work to do.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static DocumentComparison Compare(Document older, Document newer, CompareOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(older);
        ArgumentNullException.ThrowIfNull(newer);
        options ??= CompareOptions.Default;
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        var effort = new Effort(options.MaxWork, cancellationToken);
        var names = new WordNames();
        var collector = new Collector(older, newer, options);
        var streams = new List<(WordList A, WordList B, List<Edit> Edits, List<Move> Moves)>();
        // Notes and comments stand somewhere among the text, and where that is each program decides for itself, so they are compared apart from it.
        Compare(b => b.Role is not (BlockRole.PageHeader or BlockRole.PageFooter or BlockRole.Footnote or BlockRole.Comment));
        Compare(b => b.Role == BlockRole.Footnote);
        MoveFinder.Settle(streams[0].A, streams[0].B, streams[0].Edits, streams[1].A, streams[1].B, streams[1].Edits, effort);
        if (options.Comments) Compare(b => b.Role == BlockRole.Comment);
        if (options.PageHeadersAndFooters)
        {
            Compare(b => b.Role == BlockRole.PageHeader, once: true);
            Compare(b => b.Role == BlockRole.PageFooter, once: true);
        }
        long all = 0, other = 0;
        foreach (var (a, b, edits, moves) in streams)
        {
            all += Words(a, 0, a.Words.Length) + Words(b, 0, b.Words.Length);
            foreach (var edit in edits.Concat(moves.SelectMany(m => m.Inside))) other += Words(a, edit.A0, edit.A1) + Words(b, edit.B0, edit.B1);
            collector.Add(a, b, edits, moves);
        }
        var differences = collector.Describe();
        return new()
        {
            Differences = differences, Omitted = collector.Omitted, IsRough = effort.IsOut, Renumbered = collector.Renumbered,
            Likeness = all == 0 ? 1 : 1 - (double)other / all, OlderWarnings = older.Warnings, NewerWarnings = newer.Warnings,
        };

        void Compare(Func<Block, bool> wanted, bool once = false)
        {
            var a = new WordList(older, names, options.Exact, effort).Read(once ? Once(wanted) : wanted);
            var b = new WordList(newer, names, options.Exact, effort).Read(once ? Once(wanted) : wanted);
            var aligner = new Aligner(a, b, effort);
            var edits = aligner.Find();
            streams.Add((a, b, edits, new MoveFinder(a, b, aligner, effort).Take(edits)));
        }

        static int Words(WordList list, int from, int to)
        {
            var count = 0;
            for (var i = from; i < to; i++) if (list.Names.Weight(list.Words[i].Id) > 0) count++;
            return count;
        }

        // What stands on every page is one text, whatever the number of the page in it.
        static Func<Block, bool> Once(Func<Block, bool> wanted)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            return b => wanted(b) && (b is not TextBlock text || seen.Add(string.Concat(text.Text.Where(c => !char.IsAsciiDigit(c)))));
        }
    }

    /// <summary>What was found, for the log. Holds nothing from the documents.</summary>
    public override string ToString() => $"{Differences.Count + Omitted} differences, {Differences.Count(d => d.NumbersDiffer)} of them in numbers{(IsRough ? ", compared roughly" : "")}";
}
