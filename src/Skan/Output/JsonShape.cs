namespace Skan.Output;

/// <summary>Names used in JSON. They are written out, so that renaming something in the code cannot change files that others have saved.</summary>
internal static class JsonShape
{
    /// <summary>Raised only when a program that knows the older shape would misunderstand the new one. New properties do not raise it.</summary>
    public const int Version = 1;

    /// <summary>How deep mails inside mails are written and read: as deep as the reader of Outlook mails goes.</summary>
    public const int MostInside = 16;

    /// <summary>Enough for a document so many levels inside; anything deeper is refused by the reader before it takes any stack.</summary>
    public const int MostDepth = 64;

    public static readonly (DocumentFormat Value, string Name)[] Formats =
    [
        (DocumentFormat.Pdf, "pdf"), (DocumentFormat.Docx, "docx"), (DocumentFormat.Xlsx, "xlsx"), (DocumentFormat.Xls, "xls"), (DocumentFormat.Pptx, "pptx"), (DocumentFormat.Odt, "odt"),
        (DocumentFormat.Ods, "ods"), (DocumentFormat.Odp, "odp"), (DocumentFormat.Doc, "doc"), (DocumentFormat.Rtf, "rtf"), (DocumentFormat.Epub, "epub"),
        (DocumentFormat.Html, "html"), (DocumentFormat.Csv, "csv"), (DocumentFormat.Eml, "eml"), (DocumentFormat.Msg, "msg"), (DocumentFormat.Text, "text"), (DocumentFormat.Xml, "xml"), (DocumentFormat.Signed, "signed"),
        (DocumentFormat.Xlsb, "xlsb"), (DocumentFormat.Ppt, "ppt"),
    ];

    public static readonly (BlockRole Value, string Name)[] Roles =
    [
        (BlockRole.Body, "body"), (BlockRole.PageHeader, "pageHeader"), (BlockRole.PageFooter, "pageFooter"), (BlockRole.Footnote, "footnote"), (BlockRole.Comment, "comment"), (BlockRole.SpeakerNotes, "speakerNotes"),
        (BlockRole.Quoted, "quoted"), (BlockRole.Forwarded, "forwarded"), (BlockRole.Signature, "signature"),
    ];

    public static readonly (TextStyle Value, string Name)[] Styles =
    [
        (TextStyle.Bold, "bold"), (TextStyle.Italic, "italic"), (TextStyle.Strikethrough, "strikethrough"), (TextStyle.Superscript, "superscript"), (TextStyle.Subscript, "subscript"), (TextStyle.Code, "code"),
    ];

    public static readonly (PageContent Value, string Name)[] Contents =
    [
        (PageContent.Text, "text"), (PageContent.Scan, "scan"), (PageContent.ScanWithText, "scanWithText"), (PageContent.Unreadable, "unreadable"), (PageContent.Empty, "empty"), (PageContent.Drawing, "drawing"),
    ];

    public static readonly (HiddenReason Value, string Name)[] Reasons =
    [
        (HiddenReason.Invisible, "invisible"), (HiddenReason.SameColour, "sameColour"), (HiddenReason.TooSmall, "tooSmall"), (HiddenReason.OutsidePage, "outsidePage"), (HiddenReason.Marked, "marked"), (HiddenReason.Covered, "covered"), (HiddenReason.Clipped, "clipped"), (HiddenReason.NotDrawn, "notDrawn"),
    ];

    public static readonly (WarningKind Value, string Name)[] Warnings =
    [
        (WarningKind.NeedsOcr, "needsOcr"), (WarningKind.UnreadableText, "unreadableText"), (WarningKind.Damaged, "damaged"), (WarningKind.LeftOut, "leftOut"), (WarningKind.HiddenText, "hiddenText"), (WarningKind.NoPlaces, "noPlaces"),
    ];

    public static readonly (ChangeKind Value, string Name)[] Changes =
    [
        (ChangeKind.Inserted, "inserted"), (ChangeKind.Deleted, "deleted"), (ChangeKind.MovedFrom, "movedFrom"), (ChangeKind.MovedTo, "movedTo"),
    ];

    public static readonly (SignatureKind Value, string Name)[] Signatures =
    [
        (SignatureKind.Pdf, "pdf"), (SignatureKind.Cms, "cms"), (SignatureKind.Xml, "xml"), (SignatureKind.Timestamp, "timestamp"),
    ];

    public static readonly (SignatureCoverage Value, string Name)[] Coverages =
    [
        (SignatureCoverage.Unknown, "unknown"), (SignatureCoverage.WholeFile, "wholeFile"), (SignatureCoverage.EarlierVersion, "earlierVersion"), (SignatureCoverage.PartOfFile, "partOfFile"),
    ];

    public static string NameOf<T>((T Value, string Name)[] names, T value) where T : struct, Enum
    {
        foreach (var (known, name) in names)
            if (EqualityComparer<T>.Default.Equals(known, value)) return name;
        throw new ArgumentOutOfRangeException(nameof(value), value, "Not one of the values.");
    }
}
