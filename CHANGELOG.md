# Changelog

## Unreleased

- Presentations of PowerPoint 97–2003 (`.ppt`) are read: titles, lists with their levels and numbers, tables, links, comments, notes of the speaker, footers, pictures, hidden slides, and text that people would not see. With `ReadOptions.Password` the locked ones open too, and those that are only protected against changes open without it, as in PowerPoint. They are `DocumentFormat.Ppt`. A program that keeps its own list in `ReadLimits.Formats` goes on refusing them until it adds them.
- Binary workbooks of Excel (`.xlsb`) are read, with everything that is read of an `.xlsx`: shown texts and numbers, formulas with references to tables, merged and hidden cells, links, comments, headers, pictures and charts. They are `DocumentFormat.Xlsb`. A program that keeps its own list in `ReadLimits.Formats` goes on refusing them until it adds them.
- Files of Word, Excel and PowerPoint with a password are read when `ReadOptions.Password` is given: `.docx`, `.xlsx` and `.pptx` in the encryption of Office 2007 and of Office 2010 and later, `.doc` and `.xls` in both kinds of RC4. Without the password, or with a wrong one, the answer is `ReadRejection.Password` as before. Workbooks that are only protected against changes, which Excel encrypts and opens without asking, were refused and open now. `Document.IsEncrypted` tells that a file was encrypted. Not read: the older protection by XOR.
- OpenDocument files with a password (`.odt`, `.ods`, `.odp`) are read too, in all the ways that LibreOffice and OpenOffice have locked them: with AES-GCM and Argon2id since 2024, with AES before, and with Blowfish before 2011.
- `LocateNumber` and `Table.Values` put amounts in parts together, "1 mln 200 tys. zł" and "5 tys. 300 zł", give both ends of "1.2–1.5 million" their millions, and read "£5m", "$300K", "$10MM", "$5-10bn" and "15k zł", where a currency says that the letter is no metre. What is less certain, such as "1 mln 500 zł" or "od 1 do 5 mln zł", is `Uncertain`. Whoever asks for one part of such an amount is shown the whole of it, as `Uncertain`.
- `.xlsx`: a part of a cell with letters of its own but no colour is black, as Excel shows it, and no longer told to be hidden when the cell itself is white on white.
- `.xls`: an error that is not known shows as `#UNKNOWN!`, as in Excel, and a formula that uses whole rows or columns and is shared by many cells is `=SUM(B:B)` and not `=SUM(B$1:B$65536)`.
- `DocumentComparison`: `Difference.NumbersDiffer` knows numbers written in words, "thirty days" in place of "ten days" and "trzech czwartych" in place of "dwóch trzecich", and no longer marks "thirty days" in place of "30 days". The new `Difference.NegationDiffers` marks places where only one document says "not" or the like; they stand as **not** in `ToMarkdown` and as `negationDiffers` in JSON, and are left out last after those in numbers.
- Formulas of `.xls` with a small number have it as Excel does, `0.000015` and not `1.5E-05`, and know the functions that came with Excel 2007, such as `IFERROR` and `SUMIFS`.
- In "$5-$10" the dash was taken for a minus behind the 5.

## 1.1.0 (2027-01-01)

For contracts, acts, reports and invoices: what refers to what, what a word means, and which numbers do not agree with each other. It also repairs how 1.0.0 reads some numbers in PDF files, so programs that check amounts should move to it. Nothing that compiles against 1.0.0 has to be changed.

- Tables "in thousands": `Document.ScalesOf(table)` tells for every cell what its number is to be multiplied by, from the heading of its column, the name of its row, the corner, a line right over the table or the top of the page ("w tys. zł", "in millions of euros", "TEUR", "$'000"). `LocateNumber(1_234_000)` now finds the "1 234" of such a table, and `QuoteMatch.Scale` and `Chunk.Scale` say so. Where it is only likely, the scale is null and the match `Uncertain`.
- `Document.NumbersInWords()` gives the numbers written in words, in Polish, English and German, with the digits beside them, and tells where the two differ: "thirty (45) days". `LocateNumber(30)` finds "thirty days" too.
- `Document.Identifiers()` finds bank accounts, Polish NIP, REGON, PESEL, KRS, land registers and KSeF numbers, VAT numbers of the European Union, LEI and ISIN, and works out their check digits.
- Provisions of English contracts are found in most real ones now. The rules of 1.0.0 were made with texts we wrote ourselves, and of 255 real contracts they found clauses in 111; now it is 233. Clauses told by a number alone ("4.2 Payment", "7.0 PRICE"), contracts filed as an exhibit, titles with their first clause in the same paragraph, and tables of contents that were partly read as tables are understood. `Find("Article 9")` finds clause 9 where a contract has no articles. Lists inside a paragraph, "(a) …; and (b) …", are provisions of their own.
- `Document.References()` finds the references to provisions, "art. 7 ust. 2" or "Section 5.2(b) of the Lease", and tells where each leads: to a provision of this document, to another paper, or to nothing, as when a contract that ends with § 8 speaks of its § 9. What is not certain is `Unclear`.
- `Document.Terms()` finds the words that a contract or an act gives a meaning of its own (`"Affiliate" means …`, `(the "Keeper")`, `zwanym dalej „Wykonawcą”`, `należy przez to rozumieć`, `im Folgenden „Auftraggeber“`), and `Document.TermsIn(provision)` tells which of them a provision uses, whatever ending they have there, with their meanings.
- `Document.SumsOf(table)` finds the totals of a table by their numbers, down and across, and tells where one is not the sum of its parts although others in its line are. Rounding is no mistake, and where the numbers are not enough to be sure, nothing is said.
- Provisions of Polish contracts: a section at the top of a page, a number stuck to the word before it, and a file that is an annex as a whole.
- PDF: a number printed in two sizes on one line, such as 1234 with a small 34, came out as "12 34", and digits set a little higher in the same size came before their whole line. Both are one number in its place now. Found while 1.0.0 was in use.
- PDF: numbers of pages that stand right under the text, at another height on each page, as in files printed from the web, are footers now (`BlockRole.PageFooter`) and do not part a sentence that goes over the page.
- PDF: numbers of clauses that hang in the margin stay with their clauses, instead of coming as a list of numbers or as a table.
- Tools for a language model: `read_document` notes numbers whose words and digits differ and numbers whose check digits are wrong; `read_tables` and `find_values` say what a number is to be multiplied by. `read_provision` names the provisions that the text refers to and those that refer to it, and `read_document` says which references lead nowhere. `read_provision` also gives the meaning of the defined words in it, and `read_document` and `read_tables` tell about totals that are not the sum of their parts.

## 1.0.0 (2027-01-01)

The first stable version: what compiles against it will compile against every 1.x. There was no preview.3; everything since preview.2 is here. It is made for contracts, laws and invoices, and for the programs and
models that work on them.

**What has to be changed in code written for preview.2**

- `ToText` and `SkanDocumentReader.Convert` take `TextOptions`, and `ToJson` a `JsonOptions`, instead of booleans: `ToText(new() { Signatures = false })`.
- `Locate` returns `QuoteMatches`, which is a list as before and also says with `IsComplete` whether these are all the places. `MaxMatches` counts all kinds of matches together.
- `ReadOptions.HiddenText` is gone: hidden text is always in `Document.Hidden`, and never among the blocks.
- The lists in a document are copies that cannot be changed. Two documents, tables or chunks with the same contents are equal.
- `FromJson` refuses a document without `blocks` and one with the same page twice.

**New**

- `Document.Provisions()` finds the articles, sections, paragraphs and points of acts and contracts in Polish, English and German, with the address each is cited by. `Find("art. 7 ust. 2 pkt 3")` looks one up, `At` tells in which provision a quotation stands.
- Chunks say which provision they start and end in (`Chunk.Address`, `LastAddress`), can carry that address in their text (`ChunkOptions.IncludeAddress`), and are cut between provisions where they fit. `ChunkOptions.KeepProvisions = false` cuts as before.
- `DocumentComparison.Compare` tells what changed between two versions of a document, also between a Word file and a PDF: added, removed, changed and moved text with its place on both sides, a flag where a number or a date differs, and JSON or short Markdown for a language model. [docs/compare.md](docs/compare.md)
- `Document.Changes` lists tracked insertions, deletions and moves with author, date and place (`.docx`, `.doc`, `.odt`, `.rtf`). `Document.Comments` tells who said what about which text, with answers and whether it is settled, also in sheets and slides. `MarkdownOptions.Changes` shows both at their places. There is no warning any more about deleted text that is now in `Changes`.
- `Document.LocateNumber` and `LocateDate` find a value however it is printed, with its page and rectangles; what can be read in two ways is marked `QuoteMatchKind.Uncertain`. `LocatePercentage(12.5m)` finds only "12,5%". "1,2 mln zł" and "1.2 million" are found by 1200000. `Document.FindDecimalMark` tells how a document writes its numbers.
- `Table.Values` gives a `decimal?` for every cell of any table; numbers of workbooks keep digits that a double cannot hold. `Table.Records` and `Table.ToRecordsJson` give rows with the path of their header.
- `Document.ByPage()` cuts a document into its pages: a paragraph or a table that goes on over a page is divided where the page ends, and each page can be written, searched and cut like a whole document.
- XML of any kind, such as electronic invoices and tax ledgers, is read as lines and tables with the names of its elements, and files written into it are attachments (`DocumentFormat.Xml`). Before, such a file was read as text with its tags.
- Signed files open: `.p7m` and `.p7s` (CMS), `.asice` and `.asics` give the files in them as attachments (`DocumentFormat.Signed`), and mails packed in their signature are read. `Document.Signatures` tells who and when is said to have signed a PDF, an XML, a mail or such a file, and whether something was added to a PDF or a container afterwards. These are claims of the file: Skan does not check signatures, and where it cannot tell who signed or what is covered, it says so instead of guessing.
- PDF: pages with a scan beside their text now ask for OCR (`DocumentPage.ScannedParts`). `Document.WithRecognized` puts OCR words or text back as headings, lists and tables, marked `IsRecognized`, as each `Word` is. On a page that has text already the old text stays, with a warning, wherever the new words may not be the whole of it. In JSON a recognised word ends with `true`, which preview.2 does not read.
- PDF: a page of letters that were turned into shapes is no longer called empty: `PageContent.Drawing`, and `NeedsOcr` is true. `Document.IsEncrypted`. A warning when the values of an XFA form cannot be read.
- PDF: letters that are printed twice to make them look bold are read once, and so is the value of a field that is also printed under it. Fonts that name their letters by numbers (`G72`, `C101`), and ligatures and dashes of a family of fonts that keeps them at places of its own.
- New package `Skan.Extensions.AI`: tools for a language model as `AIFunction`s for `Microsoft.Extensions.AI`, without a server and without files: read, search, cite, check numbers and dates, provisions, tables as records, tracked changes, comparison.
- MCP server: `search_document`, `read_provision`, `find_values`, `read_tables`, `list_changes`, `compare_documents`. `view_scanned_pages` also shows scans that stand beside text. A number may be given as text and the number of an attachment as a number, as some models write them.
- Command line: `skan compare old.docx new.pdf`, `--find-value`, `--records`, `--changes`.
- PDF: tables of invoices, statements of account, balance sheets and ledgers, whose rows are told by their amounts and not by lines: see the numbers in the [roadmap](docs/roadmap.md).
- PDF: fields to tick come as ☒ and ☐, also those of XFA forms, whose lists give the chosen item; an XFA form with a raw `&` in it is read. `WarningKind.NoPlaces` says that a text has no places because only the form holds it.
- PDF: pages with units of their own (`UserUnit`) give places in points.
- `Attachment.Size` and `Picture.Size`, which stay in JSON also without the files. Mails inside mails come back from JSON as deep as they are read.
- A number or a date that was read off a picture says so (`QuoteMatch.IsRecognized`), as a quotation did. For a model, "12%" is confirmed only by a percentage, and "0.12%" not by one of 12%.
- Word: a comment on text that was marked as deleted is shown, as Word does, and no longer given as hidden.
- A small PDF whose streams are packed several times is refused before it takes much memory.
- With `PictureData`, a PDF of a few hundred bytes could keep the decoder of JBIG2 busy for more than a minute. A picture now ends when its data have long ended, a damaged one says so in a warning, and pixels count for the work they are.

**Repaired**

- `ReadOptions.ToString()` wrote the password, which a log could keep.
- PDF: spaces that lie under the digits of another text no longer part them. Programs that fill a label up with spaces print the value over the last of them, and the number 181301674 came out as "1 81301674".
- PDF: a field that was filled in by a program that wrote no look for it. Of several boxes that exclude each other only the chosen one is ticked, and a box that is shown twice is ticked both times.
- CSV: every row has all the columns, also when the last ones are empty, and empty rows at the end stay. A cell that a spreadsheet would run as a formula gets its apostrophe also when it holds a number, because the format of a cell is in the hands of whoever made the file.
- Text in UTF-32 was read as UTF-16. `ByPage` lost the places of changes and comments in tables. `TextOf` left out a table between the two ends of a comment. A lone carriage return joined two lines in HTML.
- A quotation with a star between numbers, `2*3`, is no longer found as `23`, and one with `[1]` before a link keeps its brackets.
- Whole numbers of sixteen digits and more stay exact also through JSON, when they are written out and not as `9.0e15`.
- `ReadLimits.Formats` also counts for what comes out of a file that says it is another kind, for mails inside Outlook mails and for `PdfPages.Take`.
- The short account of a comparison keeps to `MaxCharacters` also when there are many warnings.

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
