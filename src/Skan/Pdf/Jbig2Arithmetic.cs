using System.Numerics;
using System.Runtime.CompilerServices;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>
/// The arithmetic decoder (T.88, annex E). Every decision is made with a state of its own, a byte that learns how likely each answer is.
/// After the end of the data come ones, as the standard has it, so there is always an answer, and who calls must ask with <see cref="GoesOn"/> whether it still means anything.
/// </summary>
internal ref struct Jbig2Arithmetic
{
    private readonly ReadOnlySpan<byte> _data;

    // The standard keeps C, how far the code lies above the lower end of the interval, and A, how long the interval is. Here is A - C instead of C,
    // which does not change when the likelier answer comes, so most decisions cost one subtraction and one comparison. Both stand 16 bits higher.
    private uint _interval, _below;
    private int _at, _bits, _read, _counted, _after;
    private bool _hasEnded;

    /// <summary>
    /// How often it may be asked after the end whether the data go on. Ones at the end need not be written, so a good picture may go on for a while without data,
    /// but a few bytes could also ask for a page of a thousand million pixels.
    /// </summary>
    private const int MostAfter = 2048;

    /// <summary>
    /// Counts the work of the bytes that were used since the last time; noise is the dearest, a byte of it takes as long as a hundred pixels of white paper.
    /// To be asked every few thousand pixels. False when the data ended long ago.
    /// </summary>
    public bool GoesOn(ReadContext context)
    {
        context.Work(6L * (_read - _counted));
        _counted = _read;
        if (!_hasEnded) return true;
        context.Work(2048);
        return ++_after <= MostAfter;
    }

    public Jbig2Arithmetic(ReadOnlySpan<byte> data)
    {
        _data = data;
        _below = 0u - (uint)(Byte(0) << 16);
        NextByte();
        _below = 0x8000_0000 + (_below << 7);
        _bits -= 7;
        _interval = 0x8000_0000;
    }

    private readonly int Byte(int at) => (uint)at < (uint)_data.Length ? _data[at] : 0xFF;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Decide(ref byte state)
    {
        var entry = States[state];
        var rest = _interval - (entry & 0xFFFF_0000);
        if (_below > rest || rest < 0x8000_0000) return Exchange(ref state, entry, rest);
        _interval = rest;
        return state & 1;
    }

    /// <summary>
    /// Decides eight times at once when it is easy: the likelier answer is 0 and so likely that nothing has to be moved up in between.
    /// Scans are mostly white paper, so this is what most of the time is saved with. False, with nothing done, when it is not easy.
    /// </summary>
    public bool EightZeros(byte state)
    {
        if ((state & 1) != 0) return false;
        var eight = (ulong)(States[state] & 0xFFFF_0000) << 3;
        if (_interval - 0x8000_0000 < eight || _interval - eight < _below) return false;
        _interval -= (uint)eight;
        return true;
    }

    private int Exchange(ref byte state, uint entry, uint rest)
    {
        var unlikely = entry & 0xFFFF_0000;
        // Where the part for the unlikely answer has become the longer one, the two change places.
        var likelier = rest >= unlikely;
        if (_below > rest)
        {
            _below -= rest;
            _interval = unlikely;
            likelier = !likelier;
        }
        else _interval = rest;
        var answer = likelier ? state & 1 : ~state & 1;
        state = (byte)(likelier ? entry >> 8 : entry);
        for (var need = BitOperations.LeadingZeroCount(_interval); need > 0;)
        {
            if (_bits == 0) NextByte();
            var step = Math.Min(need, _bits);
            _interval <<= step;
            _below <<= step;
            _bits -= step;
            need -= step;
        }
        return answer;
    }

    /// <summary>BYTEIN: after 0xFF only 7 bits count, and above 0x8F it is a mark for the end.</summary>
    private void NextByte()
    {
        _read++;
        if (Byte(_at) != 0xFF)
        {
            _below -= (uint)Byte(++_at) << 8;
            _bits = 8;
        }
        else if (Byte(_at + 1) > 0x8F)
        {
            _below -= 0xFF00;
            _bits = 8;
            _hasEnded = true;
        }
        else
        {
            _below -= (uint)Byte(++_at) << 9;
            _bits = 7;
        }
    }

    /// <summary>
    /// Table E.1. A state is twice the index and one more when black is the likelier answer; an entry holds how likely the other is in the upper half,
    /// then the next state after the likelier answer and the next after the other.
    /// </summary>
    internal static readonly uint[] States = MakeStates();

    private static uint[] MakeStates()
    {
        ReadOnlySpan<ushort> chance =
        [
            0x5601, 0x3401, 0x1801, 0x0AC1, 0x0521, 0x0221, 0x5601, 0x5401, 0x4801, 0x3801, 0x3001, 0x2401, 0x1C01, 0x1601, 0x5601, 0x5401,
            0x5101, 0x4801, 0x3801, 0x3401, 0x3001, 0x2801, 0x2401, 0x2201, 0x1C01, 0x1801, 0x1601, 0x1401, 0x1201, 0x1101, 0x0AC1, 0x09C1,
            0x08A1, 0x0521, 0x0441, 0x02A1, 0x0221, 0x0141, 0x0111, 0x0085, 0x0049, 0x0025, 0x0015, 0x0009, 0x0005, 0x0001, 0x5601,
        ];
        ReadOnlySpan<byte> likelier =
        [
            1, 2, 3, 4, 5, 38, 7, 8, 9, 10, 11, 12, 13, 29, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
            33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 45, 46,
        ];
        ReadOnlySpan<byte> other =
        [
            1, 6, 9, 12, 29, 33, 6, 14, 14, 14, 17, 18, 20, 21, 14, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29,
            30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 46,
        ];
        var states = new uint[256]; // as many as a byte can say, so that no check of the index is needed
        for (var i = 0; i < chance.Length; i++)
            for (var answer = 0; answer < 2; answer++)
            {
                var turns = i is 0 or 6 or 14 ? 1 : 0; // SWITCH
                states[i << 1 | answer] = (uint)(chance[i] << 16 | (likelier[i] << 1 | answer) << 8 | other[i] << 1 | answer ^ turns);
            }
        return states;
    }
}

/// <summary>Numbers written with the arithmetic coder (T.88, annex A). Each kind of number has states of its own.</summary>
internal sealed class Jbig2Number
{
    /// <summary>The "out of band" answer, which ends a list.</summary>
    public const long End = long.MinValue;

    private readonly byte[] _states = new byte[512];

    public long Read(ref Jbig2Arithmetic coder)
    {
        var before = 1;
        var negative = Bits(ref coder, ref before, 1) == 1;
        var value = Bits(ref coder, ref before, 1) == 0 ? Bits(ref coder, ref before, 2)
            : Bits(ref coder, ref before, 1) == 0 ? Bits(ref coder, ref before, 4) + 4
            : Bits(ref coder, ref before, 1) == 0 ? Bits(ref coder, ref before, 6) + 20
            : Bits(ref coder, ref before, 1) == 0 ? Bits(ref coder, ref before, 8) + 84
            : Bits(ref coder, ref before, 1) == 0 ? Bits(ref coder, ref before, 12) + 340
            : Bits(ref coder, ref before, 32) + 4436;
        return !negative ? value : value == 0 ? End : -value;
    }

    private long Bits(ref Jbig2Arithmetic coder, ref int before, int count)
    {
        long value = 0;
        for (; count > 0; count--)
        {
            var bit = coder.Decide(ref _states[before]);
            before = before < 256 ? before << 1 | bit : (before << 1 | bit) & 511 | 256;
            value = value << 1 | (uint)bit;
        }
        return value;
    }
}
