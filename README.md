# Skan

[![NuGet](https://img.shields.io/nuget/vpre/Skan)](https://www.nuget.org/packages/Skan) [![Downloads](https://img.shields.io/nuget/dt/Skan)](https://www.nuget.org/packages/Skan) [![Tests](https://github.com/DamianTarnowski/skan/actions/workflows/tests.yml/badge.svg?branch=main)](https://github.com/DamianTarnowski/skan/actions/workflows/tests.yml) [![License](https://img.shields.io/badge/license-Apache--2.0-blue)](https://github.com/DamianTarnowski/skan/blob/main/LICENSE)

Text, tables and structure out of PDF, Word, Excel, PowerPoint, OpenDocument, RTF, EPUB, HTML, CSV, XML and mail, for programs and for language models. .NET 10 and 11. *Skan* is Polish for "scan".

```
dotnet add package Skan
```

```csharp
using Skan;

switch (await Document.ReadFileAsync("contract.pdf"))
{
    case ReadResult.Done { Document: var contract }:
        Console.WriteLine(contract.ToMarkdown());                             // headings, lists, tables, notes

        foreach (var table in contract.Blocks.OfType<Table>())                // tables cell by cell
            Console.WriteLine($"page {table.Page}: {table.RowCount} rows, first {table[0, 0]?.Text}");

        foreach (var chunk in contract.Chunks(new() { MaxTokens = 512 }))     // pieces for a search index
            Console.WriteLine($"{string.Join(" > ", chunk.Headings)}, page {chunk.Page}: {chunk.Tokens} tokens");

        foreach (var match in contract.Locate("within fourteen days"))        // does it really say so, and where
            Console.WriteLine($"page {match.Page}, {string.Join(" and ", match.Areas.Select(a => a.Bounds))}");
        break;

    case ReadResult.Rejected { Reason: var reason, Message: var message }:    // Password: The file is encrypted...
        Console.WriteLine($"{reason}: {message}");
        break;
}
```

- **A bad file is an answer, not an exception.** Damaged, encrypted, a bomb of four gigabytes, a table inside a table a hundred thousand times over: you get a document with warnings or a refusal that says why, within limits of memory and work that you set.
- **Everything has its place.** Paragraphs, tables and words know their page and rectangle, so an answer of a model can be checked against the document and shown on it.
- **What people do not see stays apart.** White on white, letters of one point, text outside the page: it goes to `Document.Hidden` and not into the prompt.
- **Nothing underneath.** Plain C#: no packages, no native libraries, no `unsafe`, no models to download. It works with trimming and NativeAOT, and the same file gives the same answer on every machine.

## What it reads

| | |
|---|---|
| PDF | the order of reading in columns, headings, lists, tables with and without lines, notes, page headers and footers, links, filled forms (also XFA), pictures, attached files such as the XML of an electronic invoice, bookmarks, tags; encrypted files with their password |
| Word (`.docx`, `.doc`), RTF (`.rtf`), OpenDocument (`.odt`) | headings, numbering as Word shows it, tables with merged cells, notes, comments, text boxes, equations; the text with all changes accepted, and beside it who changed what and when |
| Excel (`.xlsx`, `.xls`), OpenDocument (`.ods`) | cells as Excel shows them, with number, formula and address; several tables in one sheet |
| PowerPoint (`.pptx`), OpenDocument (`.odp`) | slides in order of reading, tables, charts as tables (`.pptx`), speaker notes |
| Mail (`.eml`, `.msg`) | who, when, the text, what is new in it and what is quoted, forwarded or a signature, attachments, mails inside mails, `winmail.dat` |
| Books (`.epub`) | every part in the order of reading as a page with its name from the table of contents, notes, pictures; an encrypted book says so |
| XML (`.xml`) | any of it, such as electronic invoices, ledgers and letters of offices: values with the names of their elements, repeated elements as tables, files written into it as attachments |
| Signed files (`.p7m`, `.p7s`, `.asice`, `.asics`, `.sce`) | what was signed, as attachments; for these, for signed PDF, XML and mail, who and when according to the file, and whether something was added to a PDF or a container afterwards (`document.Signatures`). Signatures are **not checked** |
| Files of Office with a password | `.docx`, `.xlsx`, `.pptx`, `.doc` and `.xls` open with `ReadOptions.Password`, and workbooks that Excel opens without asking open here too |
| HTML, CSV, Markdown, text | structure where there is one; the character set is recognised |

It does not recognise letters in pictures. A page that is a scan, or has one beside its text, says so (`page.NeedsOcr`), and `PdfPages.Take` puts chosen pages into a small PDF of their own for an OCR program or a model that can see. What that program reads goes back with `WithRecognized`, and is searched, cut and quoted like any other text, but marked (`IsRecognized`):

```csharp
int[] scans = [.. document.Pages.Where(p => p.NeedsOcr).Select(p => p.Number)];
if (scans.Length > 0 && PdfPages.Take(bytes, scans) is PagesResult.Done small)
{
    var pages = await MyOcr(small.Data);                  // your program: words with rectangles, or only text
    document = document.WithRecognized(pages.Select(p => new RecognizedPage(scans[p.Number - 1])   // the first page of the small PDF is scans[0]
    {
        Width = p.PixelWidth, Height = p.PixelHeight,     // the units of the rectangles; leave out for points
        Text = p.Text,                                    // counts only when there are no words
        Words = [.. p.Words.Select(w => new Word(w.Text, new(w.Left, w.Top, w.Right, w.Bottom)) { Confidence = w.Confidence })],
    }));
}
```

Words with places become headings, lists and tables, as in a PDF with text; with `Text` alone there are paragraphs. The old `.ppt` and the binary `.xlsb` are turned away with a sentence that says what to do.

## For contracts, laws and invoices

```csharp
var draft = await Read("draft.docx");                                     // yours: Document.ReadFileAsync and what to do with a refusal
var signed = await Read("signed.pdf");

foreach (var d in DocumentComparison.Compare(draft, signed).Differences.Where(d => d.NumbersDiffer))
    Console.WriteLine($"{d.After.Address}, page {d.After.Page}: {d.Before.Text} became {d.After.Text}");   // § 5 ust. 2, page 4: 10 became 14

var clause = signed.Provisions().Find("§ 5 ust. 2").FirstOrDefault();     // its text, page and rectangles
var amounts = signed.LocateNumber(1234.5m);                               // "1 234,50 zł", "$1,234.50"
foreach (var change in draft.Changes)
    Console.WriteLine($"{change.Date}: {change.Author} {change.Kind} \"{change.Text}\"");
```

- `DocumentComparison.Compare` tells two versions apart, also a Word file and the PDF that came back: what was added, removed, changed and moved, where on both sides, and in which of them a number or a date is another. Line ends, hyphens and quotation marks do not count. [docs/compare.md](https://github.com/DamianTarnowski/skan/blob/main/docs/compare.md)
- `Provisions` finds the articles, sections, paragraphs and points of acts and contracts in Polish, English and German with the address each is cited by. `Find("art. 7 ust. 2 pkt 3")` looks one up, `At` tells where a quotation stands, and a chunk of a search index carries its address.
- `References` finds "art. 7 ust. 2" and "Section 5.2(b) of the Lease" in the text and tells where each leads: to a provision of this document, to another paper, or to nothing, as in a contract that ends with § 8 and speaks of its § 9.
- `Terms` finds the words that a contract gives a meaning of its own, and `TermsIn` tells which of them a provision uses: "The Keeper pays the Fee" can be read together with who the Keeper is and what the Fee is.
- `SumsOf` checks the totals of a table, down and across. In real annual reports it found totals that do not add up as printed.
- `NumbersInWords` compares what is written in words with the digits beside it, in Polish, English and German, and finds "thirty (45) days". `Identifiers` finds bank accounts, tax numbers, company registers and the like, and works out their check digits, so a mistyped account is seen before money goes there.
- `Changes` and `Comments` hold what was tracked in Word, OpenDocument and RTF: who, when, what and where.
- Any XML, such as an electronic invoice or a tax ledger, is read as lines and tables with the names of its elements, and the files written into it are attachments.

## For AI

- `Chunks` cuts along headings, repeats the header of a cut table and counts tokens with your tokenizer.
- In a mail a chunk is either new text, a quoted mail, a forwarded one or a signature (`chunk.Role`), so an index can leave out what comes again with every answer.
- `Locate` finds a quotation with its page and rectangles. Spaces, line ends and quotation marks may differ, words may not, so a sentence that a model made up is not found. `IsComplete` says whether all places were given.
- `LocateNumber(1234.5m)`, `LocatePercentage(12.5m)` and `LocateDate(new(2026, 12, 31))` find a value however it is printed: "1 234,50 zł", "$1,234.50", "31 grudnia 2026", "12/31/2026"; 1200000 also in "1,2 mln zł" and "1.2 million". What can be read in two ways, such as "1,234" or "03/04/2026", is marked as uncertain unless the rest of the document tells.
- `table.Values(...)` gives the number of every cell as a `decimal`, also in a PDF, and `table.Records(...)` its rows with the names of the columns; `ToRecordsJson` writes them for a model. `document.ScalesOf(table)` tells which of the numbers are in thousands or millions.
- `ByPage` gives a document for each page, for programs that index or show text by the page; what goes on over a page is divided where the page ends.
- `ToJson` and `Document.FromJson` keep a document that was read; the shape is in [docs/json.md](https://github.com/DamianTarnowski/skan/blob/main/docs/json.md).
- **Skan.Tool** is a command line tool and an MCP server: `dnx Skan.Tool report.pdf`, or `dnx -y Skan.Tool mcp --root folder` for an assistant.
- **Skan.DataIngestion** is a reader for the pipelines of `Microsoft.Extensions.DataIngestion`.
- **Skan.Extensions.AI** gives a language model tools for your documents with `Microsoft.Extensions.AI`: to read, to cite with the page, to check amounts and dates before it states them, to read tables as records, to see tracked changes and to compare two versions.
- [skills/skan](https://github.com/DamianTarnowski/skan/blob/main/skills/skan/SKILL.md) teaches a coding agent how to use the library.

## How good it is

We measure Skan against programs that owe us nothing, and write down the bad results as well: [docs/roadmap.md](https://github.com/DamianTarnowski/skan/blob/main/docs/roadmap.md).

- In [opendataloader-bench](https://github.com/opendataloader-project/opendataloader-bench), 200 pages of PDF, it comes out ahead of every other .NET library we tried and next to programs that look at the page with neural networks. On the half we did not tune it on, the best of those are ahead, mostly in tables.
- 123 electronic invoices whose PDF carries its own contents as XML: 154 of 169 lines come out as one row of a table in the half we tuned on, and 149 of 161 in the half we did not.
- 1,741 numbers of five digits or more on which MuPDF and PDFium agree in 420 files: all there, none of them torn in two.
- 34 files made to do harm, with 1 GB of memory and 20 seconds each: all end with a document or a refusal.

What it does not do well yet: formulas in PDF, long tables of texts without lines whose rows stand close together, and anything that is a picture. The whole list is in the [roadmap](https://github.com/DamianTarnowski/skan/blob/main/docs/roadmap.md#known-gaps).

## Versions

Code written for 1.0 works with every 1.x. A minor version may bring new members, new values of an enumeration (so give a `switch` a case for the rest) and new properties in the JSON, and the text and the tables that come out of a file get better, so do not expect them to stay the same to the letter. `Skan.DataIngestion` stays a preview for as long as the package of Microsoft that it is made for is one.

What changed is in [CHANGELOG.md](https://github.com/DamianTarnowski/skan/blob/main/CHANGELOG.md). How to report a file that does harm is in [SECURITY.md](https://github.com/DamianTarnowski/skan/blob/main/SECURITY.md).
