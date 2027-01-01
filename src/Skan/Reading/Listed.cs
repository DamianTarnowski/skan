using System.Collections.ObjectModel;
using System.Diagnostics;

namespace Skan.Reading;

/// <summary>
/// A list that nobody can change any more, equal to another that holds the same. The records of a document keep their lists in it, so two of them are compared by what is in them, and whoever gave
/// the list may go on using it for something else.
/// </summary>
[DebuggerDisplay("Count = {Count}")]
internal sealed class Listed<T> : ReadOnlyCollection<T>, IEquatable<Listed<T>>
{
    private static readonly Listed<T> Nothing = new([]);

    private Listed(T[] items) : base(items) { }

    public static IReadOnlyList<T> Of(IReadOnlyList<T> items) => items switch
    {
        null => throw new ArgumentNullException(nameof(items)),
        Listed<T> => items,
        { Count: 0 } => Nothing,
        _ => new Listed<T>([.. items]),
    };

    public bool Equals(Listed<T>? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || other.Count != Count) return false;
        for (var i = 0; i < Count; i++) if (!EqualityComparer<T>.Default.Equals(this[i], other[i])) return false;
        return true;
    }

    public override bool Equals(object? other) => Equals(other as Listed<T>);

    public override int GetHashCode()
    {
        // The first few are enough to tell lists apart, and a document may have a million of them.
        var hash = new HashCode();
        hash.Add(Count);
        for (var i = 0; i < Count && i < 8; i++) hash.Add(this[i]);
        return hash.ToHashCode();
    }
}

/// <summary>Bytes that are equal to others with the same contents.</summary>
internal readonly struct Bytes(ReadOnlyMemory<byte> memory) : IEquatable<Bytes>
{
    public ReadOnlyMemory<byte> Memory => memory;

    public bool Equals(Bytes other) => memory.Span.SequenceEqual(other.Memory.Span);

    public override bool Equals(object? other) => other is Bytes bytes && Equals(bytes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(memory.Length);
        hash.AddBytes(memory.Span[..Math.Min(memory.Length, 64)]);
        return hash.ToHashCode();
    }
}
