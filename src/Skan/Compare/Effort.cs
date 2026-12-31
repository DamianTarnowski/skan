namespace Skan.Compare;

/// <summary>What a comparison may still cost.</summary>
internal sealed class Effort(long steps, CancellationToken cancellation)
{
    private const int StepsToLook = 1 << 18;
    private int _look;

    /// <summary>Whether something was compared only roughly because the work ran out.</summary>
    public bool IsOut { get; private set; }

    /// <summary>How many steps are left.</summary>
    public long Left { get; private set; } = steps;

    public void GiveUp() => IsOut = true;

    /// <summary>Counts steps that were taken.</summary>
    public void Take(long cost)
    {
        Left = Math.Max(0, Left - cost);
        Pass(cost);
    }

    /// <summary>Counts work that is done in any case, because it only goes through the documents.</summary>
    public void Pass(long cost = 1)
    {
        _look += (int)Math.Min(cost, StepsToLook);
        if (_look < StepsToLook) return;
        _look = 0;
        cancellation.ThrowIfCancellationRequested();
    }
}
