# Skan.Tool

Reads documents from the command line, and for AI assistants over the Model Context Protocol: PDF, Word, Excel, PowerPoint, OpenDocument, RTF, EPUB, HTML, CSV, XML, mail and text. Plain C#, on Windows, Linux and macOS, with .NET 10 or later. Nothing leaves your computer.

```
dnx --prerelease Skan.Tool report.pdf                  # Markdown, without installing anything
dotnet tool install --global --prerelease Skan.Tool    # then: skan report.pdf
```

```
skan report.pdf --pages 1-5                   # only some pages
skan report.pdf --json                        # structure and places, see docs/json.md in the repository
skan report.pdf --chunks                      # pieces for a search index, one JSON object in a line
skan report.pdf --find "net income"           # the page and the rectangles of a quotation
skan invoice.pdf --find-value 1234.5          # the same for an amount or a date, however it is printed
skan report.xlsx --records                    # tables as records with the names of their columns, as JSON
skan contract.docx --changes                  # tracked changes and comments at their places, with who and when
skan report.pdf --hidden                      # text people would not see
skan compare draft.docx signed.pdf            # what changed between two versions; ends with 1 when something did
skan mail.eml --attachments saved             # saves the files inside under safe names
skan mail.eml --no-quoted --no-signatures     # without the older mails it quotes and the signature
skan mail.eml --mail-markers                  # all of it, with a comment where each of them starts
skan report.pdf --take 2,5-7 -o pages.pdf     # these pages as a new, small PDF
cat report.pdf | skan -                       # from the standard input
```

The output is UTF-8, warnings go to the standard error. It ends with 0 when the document was read, 1 when `--find` or `--find-value` found nothing, 2 when the command was wrong, 3 when the document was refused. `--take` and `--attachments` never write over a file that exists; `-o` with a text does, as `>` would.

## MCP server

<!-- mcp-name: io.github.DamianTarnowski/skan -->

```json
{ "mcpServers": { "skan": { "command": "dnx", "args": ["-y", "--prerelease", "Skan.Tool", "mcp", "--root", "/path/to/documents"] } } }
```

| Tool | What it does |
|---|---|
| `read_document` | The text as Markdown with page marks, in parts of a chosen size, for all pages or some; in a mail with marks for what is quoted, forwarded or a signature, or only the new text |
| `find_quote` | Whether a quotation really stands in the document, on which page and where on it |
| `search_document` | The passages that have the most to do with a question, with their pages and, in a law or a contract, the addresses of their provisions; for a long document instead of reading all of it |
| `read_provision` | What stands under "art. 7 ust. 2 pkt 3" or "Section 4.2(b)", with the words that introduce it; or the list of articles and chapters; says so when there is no such provision |
| `find_values` | Whether amounts, percentages and dates stand in the document, however they are printed, with the words around them; many in one call, for a model to check itself before it answers |
| `read_tables` | The tables, or the rows of one as records in which every value has the name of its column |
| `list_changes` | Tracked changes and comments: who, when, what and where |
| `compare_documents` | What changed between two versions of a document, also between a Word file and a PDF, with the places where a number or a date differs marked |
| `list_attachments` | Files inside a mail, a PDF or a signed file (`.p7m`, `.asice`), which the other tools can open |
| `document_info` | Format, pages, title, headings, pages that are only a scan, and text hidden from people |
| `view_scanned_pages` | The pages of a PDF that are only pictures, as PNG or JPEG, for a model that can see |

Skan recognises no letters itself. `view_scanned_pages` lets the model read a scan with its own eyes, at most 3.75 MB of pictures in one answer; the answer names the pages that were left out and how to ask for them. JPEG 2000 and JPEG in the colours of a printing press are not accepted by models, so of these pages it only says so.

It reads only files in the folders given with `--root` (the current one when there is none), also when a link leads elsewhere, and writes nothing. The text of a document is marked as data, so that a model does not take it for instructions, and text hidden from people is reported apart from the rest. That lowers the risk of a document steering the model; it does not take it away.
