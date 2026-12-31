using System.Globalization;

namespace Skan.Pdf.Layout;

/// <summary>
/// Says how deep the items of a list lie. Where they begin does not tell it alone: in laws and contracts "1." is often set in further than the "1)" that belongs to it. So the kind of the mark
/// comes first, and the place decides among marks of one kind and for bullets.
/// </summary>
internal sealed class ListLevels
{
    private const int Deepest = 8;
    private const double Near = 3;

    private readonly record struct Open(string Kind, double Left, int Value);

    private readonly List<Open> _open = [];
    private bool _isInterrupted, _expectsMore;

    /// <summary>A text or a heading that is no item stands between the items.</summary>
    public void Interrupt(bool isHeading)
    {
        if (isHeading) _open.Clear();
        _isInterrupted = true;
    }

    /// <param name="mark">The mark of the item.</param>
    /// <param name="isBullet">Whether it is a sign and no number.</param>
    /// <param name="left">Where the item begins.</param>
    /// <param name="endsOpen">Whether the text of the item ends with a colon, so that what follows belongs to it.</param>
    public int Next(ReadOnlySpan<char> mark, bool isBullet, double left, bool endsOpen)
    {
        var (kind, value) = isBullet ? (mark.ToString(), 0) : Read(mark);
        var same = isBullet ? _open.FindLastIndex(o => o.Kind == kind && Math.Abs(o.Left - left) < Near) : _open.FindLastIndex(o => o.Kind == kind && o.Value == value - 1) is >= 0 and var before ? before : _open.FindLastIndex(o => o.Kind == kind);
        // What follows a colon and starts from one is a list in the item, also when it is a list of the same kind in a text that the item quotes.
        if (!isBullet && value == 1 && _expectsMore) same = -1;
        // The same kind of number starts again further to the right: a list in the list.
        if (!isBullet && same == _open.Count - 1 && same >= 0 && value == 1 && _open[same].Value > 0 && !_isInterrupted && left > _open[same].Left + Near) same = -1;
        // After other text only the next number goes on with a list.
        if (_isInterrupted && !_expectsMore && (same < 0 || !isBullet && value != _open[same].Value + 1 && value != _open[same].Value)) (same, _) = (-1, Clear());
        // "2." after "2)" goes on with a list whose "1." is in the text of a paragraph above.
        if (!isBullet && same < 0 && value > 1 && !_expectsMore) Clear();
        if (same >= 0) _open.RemoveRange(same, _open.Count - same);
        else if (!_expectsMore) while (_open.Count > 0 && left < _open[^1].Left + Near) _open.RemoveAt(_open.Count - 1);
        if (_open.Count > Deepest) _open.RemoveAt(_open.Count - 1);
        _open.Add(new(kind, left, value));
        (_isInterrupted, _expectsMore) = (false, endsOpen);
        return _open.Count - 1;
    }

    private bool Clear()
    {
        _open.Clear();
        return true;
    }

    /// <summary>"12)" is a number and a bracket with the value 12, "b)" a letter and a bracket with the value 2.</summary>
    private static (string Kind, int Value) Read(ReadOnlySpan<char> mark)
    {
        var body = mark.Trim("().");
        var ends = mark.Length > 0 && mark[^1] == ')' ? mark[0] == '(' ? "()" : ")" : ".";
        if (int.TryParse(body.TrimEnd("abcdefghijklmnopqrstuvwxyz"), NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return ("0" + ends, number); // 5a) comes after 5)
        if (body.Length == 1 && char.IsAsciiLetterLower(body[0])) return ("a" + ends, body[0] - 'a' + 1);
        if (body.Length == 1 && char.IsAsciiLetterUpper(body[0])) return ("A" + ends, body[0] - 'A' + 1);
        return ("i" + ends, 0);
    }
}
