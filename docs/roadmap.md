# Roadmap and measurements

Goal: a document from a stranger becomes text that a program or a language model can rely on: complete, in order, with its tables and its place on the page, from a library with nothing underneath.

| Part | State |
|---|---|
| PDF: objects, damaged files, encryption, fonts, order of reading, headings, lists, tables, notes, forms, tags, bookmarks, attached files | done |
| PDF: pictures as JPEG, JPEG 2000 or PNG, scans packed as fax or JBIG2 | done |
| PDF: pages taken out into a file of their own | done |
| Word, Excel, PowerPoint, also the files of Word and Excel 97–2003; OpenDocument texts, spreadsheets and presentations; RTF and EPUB | done |
| Mail, HTML, CSV, Markdown, text | done |
| Markdown, text, JSON there and back, chunks, places of quotations | done |
| Command line tool and MCP server, reader for `Microsoft.Extensions.DataIngestion` | done |
| Package on NuGet | previews |
| Use in real programs | under way |

## Order

1. First users: what real programs miss comes first.
2. Formulas in PDF, the tables that are still cut wrongly, letters as they stand in odd fonts.
3. Recognition of letters in scans is not planned. Pages that need it are named, and their pictures are there for a program or a model that can see.

## Who checks the text

Tests compare Skan with what we think is right. What follows compares it with programs that have nothing to do with us, on files that are not ours. None of these files are in the repository.

### PDF: structure

[opendataloader-bench](https://github.com/opendataloader-project/opendataloader-bench) has 200 pages with the Markdown that people wrote for them, and three marks from 0 to 1: the order of reading (NID), tables (TEDS) and headings (MHS). We tuned Skan on the 100 files with even numbers only. The other 100 were kept aside: we saw their marks after each round of work, but never looked at what went wrong in them.

| | Overall | Reading order | Tables | Headings | Overall, kept aside | Tables, kept aside |
|---|---|---|---|---|---|---|
| OpenDataLoader, hybrid | 0.907 | 0.934 | 0.928 | 0.821 | 0.901 | 0.937 |
| **Skan** | 0.891 | 0.923 | 0.845 | 0.819 | 0.872 | 0.803 |
| Nutrient | 0.885 | 0.925 | 0.708 | 0.819 | 0.876 | 0.718 |
| Docling | 0.882 | 0.898 | 0.887 | 0.824 | 0.885 | 0.934 |
| Marker | 0.861 | 0.890 | 0.808 | 0.796 | 0.864 | 0.751 |
| Unstructured (hi_res) | 0.841 | 0.904 | 0.588 | 0.749 | 0.837 | 0.594 |
| OpenDataLoader | 0.831 | 0.902 | 0.489 | 0.739 | 0.838 | 0.559 |
| MinerU | 0.831 | 0.857 | 0.873 | 0.743 | 0.821 | 0.815 |
| X-Ray.Content (.NET) | 0.752 | 0.897 | 0.415 | 0.464 | 0.722 | 0.392 |
| PyMuPDF4LLM | 0.732 | 0.885 | 0.401 | 0.412 | 0.718 | 0.484 |
| OfficeIMO.Pdf (.NET) | 0.724 | 0.870 | 0.550 | 0.372 | 0.690 | 0.537 |
| MarkItDown | 0.589 | 0.844 | 0.273 | 0 | 0.557 | 0.259 |
| PdfPig (.NET), text in reading order | 0.580 | 0.874 | 0 | 0 | 0.548 | 0 |

- X-Ray.Content 26.12, OfficeIMO.Pdf 4.1, PdfPig 0.1.16 and Skan we ran ourselves. The other marks are those that the authors of the benchmark publish.
- Skan ran with page headers and footers in the output, because the pages of the benchmark have them, and with tables that have merged cells as HTML, which is what it does anyway.
- Lines of dots in lists of contents are left out by Skan and kept by the benchmark, which costs a little.
- **On the files kept aside Skan is worse than on those it was tuned on**, mostly in tables, and there Docling, Nutrient and the hybrids of OpenDataLoader are ahead of it. Trust those columns more than the others.
- Docling, Marker, MinerU and the hybrids look at the page with neural networks. Skan sees only the letters and lines that the file names: a table that is a picture is not read at all.

### PDF: tables

The 67 files of the [ICDAR 2013 table competition](https://doi.org/10.1109/ICDAR.2013.292), documents of the European Union and of American offices with a description of every cell. The measure is that of the competition: which cells are neighbours. A table in the wrong place, or one that is none, counts against the program. We tuned Skan on 51 of the files. Of the other 16 we saw only the total and never a single file, but they are not quite untouched: when a new rule made that total fall from 0.892 to 0.845, we narrowed the rule. So read their columns as a little kinder than those of files nobody has measured.

| F1 | All 67, mean of files | All 67, all cells | The 16, mean of files | The 16, all cells |
|---|---|---|---|---|
| **Skan** | 0.948 | 0.964 | 0.843 | 0.871 |
| Tabula for .NET 1.0.1 | 0.609 | 0.607 | 0.532 | 0.687 |
| PyMuPDF 1.26.7 | 0.609 | 0.395 | 0.505 | 0.661 |
| pdfplumber 0.11.9 | 0.585 | 0.385 | 0.498 | 0.657 |

The others ran with their defaults; Tabula with its finder of tables without lines where it saw no lines. Before any work on these files Skan had 0.856 and 0.894 on all 67.

On the 16 files kept aside **preview.1 was better: 0.892 and 0.891**. Its rules had been made on the other 51 files, which are much like these. What was learned from many kinds of tables took their place in preview.2; it is clearly better on papers (below) and on the pages of the benchmark kept aside (tables 0.757 before, 0.803 now), and worse here. In the files that we may look at, the loss comes from names of two lines beside a row of numbers, which become two rows, and from charts taken for tables.

The benchmark has few pages with tables, 25 of the 100 that we tune on, and the tables of the competition mostly have one line in each cell. So we made a harder set: 246 open articles from PubMed Central, whose publishers give the text of every cell in XML, with 662 tables in all, nearly three quarters of them with cells of several lines, two thirds without lines between the rows, a fifth printed sideways. 206 articles were there to learn from; the other 40, from journals that are not among the 206, were kept aside, and nobody has looked into them. *Cells* is the share of cells with the right text in the right row and column (F1, mean of the tables; a table not found counts 0), *neighbours* the measure of the competition.

| 100 tables of the 40 articles kept aside | Cells | Cells, tables without lines and with cells of several lines | Neighbours, F1 | Found | Invented |
|---|---|---|---|---|---|
| **Skan** | 0.899 | 0.905 | 0.875 | 94 | 14 |
| PyMuPDF 2.3, neural networks | 0.485 | 0.282 | 0.392 | 98 | 2 |
| PyMuPDF 2.3, lines | 0.216 | 0.039 | 0.332 | 29 | 10 |
| pdfplumber 0.11.11 | 0.192 | 0.020 | 0.329 | 20 | 22 |

The two others look for lines unless told otherwise; told to look for text they invent more than a hundred tables and get under a tenth of the cells right. The set is somewhat easier than the world, because tables whose XML does not agree with the page were left out, and it says nothing about invoices or statements of account.

What is a table without lines, and where its rows begin, is mostly not said by rules but by two networks of 24 units each, which were taught on the 206 articles, on the files of the competition and the benchmark that we tune on, on two hundred pages without tables, and on 300 made-up tables. They are 2,500 numbers in the source, add and multiply and nothing else, and so give the same answer on every machine. Before them, rules got 0.744 of the cells of articles they had not been made for.

A learned rule is wrong where its examples are poor. The first version had seen nearly only papers, and put the rows of short words in lower case, or of yes and no, into one. A review by somebody who had not written it found that with 672 ordinary made-up tables of eight kinds: the rules had got 624 of them wholly right, the first learned version 566, the one that also saw our own made-up tables gets 670. None of the 672 was used for teaching.

Many PDFs say in their tags where the cells of a table are. Skan uses that when it agrees with what is on the page, and does not believe tags that make a row of every line or a table of the whole page.

### PDF: words

2,137 files from the test folders of PDFium, pdf.js, PdfPig, Poppler and pypdf, 72 Polish acts and the benchmark. For each file where Poppler and PDFium agree with each other (at least 95% of the words the same), the words of Skan are compared with the nearer of the two:

| Files | Mean share of the same words | Files compared |
|---|---|---|
| Poppler | 0.999 | 10 |
| opendataloader-bench | 0.999 | 183 |
| Polish acts | 0.995 | 52 |
| pypdf | 0.987 | 15 |
| PdfPig | 0.976 | 108 |
| pdf.js | 0.975 | 138 |
| PDFium | 0.944 | 18 |

These folders are full of files that once broke a program. A few of them Skan still does not read: fonts whose letters have no names that mean anything, and pages where all the text lies outside of what is shown, which it puts into `Hidden`.

PdfPig, PDFium, OfficeIMO.Pdf and Skan on 150 PDFs of up to 60 pages, drawn at random from the test folders of pdf.js, PdfPig, Apache Tika, pypdf and Poppler, against the text that Poppler gives (F1 of the words):

| | Median | Mean | Files below 0.9 | Time, median | Time, slowest tenth |
|---|---|---|---|---|---|
| PDFium | 0.9976 | 0.9527 | 9.3% | 10.0 ms | 70 ms |
| **Skan**, with headers and hidden text | 0.9993 | 0.9423 | 11.3% | 6.9 ms | 75 ms |
| OfficeIMO.Pdf 4.1 | 0.9955 | 0.9358 | 14.7% | 3.3 ms | 31 ms |
| **Skan**, as it comes | 0.9911 | 0.9364 | 12.7% | 6.7 ms | 76 ms |
| PdfPig 0.1.16 | 0.9961 | 0.9289 | 14.0% | 12.7 ms | 115 ms |

### Scans

Every fax picture (282 files) and every JBIG2 picture (260 files) that Poppler, PDFium or MuPDF could decode came out the same, bit by bit.

### Office, books, mail, HTML and CSV

Files from the tests of other programs (Apache POI and Tika, LibreOffice, MimeKit and more), books of Project Gutenberg and Wolne Lektury, and web pages of Polish acts. For Office files, a short Python program takes the words straight out of the XML (for DOC, out of the pieces of the text), and we count how many of them Skan gave back.

| Files | Compared with | Words found, mean | Median |
|---|---|---|---|
| 125 DOCX | the XML | 0.983 | 1.0 |
| 122 DOC | the pieces of the text | 0.979 | 1.0 |
| 345 ODT | the XML | 0.992 | 1.0 |
| 54 PPTX | the XML | 0.996 | 1.0 |
| 142 XLSX | the shared texts | 0.979 | 1.0 |
| 334 EPUB | Pandoc | 0.913 | 1.0 |
| 304 RTF | Pandoc and striprtf, the nearer one | 0.908 | 1.0 |
| 161 EML | `email` of Python and lxml | 0.948 | 1.0 |
| 47 MSG | extract-msg | 0.936 | 1.0 |
| 200 HTML | lxml | 0.985 | 1.0 |
| 120 CSV | `csv` of Python | the same, field by field | |

For RTF and EPUB the numbers are F1, because the other programs also leave out or repeat things: notes, text boxes, equations, letters of other code pages. Of the words that both judges of a file agree on, Skan has 99.84% in RTF and all but 3 of 3.4 million in EPUB. That was counted before formulas in books were written in one line (`x^2`, where Pandoc's text has the letters alone), which changed 3 of the 334.

Cells of workbooks:

| | Compared with | Cells | The same |
|---|---|---|---|
| XLSX, as they look | SheetJS | 1,118,093 | 99.84% |
| XLSX, formulas | SheetJS | 26,592 | 99.96% |
| XLS, values | xlrd | 798,639 | all but 6 |
| XLS, as they look | SheetJS | 638,589 | 99.73% |
| XLS, formulas | SheetJS | 67,932 | 96.1%, and for 3.2% Skan gives no formula |
| ODS | odfpy | 707,715 | all but 33 |

Of the 1,700 cells of XLS that look otherwise, 1,352 are in one file of fractions, and there Skan agrees with the results that the tests of Apache POI expect.

Files that could not be read, of those that are neither encrypted nor broken on purpose: 5 of 2,214 PDFs, 2 of 248 DOCX, 2 of 391 XLSX, none of 127 PPTX, 264 EML and 58 MSG. Of 226 DOC, 24, most of them of Word 95 and older; of 454 XLS, 25, most of them with a password or of Excel 4 and older; of 789 RTF, 45, most of them scrambled on purpose; of 349 EPUB, 2, with a password.

### The parts of a mail

Which text the sender wrote and which is quoted, forwarded or a signature has no truth that everybody shares, so we compare with three programs that answer the same question. On 1,959 plain mails of public lists that were kept aside, the mean F1 of the words of the new text is 0.83 to 0.87 against `email-reply-parser`, 0.81 to 0.84 against `mail-parser-reply` and 0.79 to 0.80 against `quotequail`; on 783 HTML mails kept aside, 0.89 against `quotequail`. Calling new text old is the worst that can happen here, so a review looked for just that and found some: an answer that begins with "On …", "Sent via DHL" taken for the line of a telephone, forms of web sites that begin with "From:". These are mended and are tests now, at the price of 0.002 to 0.007 in the numbers above.

### Quotations

22,185 sentences cut out of 4,401 documents, with their spaces, line ends and quotation marks changed: `Locate` found all of them. In 327 of them, all in PDFs, a rectangle holds a little more or less than the sentence, mostly raised figures and formulas. The 99,406 chunks of these documents all keep to their limit, and each document that went to JSON and back was the same.

## Files made to do harm

22 files, each in a process of its own with 1 GB of memory and 20 seconds: packed bombs of 2 and 4 GB, a hundred thousand tables in each other, forms that draw each other, lists that run in circles, entities of XML, one text used a hundred thousand times. A program passes when it gives text or an ordinary error; it fails when it is killed for time or memory, or takes the process down with it. Only the files of formats that a program reads are counted.

| | Passed |
|---|---|
| **Skan** | 22 of 22 |
| OfficeIMO.Reader | 22 of 22 |
| Xberg | 18 of 22 |
| Kreuzberg | 16 of 22 |
| MarkItDown | 17 of 19 |
| PdfPig 0.1.16 | 6 of 7 |
| PDFium | 5 of 7 |
| Open XML SDK | 6 of 10 |
| NPOI | 4 of 10 |
| MsgReader | 4 of 5 |
| ClosedXML | 3 of 4 |
| ExcelDataReader | 1 of 4 |
| MimeKit | 2 of 2 |

The slowest took Skan 1.2 s on the laptop named below, and the largest process had 541 MB. The tests have well over a hundred more such files, for every loop that a file could keep running. A workbook of 749 bytes (`.ods`) that says it has the same four cells in a million rows is refused in 0.1 seconds with 31 MB; in preview.1 that took 4 to 6 seconds and 1.3 GB. XML of 1 to 2 MB with millions of attributes, levels, names or styles, which used up all the memory, stops after 0.2 to 3.3 seconds and at most 571 MB. Still open: a CSV with 25 million cells takes more than 1.5 GB, a workbook with 4.8 million cells about 1 GB.

Damage at random (bytes changed, cut out, doubled) in 5,238 files of all formats, twelve times in each: no exception, no process taken down.

Before preview.2 a language model of another maker, which had not written any of it, read the changes since preview.1 and made 42 remarks. We looked each of them up in the code: 39 were right and are mended, most of them with a test that fails without the mending. Among them were text under a frame that was called visible, an exception for a number format with a hundred percent signs, and new text of a mail that was called old.

## Speed and size

One thread, a warmed-up process, a laptop with an Intel Core i7-12700H: an act of parliament of 203 pages takes 0.48 s, a report of 343 pages 0.6 s (a fifth more than in preview.1, which is what the tables and the true shape of what covers a text cost), a book of 352 scanned pages with all its pictures 6.5 s, a web page of 4.7 MB 0.14 s, a CSV file of 13.6 MB 1.0 s.

A program compiled ahead of time (NativeAOT) that reads all the formats has 11.0 MB, without a warning from the compiler, and gives the same answers for 3,968 files. The package has 1.6 MB.

## Known gaps

- Letters in pictures are not recognised, and tables that are pictures are not found.
- In tables without lines whose cells hold several lines each, about one cell in ten is not right, most often in long ones whose rows stand no further apart than the lines within them. A name of two lines beside a single row of numbers may become two rows. Names and addresses set in columns, formulas over several lines and listings of programs are sometimes taken for tables. Tables in a cell of another table become text of that cell.
- PDF: signs that are drawn among the letters instead of written are not recognised. U+FFFD stands in their place, with a warning; a sign drawn as a small picture is not noticed.
- Formulas in PDF come out as a row of letters. Those of Word, web pages and books come out as text in one line, as people type them: `(a+b)/2`, `x^2`, `[1, 2; 3, 4]`.
- PDF: a table with words in one column and only pictures in the others comes out as paragraphs and pictures.
- PDF: scans packed with the uncompressed mode of the T.6 fax code or with extended templates of JBIG2 are left out, and so are masks that are much finer than the picture under them.
- Word 95 and older, Excel 4 and older, `.ppt`, `.xlsb`, and Office files with a password: refused with a sentence that says so. PDFs with a password are read when you give it.
- Charts in `.xls` and `.ods` are named as left out. A formula of an `.xls` that refers to another file is not given, only its result.
- RTF: text in a cell that is merged into the one before it stays in the table, though Word is said not to show it. White letters in the cells of a table are not told apart, because the shade of a cell may be given after its text.
- EPUB: links from one part of the book to another keep only their text.
- Mail: a signature without a mark in front of it, or under two hyphens without the name of the sender, and legal notices stay in the text; in a mail that answers another, everything under a line such as "On 29 December 2026 the auditor wrote:" counts as old; a wrapped line of a quotation that lost its `>` counts as new, and answers written inside a quotation of Outlook that has no marks count as old. Digital signatures and encrypted content are not opened, UTF-7 is not read.
- HTML: only simple CSS selectors say what is hidden.
- Pictures are given in their full size, not scaled down for a model.
