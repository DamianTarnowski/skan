# Skan.DataIngestion

Lets a pipeline of [Microsoft.Extensions.DataIngestion](https://learn.microsoft.com/dotnet/ai/conceptual/data-ingestion) read PDF, Word, Excel, PowerPoint, OpenDocument, RTF, EPUB, HTML, CSV, XML and mail with Skan, in the process and without any service.

```csharp
using Microsoft.Extensions.DataIngestion;
using Skan.DataIngestion;

IngestionDocumentReader reader = new SkanDocumentReader();
IngestionDocument document = await reader.ReadAsync(new FileInfo("report.pdf"));
```

- A section for every page that has something to read, with its number; one section in formats without pages. A paragraph or a table that goes on over the page stays whole in the section where it starts.
- Headings with their levels, tables cell by cell, pictures with their descriptions.
- What is printed at the top and bottom of every page is left out; `PageHeadersAndFooters = true` keeps it as `IngestionDocumentFooter`.
- In a mail, `QuotedMails = false` and `Signatures = false` leave out the older mails it quotes and its signature. They are kept unless you say so, with `quoted`, `forwarded` or `signature` as their `role`.
- Metadata of sections: `title`, `author`, `language`, `created`, `modified`, and for a mail `from`, `to`, `subject`, `date`. Metadata of elements: `bounds` (left, top, right, bottom in points), `lastPage` when it goes on over the page, and `role` when it is not the body.
- Text that people would not see is left out. `OnRead` hands over the whole Skan document with it, and with the warnings and attachments.
- A file that cannot be read throws `DocumentRejectedException` with the reason, as pipelines expect.

The package stays a preview for as long as `Microsoft.Extensions.DataIngestion` is one.
