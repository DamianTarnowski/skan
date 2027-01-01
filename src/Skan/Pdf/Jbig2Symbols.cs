using System.Buffers.Binary;
using Skan.Reading;

namespace Skan.Pdf;

/// <summary>Letters: dictionaries of small pictures, and text that says which of them stand where.</summary>
internal sealed partial class Jbig2Reader
{
    private const int MostSymbols = 1 << 20;

    /// <summary>The symbols a dictionary gives to others, and what its coder had learned when they may go on from there.</summary>
    private sealed record Symbols(Jbig2Picture[] Items, byte[]? Direct, byte[]? Refined);

    /// <summary>How the text of a region is written (tables 9 and 17).</summary>
    private sealed class Text
    {
        public bool Huffman, Refined, Turned;

        /// <summary>The height of a strip of text is 1 shifted by this.</summary>
        public int StripBits;

        /// <summary>The corner of a symbol whose place is told.</summary>
        public bool AtTop = true, AtRight;
        public Jbig2Operator How;

        /// <summary>Is added to every distance between symbols.</summary>
        public int Gap;
        public int Template;
        public sbyte[] Places = [];

        /// <summary>Without a table for them, numbers of symbols are written with so many bits.</summary>
        public int NumberBits;
        public Jbig2Table? Numbers;

        /// <summary>What the coder has learned about refined symbols.</summary>
        public byte[] States = [];
        public required Value Strip, First, Next, InStrip, IsRefined, MoreWidth, MoreHeight, ShiftX, ShiftY;
        public Jbig2Table? Size;
        public required byte[] NumberStates;
    }

    /// <summary>A kind of number, written either with a table of codes or with states of the arithmetic coder.</summary>
    private readonly struct Value(Jbig2Table? table)
    {
        private readonly Jbig2Number? _number = table is null ? new() : null;

        public bool Read(ref Jbig2Arithmetic coder, ref Jbig2Bits bits, out long value)
        {
            if (table is not null) return table.Read(ref bits, out value);
            value = _number!.Read(ref coder);
            return true;
        }

        /// <summary>The same where a list cannot end.</summary>
        public bool ReadNumber(ref Jbig2Arithmetic coder, ref Jbig2Bits bits, out long value) => Read(ref coder, ref bits, out value) && value != Jbig2Number.End;
    }

    /// <summary>The number of a symbol (6.4.10).</summary>
    private static bool ReadSymbolNumber(Text text, ref Jbig2Arithmetic coder, ref Jbig2Bits bits, out long number)
    {
        if (text.Numbers is not null) return text.Numbers.Read(ref bits, out number);
        if (text.Huffman)
        {
            number = bits.Take(text.NumberBits);
            return !bits.Overrun;
        }
        var before = 1;
        for (var i = 0; i < text.NumberBits; i++) before = before << 1 | coder.Decide(ref text.NumberStates[before]);
        number = before - (1 << text.NumberBits);
        return true;
    }

    /// <summary>Draws the symbols of a text (6.4.5). False when the data are damaged; what was drawn before that stays.</summary>
    private bool DrawText(Text text, ref Jbig2Arithmetic coder, ref Jbig2Bits bits, Jbig2Picture on, long count, List<Jbig2Picture> symbols)
    {
        if (!text.Strip.ReadNumber(ref coder, ref bits, out var strip)) return false;
        strip = -strip << text.StripBits;
        long first = 0;
        for (long done = 0; done < count;)
        {
            if (!text.Strip.ReadNumber(ref coder, ref bits, out var down) || !text.First.ReadNumber(ref coder, ref bits, out var along)) return false;
            strip += down << text.StripBits;
            first += along;
            for (var at = first; ;)
            {
                _context.Work(4);
                if (!text.Huffman && !coder.GoesOn(_context)) return false;
                long inStrip = 0;
                if (text.StripBits > 0)
                {
                    if (text.Huffman) inStrip = bits.Take(text.StripBits);
                    else if (!text.InStrip.ReadNumber(ref coder, ref bits, out inStrip)) return false;
                }
                if (!ReadSymbolNumber(text, ref coder, ref bits, out var number) || number >= symbols.Count) return false;
                var symbol = symbols[(int)number];
                if (text.Refined)
                {
                    long refined;
                    if (text.Huffman) refined = bits.Bit();
                    else if (!text.IsRefined.ReadNumber(ref coder, ref bits, out refined)) return false;
                    if (refined != 0)
                    {
                        if (!text.MoreWidth.ReadNumber(ref coder, ref bits, out var width) || !text.MoreHeight.ReadNumber(ref coder, ref bits, out var height)) return false;
                        if (RefineSymbol(text, ref coder, ref bits, symbol, symbol.Width + width, symbol.Height + height, width >> 1, height >> 1) is not { } better) return false;
                        symbol = better;
                    }
                }
                // The place along the text goes from one edge of a symbol to the other, before or after it is drawn.
                var length = (text.Turned ? symbol.Height : symbol.Width) - 1;
                var fromEnd = text.Turned ? !text.AtTop : text.AtRight;
                if (fromEnd) at += length;
                var (x, y) = text.Turned ? (strip + inStrip, at) : (at, strip + inStrip);
                Draw(on, symbol, text.AtRight ? x - symbol.Width + 1 : x, text.AtTop ? y : y - symbol.Height + 1, text.How);
                if (!fromEnd) at += length;
                done++;
                if (!text.Next.Read(ref coder, ref bits, out var distance)) return done == count; // some writers leave out the end of the last strip
                if (distance == Jbig2Number.End) break;
                if (done == count) return false;
                at += distance + text.Gap;
            }
        }
        return true;
    }

    /// <summary>A symbol that is a better version of another (6.4.11). The shifts given are added to those in the data.</summary>
    private Jbig2Picture? RefineSymbol(Text text, ref Jbig2Arithmetic coder, ref Jbig2Bits bits, Jbig2Picture old, long width, long height, long shiftX, long shiftY)
    {
        if (!text.ShiftX.ReadNumber(ref coder, ref bits, out var x) || !text.ShiftY.ReadNumber(ref coder, ref bits, out var y)) return null;
        long size = 0;
        if (text.Huffman && (!text.Size!.Read(ref bits, out size) || size < 0)) return null;
        if (New(width, height) is not { } better) return null;
        if (!text.Huffman) return Refine(ref coder, text.States, better, text.Template, false, text.Places, old, shiftX + x, shiftY + y) ? better : null;
        // Between Huffman codes stands a piece for the arithmetic coder, on whole bytes and with its length before it.
        bits.Align();
        var rest = bits.Rest;
        var own = new Jbig2Arithmetic(rest[..(int)Math.Min(size, rest.Length)]);
        if (!Refine(ref own, text.States, better, text.Template, false, text.Places, old, shiftX + x, shiftY + y)) return null;
        bits.Align(size);
        return better;
    }

    /// <summary>Hands out the tables a segment names itself, one after the other, where it does not take a standard one.</summary>
    private struct Tables(List<Jbig2Table> own)
    {
        private int _next;

        /// <summary>False once a table was asked for that is not there.</summary>
        public bool Good { get; private set; } = true;

        /// <summary>0 is the first of the standard tables given, 1 the second and so on, 3 one that came with the file.</summary>
        public Jbig2Table Pick(int choice, params ReadOnlySpan<int> standard)
        {
            if (choice < standard.Length) return Jbig2Table.Standard(standard[choice]);
            if (choice == 3 && _next < own.Count) return own[_next++];
            Good = false;
            return Jbig2Table.Standard(1);
        }
    }

    /// <summary>All symbols of the dictionaries a segment names, null when there are too many.</summary>
    private List<Jbig2Picture>? Available(List<Symbols> dictionaries)
    {
        long count = 0;
        foreach (var dictionary in dictionaries) count += dictionary.Items.Length;
        _context.Work(dictionaries.Count + count / 16);
        if (count > MostSymbols) return null;
        _context.Unpacked(count * 8);
        var all = new List<Jbig2Picture>((int)count);
        foreach (var dictionary in dictionaries) all.AddRange(dictionary.Items);
        return all;
    }

    /// <summary>A text region (7.4.3).</summary>
    private bool ReadText(Segment segment, Place place, ReadOnlySpan<byte> data, out Jbig2Picture? picture)
    {
        picture = null;
        if (data.Length < 2) return false;
        int flags = BinaryPrimitives.ReadUInt16BigEndian(data), choices = 0;
        data = data[2..];
        bool huffman = (flags & 1) != 0, refined = (flags & 2) != 0;
        if (huffman)
        {
            if (data.Length < 2) return false;
            choices = BinaryPrimitives.ReadUInt16BigEndian(data);
            data = data[2..];
        }
        var template = flags >> 15;
        if (!Places(ref data, refined && template == 0 ? 4 : 0, out var places) || data.Length < 4) return false;
        long count = BinaryPrimitives.ReadUInt32BigEndian(data);
        data = data[4..];
        if (Available(Needed<Symbols>(segment)) is not { } symbols) return false;

        var tables = new Tables(Needed<Jbig2Table>(segment));
        Jbig2Table? Pick(int shift, params ReadOnlySpan<int> standard) => huffman ? tables.Pick(choices >> shift & 3, standard) : null;
        var numberBits = BitsFor(symbols.Count);
        // The tables are handed out in the order in which these lines stand (7.4.3.1.6).
        var first = Pick(0, 6, 7);
        var next = Pick(2, 8, 9, 10);
        var strip = Pick(4, 11, 12, 13);
        var moreWidth = Pick(6, 14, 15);
        var moreHeight = Pick(8, 14, 15);
        var shiftX = Pick(10, 14, 15);
        var shiftY = Pick(12, 14, 15);
        var size = huffman ? tables.Pick((choices >> 14 & 1) * 3, 1) : null;
        if (!tables.Good) return false;
        var text = new Text
        {
            Huffman = huffman, Refined = refined, StripBits = flags >> 2 & 3, AtTop = (flags & 0x10) != 0, AtRight = (flags & 0x20) != 0, Turned = (flags & 0x40) != 0,
            How = (Jbig2Operator)(flags >> 7 & 3), Gap = (flags >> 10 & 31 ^ 16) - 16, Template = template, Places = places, NumberBits = numberBits,
            Strip = new(strip), First = new(first), Next = new(next), InStrip = new(null), IsRefined = new(null), MoreWidth = new(moreWidth), MoreHeight = new(moreHeight),
            ShiftX = new(shiftX), ShiftY = new(shiftY), Size = size,
            NumberStates = huffman ? [] : States(1 << numberBits), States = refined ? States(Jbig2Pixels.RefinementStates) : [],
        };
        var bits = new Jbig2Bits(data);
        if (huffman)
        {
            text.Numbers = Jbig2Table.ParseSymbols(ref bits, symbols.Count, _context);
            if (text.Numbers is null) return false;
        }
        picture = New(place.Width, place.Height);
        if (picture is null) return false;
        if ((flags & 0x200) != 0) picture.Blacken();
        var coder = new Jbig2Arithmetic(huffman ? default : data);
        return DrawText(text, ref coder, ref bits, picture, count, symbols);
    }

    /// <summary>A symbol dictionary (7.4.2, 6.5). Symbols come in classes of the same height, each a little wider than the one before.</summary>
    private Symbols? ReadSymbols(Segment segment, ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return null;
        int flags = BinaryPrimitives.ReadUInt16BigEndian(data);
        data = data[2..];
        bool huffman = (flags & 1) != 0, built = (flags & 2) != 0;
        int template = flags >> 10 & 3, refinement = flags >> 12 & 1;
        if (!Places(ref data, huffman ? 0 : Jbig2Pixels.Places(template), out var places) || !Places(ref data, built && refinement == 0 ? 4 : 0, out var refinedPlaces)
            || data.Length < 8) return null;
        long given = BinaryPrimitives.ReadUInt32BigEndian(data), count = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        data = data[8..];
        var dictionaries = Needed<Symbols>(segment);
        if (Available(dictionaries) is not { } symbols || symbols.Count + count > MostSymbols) return null;
        var before = symbols.Count;

        var tables = new Tables(Needed<Jbig2Table>(segment));
        Jbig2Table? Pick(int choice, params ReadOnlySpan<int> standard) => huffman ? tables.Pick(choice, standard) : null;
        var higher = new Value(Pick(flags >> 2 & 3, 4, 5));
        var wider = new Value(Pick(flags >> 4 & 3, 2, 3));
        var packedSize = Pick((flags >> 6 & 1) * 3, 1);
        var parts = new Value(Pick((flags >> 7 & 1) * 3, 1));
        var runs = new Value(Pick(0, 1));
        if (!tables.Good) return null;

        byte[] direct = [], refined = [];
        if ((flags & 0x100) != 0)
        {
            // Goes on with what the coder learned in the last dictionary named.
            if (dictionaries.Count == 0) return null;
            var last = dictionaries[^1];
            direct = (byte[]?)last.Direct?.Clone() ?? [];
            refined = (byte[]?)last.Refined?.Clone() ?? [];
        }
        if (!huffman && !built && direct.Length != Jbig2Pixels.States(template)) direct = States(Jbig2Pixels.States(template));
        if (built && refined.Length == 0) refined = States(Jbig2Pixels.RefinementStates);
        var numberBits = Math.Max(BitsFor(before + count), huffman ? 1 : 0);
        var text = !built ? null : new Text
        {
            Huffman = huffman, Refined = true, Template = refinement, Places = refinedPlaces, NumberBits = numberBits, States = refined,
            First = new(Pick(0, 6)), Next = new(Pick(0, 8)), Strip = new(Pick(0, 11)), InStrip = new(null), IsRefined = new(null), MoreWidth = new(Pick(0, 15)),
            MoreHeight = new(Pick(0, 15)), ShiftX = new(Pick(0, 15)), ShiftY = new(Pick(0, 15)), Size = Pick(0, 1), NumberStates = huffman ? [] : States(1 << numberBits),
        };

        var coder = new Jbig2Arithmetic(huffman ? default : data);
        var bits = new Jbig2Bits(data);
        var widths = new List<int>();
        for (long height = 0; symbols.Count < before + count;)
        {
            _context.Work(8);
            if (!huffman && !coder.GoesOn(_context)) return null;
            if (!higher.ReadNumber(ref coder, ref bits, out var more)) return null;
            height += more;
            if (height is < 0 or > LongestSide) return null;
            long width = 0, together = 0;
            widths.Clear();
            while (true)
            {
                _context.Work(8);
                if (!huffman && !coder.GoesOn(_context)) return null;
                if (!wider.Read(ref coder, ref bits, out more)) return null;
                if (more == Jbig2Number.End) break;
                width += more;
                together += width;
                if (width is < 0 or > LongestSide || symbols.Count + widths.Count >= before + count) return null;
                if (huffman && !built)
                {
                    widths.Add((int)width);
                    continue;
                }
                Jbig2Picture? symbol;
                if (!built)
                {
                    symbol = New(width, height);
                    if (symbol is null || !Direct(ref coder, direct, symbol, template, false, places)) return null;
                }
                else
                {
                    if (!parts.ReadNumber(ref coder, ref bits, out var instances)) return null;
                    if (instances == 1)
                    {
                        if (!ReadSymbolNumber(text!, ref coder, ref bits, out var number) || number >= symbols.Count) return null;
                        symbol = RefineSymbol(text!, ref coder, ref bits, symbols[(int)number], width, height, 0, 0);
                    }
                    else
                    {
                        symbol = New(width, height);
                        if (symbol is not null && !DrawText(text!, ref coder, ref bits, symbol, instances, symbols)) return null;
                    }
                    if (symbol is null) return null;
                }
                symbols.Add(symbol);
            }
            if (widths.Count > 0 && !ReadTogether(ref bits, packedSize!, widths, together, height, symbols)) return null;
        }

        // Which symbols others may use is told in runs: so many not, so many yes, and so on.
        var items = new List<Jbig2Picture>();
        var use = false;
        for (var at = 0; at < symbols.Count; use = !use)
        {
            _context.Work(4);
            if (!runs.ReadNumber(ref coder, ref bits, out var run) || run < 0 || run > symbols.Count - at) return null;
            _context.Unpacked(use ? run * 8 : 0);
            if (use) items.AddRange(symbols.GetRange(at, (int)run));
            at += (int)run;
        }
        if (items.Count != given) _damaged = true;
        var keeps = (flags & 0x200) != 0;
        return new(items.ToArray(), keeps ? direct : null, keeps ? refined : null);
    }

    /// <summary>The symbols of one height side by side in one picture (6.5.9), plain or packed as a fax.</summary>
    private bool ReadTogether(ref Jbig2Bits bits, Jbig2Table sizes, List<int> widths, long width, long height, List<Jbig2Picture> symbols)
    {
        if (!sizes.Read(ref bits, out var size) || size < 0 || New(width, height) is not { } all) return false;
        bits.Align();
        var rest = bits.Rest;
        var packed = size > 0;
        if (!packed) size = all.Bytes.Length;
        if (size > rest.Length) return false;
        rest = rest[..(int)size];
        if (packed) CcittFax.DecodeInto(rest, all.Bytes, all.Width, all.Height, _context, out _);
        else
        {
            rest.CopyTo(all.Bytes);
            all.CleanEdge();
        }
        bits.Align(size);
        long x = 0;
        foreach (var own in widths)
        {
            if (New(own, height) is not { } symbol) return false;
            Draw(symbol, all, -x, 0, Jbig2Operator.Replace);
            symbols.Add(symbol);
            x += own;
        }
        return true;
    }
}
