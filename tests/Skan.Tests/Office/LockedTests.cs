using System.Diagnostics;
using System.Text;
using Skan.Tests.Mail;
using static Skan.Tests.Office.OfficeFiles;
using static Skan.Tests.Office.XlsFile;

namespace Skan.Tests.Office;

public class LockedTests
{
    private const string Right = "Zażółć 7!";

    private static readonly byte[] Package = Docx("<w:p><w:r><w:t>Locked text</w:t></w:r></w:p>", ("word/more.xml", string.Concat(Enumerable.Range(0, 3_000).Select(i => $"<a n='{i * 7919 % 10007}'/>"))));

    public static TheoryData<string> Ways => ["agile", "agile sha1", "agile mixed", "agile 192", "standard", "standard 256", "doc md5", "doc 40", "doc 128", "xls md5", "xls 40", "xls 128"];

    private static byte[] File(string way, string password) => way switch
    {
        "agile" => Locked.Agile(Package, password),
        "agile sha1" => Locked.Agile(Package, password, "SHA1", 128, "SHA1", 128),
        "agile mixed" => Locked.Agile(Package, password, "SHA512", 256, "SHA1", 128),
        "agile 192" => Locked.Agile(Package, password, "SHA384", 192, "SHA256", 256),
        "standard" => Locked.Standard(Package, password),
        "standard 256" => Locked.Standard(Package, password, 256),
        "doc md5" => Doc(password, 0),
        "doc 40" => Doc(password, 40),
        "doc 128" => Doc(password, 128),
        "xls md5" => Xls(password, 0),
        "xls 40" => Xls(password, 40),
        _ => Xls(password, 128),
    };

    private static byte[] Doc(string password, int bits)
    {
        var (info, block) = Locked.Rc4(password, bits);
        return DocTests.Doc("Locked text\r" + new string('x', 3_000) + "\r", lockedWith: (info, block));
    }

    /// <summary>Everything after the record with the encryption is mixed, but for the heads of the records, all of some records, and the place of a sheet.</summary>
    private static byte[] Xls(string password, int bits)
    {
        var (info, block) = Locked.Rc4(password, bits);
        var plain = new XlsFile { Globals = Record(0x2F, U16(1), info) }.Sheet("Sheet", [.. Enumerable.Range(0, 200).Select(i => Label(i, 0, i == 0 ? "Locked text" : $"row {i}"))]).Stream();
        var mixed = Locked.Stream(plain, 1_024, block);
        var open = false;
        for (var at = 0; at < plain.Length;)
        {
            int type = plain[at] | plain[at + 1] << 8, length = plain[at + 2] | plain[at + 3] << 8;
            var clear = !open || type is 0x809 or 0x2F ? length : type == 0x85 ? 4 : 0;
            plain.AsSpan(at, 4 + clear).CopyTo(mixed.AsSpan(at));
            open |= type == 0x2F;
            at += 4 + length;
        }
        return Wrap(mixed);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void Only_the_password_opens_it(string way)
    {
        var data = File(way, Right);
        var document = Strict.Read(data, new() { Password = Right });
        Assert.Contains("Locked text", document.ToText());
        Assert.True(document.IsEncrypted);
        Assert.Empty(document.Warnings);
        var none = Assert.IsType<ReadResult.Rejected>(Document.Read(data));
        Assert.Equal((ReadRejection.Password, "The file is encrypted and needs a password."), (none.Reason, none.Message));
        var wrong = Assert.IsType<ReadResult.Rejected>(Document.Read(data, new() { Password = "wrong" }));
        Assert.Equal((ReadRejection.Password, "The password does not open the file."), (wrong.Reason, wrong.Message));
    }

    [Theory]
    [InlineData("agile")]
    [InlineData("standard")]
    [InlineData("xls 128")]
    public void A_workbook_that_Excel_opens_without_asking_opens_here_too(string way)
    {
        foreach (var given in new[] { null, "something" })
            Assert.True(Strict.Read(File(way, "VelvetSweatshop"), new() { Password = given }).IsEncrypted);
    }

    [Fact]
    public void All_rows_of_a_long_sheet_are_there() =>
        Assert.Equal(200, Assert.IsType<Table>(Assert.Single(Strict.Read(Xls(Right, 128), new() { Password = Right }).Blocks.OfType<Table>())).RowCount);

    [Fact]
    public void A_file_changed_after_it_was_locked_says_so() =>
        Assert.Contains(Strict.Read(Locked.Agile(Package, Right, damaged: true), new() { Password = Right }).Warnings, w => w.Kind == WarningKind.Damaged && w.Message.Contains("check sum"));

    [Fact]
    public void What_is_inside_obeys_the_limits_too()
    {
        var data = File("agile", Right);
        var allowed = new ReadLimits { Formats = new HashSet<DocumentFormat> { DocumentFormat.Pdf } };
        Assert.Equal(ReadRejection.FormatNotAllowed, Strict.Refusal(data, new() { Password = Right }, allowed));
        Assert.Equal(ReadRejection.TooLarge, Strict.Refusal(data, new() { Password = Right }, new() { MaxUnpackedBytes = 1_000 }));
        Assert.Equal(ReadRejection.Unsupported, Strict.Refusal(Locked.Agile(data, Right), new() { Password = Right })); // locked twice
        Assert.Equal(ReadRejection.UnknownFormat, Strict.Refusal(Locked.Agile([1, 2, 3], Right), new() { Password = Right }));
        Assert.Equal(ReadRejection.Empty, Strict.Refusal(Locked.Agile([], Right), new() { Password = Right }));
    }

    [Theory]
    [InlineData("10000000", ReadRejection.TooLarge)]
    [InlineData("2147483647", ReadRejection.Damaged)]
    [InlineData("99999999999", ReadRejection.Damaged)]
    public void A_file_that_asks_for_endless_rounds_is_turned_away(string rounds, ReadRejection reason)
    {
        var clock = Stopwatch.StartNew();
        Assert.Equal(reason, Strict.Refusal(Locked.Agile(Package, Right, rounds: rounds), new() { Password = "a" }));
        Assert.True(clock.Elapsed < Patience.Seconds(20), clock.Elapsed.ToString());
    }

    [Fact]
    public void Ways_that_are_not_known_are_named()
    {
        Assert.Equal(ReadRejection.Unsupported, Strict.Refusal(Locked.Agile(Package, Right, cipher: "RC2"), new() { Password = Right }));
        // A key for a certificate stands beside the one for the password, and is passed over.
        var both = Locked.Agile(Package, Right, extra: """<keyEncryptor uri="http://schemas.microsoft.com/office/2006/keyEncryptor/certificate"><c:encryptedKey xmlns:c="http://schemas.microsoft.com/office/2006/keyEncryptor/certificate" encryptedKeyValue="AAAA"/></keyEncryptor>""");
        Assert.Contains("Locked text", Strict.Read(both, new() { Password = Right }).ToText());
        Assert.Equal(ReadRejection.Unsupported, Strict.Refusal(new XlsFile { Globals = Record(0x2F, new byte[6]) }.Sheet("s").Build())); // XOR, of Excel 95
    }

    [Theory]
    [InlineData(0, ReadRejection.Damaged)]
    [InlineData(8, ReadRejection.Damaged)]
    [InlineData(11, ReadRejection.Damaged)]
    [InlineData(12, ReadRejection.Damaged)]
    [InlineData(-1, ReadRejection.Unsupported)] // rights management says nothing there
    public void What_says_how_a_file_is_encrypted_may_end_anywhere(int length, ReadRejection reason)
    {
        var file = new MsgFile.Folder();
        file.Items["EncryptedPackage"] = new byte[40];
        if (length >= 0) file.Items["EncryptionInfo"] = ((byte[])[3, 0, 2, 0, 0x24, 0, 0, 0, 32, 0, 0, 0])[..length];
        Assert.Equal(reason, Strict.Refusal(MsgFile.Build(file), new() { Password = Right }));
    }

    [Fact]
    public void Damage_anywhere_ends_in_an_answer()
    {
        foreach (var way in new[] { "agile", "doc md5", "doc 128", "xls 128" })
        {
            var good = File(way, Right);
            for (var seed = 0; seed < 300; seed++) Document.Read(Damage.Do(good, seed), new() { Password = Right }, new() { MaxWork = 20_000_000 });
        }
    }
}
