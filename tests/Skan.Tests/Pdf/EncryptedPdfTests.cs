using System.IO.Compression;
using static Skan.Tests.Pdf.PdfBuilder;

namespace Skan.Tests.Pdf;

/// <summary>One page encrypted by pypdf in each of the ways there are, with the password "user" and that of the owner, "owner".</summary>
public class EncryptedPdfTests
{
    private static readonly Dictionary<string, string> Files = new()
    {
        ["RC4-40"] = "H4sIAAAAAAAC/61SPW8TQRBFlFuAREW5jQUN3H7d7q1kGZTEVviIbNlAQUix9s0ZE3MX3a1RQkFDBzWU/IBIFEiU/AYoaCzowr+gQMyencSSKbm925t982bm7Wgava3ODX5TksbJr2/fCaeMFsNnpNkk0YOjA6DRpvNuWoxJ1HNjqKhAQp+0WgTyNBDFWkDNI9FmMcs95SS6N0kruktlCKR7K6Hyn6GhUAkYuqgU7UA6cRvFIaZguCRjlOO3FyrkHokVVQtmH6piVo5QZMjYQe/C4DQ+Fb14l/XVSv37kI/9U6pE8Fe+BPecvL729fPP+YUPV948mb+99WP3+u2L+72T949/zy/v3L166dO74/3jL+0/3VcfQ8Zl0DJ3vHa3oIdEg9nQ18cAYnM2XAW10mgbpi/AT0ZuRaFeyfIo9LJPxblWhq1CxVZZbYRFR2cy9VDSaOBdnroyJVGXNq2ChFmluNVaOGOUUiIbMiNApjbjFmzKJYMRs06ljGkOJsnACpYZN9Qia5HoIW2OgNlY85HkIGINRhrNke4sz2SSpC5JM2PwJ0Fbq7OhTJyR2qWcxbHBCqt9PywhI4waws4equNYxjSjZxjHDtae/BzTag3jQq5hIuZrmFTrPMVXMF+6yRTKutWDyUtAeVG/KHCCF8N1ZwsHsCmFDKnw8lKinWi08SzwLzXHPdFo4IolQyvgCTICJnBXrf+RAke/nY/KowNP9elgV96Vvm6sFoY0Gu1uh/wFm668QdsDAAA=",
        ["RC4-128"] = "H4sIAAAAAAAC/61SvY7TQBDut4fmmm0i0cD+rzdSlOJ+IhCc7kgACcEV6/U6GAX7ZG/Q5cQbIK6hhwdAiIaWJ0BAgUQPtEjo3oBZJxcshRKv1579Zuabb0fTO9wdXWXXBOr9+PnlK2KY4ip9jAYDRO4sjj0mOzbYWTVF5NBOfYM5BIzRcIh8mcVAvpHQxiGyU83LgBkiN4uswQ+wiIn4qJMq/pkaC9UeUpeVyL7PCrtdnQAFhSUoxQz2UaxQBghssFxGjn1TzWsHIiPjCLxLg2F1IXr5rurLTv1bvpyGR1jy6G9C7e0TVL14Ny+vnL3nn3+5/Utb568fnonb38qPxbPTxfz328v3X33Y+v7p/OXzN5FxlbTiVht3i3oQmczT0B4jCM3Zto1vlZLrfvbUh8LZjkLdYbmHOVwRi7VWxg30CiT3ZV8nvA/uUTELvsZkEmyZ2TpD5AAPaGqFESo3Ju9TYYxPpFdSGcm4cp5JnnqaeS6dTmkmkkRqTxOVmj5LlNYJGyJyF1hYLp1zJjVaZdL6TOdSO6cdTXiWSsdNmgOvlz5RxkqmJaVw1nmeW8qo6Tb+pPY5ojhBdP1grZRQOMdrjEELW0/5F9NyA2NcbGBcsQ1MyM04yTpYqG0x83Xb60lx6kEeGVcVjPByum7swgQOBBeRKtFMCLCNBhvOHP5Cw6UBAQOWEhSsiBuIiBiHrxz+DwqY/b3S1YvjgPXFZDfB1qFtrIa56PX2DkboD1xJ2oDcAwAA",
        ["AES-128"] = "H4sIAAAAAAAC/61TzWsTQRQHwYPzV8wl6KXO9+wEQrBNEyy1NDRaLFJhdne2jaa7ZXdS2oqXIl4LKnj346r/gwcPXop47EFQj3oQ/wHfJGkbiEd3dmff+817v/cxM7XuYmeOXReo9u37yRfEMMVF/AA1GojcPth1mLSst4NiC5Gu3XIV5mCwhppN5PI0GPIZh5EdIq1imHvMEFnupxW+h0VwxJtTruKfriFQ6cB1HImsuLRvF4p9oKAwBKWYwbcZIuQeDCssx5ZrriqGZQJJBsYOrI4FhtVZ0uN3El9Oxb/l8i2/jbUM65Uvnd1BrU/3313G1+4+O/r55v3bpcPX3Uv46stXtcdD+nRufeXF6dHCjSuDX7XuxvHG6dH84Z+vJx8e/v7RLZ80Hx1//vg8xJlQTSKqmYpDloj0hrEfqQGEli3Yyo3yJzfdYM/5fmKn8tZTLOtYQuFhmlTAuIEOYsnrsq4jXufQgP7AuxKTnrd5assUkVXcoLEVRqjMmKxOhTEukk5JZSTjKnFM8tjR1HGZ6JimIoqkdjRSsamzSGkdsSYid4CFZTJJEhMbrVJpXaozqZNEJzTiaSwTbuIMeJ10kTJWMi0pBV1nWWYpowZYWp3RLvV8OpHmh367vRdOAFksktVdlwejFUzm2711flGonuwmuO508JggKOW5ctGy/dJliOII0fMHa6WEwhk+xxhsz2glv8C0nMEYFzMYV2wGE3qWT4opzJe2P3DlaB97/UMH6ZG1ooBLMz7PS4tw5huCCyqkiDQTAmSjQQadw19oaCggIMBQgoIUcAMWAeMwy+b/oIDb1s6T8mDXY312lypvSz9qbCQ5qtXaqx30F/6VylxOBAAA",
        ["AES-256-R5"] = "H4sIAAAAAAAC/61UvYtkRRA3MLFjExG0ETbU113VnzAs7O3O6HEeu+zoKRzH0Z+7c+zOrG/eHHsaKMYGJoeBRibePyGCYGJiYCJn5kUaCGZmWm9mbm9gDH0fTfWvq3710dW9c3Qwel2+gWzntyc//cwkF3wW77HBgDXvPLgovNkPXTibnbDmKJyUOQdSOGa7u6xMc68IWwZLPdbszxbTjkvW3JjkOb/NsTfkdzZM8T9Ne0dtIdOVp+ZmyZNwbXZJFIJeFIJL+u/0HqYdKc65Wmkel/ls0SYKsmcc0epKkFw/DXr1rf2rDf9vl+lJd8qN6tfnXVvCObv+6R+vXTz3yd3nv//48b33vv7syS+Pjn4d873m9IXLxY2/xh9MHv745Ue3+edfvfiFf3Xy5vuP7n77zZ/fPfz7h39eefzS7y/3ftZUa496K+M+StaMF7FbTnuQSnYtzMsy/uatcna/dJMUNuI2Gyy3uKbE+2GdAWhDFeQKvPLGggcqwOSsKy1vxl2Y5tBm1hzyQXUuAnqVBEgdjcs2ZHRCIkRTvDFOG5FcqlFjrT6jiAiyCOViQlTJhxpDUhGctDpCylF7VEJlGzOg9nGXNe/yQc4yBm2SsS4lrDYIgzUb0tCgtBQ+2AqebG0BY2NSYJQUCkr2OmQoFH/VzshYlQwgdBRGYwRjfAklJ0Ne9kfLXR53eS3tLbrT4f2+g5qDWTq8KNNe6SZv9objW3hVKIR1N5Dp+YivCPpJ+2xyOOQDWQNUW9D5kI0NkKBUDD7m4JQHqnDRWlZnFUqnRdKUqS8KZFA+1ZRtXwii8R6900r7lIQL2lqTItTknMtUBelqUlg1LVeRpcyUbqTdMTHHClBST3NU2nPqbZA5uZqLw5QdBuNkjcpJ7VQt1eq82eKXbalMcMvE1cON1qh55VeYpLZcrkyfYUZtYRJwCwMttzA023wKN7CuDZOz0i77dzz5sFB4zfFsRpfF6hxfP6CzPkBAgQqtkYgkO0MyzalBEI2k0RkS6NVITbXEHWn0GNCodv8PCrplhtPUPrjouHl6h8y70HbLwnov2M7O8HDE/gVjyA67RgUAAA==",
        ["AES-256"] = "H4sIAAAAAAAC/61UPYwcNRQWosI1FZWFdAoNjO1nP9vRctLlbldBIbrjloQCpfDfXDba2z3NzkY5GlIiIRokmogUoFTpIU1qGgqK9EiAKOghooM3s5vLSkvJeH6en7/3vR+/8c7Rweht+Q6wnV9/++kZk1zwebzDBgNWfXh+Vni1H9ownZ+w6iiclAVXBDhmu7uszHIHVFsGPY5V+/PlrOWSVdcmecE/5tAZ8lsbpvCfpp2jppDpylN1veRJuDK/RxSCBgjBJT23Og+zloALrlfI47KYL5tEQXaMI1pdCZKbF0Gv7rV/veH//TI7aW9z1N36om1KOGVfPfj6ox8f/fPHnXd/Hz/9QT948sWfy28+eOXzs2sPn00n3+698eX3r7722c9vPvxrcumtx69ffn75u+H5p6fN/UftL8/l/b87P2uqtUezlXEXJavGy9j2005JJbsSFqWPv7papndLO0lhI27cYLnJDSXO8SIDZUg+4lp57dEqr6gAk2lbGl6N2zDLocmsOuQD77JzJkIqwgi0XuegtHYOXUTUQZRSh1ySB8zeR61UVFIXZZxEl31WtVJGQknaRhGT0y5a742VSltUdYFdVt3gA2cwZkC0JSYICQpmTAG0FdlJiqBE0K526JNU3umUY0AnU617dlvHkLQKkEPQyQCSozoJ6SPmIBTaSF72R/0uj9u8lvaW7e3h3a6DqoN5Ojwrsw50nVd7w/FNuCgUqHU3kOnpiK8IuknzcnI45IM6awnBWVtCTXlmWbI1xdja2BSKhQy2CITonLZGJ+G1QeVkEFZqVfoQbxCNhGgoq2wMOhMwyhwIkBCDgiCtSSEIAsQUvRE21CKjdJSzJjjtgCeao9KcUm/nlJE2SkRVexWMAxVkoRqZ5JUvtd5s8XtNqZnglomLi6MxYHjNL3SS2rJfmb3Uod7SSQVbOtqlLR3gNp+GDV3bhMm0NH3/jiefFAqvOp7P6bBY/cfvHdC/PgAFAjRYlAAkOySZ5oq+gJLeDkmgYYDK3+sdITqdorfe/T8o6JQZzlJzftZyfHGGLNrQtH1hvRdsZ2d4OGL/AiTqR8lGBQAA",
    };

    public static TheoryData<string> Names => [.. Files.Keys];

    internal static byte[] File(string name)
    {
        var to = new MemoryStream();
        using (var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(Files[name])), CompressionMode.Decompress)) zip.CopyTo(to);
        return to.ToArray();
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Either_password_opens_it_and_no_other(string name)
    {
        var data = File(name);
        Assert.Equal("Locked text", Strict.Read(data, new() { Password = "user" }).ToText().Trim());
        Assert.True(Strict.Read(data, new() { Password = "user" }) is { IsEncrypted: true } locked && Document.FromJson(locked.ToJson()).IsEncrypted);
        Assert.False(Strict.Read(OnePage(At(72, 700, "x"))).IsEncrypted);
        Assert.Equal("Locked text", Strict.Read(data, new() { Password = "owner" }).ToText().Trim());
        Assert.Equal(ReadRejection.Password, Assert.IsType<ReadResult.Rejected>(Document.Read(data)).Reason);
        Assert.Equal(ReadRejection.Password, Assert.IsType<ReadResult.Rejected>(Document.Read(data, new() { Password = "wrong" })).Reason);
    }

    [Fact]
    public void Pages_taken_out_of_it_need_no_password()
    {
        var taken = Assert.IsType<PagesResult.Done>(PdfPages.Take(File("AES-256"), [1], "user"));
        Assert.Equal("Locked text", Strict.Read(taken.Data.ToArray()).ToText().Trim());
    }

    [Fact]
    public void A_document_is_read_when_only_the_files_attached_to_it_are_locked()
    {
        var document = Strict.Read(With(b =>
        {
            var file = b.Stream("/Type/EmbeddedFile", new byte[64]);
            b.Page(At(72, 700, "Open to everybody"));
            b.Catalogue = $"/Names<</EmbeddedFiles<</Names[(a.pdf)<</Type/Filespec/F(a.pdf)/EF<</F {file} 0 R>>>>]>>>>";
            b.Trailer = $"/Encrypt<</Filter/Standard/V 5/R 6/Length 256/P -4/O<{new string('A', 96)}>/U<{new string('B', 96)}>/OE<{new string('C', 64)}>/UE<{new string('D', 64)}>/CF<</StdCF<</CFM/AESV3/AuthEvent/EFOpen>>>>/StmF/Identity/StrF/Identity/EFF/StdCF>>";
        }));
        Assert.Equal("Open to everybody", document.ToText().Trim());
        Assert.Empty(document.Attachments);
        Assert.Contains(document.Warnings, w => w.Kind == WarningKind.LeftOut && w.Message.Contains("password"));
    }
}
