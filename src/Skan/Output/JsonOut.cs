using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Skan.Output;

/// <summary>Writes a document as JSON. What is empty, null or as usual is left out.</summary>
internal sealed class JsonOut
{
    private readonly JsonOptions _options;
    private readonly Utf8JsonWriter _to;

    private JsonOut(JsonOptions options, Utf8JsonWriter to) => (_options, _to) = (options, to);

    public static string Write(Document document, JsonOptions options)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        // The relaxed encoder leaves letters of all languages as they are. It does not guard <, > and &, which matters only to those who paste JSON into a page as it is.
        using (var to = new Utf8JsonWriter(buffer, new() { Indented = options.Indented, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            new JsonOut(options, to).Write(document, 0);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private void Write(Document document, int inside)
    {
        _to.WriteStartObject();
        if (inside == 0) _to.WriteNumber("skan", JsonShape.Version);
        _to.WriteString("format", JsonShape.NameOf(JsonShape.Formats, document.Format));
        Number("pageCount", document.PageCount);
        if (document.IsEncrypted) _to.WriteBoolean("encrypted", true);
        var info = document.Info;
        if (info != new DocumentInfo())
        {
            _to.WriteStartObject("info");
            Text("title", info.Title);
            Text("author", info.Author);
            Text("subject", info.Subject);
            Text("keywords", info.Keywords);
            Text("language", info.Language);
            Text("producer", info.Producer);
            Date("created", info.Created);
            Date("modified", info.Modified);
            _to.WriteEndObject();
        }
        if (document.Mail is { } mail)
        {
            _to.WriteStartObject("mail");
            Text("subject", mail.Subject);
            Text("from", mail.From);
            Text("to", mail.To);
            Text("cc", mail.Cc);
            Date("date", mail.Date);
            _to.WriteEndObject();
        }
        _to.WriteStartArray("blocks");
        foreach (var block in document.Blocks) Write(block);
        _to.WriteEndArray();
        List("pages", document.Pages, Write);
        List("attachments", document.Attachments, a => Write(a, inside));
        List("signatures", document.Signatures, s =>
        {
            _to.WriteString("kind", JsonShape.NameOf(JsonShape.Signatures, s.Kind));
            Text("claimedSigner", s.ClaimedSigner);
            Text("claimedOrganization", s.ClaimedOrganization);
            Text("claimedIssuer", s.ClaimedIssuer);
            Date("claimedDate", s.ClaimedDate);
            Text("reason", s.Reason);
            Text("location", s.Location);
            if (s.Coverage != SignatureCoverage.Unknown) _to.WriteString("coverage", JsonShape.NameOf(JsonShape.Coverages, s.Coverage));
            Number("page", s.Page);
            if (s.Files.Count == 0) return;
            _to.WriteStartArray("files");
            foreach (var file in s.Files) _to.WriteStringValue(file);
            _to.WriteEndArray();
        });
        List("changes", document.Changes, c =>
        {
            _to.WriteString("kind", JsonShape.NameOf(JsonShape.Changes, c.Kind));
            Text("text", c.Text);
            Text("author", c.Author);
            Date("date", c.Date);
            Place("at", c.At);
        });
        List("comments", document.Comments, c =>
        {
            Text("text", c.Text);
            Text("author", c.Author);
            Date("date", c.Date);
            if (c.IsResolved) _to.WriteBoolean("resolved", true);
            Number("replyTo", c.ReplyTo);
            Number("page", c.Page);
            Text("address", c.Address);
            Place("from", c.From);
            Place("to", c.To);
            if (c.Blocks.Count == 0) return;
            _to.WriteStartArray("blocks");
            foreach (var block in c.Blocks) _to.WriteNumberValue(block);
            _to.WriteEndArray();
        });
        List("hidden", document.Hidden, h =>
        {
            Text("text", h.Text);
            _to.WriteString("reason", JsonShape.NameOf(JsonShape.Reasons, h.Reason));
            Place(h.Page, h.Bounds);
        });
        List("warnings", document.Warnings, w =>
        {
            _to.WriteString("kind", JsonShape.NameOf(JsonShape.Warnings, w.Kind));
            Text("message", w.Message);
            Number("page", w.Page);
        });
        _to.WriteEndObject();
        if (_to.BytesPending > 1 << 20) _to.Flush();
    }

    private void Write(Block block)
    {
        _to.WriteStartObject();
        _to.WriteString("type", block switch { Heading => "heading", Paragraph => "paragraph", ListItem => "listItem", Code => "code", Table => "table", _ => "picture" });
        if (block is TextBlock text) Text("text", text.Text);
        switch (block)
        {
            case Heading heading: _to.WriteNumber("level", heading.Level); break;
            case ListItem item:
                if (item.Level != 0) _to.WriteNumber("level", item.Level);
                Text("marker", item.Marker);
                break;
            case Table table:
                Text("name", table.Name);
                _to.WriteNumber("rows", table.RowCount);
                _to.WriteNumber("columns", table.ColumnCount);
                if (table.HeaderRows != 0) _to.WriteNumber("headerRows", table.HeaderRows);
                Number("lastPage", table.LastPage);
                break;
            case Picture picture:
                Text("description", picture.Description);
                Text("contentType", picture.ContentType);
                Number("pixelWidth", picture.PixelWidth);
                Number("pixelHeight", picture.PixelHeight);
                Bytes(picture.Data);
                break;
        }
        if (block.Role != BlockRole.Body) _to.WriteString("role", JsonShape.NameOf(JsonShape.Roles, block.Role));
        Place(block.Page, block.Bounds);
        if (block.IsRecognized) _to.WriteBoolean("recognized", true);
        if (block.Confidence is { } sure && double.IsFinite(sure)) _to.WriteNumber("confidence", sure);
        if (block is TextBlock { Spans: var spans, Parts: var parts })
        {
            Write(spans);
            List("parts", parts, part =>
            {
                _to.WriteNumber("start", part.Start);
                _to.WriteNumber("length", part.Length);
                Place(part.Area.Page, part.Area.Bounds);
            });
        }
        if (block is Table { Cells: var cells }) List("cells", cells, Write);
        _to.WriteEndObject();
    }

    private void Write(TableCell cell)
    {
        _to.WriteNumber("row", cell.Row);
        _to.WriteNumber("column", cell.Column);
        Text("text", cell.Text);
        if (cell.RowSpan != 1) _to.WriteNumber("rowSpan", cell.RowSpan);
        if (cell.ColumnSpan != 1) _to.WriteNumber("columnSpan", cell.ColumnSpan);
        if (cell.Number is { } number && double.IsFinite(number))
        {
            if (Skan.Values.ExactNumber.Beyond(cell) is { } exact) _to.WriteNumber("number", exact); else _to.WriteNumber("number", number);
        }
        Text("formula", cell.Formula);
        Text("address", cell.Address);
        Place(cell.Page, cell.Bounds);
        Write(cell.Spans);
    }

    private void Write(IReadOnlyList<TextSpan> spans) => List("spans", spans, span =>
    {
        _to.WriteNumber("start", span.Start);
        _to.WriteNumber("length", span.Length);
        if (span.Style != 0)
        {
            _to.WriteStartArray("style");
            foreach (var (style, name) in JsonShape.Styles)
                if (span.Style.HasFlag(style)) _to.WriteStringValue(name);
            _to.WriteEndArray();
        }
        Text("link", span.Link);
    });

    private void Write(DocumentPage page)
    {
        _to.WriteNumber("number", page.Number);
        Text("name", page.Name);
        if (page.Width != 0 && double.IsFinite(page.Width)) _to.WriteNumber("width", Rounded(page.Width));
        if (page.Height != 0 && double.IsFinite(page.Height)) _to.WriteNumber("height", Rounded(page.Height));
        if (page.Content != PageContent.Text) _to.WriteString("content", JsonShape.NameOf(JsonShape.Contents, page.Content));
        if (page.IsRecognized) _to.WriteBoolean("recognized", true);
        if (page.ScannedParts.Count > 0)
        {
            _to.WriteStartArray("scannedParts");
            foreach (var part in page.ScannedParts)
            {
                _to.WriteStartArray();
                Four(part);
                _to.WriteEndArray();
            }
            _to.WriteEndArray();
        }
        if (page.Words.Count == 0 || !_options.Words) return;
        // A page has hundreds of words, so each is a short array and not an object.
        _to.WriteStartArray("words");
        foreach (var word in page.Words)
        {
            _to.WriteStartArray();
            _to.WriteStringValue(word.Text);
            Four(word.Bounds);
            if (word.Confidence is { } sure) _to.WriteNumberValue(sure);
            if (word.IsRecognized) _to.WriteBooleanValue(true);
            _to.WriteEndArray();
        }
        _to.WriteEndArray();
    }

    private void Write(Attachment attachment, int inside)
    {
        Text("name", attachment.Name);
        Text("contentType", attachment.ContentType);
        Text("description", attachment.Description);
        Text("relationship", attachment.Relationship);
        if (attachment.IsInline) _to.WriteBoolean("inline", true);
        if (attachment.Inner is null) Bytes(attachment.Data);
        else if (_options.Data && inside < JsonShape.MostInside)
        {
            _to.WritePropertyName("document");
            Write(attachment.Inner, inside + 1);
        }
    }

    private void Bytes(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty) return;
        _to.WriteNumber("size", data.Length);
        if (_options.Data) _to.WriteBase64String("data", data.Span);
    }

    private void List<T>(string name, IReadOnlyList<T> items, Action<T> write)
    {
        if (items.Count == 0) return;
        _to.WriteStartArray(name);
        foreach (var item in items)
        {
            _to.WriteStartObject();
            write(item);
            _to.WriteEndObject();
        }
        _to.WriteEndArray();
    }

    private void Place(string name, TextPosition? at)
    {
        if (at is not { } place) return;
        _to.WriteStartObject(name);
        _to.WriteNumber("block", place.Block);
        if (place.Offset != 0) _to.WriteNumber("offset", place.Offset);
        Number("row", place.Row);
        Number("column", place.Column);
        _to.WriteEndObject();
    }

    private void Place(int? page, Bounds? bounds)
    {
        Number("page", page);
        if (bounds is not { } b || !double.IsFinite(b.Left) || !double.IsFinite(b.Top) || !double.IsFinite(b.Right) || !double.IsFinite(b.Bottom)) return;
        _to.WriteStartArray("bounds");
        Four(b);
        _to.WriteEndArray();
    }

    private void Four(Bounds b)
    {
        _to.WriteNumberValue(Rounded(b.Left));
        _to.WriteNumberValue(Rounded(b.Top));
        _to.WriteNumberValue(Rounded(b.Right));
        _to.WriteNumberValue(Rounded(b.Bottom));
    }

    // A thousandth of a point is less than anyone can see, and 72.024 is shorter than 72.02400000000001.
    private static double Rounded(double value) => double.IsFinite(value) ? Math.Round(value, 3) + 0.0 : 0;

    private void Text(string name, string? value)
    {
        if (value is not null) _to.WriteString(name, value);
    }

    private void Number(string name, int? value)
    {
        if (value is { } number) _to.WriteNumber(name, number);
    }

    private void Date(string name, DateTimeOffset? value)
    {
        if (value is { } date) _to.WriteString(name, date);
    }
}
