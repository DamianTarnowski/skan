using System.Diagnostics;
using Skan.Pdf;
using Skan.Reading;

namespace Skan.Tests;

/// <summary>Pictures packed with CCITTFaxDecode and JBIG2Decode: good ones, damaged ones, and some that were made to cost a lot.</summary>
public class PictureTests
{
    private static ReadContext Context(ReadLimits? limits = null) => new(new ReadOptions(), limits ?? new ReadLimits(), CancellationToken.None);

    private static byte[]? Fax(byte[] data, CcittOptions o) => CcittFax.Decode(data, o, Context());

    private static byte[]? Unpack(Jbig2Writer data, int width, int height) => Jbig2.Decode(data.ToArray(), default, width, height, Context());

    [Theory]
    [InlineData(1, 5)]
    [InlineData(7, 20)]
    [InlineData(8, 20)]
    [InlineData(65, 90)]
    [InlineData(1728, 60)]
    [InlineData(5300, 12)]
    public void A_fax_comes_back(int width, int height)
    {
        var d = Drawing.Make(width, height, width);
        for (var x = 0; x < width; x++) d[x, height / 2] = d[x, height / 2 + 1] = false; // rows with one long run
        var o = new CcittOptions { Columns = width };
        Assert.Equal(d.Rows(), Fax(FaxWriter.Group4(d), o with { K = -1 }));
        Assert.Equal(d.Rows(), Fax(FaxWriter.Group4(d, align: true), o with { K = -1, EncodedByteAlign = true }));
        Assert.Equal(d.Rows(), Fax(FaxWriter.Group4(d, end: false), o with { K = -1, EndOfBlock = false, Rows = height }));
        Assert.Equal(d.Rows(), Fax(FaxWriter.Group3(d), o with { EndOfLine = true }));
        Assert.Equal(d.Rows(), Fax(FaxWriter.Group3(d, align: true), o with { EndOfLine = true, EncodedByteAlign = true }));
        Assert.Equal(d.Rows(), Fax(FaxWriter.Group3(d, marks: false), o with { Rows = height, EndOfBlock = false }));
        Assert.Equal(d.Rows(), Fax(FaxWriter.Group3(d, marks: false, align: true), o with { Rows = height, EndOfBlock = false, EncodedByteAlign = true }));
        Assert.Equal(d.Rows(), Fax(FaxWriter.Group3(d, k: 4), o with { K = 4, EndOfLine = true }));
        Assert.Equal(d.Rows().Select(b => (byte)~b), Fax(FaxWriter.Group4(d), o with { K = -1, BlackIs1 = true }));
    }

    [Fact]
    public void Rows_of_a_fax_before_the_damage_stay()
    {
        var d = Drawing.Make(300, 100, 3);
        var whole = d.Rows();
        var data = FaxWriter.Group4(d);
        var part = Fax(data[..(data.Length / 2)], new() { K = -1, Columns = 300 })!;
        Assert.InRange(part.Length, 38 * 20, 38 * 80);
        Assert.Equal(whole[..(part.Length - 38)], part[..^38]);
        Assert.Null(Fax([], new() { K = -1 }));
        Assert.Null(Fax([0, 0, 0], new() { K = -1 }));
        Assert.Null(Fax(data, new() { K = -1, Columns = 0 }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void A_fax_with_marks_goes_on_after_the_damage(int k)
    {
        var d = Drawing.Make(300, 100, 4);
        var whole = d.Rows();
        var data = FaxWriter.Group3(d, k);
        for (var i = 0; i < 4; i++) data[data.Length / 2 + i] = 0;
        var rows = Fax(data, new() { K = k, Columns = 300, EndOfLine = true })!;
        Assert.Equal(whole[..(38 * 30)], rows[..(38 * 30)]);
        Assert.Equal(whole[^(38 * 30)..], rows[^(38 * 30)..]);
    }

    /// <summary>The sequence the standard gives for this (T.88, H.2).</summary>
    [Fact]
    public void The_arithmetic_coder_does_what_the_standard_says()
    {
        var coder = new Jbig2Arithmetic(Convert.FromHexString("84C73BFCE1A1430402200000410DBB86F4317FFF88FF37471ADB6ADFFFAC"));
        byte state = 0;
        var bytes = new byte[32];
        for (var i = 0; i < 256; i++) bytes[i / 8] |= (byte)(coder.Decide(ref state) << (7 - i % 8));
        Assert.Equal("00020051000000C00352872AAAAAAAAA82C02000FCD79EF6BF7FED904F46A3BF", Convert.ToHexString(bytes));
    }

    [Theory]
    [CombinatorialTemplates]
    public void A_region_comes_back(int template, bool typical, bool moved)
    {
        foreach (var width in (int[])[1, 8, 61, 200])
        {
            var d = Drawing.Make(width, 40, template);
            for (var x = 0; x < width; x++) (d[x, 20], d[x, 21], d[x, 22]) = (true, true, true);
            sbyte[] places = !moved ? ArithmeticWriter.Usual(template) : template == 0 ? [-5, 0, 7, -3, -90, -1, 2, -2] : [-6, -4];
            var page = new Jbig2Writer().Page(width, 40).Segment(1, 38, Jbig2Writer.Direct(d, template, typical, places));
            Assert.Equal(d.Rows(), Unpack(page, width, 40));
        }
    }

    private sealed class CombinatorialTemplatesAttribute : Xunit.v3.DataAttribute
    {
        public override ValueTask<IReadOnlyCollection<ITheoryDataRow>> GetData(System.Reflection.MethodInfo method, Xunit.Sdk.DisposalTracker tracker) =>
            new([.. from t in Enumerable.Range(0, 4) from a in (bool[])[false, true] from b in (bool[])[false, true] select new TheoryDataRow(t, a, b)]);

        public override bool SupportsDiscoveryEnumeration() => true;
    }

    [Fact]
    public void Regions_are_laid_over_the_page_where_they_belong()
    {
        Drawing one = Drawing.Make(100, 50, 1), two = Drawing.Make(60, 40, 2);
        var expected = new Drawing(100, 80).With(one, 0, 0).With(two, 55, 33, xor: true);
        var fax = (byte[])[.. Jbig2Writer.Region(60, 40, 55, 33, how: 2), 1, .. FaxWriter.Group4(two)];
        var open = (byte[])[.. Jbig2Writer.Direct(one), .. Jbig2Writer.Four(50)];
        var data = new Jbig2Writer().Page(100, uint.MaxValue).Segment(1, 38, open, length: uint.MaxValue).Segment(2, 50, Jbig2Writer.Four(49)).Segment(3, 38, fax);
        Assert.Equal(expected.Rows(), Unpack(data, 100, 80));
        // The same as a whole file.
        byte[] file = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, 1, 0, 0, 0, 1, .. data.ToArray()];
        Assert.Equal(expected.Rows(), Jbig2.Decode(file, default, 100, 80, Context()));
    }

    // Letters for the texts below: three of the same height.
    private static readonly Drawing[] Letters = [Drawing.Make(9, 12, 11), Drawing.Make(11, 12, 12), Drawing.Make(14, 12, 13)];

    private static byte[] Dictionary()
    {
        var states = new byte[1 << 16];
        var coder = new ArithmeticWriter().Number("DH", 12);
        var width = 0;
        foreach (var letter in Letters)
        {
            coder.Number("DW", letter.Width - width).Direct(letter, 1, false, [3, -1], states);
            width = letter.Width;
        }
        return [4, 0, 3, 0xFF, .. Jbig2Writer.Four(3, 3), .. coder.Number("DW", null).Number("EX", 0).Number("EX", 3).Finish()];
    }

    private static Jbig2Writer Text(out Drawing expected)
    {
        // Two strips; the second letter of the second is written as a better version of a letter.
        var better = Drawing.Make(13, 13, 14);
        expected = new Drawing(120, 50).With(Letters[0], 5, 3).With(Letters[2], 5 + 8 + 4, 3).With(Letters[1], 2, 30).With(better, 2 + 10 + 3, 30);
        var coder = new ArithmeticWriter().Number("DT", 0)
            .Number("DT", 3).Number("FS", 5).Symbol(0, 2).Number("RI", 0).Number("DS", 4).Symbol(2, 2).Number("RI", 0).Number("DS", null)
            .Number("DT", 27).Number("FS", -3).Symbol(1, 2).Number("RI", 0).Number("DS", 3).Symbol(1, 2).Number("RI", 1)
            .Number("RDW", 2).Number("RDH", 1).Number("RDX", -1).Number("RDY", 2).Better(better, Letters[1], 1 - 1, 0 + 2, new byte[1 << 13]).Number("DS", null);
        byte[] text = [.. Jbig2Writer.Region(120, 50), 0, 0x12, 0xFF, 0xFF, 0xFF, 0xFF, .. Jbig2Writer.Four(4), .. coder.Finish()];
        return new Jbig2Writer().Page(120, 50).Segment(1, 0, Dictionary()).Segment(2, 6, text, [1]);
    }

    [Fact]
    public void Text_comes_back()
    {
        var data = Text(out var expected);
        Assert.Equal(expected.Rows(), Unpack(data, 120, 50));
    }

    [Fact]
    public void Symbols_may_come_from_the_globals()
    {
        Text(out var expected);
        var own = Text(out _).ToArray();
        var page = new Jbig2Writer().Page(120, 50).ToArray().Length;
        var dictionary = new Jbig2Writer().Segment(1, 0, Dictionary()).ToArray();
        Assert.Equal(expected.Rows(), Jbig2.Decode([.. own[..page], .. own[(page + dictionary.Length)..]], dictionary, 120, 50, Context()));
    }

    private static Jbig2Writer HuffmanText(out Drawing expected)
    {
        expected = new Drawing(120, 50).With(Letters[1], 7, 9).With(Letters[2], 7 + 10 + 1, 9).With(Letters[0], 7 + 10 + 1 + 13 + 5, 9);
        // Dictionary: heights by table B.4, widths by B.2, the letters side by side as a fax.
        var together = new Drawing(34, 12).With(Letters[0], 0, 0).With(Letters[1], 9, 0).With(Letters[2], 20, 0);
        var fax = FaxWriter.Group4(together, end: false);
        var dictionary = new BitWriter().Put("11110").Put(0, 6).Put("1110").Put(6, 3).Put("110").Put("1110").Put(0, 3).Put("111111")
            .Put(fax.Length < 16 ? "0" : "10").Put(fax.Length < 16 ? fax.Length : fax.Length - 16, fax.Length < 16 ? 4 : 8).Put(fax)
            .Put("0").Put(0, 4).Put("0").Put(3, 4).ToArray();
        // Text: letters 0 and 2 have codes of 2 bits, letter 1 one of 1 bit. The lengths are told with run codes 1 and 2 of one bit each.
        var bits = new BitWriter();
        for (var i = 0; i < 35; i++) bits.Put(i is 1 or 2 ? 1 : 0, 4);
        bits.Put("1 0 1").Align()
            .Put("0").Put("11101").Put(1, 2) // strips begin at -1 (table B.11), the first is 10 further down
            .Put("00").Put(7, 7).Put("0") // 7 to the right (B.6), letter 1
            .Put("00 1").Put("11") // 1 on (B.8), letter 2
            .Put("100").Put(1, 4).Put("10") // 5 on, letter 0
            .Put("01"); // and that is all
        byte[] text = [.. Jbig2Writer.Region(120, 50), 0, 0x11, 0, 0, .. Jbig2Writer.Four(3), .. bits.ToArray()];
        return new Jbig2Writer().Page(120, 50).Segment(1, 0, [0, 1, .. Jbig2Writer.Four(3, 3), .. dictionary]).Segment(2, 6, text, [1]);
    }

    [Fact]
    public void Text_in_huffman_codes_comes_back()
    {
        var data = HuffmanText(out var expected);
        Assert.Equal(expected.Rows(), Unpack(data, 120, 50));
    }

    private static Jbig2Writer Grey(out Drawing expected, bool fax)
    {
        // Four patterns of 4 x 4 with 0, 1, 2 and 3 black columns, and values on a grid of 10 x 8.
        var patterns = new Drawing(16, 4);
        for (var p = 0; p < 4; p++)
            for (var x = 0; x < p; x++)
                for (var y = 0; y < 4; y++) patterns[p * 4 + x, y] = true;
        int Value(int column, int row) => (column * 3 + row) % 4;
        Drawing high = new(10, 8), low = new(10, 8);
        expected = new Drawing(40, 32);
        for (var row = 0; row < 8; row++)
            for (var column = 0; column < 10; column++)
            {
                var value = Value(column, row);
                high[column, row] = value > 1;
                low[column, row] = (value & 1) != value >> 1;
                for (var x = 0; x < value; x++)
                    for (var y = 0; y < 4; y++) expected[column * 4 + x, row * 4 + y] = true;
            }
        byte[] grid = [.. Jbig2Writer.Four(10, 8, 0, 0), 4, 0, 0, 0];
        var states = new byte[1 << 16];
        byte[] dictionary = fax ? [1, 4, 4, .. Jbig2Writer.Four(3), .. FaxWriter.Group4(patterns)]
            : [0, 4, 4, .. Jbig2Writer.Four(3), .. new ArithmeticWriter().Direct(patterns, 0, false, [-4, 0, -3, -1, 2, -2, -2, -2], new byte[1 << 16]).Finish()];
        byte[] values = fax ? [.. FaxWriter.Group4(high), .. FaxWriter.Group4(low)]
            : new ArithmeticWriter().Direct(high, 0, false, ArithmeticWriter.Usual(0), states).Direct(low, 0, false, ArithmeticWriter.Usual(0), states).Finish();
        return new Jbig2Writer().Page(40, 32).Segment(1, 16, dictionary).Segment(2, 22, [.. Jbig2Writer.Region(40, 32), (byte)(fax ? 1 : 0), .. grid, .. values], [1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Greys_come_back(bool fax)
    {
        var data = Grey(out var expected, fax);
        Assert.Equal(expected.Rows(), Unpack(data, 40, 32));
    }

    [Fact]
    public void A_damaged_segment_is_left_out_and_the_rest_stays()
    {
        var d = Drawing.Make(100, 50, 5);
        var data = new Jbig2Writer().Page(100, 50).Segment(1, 0, [4, 0]).Segment(2, 6, [.. Jbig2Writer.Region(100, 50), 0, 0x10, 0, 0, 0, 9, 1, 2, 3], [1]).Segment(3, 38, Jbig2Writer.Direct(d))
            .Segment(4, 38, [1, 2, 3]);
        Assert.Equal(d.Rows(), Unpack(data, 100, 50));
        Assert.Null(Unpack(new Jbig2Writer().Page(100, 50).Segment(4, 38, [1, 2, 3]), 100, 50));
        Assert.Null(Unpack(new Jbig2Writer(), 100, 50));
        Assert.Null(Unpack(data, 0, 50));
        Assert.Null(Unpack(data, int.MaxValue, int.MaxValue));
    }

    public static TheoryData<string> Traps => [.. MakeTraps().Keys];

    /// <summary>One for each loop whose length the file decides.</summary>
    private static Dictionary<string, byte[]> MakeTraps()
    {
        byte[] Wide(int type, byte[] data, int[]? needs = null) => new Jbig2Writer().Page(2000, 2000).Segment(1, 0, Dictionary()).Segment(2, type, data, needs).ToArray();
        byte[] Many(int type, byte[] data, int[]? needs, int times)
        {
            var writer = new Jbig2Writer().Page(2000, 2000).Segment(1, 0, Dictionary()).Segment(3, 16, [0, 255, 255, .. Jbig2Writer.Four(3), 1, 2, 3]);
            for (var i = 0; i < times; i++) writer.Segment(4, type, data, needs);
            return writer.ToArray();
        }
        byte[] noise = new byte[4000];
        new Random(1).NextBytes(noise);
        byte[] zeros = new byte[4000];
        byte[] end = [0xFF, 0xAC];
        sbyte[] usual = ArithmeticWriter.Usual(0);
        byte[] direct = [0, .. Jbig2Writer.Bytes(usual)];
        // Classes without symbols, for ever; symbols without pixels, a million; strips and letters without end.
        var classes = new ArithmeticWriter();
        for (var i = 0; i < 20000; i++) classes.Number("DH", 0).Number("DW", null);
        var none = new ArithmeticWriter().Number("DH", 0);
        for (var i = 0; i < 20000; i++) none.Number("DW", 0);
        var big = new ArithmeticWriter().Number("DH", 65535);
        for (var i = 0; i < 100; i++) big.Number("DW", i == 0 ? 65535 : 0);
        byte[] symbols = [4, 0, 3, 0xFF, .. Jbig2Writer.Four(1 << 19, 1 << 19)];
        byte[] table = [0x0E, .. Jbig2Writer.Four(int.MinValue, int.MaxValue), .. zeros];
        return new()
        {
            ["a region of 4 thousand million rows"] = Wide(38, [.. Jbig2Writer.Region(uint.MaxValue, uint.MaxValue), .. direct, .. noise]),
            ["a thousand regions as large as the page"] = Many(38, [.. Jbig2Writer.Region(2000, 2000), .. direct, .. noise[..20]], null, 1000),
            ["a thousand refinements of the page"] = Many(42, [.. Jbig2Writer.Region(2000, 2000, how: 4), 1, .. noise[..20]], null, 1000),
            ["a thousand million symbols"] = Wide(0, [4, 0, 3, 0xFF, .. Jbig2Writer.Four(1 << 30, 1 << 30), .. noise]),
            ["classes without symbols"] = Wide(0, [.. symbols, .. classes.Finish()]),
            ["symbols without pixels"] = Wide(0, [.. symbols, .. none.Finish()]),
            ["symbols of 65535 x 65535"] = Wide(0, [.. symbols, .. big.Finish()]),
            ["symbols from noise"] = Wide(0, [.. symbols, .. noise]),
            ["symbols from nothing"] = Wide(0, symbols),
            ["huffman symbols from zeros"] = Wide(0, [0, 1, .. Jbig2Writer.Four(1 << 19, 1 << 19), .. zeros]),
            ["huffman symbols from ones"] = Wide(0, [0, 1, .. Jbig2Writer.Four(1 << 19, 1 << 19), .. zeros.Select(_ => (byte)255)]),
            ["text of 2^32 letters from noise"] = Wide(6, [.. Jbig2Writer.Region(2000, 2000), 0, 0x10, .. Jbig2Writer.Four(uint.MaxValue), .. noise], [1]),
            ["text of 2^32 letters from nothing"] = Wide(6, [.. Jbig2Writer.Region(2000, 2000), 0, 0x10, .. Jbig2Writer.Four(uint.MaxValue), .. end], [1]),
            ["refined text of 2^32 letters"] = Wide(6, [.. Jbig2Writer.Region(2000, 2000), 0x80, 0x12, .. Jbig2Writer.Four(uint.MaxValue), .. noise], [1]),
            ["huffman text of 2^32 letters"] = Wide(6, [.. Jbig2Writer.Region(2000, 2000), 0, 0x11, 0, 0, .. Jbig2Writer.Four(uint.MaxValue), .. noise], [1]),
            ["a dictionary named again and again"] = Many(6, [.. Jbig2Writer.Region(20, 20), 0, 0x10, .. Jbig2Writer.Four(1), .. end], [.. Enumerable.Repeat(1, 250)], 4000),
            ["four thousand million patterns"] = Wide(16, [0, 1, 1, .. Jbig2Writer.Four(uint.MaxValue), .. noise]),
            ["large patterns on a grid without steps"] = Many(22, [.. Jbig2Writer.Region(2000, 2000), 0, .. Jbig2Writer.Four(4000, 4000, 0, 0), 0, 0, 0, 0, .. noise], [3], 20),
            ["a grid that skips everything"] = Many(22, [.. Jbig2Writer.Region(1, 1), 8, .. Jbig2Writer.Four(1 << 13, 1 << 13, 1 << 30, 0), 0, 0, 0, 0, .. noise], [3], 50),
            ["a table with a line for every number"] = Wide(53, table),
            ["a count of needed segments beyond the end"] = [.. Jbig2Writer.Four(1), 0, 0xFF, 0xFF, 0xFF, 0xFF, .. noise],
            ["segments that say nothing"] = [.. Enumerable.Repeat(new Jbig2Writer().Segment(1, 62, []).ToArray(), 20000).SelectMany(s => s)],
            ["segments that do not know their end"] = [.. Enumerable.Repeat(new Jbig2Writer().Segment(1, 38, noise[..30], length: uint.MaxValue).ToArray(), 5000).SelectMany(s => s)],
            ["zeros"] = zeros,
            ["noise"] = noise,
        };
    }

    [Theory]
    [MemberData(nameof(Traps))]
    public void A_trap_ends_soon(string name)
    {
        var data = MakeTraps()[name];
        var clock = Stopwatch.StartNew();
        var context = Context();
        try
        {
            var rows = Jbig2.Decode(data, default, 2000, 2000, context);
            Assert.True(rows is null or { Length: 250 * 2000 });
        }
        catch (ReadStopped) { }
        Assert.True(clock.Elapsed < Patience.Seconds(20), $"It took {clock.Elapsed}.");
    }

    /// <summary>A page of a thousand million pixels may be asked for by a few bytes. Its data then end at once, or they are noise that is packed a thousand times smaller.</summary>
    [Fact]
    public void A_vast_picture_ends_with_its_data_or_at_the_limit_of_work()
    {
        const int side = 32_000;
        var noise = new byte[1 << 14];
        new Random(5).NextBytes(noise);
        for (var i = 0; i < noise.Length; i++) if (noise[i] == 0xFF) noise[i] = 0x3C; // no mark for the end
        byte[] usual = [0, .. Jbig2Writer.Bytes(ArithmeticWriter.Usual(0))], moved = [0, .. Jbig2Writer.Bytes([4, -1, -4, -1, 3, -2, -3, -2])], refined = [1];
        foreach (var (type, head, data) in ((int, byte[], byte[])[])[(38, usual, [0xFF, 0xAC]), (38, usual, new byte[40]), (38, moved, noise[..4000]), (42, refined, noise[..4000])])
        {
            var clock = Stopwatch.StartNew();
            var context = Context();
            Assert.NotNull(Jbig2.Decode(new Jbig2Writer().Page(side, side).Segment(1, type, [.. Jbig2Writer.Region(side, side), .. head, .. data]).ToArray(), default, side, side, context));
            Assert.Equal([WarningKind.Damaged], context.Warnings.Select(w => w.Kind));
            Assert.True(clock.Elapsed < Patience.Seconds(10), $"{type} with {data.Length} bytes took {clock.Elapsed}.");
        }
        byte[] many = [.. Enumerable.Repeat(noise, 600).SelectMany(b => b)]; // about 10 MB, and a tenth of the limit would do for 4
        foreach (var (type, head) in ((int, byte[])[])[(38, usual), (38, moved), (42, refined)])
            Assert.Throws<ReadStopped>(() => Jbig2.Decode(new Jbig2Writer().Page(side, side).Segment(1, type, [.. Jbig2Writer.Region(side, side), .. head, .. many]).ToArray(), default, side, side,
                Context(new() { MaxWork = 25_000_000 })));
    }

    /// <summary>A writer may leave out pairs of 7F and FF at the end, because a reader goes on with ones by itself.</summary>
    [Fact]
    public void Ones_at_the_end_of_a_picture_need_not_be_written()
    {
        byte[]? Of(byte[] data) => Unpack(new Jbig2Writer().Page(400, 400).Segment(1, 38, [.. Jbig2Writer.Region(400, 400), 0, .. Jbig2Writer.Bytes(ArithmeticWriter.Usual(0)), .. data, 0xFF, 0xAC]), 400, 400);
        var written = Of([0x12, 0x34, .. Enumerable.Repeat((byte[])[0xFF, 0x7F], 20_000).SelectMany(b => b)]);
        Assert.NotNull(written);
        Assert.Contains(written[^5000..], b => b != 0);
        Assert.Equal(written, Of([0x12, 0x34]));
        // So may all of a black strip be, whose rows are short.
        var strip = Unpack(new Jbig2Writer().Page(8, 30_000).Segment(1, 42, [.. Jbig2Writer.Region(8, 30_000), 0, .. Jbig2Writer.Bytes([-1, -1, -1, -1]), 0xF3, 0x5F, 0x57, 0xFF, 0x7F, 0xFF, 0xAC]), 8, 30_000);
        Assert.Equal(new byte[30_000], strip);
    }

    [Fact]
    public void Traps_in_a_fax_end_soon()
    {
        var clock = Stopwatch.StartNew();
        var ones = new byte[1 << 20];
        Array.Fill(ones, (byte)0xFF);
        var noise = new byte[1 << 20];
        new Random(1).NextBytes(noise);
        foreach (var data in (byte[][])[ones, noise, new byte[1 << 20], [.. Enumerable.Repeat((byte[])[0x80, 1], 1 << 19).SelectMany(b => b)]]) // rows as short as they get, marks without rows
            foreach (var k in (int[])[-1, 0, 4])
                foreach (var columns in (int[])[1, 1728, 1 << 20, int.MaxValue, -5])
                    foreach (var rows in (int[])[0, 100, int.MaxValue])
                    {
                        try
                        {
                            var result = Fax(data, new() { K = k, Columns = columns, Rows = rows, EndOfBlock = rows == 0 });
                            Assert.True(result is null || columns > 0 && result.Length % ((columns + 7) / 8) == 0);
                        }
                        catch (ReadStopped) { }
                    }
        Assert.True(clock.Elapsed < Patience.Seconds(60), $"It took {clock.Elapsed}.");
    }

    [Fact]
    public void Random_damage_never_gets_out()
    {
        var d = Drawing.Make(120, 50, 9);
        byte[][] faxes = [FaxWriter.Group4(d), FaxWriter.Group3(d), FaxWriter.Group3(d, 4)];
        byte[][] pictures =
        [
            Text(out _).ToArray(), HuffmanText(out _).ToArray(), Grey(out _, false).ToArray(), Grey(out _, true).ToArray(),
            new Jbig2Writer().Page(120, 50).Segment(1, 36, Jbig2Writer.Direct(d, 2, true)).Segment(2, 42, [.. Jbig2Writer.Region(120, 50), 2, 255, 255, 255, 255, 1, 2, 3, 4], [1]).ToArray(),
        ];
        var random = new Random(7);
        var limits = new ReadLimits { MaxWork = 200_000, MaxUnpackedBytes = 1 << 24 };
        for (var round = 0; round < 6000; round++)
        {
            var fax = round % 3 == 0;
            var data = (byte[])(fax ? faxes[round / 3 % faxes.Length] : pictures[round % pictures.Length]).Clone();
            for (var i = random.Next(1, 6); i > 0; i--)
                data[random.Next(data.Length)] = random.Next(3) switch { 0 => 0, 1 => 255, _ => (byte)random.Next(256) };
            if (random.Next(5) == 0) data = data[..random.Next(data.Length)];
            try
            {
                if (fax) CcittFax.Decode(data, new() { K = round / 3 % 3 is 0 ? -1 : round / 3 % 3 is 1 ? 0 : 4, Columns = random.Next(1, 200), EncodedByteAlign = random.Next(2) == 0 }, Context(limits));
                else Jbig2.Decode(data, default, 120, 50, Context(limits));
            }
            catch (ReadStopped) { }
        }
    }
}
