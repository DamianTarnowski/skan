# Changelog

## 0.1.0-preview.1 (2026-12-31)

First package.

- PDF: the order of reading in columns, headings, lists, tables with and without lines, notes, page headers and footers, links, forms, tags, bookmarks, pictures, attached files, files with a password, damaged files.
- Word, Excel and PowerPoint, the older `.doc` and `.xls`, OpenDocument texts, spreadsheets and presentations, RTF, EPUB.
- Formulas of Word, web pages and books in one line, as people type them: `(a+b)/2`.
- Mail as `.eml` and `.msg` with attachments and mails inside mails, HTML, CSV, Markdown, text.
- Paragraphs, tables and words with their page and rectangle. Text that people would not see is set apart, with the reason.
- Output as Markdown, text and JSON, and JSON back into a document.
- `Chunks` for search indexes, `Locate` for the place of a quotation, `NeedsOcr` for pages that are only a scan, `PdfPages.Take` for a PDF of chosen pages.
- A damaged or hostile file gives a document with warnings or a refusal with a reason, within limits of memory and work.
- No dependencies, no native libraries, no `unsafe`. .NET 10 and 11, trimming and NativeAOT.
- `Skan.Tool`: a command line tool and an MCP server. `Skan.DataIngestion`: a reader for `Microsoft.Extensions.DataIngestion`.
