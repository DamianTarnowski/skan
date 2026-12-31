namespace Skan.Office;

/// <summary>A list that may become very long. It is kept in pieces, because a list that doubles its room holds everything twice, and three times as much room as it needs, just when memory is short.</summary>
internal sealed class PieceList<T>
{
    private const int Bits = 10, Size = 1 << Bits, First = 16;

    private readonly List<T[]> _pieces = [];

    public int Count { get; private set; }

    public ref T this[int index] => ref _pieces[index >> Bits][index & Size - 1];

    public void Add(in T item)
    {
        int piece = Count >> Bits, at = Count & Size - 1;
        if (piece == _pieces.Count) _pieces.Add(new T[piece == 0 ? First : Size]);
        else if (at == _pieces[piece].Length) _pieces[piece] = Grown(_pieces[piece]); // only the first one starts small, for the many sheets with a few cells
        _pieces[piece][at] = item;
        Count++;
    }

    /// <summary>Forgets everything after so many items.</summary>
    public void Cut(int count)
    {
        for (var i = count; i < Count; i++) this[i] = default!;
        Count = count;
    }

    /// <summary>Gives back the memory of what lies before an item and will not be asked for again.</summary>
    public void Leave(int index)
    {
        for (var piece = (index >> Bits) - 1; piece >= 0 && _pieces[piece].Length > 0; piece--) _pieces[piece] = [];
    }

    private static T[] Grown(T[] piece)
    {
        Array.Resize(ref piece, Math.Min(piece.Length * 2, Size));
        return piece;
    }
}
