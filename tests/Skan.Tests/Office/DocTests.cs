using System.Buffers.Binary;
using System.Text;
using static Skan.Tests.Office.OfficeFiles;

namespace Skan.Tests.Office;

public class DocTests
{
    /// <summary>Properties of letters or of a paragraph up to a place in the text.</summary>
    private readonly record struct Run(int End, params byte[] Properties);

    /// <summary>Builds the smallest Word 97 file: the text as letters of two bytes, one page of properties for letters and one for paragraphs, and three styles.</summary>
    private static byte[] Doc(string text, Run[]? letters = null, Run[]? paragraphs = null, int flags = 0x200, int version = 0xC1, int notes = 0, int comments = 0, int start = 1024, params (int Part, byte[] Bytes)[] more) =>
        Doc(text, letters, paragraphs, flags, version, notes, comments, start, null, more);

    /// <summary>A file with nothing but text, encrypted in one of the ways of Word 97 to 2003.</summary>
    internal static byte[] Doc(string text, (byte[] Info, Func<int, byte[], byte[]> Block) lockedWith) => Doc(text, null, null, 0x300, 0xC1, 0, 0, 1024, lockedWith);

    private static byte[] Doc(string text, Run[]? letters, Run[]? paragraphs, int flags, int version, int notes, int comments, int start, (byte[] Info, Func<int, byte[], byte[]> Block)? lockedWith, params (int Part, byte[] Bytes)[] more)
    {
        var word = new byte[Math.Max(8192, start + text.Length * 2 + 1536) / 512 * 512 + 1024];
        Encoding.Unicode.GetBytes(text, word.AsSpan(start));
        int letterPage = word.Length / 512 - 2, paragraphPage = word.Length / 512 - 1;
        Page(letterPage, letters ?? [new(text.Length)], 1);
        Page(paragraphPage, paragraphs ?? [new(text.Length, 0, 0)], 13);

        var table = new List<byte>(lockedWith?.Info ?? []);
        var parts = new (int At, int Length)[start > 1024 ? 113 : 93]; // the header reaches as far as the text begins
        Part(1, [18, 0, 3, 0, 10, 0, .. new byte[14], .. Style(0), .. Style(1), .. Style(2)]);
        Part(12, [.. I32(start), .. I32(start + text.Length * 2), .. I32(letterPage)]);
        Part(13, [.. I32(start), .. I32(start + text.Length * 2), .. I32(paragraphPage)]);
        Part(33, [2, .. I32(16), .. I32(0), .. I32(text.Length), 0, 0, .. I32(start), 0, 0]);
        foreach (var (part, bytes) in more) Part(part, bytes);

        U16(0, 0xA5EC); U16(2, version); U16(10, flags); U16(32, 14); U16(62, 22);
        BinaryPrimitives.WriteInt32LittleEndian(word.AsSpan(64 + 3 * 4), text.Length - notes - comments);
        BinaryPrimitives.WriteInt32LittleEndian(word.AsSpan(64 + 4 * 4), notes);
        BinaryPrimitives.WriteInt32LittleEndian(word.AsSpan(64 + 7 * 4), comments);
        U16(152, parts.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(word.AsSpan(154 + i * 8), parts[i].At);
            BinaryPrimitives.WriteInt32LittleEndian(word.AsSpan(158 + i * 8), parts[i].Length);
        }
        byte[] tables = [.. table, .. new byte[Math.Max(0, 4096 - table.Count)]];
        if (lockedWith is var (info, block))
        {
            BinaryPrimitives.WriteInt32LittleEndian(word.AsSpan(14), info.Length);
            word = [.. word[..68], .. Locked.Stream(word, 512, block)[68..]];
            tables = [.. info, .. Locked.Stream(tables, 512, block)[info.Length..]];
        }
        return Compound(("WordDocument", word), ("1Table", tables));

        void U16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(word.AsSpan(at), (ushort)value);

        void Part(int index, byte[] bytes)
        {
            parts[index] = (table.Count, bytes.Length);
            table.AddRange(bytes);
        }

        // A style with nothing but the number by which Word knows it: 1 and 2 are its first two headings.
        static byte[] Style(int number) => [16, 0, (byte)number, 0, 1, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        void Page(int page, Run[] runs, int size)
        {
            var bytes = word.AsSpan(page * 512, 512);
            bytes[511] = (byte)runs.Length;
            int from = start, at = 510;
            for (var i = 0; i < runs.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes[(i * 4)..], from);
                from = start + runs[i].End * 2;
                BinaryPrimitives.WriteInt32LittleEndian(bytes[((i + 1) * 4)..], from);
                var properties = runs[i].Properties ?? [];
                byte[] written = size == 1 ? [(byte)properties.Length, .. properties] : properties.Length % 2 == 1 ? [(byte)((properties.Length + 1) / 2), .. properties] : [0, (byte)(properties.Length / 2), .. properties];
                at = at - written.Length & ~1;
                written.CopyTo(bytes[at..]);
                bytes[(runs.Length + 1) * 4 + i * size] = (byte)(at / 2);
            }
        }
    }

    private static byte[] I32(int value) => BitConverter.GetBytes(value);

    /// <summary>A compound file with one sector for its table and one for its list; every stream must be 4096 bytes or longer.</summary>
    private static byte[] Compound(params (string Name, byte[] Data)[] streams)
    {
        var file = new List<byte>(new byte[512 * 3]);
        var next = new int[128];
        Array.Fill(next, -1);
        (next[0], next[1]) = (-3, -2);
        var list = new byte[512];
        Entry(0, "Root Entry", 5, 1, -1, -2, 0);
        for (var i = 0; i < streams.Length; i++)
        {
            var first = file.Count / 512 - 1;
            var data = streams[i].Data;
            file.AddRange(data);
            file.AddRange(new byte[(512 - data.Length % 512) % 512]);
            var end = file.Count / 512 - 1;
            for (var s = first; s < end; s++) next[s] = s + 1 < end ? s + 1 : -2;
            Entry(i + 1, streams[i].Name, 2, -1, i + 1 < streams.Length ? i + 2 : -1, first, data.Length);
        }
        var bytes = file.ToArray();
        ((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]).CopyTo(bytes);
        foreach (var (at, value) in ((int, int)[])[(0x18, 0x0003003E), (0x1C, 0x0009FFFE), (0x20, 6), (0x2C, 1), (0x30, 1), (0x38, 4096), (0x3C, -2), (0x44, -2)]) I32(value).CopyTo(bytes, at);
        for (var i = 1; i < 109; i++) I32(-1).CopyTo(bytes, 0x4C + i * 4);
        for (var i = 0; i < next.Length; i++) I32(next[i]).CopyTo(bytes, 512 + i * 4);
        list.CopyTo(bytes, 1024);
        return bytes;

        void Entry(int index, string name, byte type, int child, int right, int start, int size)
        {
            var entry = list.AsSpan(index * 128, 128);
            Encoding.Unicode.GetBytes(name, entry);
            entry[64] = (byte)(name.Length * 2 + 2);
            entry[66] = type;
            I32(-1).CopyTo(entry[68..]);
            I32(right).CopyTo(entry[72..]);
            I32(child).CopyTo(entry[76..]);
            I32(start).CopyTo(entry[116..]);
            I32(size).CopyTo(entry[120..]);
        }
    }

    [Fact]
    public void Paragraphs_headings_and_letters()
    {
        var document = Read(Doc("Title\rplain bold\r", [new(12), new(16, 0x35, 0x08, 1), new(17)], [new(6, 1, 0), new(17, 0, 0)]));
        Assert.Equal(("Title", 1), (((Heading)document.Blocks[0]).Text, ((Heading)document.Blocks[0]).Level));
        var text = (Paragraph)document.Blocks[1];
        Assert.Equal(("plain bold", new TextSpan(6, 4, TextStyle.Bold)), (text.Text, Assert.Single(text.Spans)));
    }

    [Fact]
    public void Fields_give_their_result_and_links_their_address()
    {
        var text = (Paragraph)Assert.Single(Read(Doc("see \u0013 HYPERLINK \"https://example.com/\" \u0014here\u0015 on \u0013 PAGE \u00147\u0015\r")).Blocks);
        Assert.Equal("see here on 7", text.Text);
        Assert.Equal(new TextSpan(4, 4, TextStyle.None) { Link = "https://example.com/" }, Assert.Single(text.Spans));
    }

    [Fact]
    public void Tables_come_from_the_marks_of_cells_and_rows()
    {
        byte[] cell = [0, 0, 0x16, 0x24, 1], end = [0, 0, 0x16, 0x24, 1, 0x17, 0x24, 1];
        var table = Assert.IsType<Table>(Assert.Single(Read(Doc("a\ab\a\ac\ad\a\a\r", null, [new(4, cell), new(5, end), new(9, cell), new(10, end), new(11, 0, 0)])).Blocks));
        Assert.Equal([("a", 0, 0), ("b", 0, 1), ("c", 1, 0), ("d", 1, 1)], table.Cells.Select(c => (c.Text, c.Row, c.Column)));
    }

    [Fact]
    public void Hidden_and_deleted_text_is_set_apart()
    {
        var document = Read(Doc("seen secret gone\r", [new(5), new(12, 0x3C, 0x08, 1), new(16, 0x00, 0x08, 1), new(17)]));
        Assert.Equal("seen", ((Paragraph)Assert.Single(document.Blocks)).Text);
        Assert.Equal((HiddenReason.Marked, "secret"), (document.Hidden[0].Reason, document.Hidden[0].Text));
        Assert.Equal((ChangeKind.Deleted, "gone", new TextPosition(0, 4)), (document.Changes[0].Kind, document.Changes[0].Text, document.Changes[0].At));
        Assert.DoesNotContain(document.Warnings, w => w.Kind == WarningKind.LeftOut);
    }

    [Fact]
    public void Changes_and_comments_have_their_authors()
    {
        // Text, what is put in, what is taken out with the code of a field and the end of its paragraph, and a comment about "30 days".
        const string body = "Pay in 60 30 days\u0005.\rgone\rnext\r", note = "\u0005why?\r";
        byte[] put = [0x01, 0x08, 1, 0x04, 0x48, 1, 0, 0x05, 0x68, .. I32(30 | 10 << 6 | 4 << 11 | 5 << 16 | 126 << 20)], gone = [0x00, 0x08, 1, 0x63, 0x48, 2, 0];
        var document = Read(Doc(body + note, [new(7), new(10, put), new(12, gone), new(17), new(18, 0x55, 0x08, 1), new(20), new(25, gone), new(30), new(31, 0x55, 0x08, 1), new(body.Length + note.Length)], notes: 0, more:
        [
            (4, [.. I32(17), .. I32(body.Length), .. new byte[20], 1, 0, 0, 0, 0, 0, .. I32(77)]), (5, [.. I32(0), .. I32(note.Length), .. I32(note.Length)]), (36, [.. Name("Nobody"), .. Name("Anna Nowak")]),
            (37, [0xFF, 0xFF, 1, 0, 10, 0, 0, 0, 0, 1, .. I32(77), .. I32(77)]), (42, [.. I32(10), .. I32(body.Length), 0, 0, 0, 0]), (43, [.. I32(17), .. I32(body.Length)]),
            (51, [0xFF, 0xFF, 3, 0, 0, 0, .. Name("Unknown"), .. Name("Anna Nowak"), .. Name("Jan Lis")]),
        ], comments: note.Length));
        Assert.Equal(["Pay in 60  days.", "next", "why?"], document.Blocks.Select(b => ((Paragraph)b).Text));
        Assert.Equal([(ChangeKind.Inserted, "60 ", "Anna Nowak", new TextPosition(0, 7)), (ChangeKind.Deleted, "30", "Jan Lis", new TextPosition(0, 10)), (ChangeKind.Deleted, "gone", "Jan Lis", new TextPosition(1, 0))],
            document.Changes.Select(c => (c.Kind, c.Text, c.Author!, c.At!.Value)));
        Assert.Equal(new DateTimeOffset(2026, 5, 4, 10, 30, 0, TimeSpan.Zero), document.Changes[0].Date);
        var comment = Assert.Single(document.Comments);
        Assert.Equal(("why?", "Anna Nowak", " days"), (comment.Text, comment.Author, document.TextOf(comment)));

        // Newer files also say when, and which comment an answer belongs to.
        document = Read(Doc("text\u0005\u0005\rwhy?\rso!\r", [new(4), new(6, 0x55, 0x08, 1), new(16)], comments: 9, start: 2048, more:
        [
            (4, [.. I32(4), .. I32(5), .. I32(7), .. new byte[60]]), (5, [.. I32(0), .. I32(5), .. I32(9), .. I32(9)]),
            (112, [.. put[^4..], .. new byte[14], .. put[^4..], 0, 0, .. I32(1), .. I32(-1), .. I32(0)]),
        ]));
        Assert.Equal([("why?", 2026, null), ("so!", 2026, 0)], document.Comments.Select(c => (c.Text, c.Date!.Value.Year, c.ReplyTo)));

        static byte[] Name(string name) => [(byte)name.Length, 0, .. Encoding.Unicode.GetBytes(name)];
    }

    [Fact]
    public void Footnotes_have_their_number()
    {
        var document = Read(Doc("word\u0002.\r\u0002 a note\r", [new(4), new(5, 0x55, 0x08, 1), new(7), new(8, 0x55, 0x08, 1), new(16)], notes: 9, more: [(2, [.. I32(4), .. I32(7), 1, 0]), (3, [.. I32(0), .. I32(9), .. I32(9)])]));
        Assert.Equal([(BlockRole.Body, "word1."), (BlockRole.Footnote, "1 a note")], document.Blocks.Select(b => (b.Role, ((Paragraph)b).Text)));
    }

    [Fact]
    public void What_is_not_read_is_said_plainly()
    {
        Assert.Equal(ReadRejection.Unsupported, Refused(Doc("x\r", flags: 0x8300)).Reason); // the XOR of Word 95
        Assert.Equal(ReadRejection.Damaged, Refused(Doc("x\r", flags: 0x300)).Reason);
        Assert.Equal((ReadRejection.Unsupported, "Files of Word 95 and older are not read; save it as .docx."), (Refused(Doc("x\r", version: 0x68)).Reason, Refused(Doc("x\r", version: 0x68)).Message));
    }

    [Fact]
    public void Damage_anywhere_ends_in_an_answer()
    {
        var file = Doc("Title\rtext \u0013 HYPERLINK \"https://example.com/\" \u0014here\u0015 and more\ra\ab\a\a\r");
        var random = new Random(7);
        for (var i = 0; i < 3_000; i++)
        {
            var broken = (byte[])file.Clone();
            for (var j = 0; j < 1 + i % 8; j++) broken[random.Next(broken.Length)] = (byte)random.Next(256);
            _ = Document.Read(broken); // no exception leaves, not even in tests
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Names_of_streams_may_be_in_any_letters(bool large)
    {
        var file = Doc("text\r");
        foreach (var name in (ReadOnlySpan<string>)["WordDocument", "1Table"])
        {
            var at = file.AsSpan().IndexOf(Encoding.Unicode.GetBytes(name));
            Encoding.Unicode.GetBytes(large ? name.ToUpperInvariant() : name.ToLowerInvariant()).CopyTo(file, at);
        }
        Assert.Equal("text\n", Read(file).ToMarkdown());
    }

    [Fact]
    public void Changes_that_hold_for_a_piece_are_paid_for_in_every_paragraph()
    {
        var text = new string('\r', 12_000);
        byte[] pieces = [1, .. BitConverter.GetBytes((ushort)25_000), .. new byte[25_000], 2, .. I32(16), .. I32(0), .. I32(text.Length), 0, 0, .. I32(1024), 1, 0];
        var result = Document.Read(Doc(text, more: (33, pieces)), limits: new() { MaxWork = 10_000_000 });
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(result).Reason);
    }

    private const int Word = 1536; // where the stream with the text begins in a file of Doc

    [Fact]
    public void A_picture_at_the_end_of_all_numbers_is_no_picture() =>
        Assert.Equal("x", ((Paragraph)Assert.Single(Read(Doc("x\u0001\r", [new(1), new(2, 0x55, 0x08, 1, 0x03, 0x6A, 0xFF, 0xFF, 0xFF, 0x7F), new(3)])).Blocks)).Text);

    [Fact]
    public void A_picture_that_ends_before_its_name_is_left_empty()
    {
        const string text = "\b\r\0\uF007\0\0aa\r";
        byte[] shape = [0x0F, 0, 0x04, 0xF0, 30, 0, 0, 0, 0x02, 0, 0x0A, 0xF0, 8, 0, 0, 0, 7, 0, 0, 0, 0, 0, 0, 0, 0x13, 0, 0x0B, 0xF0, 6, 0, 0, 0, 0x04, 0x41, 1, 0, 0, 0];
        byte[] entry = [0, 0, 0x07, 0xF0, 36, 0, 0, 0, .. new byte[20], .. I32(9), .. new byte[4], .. I32(1024 + 4), .. new byte[4]];
        var file = Doc(text, [new(1, 0x55, 0x08, 1), new(text.Length)], more: [(40, [.. I32(0), .. I32(text.Length), .. I32(7), .. new byte[22]]), (50, [.. shape, .. entry])]);
        var document = Assert.IsType<ReadResult.Done>(Document.Read(file, new() { PictureData = true })).Document;
        Assert.True(Assert.IsType<Picture>(document.Blocks[0]).Data.IsEmpty);
    }

    [Fact]
    public void Properties_that_would_lie_after_the_file_are_none()
    {
        var file = Doc("x\r");
        file[Word + 17 * 512 + 8] = 255;
        Assert.Equal("x", ((Paragraph)Assert.Single(Read(file).Blocks)).Text);
    }

    [Fact]
    public void Fields_without_an_end_are_paid_for() =>
        Assert.Equal(ReadRejection.TooLarge, Assert.IsType<ReadResult.Rejected>(Document.Read(Doc(new string('\u0013', 20_000)), limits: new() { MaxUnpackedBytes = 2_000_000 })).Reason);

    [Fact]
    public void Text_in_a_box_is_given_once()
    {
        const string text = "\bbody\rboxed\r";
        var file = Doc(text, [new(1, 0x55, 0x08, 1), new(text.Length)], more: [(40, [.. I32(0), .. I32(6), .. I32(7), .. new byte[22]]), (56, [.. I32(0), .. I32(6), .. new byte[14], .. I32(7), .. new byte[4]])]);
        I32(6).CopyTo(file, Word + 64 + 3 * 4);
        I32(6).CopyTo(file, Word + 64 + 9 * 4);
        Assert.Equal(["body", "boxed"], Read(file).Blocks.Select(b => ((Paragraph)b).Text));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    public void Merged_cells_keep_the_text_of_the_first(byte first, byte next)
    {
        byte[] cell = [0, 0, 0x16, 0x24, 1], end = [0, 0, 0x16, 0x24, 1, 0x17, 0x24, 1, 0x08, 0xD6, 70, 0, 3, 0, 0, 100, 0, 200, 0, 44, 1, .. new byte[20], first, .. new byte[19], next, .. new byte[19]];
        var document = Read(Doc("a\ab\ac\a\a\r", null, [new(6, cell), new(7, end), new(8, 0, 0)]));
        Assert.Equal(["a", "b"], Assert.IsType<Table>(Assert.Single(document.Blocks)).Cells.Select(c => c.Text));
        Assert.Equal("c", Assert.Single(document.Hidden).Text); // Word does not show it
    }

    [Fact]
    public void What_a_paragraph_is_stands_at_its_end() =>
        Assert.IsType<Heading>(Assert.Single(Read(Doc("Title\r", null, [new(5, 0, 0), new(6, 1, 0)])).Blocks));
}
