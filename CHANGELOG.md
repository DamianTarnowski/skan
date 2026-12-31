# Changelog

## 0.1.0-preview.2 (2026-12-31)

- PDF: a paragraph or a note that a page cuts says where each part of it stands: `TextBlock.Parts`, `parts` in JSON, `lastPage` in `Skan.DataIngestion`.
- PDF: notes go on over the page, and small print under an article, entries of an index and labels of a chart are no longer taken for notes.
- PDF: tables without lines are found and cut into rows by two small models that were taught on tables whose cells are known, instead of by rules: cells of several lines stay whole, and columns of text, lists, forms and most indexes are taken for tables less often.
- PDF: tables printed up or down a level page, tables whose last line is missing, lines made of points, and tags or lines that do not agree with the boxes drawn around the cells.
- PDF: rows written with bars, `Code | Price | Year`, are a table. Lines of full stops in a form stay in the text as places to fill in.
- PDF: a sign that is drawn among the letters instead of written, such as the raised 2 of "art. 109²" in some statutes, leaves U+FFFD in its place and a warning, so that the text does not quietly name another article.
- PDF: text in the openings of a frame that was painted after it is no longer taken for hidden. What is open is told as a program that draws the page would, from the true shape of the frame, so that no covered text comes through.
- Mail: what the sender wrote is told apart from the older mails below it and from the signature, in `.eml`, `.msg` and `winmail.dat`: `BlockRole.Quoted`, `BlockRole.Forwarded`, `BlockRole.Signature`. Nothing is left out unless you ask for it: `MarkdownOptions.QuotedMails`, `Signatures` and `MailMarkers`, the same in `ToText` and in `SkanDocumentReader`.
- `Chunk.Role`; a chunk never mixes new text with quoted text or a signature.
- Tool: `--no-quoted`, `--no-signatures`, `--mail-markers`. MCP server: `read_document` marks the parts of a mail, also where one answer ends and the next goes on, and takes `new_text_only`.
- Excel: dates before March 1900 and at the end of the calendar, fractions, large numbers, shared formulas, cells without an address, headers of the first and of even pages. Text hidden by a format or inside a comment is set apart. Text beside formatted parts of a cell is no longer lost, a cell with two values and a format with a hundred percent signs no longer end in an exception, dates written out get the right number in workbooks that count from 1904, and rows after the last possible one no longer refuse the workbook.
- Excel and `.ods`: a formula whose result is an empty text is left out with a warning.
- Sheets take half the memory for each cell, and a small file that repeats a row a million times is refused before the rows are made. Texts with many differently formatted parts are counted wherever a format or a cell repeats them.
- Small files with millions of attributes, levels, names or styles no longer take all the memory.
- A text, a mail or a web page that mentions `%PDF-` is no longer taken for a PDF, and pieces of HTML, mails and RTF are recognised better. A paragraph that begins with "From" no longer turns a mail into plain text.
- Code compiled against preview.1 has to be compiled again: `ToText` and `SkanDocumentReader.Convert` have more parameters.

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
