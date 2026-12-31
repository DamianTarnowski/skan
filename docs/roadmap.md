# Roadmap and measurements

Goal: a document from a stranger becomes text that a program or a language model can rely on: complete, in order, with its tables and its place on the page, from a library with nothing underneath.

| Part | State |
|---|---|
| PDF: objects, damaged files, encryption, fonts, order of reading, headings, lists, tables, notes, forms, tags, bookmarks, attached files | done |
| PDF: pictures as JPEG, JPEG 2000 or PNG, scans packed as fax or JBIG2 | done |
| PDF: pages taken out into a file of their own | done |
| Word, Excel, PowerPoint, Word 97–2003, OpenDocument text | done |
| Mail, HTML, CSV, Markdown, text | done |
| Markdown, text, JSON there and back, chunks, places of quotations | done |
| Command line tool and MCP server, reader for `Microsoft.Extensions.DataIngestion` | done |
| Package on NuGet | previews |
| Use in real programs | under way |

## Order

1. First users: what real programs miss comes first.
2. Tables without lines whose cells hold several lines, formulas in PDF, notes that go on over the page.
3. Recognition of letters in scans is not planned. Pages that need it are named, and their pictures are there for a program or a model that can see.

## Who checks the text

Tests compare Skan with what we think is right. What follows compares it with programs that have nothing to do with us, on files that are not ours. None of these files are in the repository.

### PDF: structure

[opendataloader-bench](https://github.com/opendataloader-project/opendataloader-bench) has 200 pages with the Markdown that people wrote for them, and three marks from 0 to 1: the order of reading (NID), tables (TEDS) and headings (MHS). We tuned Skan on the 100 files with even numbers only. The other 100 were kept aside: we know their marks, but we did not look at what went wrong in them.

@@BENCH@@

- The marks of Docling, OpenDataLoader, PyMuPDF4LLM and MarkItDown are those that the authors of the benchmark publish. The others we ran ourselves.
- Skan ran with page headers and footers in the output, because the pages of the benchmark have them, and with tables that have merged cells as HTML, which is what it does anyway.
- Lines of dots in lists of contents are left out by Skan and kept by the benchmark, which costs a little.
- Docling finds tables and headings with neural networks. Skan has rules only: a table without lines whose cells hold several lines each is still often cut wrongly, and that is where most of the marks are lost.

### PDF: words

2,137 files from the test folders of PDFium, pdf.js, PdfPig, Poppler and pypdf, 120 Polish acts and the benchmark. For each file where Poppler and PDFium agree with each other (at least 95% of the words the same), the words of Skan are compared with the nearer of the two:

@@WORDS@@

### Office, mail, HTML and CSV

@@OFFICE@@

## Files made to do harm

@@HOSTILE@@

## Speed and size

@@SPEED@@

## Known gaps

@@GAPS@@
