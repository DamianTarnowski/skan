namespace Skan.Values;

/// <summary>What the marks around a number say about its sign.</summary>
internal enum Sign : byte
{
    Plus,
    Minus,
    /// <summary>In brackets inside a sentence, which are nearly always only brackets.</summary>
    PlusInBrackets,
    /// <summary>It cannot be told: (12) alone in a cell, a dash apart from the number.</summary>
    Unsure,
}

/// <summary>A number as it is printed at characters <paramref name="Start"/> to <paramref name="End"/> of a text, with its sign and percent mark.</summary>
/// <param name="Start">Where it starts.</param>
/// <param name="End">Where it ends.</param>
/// <param name="Value">Its value without the sign, as printed: 12 for 12%. With <paramref name="Doubt"/> the one with groups: 1234 for "1,234".</param>
/// <param name="Doubt">The mark that may be either one of groups or that of decimals; 0 when there is no such.</param>
internal readonly record struct PrintedNumber(int Start, int End, decimal Value, char Doubt)
{
    public Sign Sign { get; init; }
    /// <summary>100 for a percentage, 1000 for ‰, otherwise 1.</summary>
    public short Of { get; init; } = 1;
    /// <summary>The noughts that a word after it stands for: 6 for "1.2 million", otherwise 0.</summary>
    public byte Noughts { get; init; }
    /// <summary>How many characters after <see cref="End"/> that word takes, with the space before it.</summary>
    public byte Word { get; init; }
    /// <summary>Whether something else than the marks makes the number doubtful, such as the end of a line in its middle.</summary>
    public bool IsLoose { get; init; }
    /// <summary>Whether it is doubtful only because it stands beside another with such a word, as both parts of "1 mln 200 tys." do.</summary>
    public bool IsPart { get; init; }
    /// <summary>Of an amount in parts the first one: 1,000,000 of "1 mln 200 tys."; otherwise 0.</summary>
    public decimal First { get; init; }
    /// <summary>Whether nothing but the number and its currency stands in the text.</summary>
    public bool IsAll { get; init; }
    /// <summary>Whether it stands in brackets alone in its cell.</summary>
    public bool InBrackets { get; init; }
    /// <summary>The mark of decimals that this number proves, and how well (0 to 3).</summary>
    public DecimalMark Proves { get; init; }
    public byte Proof { get; init; }
    /// <summary>Whether the only mark in it is that of the decimals, so that a digit left out may have made it.</summary>
    public bool IsSingleMark { get; init; }
    /// <summary>The power of ten that the last digit counts: -2 for 1.25.</summary>
    public short LastDigit { get; init; }
    /// <summary>The number behind the text of a cell, when the cell shows it rounded or in thousands.</summary>
    public decimal? Behind { get; init; }

    /// <summary>Whether a currency, a percent mark or a word such as "million" stands with it.</summary>
    public bool HasUnit { get; init; }
    /// <summary>What the table says it is to be multiplied by: 1000 under "w tys. zł".</summary>
    public CellScale Under { get; init; } = CellScale.None;

    /// <summary>The other reading of a doubtful one: 1.234 for "1,234". It always has three decimals.</summary>
    public decimal Other => Value * 0.001m;

    /// <summary>The number once it is known how numbers are written here.</summary>
    public PrintedNumber In(DecimalMark mark) => Doubt == 0 || mark == DecimalMark.Unknown ? this
        : (Doubt == ',') == (mark == DecimalMark.Comma) ? this with { Value = Other, Doubt = '\0', LastDigit = -3 } : this with { Doubt = '\0' };

    /// <summary>The value with its sign, as a part of one when it is a percentage and in full when it is "1.2 million"; null when there is any doubt.</summary>
    public decimal? Settled => Doubt != 0 || IsLoose || Sign == Sign.Unsure ? null : (Sign == Sign.Minus ? -Value : Value) * Power / Of;

    /// <summary>What the word after it multiplies it by.</summary>
    public decimal Power => Noughts switch { 3 => 1_000m, 6 => 1_000_000m, 9 => 1_000_000_000m, 12 => 1_000_000_000_000m, _ => 1m };

    /// <summary>Whether it says this value: 0 when not, 1 when it surely does, 2 when it may.</summary>
    public int Says(decimal value)
    {
        var size = Math.Abs(value);
        if (value != 0 && Sign is not Sign.Unsure && (value < 0 ? Sign == Sign.Plus : Sign == Sign.Minus)) return 0;
        var other = Doubt != 0 && Is(Other * Power, size);
        // "1.2 million" says 1,200,000. Who looks for 1.2 is shown it too, but not as what was meant.
        if (First != 0 && (size == First || size == Value - First)) return 2; // one part of it
        if (!other && !Is(Value * Power, size)) return Noughts != 0 && (Is(Value, size) || Doubt != 0 && Is(Other, size)) ? 2 : 0;
        return Doubt != 0 && Value != 0 || IsLoose || value != 0 && (Sign == Sign.Unsure || Sign == Sign.PlusInBrackets && value < 0) ? 2 : 1;
    }

    /// <summary>The same for a value without the noughts that the heading of the table took away: 0 when it does not say it, 1 when it surely does, 2 when it may.</summary>
    public int SaysInFull(decimal value)
    {
        if (Under.Noughts == 0) return 0;
        var part = value / Under.Times;
        if (part * Under.Times != value) return 0;
        // Of a cell of a sheet the heading is about what it holds. Where that is shown in thousands already, the two are the same and the value was found before.
        if (Behind is { } exact) return exact == part && Shows(exact, 1) ? Under.IsSure ? 1 : 2 : 0;
        var says = Says(part);
        return says == 1 && !Under.IsSure ? 2 : says;
    }

    /// <summary>The number as the one behind the cell decides it, when the text shows that one, rounded or in thousands; otherwise null.</summary>
    public PrintedNumber? Showing(decimal exact)
    {
        // Many sheets show a loss in red and without its sign, so only a minus too many speaks against it.
        if (exact > 0 && Value != 0 && Sign == Sign.Minus) return null;
        var known = this with { Sign = exact < 0 && Value != 0 ? Sign.Minus : Sign.Plus, IsLoose = false, Behind = exact };
        // 1.234 over 1234 has groups, and over 1.234 decimals. Over 1234000 it may be either, in thousands or in millions, so there the mark stays in doubt.
        if (Doubt != 0)
            foreach (var mark in (ReadOnlySpan<DecimalMark>)[DecimalMark.Point, DecimalMark.Comma])
                if (In(mark) is var one && one.Shows(exact, 1)) return known with { Value = one.Value, LastDigit = one.LastDigit, Doubt = '\0', Proves = mark, Proof = 3 };
        for (var thousands = 1.0; thousands <= 1e9; thousands *= 1000)
        {
            if (Shows(exact, thousands)) return known;
            if (Value == 0) break;
        }
        return null;
    }

    /// <summary>Whether it is the number behind its cell, perhaps rounded, and not that number in thousands.</summary>
    public bool ShowsInFull(decimal exact) => Shows(exact, 1);

    private bool Shows(decimal exact, double thousands)
    {
        var (size, printed, room) = (Math.Abs((double)exact), (double)Value / Of, 0.5000001 * Math.Pow(10, LastDigit) / Of);
        return Math.Abs(printed * thousands - size) <= room * thousands + 1e-12 * size;
    }

    /// <summary>12% is both 12 and 0.12.</summary>
    private bool Is(decimal printed, decimal wanted) => printed == wanted || Of != 1 && printed / Of == wanted;
}

/// <summary>Adds up what the numbers of a table or a document prove about how they are written.</summary>
internal struct Habit
{
    private const int Enough = 3, Times = 4;
    private int _comma, _point;

    public void Add(in PrintedNumber number)
    {
        if (number.Proves == DecimalMark.Comma) _comma += number.Proof; else if (number.Proves == DecimalMark.Point) _point += number.Proof;
    }

    public void Add(DecimalMark mark, int proof)
    {
        if (mark == DecimalMark.Comma) _comma += proof; else if (mark == DecimalMark.Point) _point += proof;
    }

    public void Add(in Habit other)
    {
        _comma += other._comma;
        _point += other._point;
    }

    /// <summary>One plain proof is enough when hardly anything speaks against it.</summary>
    public readonly DecimalMark Mark => _comma >= Enough && _comma >= (long)Times * _point ? DecimalMark.Comma : _point >= Enough && _point >= (long)Times * _comma ? DecimalMark.Point : DecimalMark.Unknown;
}
