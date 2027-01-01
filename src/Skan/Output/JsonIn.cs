using System.Text;
using System.Text.Json;
using Skan.Reading;

namespace Skan.Output;

/// <summary>
/// Reads a document from JSON. The JSON may come from a stranger, so everything the rest of the library relies on is checked: places of spans, the order of cells, sizes.
/// Whatever is wrong ends with a <see cref="JsonException"/>, and with nothing else.
/// </summary>
internal ref struct JsonIn
{
    private Utf8JsonReader _from;
    private readonly ReadLimits _limits;
    private long _characters, _inWords, _places;

    private JsonIn(ReadOnlySpan<byte> json, ReadLimits limits)
    {
        _from = new(json, new JsonReaderOptions { MaxDepth = JsonShape.MostDepth });
        _limits = limits;
    }

    public static Document Read(string json, ReadLimits limits)
    {
        if (json.Length > limits.MaxBytes) throw TooLarge();
        // Counted a part at a time: all at once may be more than an int holds, and the bytes three times the limit.
        var bytes = 0L;
        for (int at = 0, next; at < json.Length; at = next)
        {
            next = Math.Min(json.Length, at + (1 << 20));
            if (next < json.Length && char.IsHighSurrogate(json[next - 1])) next--;
            if ((bytes += Encoding.UTF8.GetByteCount(json.AsSpan(at, next - at))) > limits.MaxBytes) throw TooLarge();
        }
        return Read(Encoding.UTF8.GetBytes(json), limits);

        JsonException TooLarge() => new($"The JSON is over {limits.MaxBytes} bytes.");
    }

    private static Document Read(ReadOnlySpan<byte> json, ReadLimits limits)
    {
        var from = new JsonIn(json, limits);
        try
        {
            from.Next();
            var document = from.Document(0);
            if (from._from.Read()) throw from.Wrong("Something follows the document.");
            return document;
        }
        catch (InvalidOperationException) // the reader's answer to a string that is not valid UTF-16
        {
            throw from.Wrong("A text is not valid Unicode.");
        }
    }

    private Document Document(int inside)
    {
        int? version = null, pageCount = null;
        var isEncrypted = false;
        DocumentFormat? format = null;
        DocumentInfo info = new();
        MailInfo? mail = null;
        List<Block>? blocks = null;
        List<DocumentPage> pages = [];
        var numbers = new HashSet<int>();
        List<Attachment> attachments = [];
        List<SignatureClaim> signatures = [];
        List<Change> changes = [];
        List<Comment> comments = [];
        List<HiddenText> hidden = [];
        List<Warning> warnings = [];
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
        {
            switch (name)
            {
                case "skan":
                    version = Whole();
                    if (version is < 1 or > JsonShape.Version) throw Wrong($"Version {version} of the shape is not known here.");
                    break;
                case "format": format = Name(JsonShape.Formats); break;
                case "pageCount": pageCount = Whole(); break;
                case "encrypted": isEncrypted = Yes(); break;
                case "info": info = Info(); break;
                case "mail": mail = Mail(); break;
                case "blocks": Start(JsonTokenType.StartArray); blocks = []; while (Item()) blocks.Add(Block()); break;
                case "pages":
                    Start(JsonTokenType.StartArray);
                    while (Item())
                    {
                        if (pages.Count == _limits.MaxPages) throw Wrong($"There are over {_limits.MaxPages} pages.");
                        pages.Add(Page());
                        if (!numbers.Add(pages[^1].Number)) throw Wrong("A page comes twice.");
                    }
                    break;
                case "attachments": Start(JsonTokenType.StartArray); while (Item()) attachments.Add(Attachment(inside)); break;
                case "signatures": Start(JsonTokenType.StartArray); while (Item()) signatures.Add(Signature()); break;
                case "changes": Start(JsonTokenType.StartArray); while (Item()) changes.Add(Change()); break;
                case "comments": Start(JsonTokenType.StartArray); while (Item()) comments.Add(Comment()); break;
                case "hidden": Start(JsonTokenType.StartArray); while (Item()) hidden.Add(Hidden()); break;
                case "warnings": Start(JsonTokenType.StartArray); while (Item()) warnings.Add(Warning()); break;
                default: _from.Skip(); break;
            }
        }
        if (inside == 0 && version is null) throw Wrong("This is not a document written by Skan: \"skan\" is missing.");
        if (blocks is null) throw Missing("blocks");
        foreach (var change in changes) Check(change.At, blocks, change.Kind is ChangeKind.Inserted or ChangeKind.MovedTo ? change.Text : "");
        foreach (var comment in comments)
        {
            Check(comment.From, blocks);
            Check(comment.To, blocks);
            if (comment.From is null != comment.To is null) throw Wrong("What a comment is about has a beginning and an end, or neither.");
            if (comment.ReplyTo is { } first && (first >= comments.Count || comments[first].ReplyTo is not null)) throw Wrong("A comment may only answer one that is no answer itself.");
            foreach (var block in comment.Blocks) if (block >= blocks.Count) throw Wrong("A comment names a block that is not there.");
        }
        return new()
        {
            Format = format ?? throw Missing("format"), PageCount = pageCount, IsEncrypted = isEncrypted, Info = info, Mail = mail, Blocks = blocks, Pages = pages, Attachments = attachments, Signatures = signatures, Changes = changes, Comments = comments, Hidden = hidden, Warnings = warnings,
        };
    }

    private DocumentInfo Info()
    {
        var info = new DocumentInfo();
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "title": info = info with { Title = Text() }; break;
                case "author": info = info with { Author = Text() }; break;
                case "subject": info = info with { Subject = Text() }; break;
                case "keywords": info = info with { Keywords = Text() }; break;
                case "language": info = info with { Language = Text() }; break;
                case "producer": info = info with { Producer = Text() }; break;
                case "created": info = info with { Created = Date() }; break;
                case "modified": info = info with { Modified = Date() }; break;
                default: _from.Skip(); break;
            }
        return info;
    }

    private MailInfo Mail()
    {
        var mail = new MailInfo();
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "subject": mail = mail with { Subject = Text() }; break;
                case "from": mail = mail with { From = Text() }; break;
                case "to": mail = mail with { To = Text() }; break;
                case "cc": mail = mail with { Cc = Text() }; break;
                case "date": mail = mail with { Date = Date() }; break;
                default: _from.Skip(); break;
            }
        return mail;
    }

    private Block Block()
    {
        string? type = null, text = null, marker = null, tableName = null, description = null, contentType = null;
        int? level = null, rows = null, columns = null, page = null, lastPage = null, width = null, height = null;
        var headerRows = 0;
        BlockRole role = default;
        var isRecognized = false;
        double? confidence = null;
        Bounds? bounds = null;
        List<TextSpan> spans = [];
        List<TextPart> parts = [];
        List<TableCell> cells = [];
        byte[] data = [];
        var size = 0L;
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "type": type = Name(); break;
                case "text": text = Text(); break;
                case "level": level = Whole(); break;
                case "marker": marker = Text(); break;
                case "name": tableName = Text(); break;
                case "rows": rows = Whole(); break;
                case "columns": columns = Whole(); break;
                case "headerRows": headerRows = Whole(); break;
                case "lastPage": lastPage = PageNumber(); break;
                case "cells": Start(JsonTokenType.StartArray); while (Item()) cells.Add(Cell()); break;
                case "description": description = Text(); break;
                case "contentType": contentType = Text(); break;
                case "pixelWidth": width = Whole(); break;
                case "pixelHeight": height = Whole(); break;
                case "data": data = Bytes(); break;
                case "size": size = Long(); break;
                case "role": role = Name(JsonShape.Roles); break;
                case "recognized": isRecognized = Yes(); break;
                case "confidence": confidence = Confidence(); break;
                case "page": page = PageNumber(); break;
                case "bounds": bounds = Bounds(); break;
                case "spans": spans = Spans(); break;
                case "parts": parts = Parts(); break;
                default: _from.Skip(); break;
            }
        Block block = type switch
        {
            "heading" => new Heading(text ?? throw Missing("text"), level is >= 1 and <= 6 ? level.Value : throw Wrong("The level of a heading is from 1 to 6.")) { Spans = Checked(spans, text) },
            "paragraph" => new Paragraph(text ?? throw Missing("text")) { Spans = Checked(spans, text) },
            "listItem" => new ListItem(text ?? throw Missing("text")) { Level = level ?? 0, Marker = marker, Spans = Checked(spans, text) },
            "code" => new Code(text ?? throw Missing("text")) { Spans = Checked(spans, text) },
            "table" => Checked(new Table(rows ?? throw Missing("rows"), columns ?? throw Missing("columns"), cells) { Name = tableName, HeaderRows = headerRows, LastPage = lastPage }),
            "picture" => new Picture { Description = description, ContentType = contentType, PixelWidth = width, PixelHeight = height, Data = data },
            null => throw Missing("type"),
            _ => throw Wrong("The type of a block is not known here."),
        };
        if (block is Picture picture) block = picture with { Size = size };
        if (block is TextBlock whole && parts.Count > 0) block = whole with { Parts = Checked(parts, whole.Text) };
        return block with { Role = role, Page = page, Bounds = bounds, IsRecognized = isRecognized, Confidence = confidence };
    }

    private TableCell Cell()
    {
        int? row = null, column = null;
        var cell = new TableCell(0, 0, "");
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "row": row = Whole(); break;
                case "column": column = Whole(); break;
                case "text": cell = cell with { Text = Text() }; break;
                case "rowSpan": cell = cell with { RowSpan = Whole() }; break;
                case "columnSpan": cell = cell with { ColumnSpan = Whole() }; break;
                case "number": cell = cell with { Number = Real(), Exact = Beyond() }; break;
                case "formula": cell = cell with { Formula = Text() }; break;
                case "address": cell = cell with { Address = Text() }; break;
                case "page": cell = cell with { Page = PageNumber() }; break;
                case "bounds": cell = cell with { Bounds = Bounds() }; break;
                case "spans": cell = cell with { Spans = Spans() }; break;
                default: _from.Skip(); break;
            }
        return cell with { Row = row ?? throw Missing("row"), Column = column ?? throw Missing("column"), Spans = Checked(cell.Spans, cell.Text) };
    }

    /// <summary>The outputs and the search count on cells that come row by row and lie inside the table.</summary>
    private Table Checked(Table table)
    {
        if (table.HeaderRows > table.RowCount) throw Wrong("A table has more rows in its header than in all.");
        int row = -1, column = -1;
        foreach (var cell in table.Cells)
        {
            if (cell.Row < row || cell.Row == row && cell.Column <= column) throw Wrong("The cells of a table must come row by row, one for each place.");
            if (cell.Row != row && (_places += table.ColumnCount) > 6L * _limits.MaxCharacters) throw Wrong("The tables have too many places without a cell."); // every row is written with all its columns
            (row, column) = (cell.Row, cell.Column);
            if (cell.RowSpan < 1 || cell.ColumnSpan < 1 || cell.RowSpan > table.RowCount - row || cell.ColumnSpan > table.ColumnCount - column) throw Wrong("A cell lies outside its table.");
        }
        return table;
    }

    private List<TextSpan> Spans()
    {
        var spans = new List<TextSpan>();
        Start(JsonTokenType.StartArray);
        while (Item())
        {
            int? start = null, length = null;
            TextStyle style = 0;
            string? link = null;
            Start(JsonTokenType.StartObject);
            while (Property() is { } name)
                switch (name)
                {
                    case "start": start = Whole(); break;
                    case "length": length = Whole(); break;
                    case "style": Start(JsonTokenType.StartArray); while (Item()) style |= Name(JsonShape.Styles); break;
                    case "link": link = Text(); break;
                    default: _from.Skip(); break;
                }
            if (link is not null && Links.Safe(link) != link) throw Wrong("A link is neither a web nor a mail address.");
            spans.Add(new(start ?? throw Missing("start"), length ?? throw Missing("length"), style) { Link = link });
        }
        return spans;
    }

    private readonly IReadOnlyList<TextSpan> Checked(IReadOnlyList<TextSpan> spans, string text)
    {
        var at = 0;
        foreach (var span in spans)
        {
            if (span.Start < at || span.Start > text.Length || span.Length > text.Length - span.Start) throw Wrong("The spans of a text must lie in it, in order and apart.");
            at = span.Start + span.Length;
        }
        return spans;
    }

    private List<TextPart> Parts()
    {
        var parts = new List<TextPart>();
        Start(JsonTokenType.StartArray);
        while (Item())
        {
            int? start = null, length = null, page = null;
            Bounds? bounds = null;
            Start(JsonTokenType.StartObject);
            while (Property() is { } name)
                switch (name)
                {
                    case "start": start = Whole(); break;
                    case "length": length = Whole(); break;
                    case "page": page = PageNumber(); break;
                    case "bounds": bounds = Bounds(); break;
                    default: _from.Skip(); break;
                }
            parts.Add(new(start ?? throw Missing("start"), length ?? throw Missing("length"), new(page ?? throw Missing("page"), bounds ?? throw Missing("bounds"))));
        }
        return parts;
    }

    private readonly IReadOnlyList<TextPart> Checked(IReadOnlyList<TextPart> parts, string text)
    {
        var at = 0;
        foreach (var part in parts)
        {
            if (part.Start < at || part.Start > text.Length || part.Length > text.Length - part.Start) throw Wrong("The parts of a text must lie in it, in order and apart.");
            at = part.Start + part.Length;
        }
        return parts;
    }

    private DocumentPage Page()
    {
        int? number = null;
        var page = new DocumentPage(1);
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "number": number = PageNumber(); break;
                case "name": page = page with { Name = Text() }; break;
                case "width": page = page with { Width = Size() }; break;
                case "height": page = page with { Height = Size() }; break;
                case "content": page = page with { Content = Name(JsonShape.Contents) }; break;
                case "recognized": page = page with { IsRecognized = Yes() }; break;
                case "scannedParts":
                    var scans = new List<Bounds>();
                    Start(JsonTokenType.StartArray);
                    while (Item()) scans.Add(Bounds());
                    page = page with { ScannedParts = scans };
                    break;
                case "words":
                    var words = new List<Word>();
                    Start(JsonTokenType.StartArray);
                    while (Item())
                    {
                        Start(JsonTokenType.StartArray);
                        Next();
                        var text = Name();
                        if ((_inWords += text.Length) > _limits.MaxCharacters) throw Wrong($"The words of the pages are over {_limits.MaxCharacters} characters.");
                        var word = new Word(text, Sides());
                        var isMore = Item();
                        if (isMore && _from.TokenType == JsonTokenType.Number)
                        {
                            word = word with { Confidence = Confidence() };
                            isMore = Item();
                        }
                        if (isMore)
                        {
                            word = word with { IsRecognized = Yes() };
                            if (Item()) throw Unexpected();
                        }
                        words.Add(word);
                    }
                    page = page with { Words = words };
                    break;
                default: _from.Skip(); break;
            }
        return page with { Number = number ?? throw Missing("number") };
    }

    private Attachment Attachment(int inside)
    {
        string? fileName = null;
        var size = 0L;
        var attachment = new Attachment("", default);
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "name": fileName = Text(); break;
                case "contentType": attachment = attachment with { ContentType = Text() }; break;
                case "description": attachment = attachment with { Description = Text() }; break;
                case "relationship": attachment = attachment with { Relationship = Text() }; break;
                case "inline": attachment = attachment with { IsInline = Yes() }; break;
                case "data": attachment = attachment with { Data = Bytes() }; break;
                case "size": size = Long(); break;
                case "document":
                    if (inside >= JsonShape.MostInside) throw Wrong("Mails lie too deep in one another.");
                    attachment = attachment with { Inner = Document(inside + 1) };
                    break;
                default: _from.Skip(); break;
            }
        // The promise that it holds no folders is kept here too.
        if (string.IsNullOrEmpty(fileName) || fileName.AsSpan().ContainsAny('/', '\\')) throw Wrong("The name of an attachment is missing or holds a folder.");
        return attachment with { Name = fileName, Size = size };
    }

    private SignatureClaim Signature()
    {
        SignatureKind? kind = null;
        var claim = new SignatureClaim(default(SignatureKind));
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "kind": kind = Name(JsonShape.Signatures); break;
                case "claimedSigner": claim = claim with { ClaimedSigner = Text() }; break;
                case "claimedOrganization": claim = claim with { ClaimedOrganization = Text() }; break;
                case "claimedIssuer": claim = claim with { ClaimedIssuer = Text() }; break;
                case "claimedDate": claim = claim with { ClaimedDate = Date() }; break;
                case "reason": claim = claim with { Reason = Text() }; break;
                case "location": claim = claim with { Location = Text() }; break;
                case "coverage": claim = claim with { Coverage = Name(JsonShape.Coverages) }; break;
                case "page": claim = claim with { Page = PageNumber() }; break;
                case "files":
                    var files = new List<string>();
                    Start(JsonTokenType.StartArray);
                    while (Item()) files.Add(Text());
                    claim = claim with { Files = files };
                    break;
                default: _from.Skip(); break;
            }
        return claim with { Kind = kind ?? throw Missing("kind") };
    }

    private Change Change()
    {
        string? text = null;
        ChangeKind? kind = null;
        var change = new Change(default, "");
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "kind": kind = Name(JsonShape.Changes); break;
                case "text": text = Text(); break;
                case "author": change = change with { Author = Text() }; break;
                case "date": change = change with { Date = Date() }; break;
                case "at": change = change with { At = Position() }; break;
                default: _from.Skip(); break;
            }
        return change with { Kind = kind ?? throw Missing("kind"), Text = text ?? throw Missing("text") };
    }

    private Comment Comment()
    {
        string? text = null;
        var comment = new Comment("");
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "text": text = Text(); break;
                case "author": comment = comment with { Author = Text() }; break;
                case "date": comment = comment with { Date = Date() }; break;
                case "resolved": comment = comment with { IsResolved = Yes() }; break;
                case "replyTo": comment = comment with { ReplyTo = Whole() }; break;
                case "page": comment = comment with { Page = PageNumber() }; break;
                case "address": comment = comment with { Address = Text() }; break;
                case "from": comment = comment with { From = Position() }; break;
                case "to": comment = comment with { To = Position() }; break;
                case "blocks":
                    var blocks = new List<int>();
                    Start(JsonTokenType.StartArray);
                    while (Item()) blocks.Add(Whole());
                    comment = comment with { Blocks = blocks };
                    break;
                default: _from.Skip(); break;
            }
        return comment with { Text = text ?? throw Missing("text") };
    }

    private TextPosition Position()
    {
        int? block = null, row = null, column = null;
        var offset = 0;
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "block": block = Whole(); break;
                case "offset": offset = Whole(); break;
                case "row": row = Whole(); break;
                case "column": column = Whole(); break;
                default: _from.Skip(); break;
            }
        return new(block ?? throw Missing("block"), offset) { Row = row, Column = column };
    }

    /// <summary>A place has to be in the document, and what was put in has to stand there.</summary>
    private readonly void Check(TextPosition? position, List<Block> blocks, string put = "")
    {
        if (position is not { } at) return;
        if (at.Block >= blocks.Count) throw Wrong("A place lies in a block that is not there.");
        var text = "";
        if (blocks[at.Block] is Table && at.Row is null)
        {
            if (at.Column is not null || at.Offset > 1 || put.Length > 0) throw Wrong("A place lies outside its table.");
            return;
        }
        if (blocks[at.Block] is Table table)
        {
            var row = at.Row!.Value;
            if (row > table.RowCount || at.Column is { } column && (row == table.RowCount || column >= table.ColumnCount)) throw Wrong("A place lies outside its table.");
            if (at.Column is { } of) text = Cell(table, row, of)?.Text ?? "";
        }
        else if (at.Row is not null || at.Column is not null) throw Wrong("Only a place in a table has a row and a column.");
        else if (blocks[at.Block] is TextBlock block) text = block.Text;
        if (at.Offset > text.Length || string.CompareOrdinal(text, at.Offset, put, 0, put.Length) != 0) throw Wrong("A place or a text that was put in does not lie in the text of its block.");
    }

    private static TableCell? Cell(Table table, int row, int column)
    {
        int low = 0, high = table.Cells.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (table.Cells[middle] is var cell && (cell.Row < row || cell.Row == row && cell.Column < column)) low = middle + 1; else high = middle;
        }
        return low < table.Cells.Count && table.Cells[low] is var found && found.Row == row && found.Column == column ? found : null;
    }

    private HiddenText Hidden()
    {
        string? text = null;
        HiddenReason? reason = null;
        int? page = null;
        Bounds? bounds = null;
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "text": text = Text(); break;
                case "reason": reason = Name(JsonShape.Reasons); break;
                case "page": page = PageNumber(); break;
                case "bounds": bounds = Bounds(); break;
                default: _from.Skip(); break;
            }
        return new(text ?? throw Missing("text"), reason ?? throw Missing("reason")) { Page = page, Bounds = bounds };
    }

    private Warning Warning()
    {
        string? message = null;
        WarningKind? kind = null;
        int? page = null;
        Start(JsonTokenType.StartObject);
        while (Property() is { } name)
            switch (name)
            {
                case "message": message = Text(); break;
                case "kind": kind = Name(JsonShape.Warnings); break;
                case "page": page = PageNumber(); break;
                default: _from.Skip(); break;
            }
        return new(kind ?? throw Missing("kind"), message ?? throw Missing("message")) { Page = page };
    }

    // ---- Values. The reader stands on the value when these are called, and on its last token after.

    private void Next()
    {
        if (!_from.Read()) throw Wrong("The JSON ends too early.");
    }

    private readonly void Start(JsonTokenType token)
    {
        if (_from.TokenType != token) throw Unexpected();
    }

    /// <summary>The name of the next property, with the reader on its value; null at the end of the object. A null value counts as a property that is not there.</summary>
    private string? Property()
    {
        while (true)
        {
            Next();
            if (_from.TokenType == JsonTokenType.EndObject) return null;
            var name = _from.ValueSpan.Length > 200 ? "" : _from.GetString()!;
            Next();
            if (_from.TokenType != JsonTokenType.Null) return name;
        }
    }

    private bool Item()
    {
        Next();
        return _from.TokenType != JsonTokenType.EndArray;
    }

    /// <summary>A text that is not counted here.</summary>
    private readonly string Name() => _from.TokenType == JsonTokenType.String ? _from.GetString()! : throw Unexpected();

    private string Text()
    {
        var text = Name();
        // Twice, because addresses, links, formulas and the names of attachments come on top of what the limit is about.
        if ((_characters += text.Length) > 2L * _limits.MaxCharacters) throw Wrong($"The text is over {_limits.MaxCharacters} characters.");
        return text;
    }

    private readonly int Whole() => _from.TokenType == JsonTokenType.Number && _from.TryGetInt32(out var value) && value >= 0 ? value : throw Wrong("A whole number, not negative, was expected.");

    private readonly long Long() => _from.TokenType == JsonTokenType.Number && _from.TryGetInt64(out var value) && value >= 0 ? value : throw Wrong("A whole number, not negative, was expected.");

    private readonly int PageNumber() => Whole() is var page and > 0 ? page : throw Wrong("Pages are counted from 1.");

    private readonly double Real() => _from.TokenType == JsonTokenType.Number && _from.TryGetDouble(out var value) && double.IsFinite(value) ? value : throw Wrong("A number was expected.");

    private readonly object? Beyond()
    {
        if (_from.ValueSpan.Length is < 16 or > 60) return null;
        Span<char> written = stackalloc char[60];
        return Skan.Values.ExactNumber.Beyond(written[..System.Text.Encoding.ASCII.GetChars(_from.ValueSpan, written)], _from.GetDouble());
    }

    private readonly double Confidence() => Real() is var sure and >= 0 and <= 1 ? sure : throw Wrong("A confidence is from 0 to 1.");

    private readonly bool Yes() => _from.TokenType is JsonTokenType.True || (_from.TokenType is JsonTokenType.False ? false : throw Unexpected());

    private readonly double Size() => Real() is var size and >= 0 ? size : throw Wrong("A size is negative.");

    private readonly DateTimeOffset Date() => _from.TokenType == JsonTokenType.String && _from.TryGetDateTimeOffset(out var value) ? value : throw Wrong("A date was expected, such as 2026-01-31T12:00:00+01:00.");

    private readonly byte[] Bytes() => _from.TokenType == JsonTokenType.String && _from.TryGetBytesFromBase64(out var value) ? value : throw Wrong("Base64 was expected.");

    private Bounds Bounds()
    {
        Start(JsonTokenType.StartArray);
        return Four();
    }

    /// <summary>Four numbers and the end of the array.</summary>
    private Bounds Four()
    {
        var sides = Sides();
        if (Item()) throw Unexpected();
        return sides;
    }

    private Bounds Sides()
    {
        Next(); var left = Real();
        Next(); var top = Real();
        Next(); var right = Real();
        Next(); var bottom = Real();
        return new(left, top, right, bottom);
    }

    private readonly T Name<T>((T Value, string Name)[] names) where T : struct, Enum
    {
        if (_from.TokenType == JsonTokenType.String)
            foreach (var (value, name) in names)
                if (_from.ValueTextEquals(name)) return value;
        throw Wrong($"Not one of the names of {typeof(T).Name}.");
    }

    private readonly JsonException Unexpected() => Wrong($"{_from.TokenType} was not expected.");

    private readonly JsonException Missing(string name) => Wrong($"\"{name}\" is missing.");

    private readonly JsonException Wrong(string message) => new($"{message} (byte {_from.TokenStartIndex})");
}
