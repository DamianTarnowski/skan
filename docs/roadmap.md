# Roadmap and measurements

Goal: a document from a stranger becomes text that a program or a language model can rely on: complete, in order, with its tables and its place on the page, from a library with nothing underneath.

| Part | State |
|---|---|
| PDF: objects, damaged files, encryption, fonts, order of reading, headings, lists, tables, notes, forms, tags, bookmarks, attached files | done |
| PDF: pictures as JPEG, JPEG 2000 or PNG, scans packed as fax or JBIG2 | done |
| PDF: pages taken out into a file of their own | done |
| Word, Excel, PowerPoint, also the files of Word and Excel 97–2003; OpenDocument texts, spreadsheets and presentations; RTF and EPUB | done |
| Mail, HTML, XML, CSV, Markdown, text | done |
| Tracked changes and comments; numbers and dates with their place; tables as records | done |
| Tables in thousands; numbers in words against their digits; accounts and tax numbers with their check digits; references to provisions; defined terms; totals of tables that do not add up | done |
| Provisions of acts and contracts with the address they are cited by; comparison of two versions | done, Polish best, English measured on real contracts since 1.0, German only on texts we made up |
| Text of a program for OCR put back into its pages | done |
| Files that hold others with their signatures (`.p7m`, ASiC); who and when is said to have signed | done; signatures are not checked, and will not be |
| Markdown, text, JSON there and back, chunks, places of quotations | done |
| Command line tool and MCP server, tools for `Microsoft.Extensions.AI`, reader for `Microsoft.Extensions.DataIngestion` | done |
| Packages | 1.1 |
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

Files printed from a web page have the number of each page right under its last line, at another height every time, and it used to stay in the text and tear the sentence that goes over the page. In 510 contracts 4,334 such numbers stood at the end of a page, and now 146 do. They are told by counting on from page to page; a number that may belong to the text stays there. In the other test folders this changed 2 files, both rightly. A page that holds nothing but a number keeps it.

### PDF: tables

The 67 files of the [ICDAR 2013 table competition](https://doi.org/10.1109/ICDAR.2013.292), documents of the European Union and of American offices with a description of every cell. The measure is that of the competition: which cells are neighbours. A table in the wrong place, or one that is none, counts against the program. We tuned Skan on 51 of the files. Of the other 16 we saw only the total and never a single file, but they are not quite untouched: when a new rule made that total fall from 0.892 to 0.845, we narrowed the rule. So read their columns as a little kinder than those of files nobody has measured.

| F1 | All 67, mean of files | All 67, all cells | The 16, mean of files | The 16, all cells |
|---|---|---|---|---|
| **Skan** | 0.958 | 0.968 | 0.886 | 0.892 |
| Tabula for .NET 1.0.1 | 0.609 | 0.607 | 0.532 | 0.687 |
| PyMuPDF 1.26.7 | 0.609 | 0.395 | 0.505 | 0.661 |
| pdfplumber 0.11.9 | 0.585 | 0.385 | 0.498 | 0.657 |

The others ran with their defaults; Tabula with its finder of tables without lines where it saw no lines. Before any work on these files Skan had 0.856 and 0.894 on all 67.

On the 16 files kept aside preview.1 had 0.892 and 0.891. Its rules had been made on the other 51 files, which are much like these. What was learned from many kinds of tables took their place in preview.2, which was clearly better on papers (below) and on the pages of the benchmark kept aside (tables 0.757 before, 0.803 now), and worse here: 0.843 and 0.871. The rows told by their amounts (also below), made for invoices and not for these files, brought that back.

The benchmark has few pages with tables, 25 of the 100 that we tune on, and the tables of the competition mostly have one line in each cell. So we made a harder set: 246 open articles from PubMed Central, whose publishers give the text of every cell in XML, with 662 tables in all, nearly three quarters of them with cells of several lines, two thirds without lines between the rows, a fifth printed sideways. 206 articles were there to learn from; the other 40, from journals that are not among the 206, were kept aside, and nobody has looked into them. *Cells* is the share of cells with the right text in the right row and column (F1, mean of the tables; a table not found counts 0), *neighbours* the measure of the competition.

| 100 tables of the 40 articles kept aside | Cells | Cells, tables without lines and with cells of several lines | Neighbours, F1 | Found | Invented |
|---|---|---|---|---|---|
| **Skan** | 0.901 | 0.905 | 0.879 | 94 | 14 |
| PyMuPDF 2.3, neural networks | 0.485 | 0.282 | 0.392 | 98 | 2 |
| PyMuPDF 2.3, lines | 0.216 | 0.039 | 0.332 | 29 | 10 |
| pdfplumber 0.11.11 | 0.192 | 0.020 | 0.329 | 20 | 22 |

The two others look for lines unless told otherwise; told to look for text they invent more than a hundred tables and get under a tenth of the cells right. The set is somewhat easier than the world, because tables whose XML does not agree with the page were left out, and it says nothing about invoices or statements of account, which come next.

What is a table without lines, and where its rows begin, is mostly not said by rules but by two networks of 24 units each, which were taught on the 206 articles, on the files of the competition and the benchmark that we tune on, on two hundred pages without tables, and on 300 made-up tables. They are 2,500 numbers in the source, add and multiply and nothing else, and so give the same answer on every machine. Before them, rules got 0.744 of the cells of articles they had not been made for.

A learned rule is wrong where its examples are poor. The first version had seen nearly only papers, and put the rows of short words in lower case, or of yes and no, into one. A review by somebody who had not written it found that with 672 ordinary made-up tables of eight kinds: the rules had got 624 of them wholly right, the first learned version 566, the one that also saw our own made-up tables gets 670. None of the 672 was used for teaching.

#### Invoices, statements and ledgers

Most tables that somebody has to pay for have no lines and no headings that a network trained on papers would know. What makes them tables is that row after row holds amounts that stand under each other. Skan 1.0 looks for just that. Two sets, each in two halves; of the second half we saw only the totals.

- **Electronic invoices**: 123 PDFs of the [ZUGFeRD corpus](https://github.com/ZUGFeRD/corpus) that carry their own contents as XML. A line of the invoice counts as right when one row of a table has its amount, its quantity in another cell, and its name. Invoices that look alike are in the same half.
- **Made-up documents**: 130 invoices, statements of account, balance sheets, lists of creditors, schedules and reports in 26 layouts, printed by a browser, with the tags taken out. A row counts as right when it has all its cells, each by itself, and nothing else. We made the layouts ourselves, half of them for the half kept aside before any rule was written; they are still easier than the world.

The others ran with the defaults of their finders of tables, Tabula as above. Several of them have settings for a known layout, which we did not try.

| Right | Invoices, lines, tuned on | Invoices, lines, kept aside | Made up, rows, tuned on | Made up, rows, kept aside |
|---|---|---|---|---|
| **Skan** | 154 of 169 | 149 of 161 | 0.991 | 0.983 |
| PyMuPDF 2.3, neural networks | 101 of 169 | 108 of 161 | 0.808 | 0.484 |
| Tabula for .NET 1.0.1 | 43 of 169 | 27 of 161 | 0.591 | 0.481 |
| PyMuPDF 1.26.7, lines | 39 of 169 | 24 of 161 | 0.132 | 0.054 |
| pdfplumber 0.11.9 | 39 of 169 | 24 of 161 | 0.132 | 0.054 |
| Skan before this was added | 61 of 169 | 53 of 161 | 0.835 | 0.838 |

Of the fifteen lines still wrong in the half that we may look at, most have their quantity in another cell than it should be, or belong to credit notes and to one invoice in which no table is found at all.

Many PDFs say in their tags where the cells of a table are. Skan uses that when it agrees with what is on the page, and does not believe tags that make a row of every line or a table of the whole page.

### PDF: words

2,137 files from the test folders of PDFium, pdf.js, PdfPig, Poppler and pypdf, 72 Polish acts and the benchmark. For each file where Poppler and PDFium agree with each other (at least 95% of the words the same), the words of Skan are compared with the nearer of the two:

| Files | Mean share of the same words | Files compared |
|---|---|---|
| Poppler | 0.999 | 10 |
| opendataloader-bench | 0.999 | 183 |
| Polish acts | 0.995 | 52 |
| pypdf | 0.987 | 15 |
| PdfPig | 0.977 | 108 |
| pdf.js | 0.976 | 138 |
| PDFium | 0.944 | 18 |

A mean hides the word that matters most. The number of an invoice, 181301674, came out as "1 81301674", and 96 of 100 words of that file were right all the same: the program that made it fills a label up with spaces and prints the value over the last of them. So numbers are now counted by themselves. In 420 files (the ZUGFeRD corpus, the Polish acts, the benchmark) MuPDF and PDFium agree on 1,741 runs of five digits or more, each counted once in a file. Torn by white between their digits were:

| | Torn | Files |
|---|---|---|
| **Skan** | 0 | 0 |
| PdfPig 0.1.16 | 0 | 0 |
| pypdf 6.4.2 | 1 | 1 |
| OfficeIMO.Reader 4.1, X-Ray.Content 26.12 | 2 | 2 |
| pdfplumber 0.11.9 | 83 | 20 |
| Skan the day before | 83 | 20 |

Skan has all the others as well, as often as the two see them. Some programs leave out what they take for headers and footers, which is not counted here.

That measure did not see two other ways to lose a number, which were found while 1.0.0 was in use, with small files made to show them. Digits in a smaller font on the same line were set apart, "12 34" for 1234, and digits set five points higher in the same size came before their whole line. Both are repaired. Of 1,748 PDFs the repair changes the text of 4: in a real contract the "th" of "this 5th day of January" had stood in a paragraph of its own, two others are better, and one is a test file with labels strewn over the page. The scores of the benchmark are the same as before; of the tables in papers kept aside one is better, and none worse. Our first repair was wrong itself: it joined the number of a note to a year, "20261", and a date to the price before it. A test and a reading of the code by another model found that before anybody else did. On one base and without a space, a small digit beside a large one is still taken for a part of the number, as it is for the eye.

These folders are full of files that once broke a program. A few of them Skan still does not read: fonts whose letters have no names that mean anything, and pages where all the text lies outside of what is shown, which it puts into `Hidden`.

PdfPig, PDFium, OfficeIMO.Pdf and the first preview of Skan on 150 PDFs of up to 60 pages, drawn at random from the test folders of pdf.js, PdfPig, Apache Tika, pypdf and Poppler, against the text that Poppler gives (F1 of the words):

| | Median | Mean | Files below 0.9 | Time, median | Time, slowest tenth |
|---|---|---|---|---|---|
| PDFium | 0.9976 | 0.9527 | 9.3% | 10.0 ms | 70 ms |
| **Skan**, with headers and hidden text | 0.9993 | 0.9423 | 11.3% | 6.9 ms | 75 ms |
| OfficeIMO.Pdf 4.1 | 0.9955 | 0.9358 | 14.7% | 3.3 ms | 31 ms |
| **Skan**, as it comes | 0.9911 | 0.9364 | 12.7% | 6.7 ms | 76 ms |
| PdfPig 0.1.16 | 0.9961 | 0.9289 | 14.0% | 12.7 ms | 115 ms |

### Scans

Every fax picture (282 files) and every JBIG2 picture (260 files) that Poppler, PDFium or MuPDF could decode came out the same, bit by bit.

Pages that have a scan beside their text: on 10,099 pages of files that are not ours Skan names 24, and each of the 24, looked at one by one, does hold a scan. Of 117 pages that we put together from text and a scan it finds all.

The text of a program for OCR, put back into its pages with `Document.WithRecognized`, measured on the 100 pages of opendataloader-bench with even numbers:

| Where the words come from | Order | Tables | Headings |
|---|---|---|---|
| The PDF itself, read as usual | 0.925 | 0.873 | 0.875 |
| The words of the PDF with their exact boxes and lines, handed over as if from OCR | 0.917 | 0.836 | 0.508 |
| The same, each box off by up to a point, the page turned by half a degree, 2% of the words missing | 0.906 | 0.805 | 0.472 |
| The OCR of Windows, from clean pictures of the pages | 0.925 | 0.597 | 0.490 |

A page that had text already, and is read again with all of its words, comes out as good as one that had none (0.826 overall, and 0.825). With boxes that are off and 2% of the words missing it is 0.810 against 0.806: there the old text often stays, because it stays wherever the new words may not be the whole of it.

Programs for OCR seldom say what is bold, so headings that differ only by weight become paragraphs, and without the drawn lines of a table (`RecognizedPage.Lines`) one table in three or so is lost or cut wrongly.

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

### Binary workbooks

Excel opened 90 workbooks from the tests of Apache POI and one made for this, with formulas of every kind, and saved 84 of them both as `.xlsx` and as `.xlsb`; the others it would not open. Of the 64,440 cells all have the same text and the same number in both. Of 21,776 formulas all but one are the same, spaces aside; that one calls a function of another file and is left out. 74 documents are the same to the last character of their JSON; the others differ by spaces in formulas, and one by a drawing that Excel itself writes in another way. The 84 binary files take 0.4 seconds, a third of the time of the others.

Nine `.xlsb` from the same tests were held against pyxlsb: 462 cells agree, and the five others are errors, which pyxlsb gives as numbers ("0x7" for `#DIV/0!`). A tenth has a password, which pyxlsb does not open and Skan does. An eleventh comes from a trial version of Excel 2007 with records of another shape, and neither program reads it.

Two independent reviews of the code then found what the files of Excel could not show:

- SheetJS 0.18.5 writes a cell that stands right behind another in a shorter record, which the specification no longer lists. All but the first cell of each row were lost without a word. They are read now, and its files give the same as its `.xlsx`.
- A name of a sheet of millions of letters, or a long text in a shared formula, was copied for every cell: 225 KB took more than 50 s. Names over 255 letters and texts over 8,192 give no formula now, and what is copied is counted. Long headers are counted too.
- The header and the frozen rows of a view that somebody saved for themselves were taken for those of the sheet.
- `CONVERT` and `INFO` were not given, rows above a shared formula only when they were written as Excel does it, and what was broken off was not always told.
- In `.xlsx` as well: a part of a text with letters of its own but no colour took the white of its cell and was told to be hidden. Excel shows it in black.

The caption of a button stands only in the old form of drawings (VML) when Excel saves `.xlsb`, and is not read there.

### Old presentations

PowerPoint opened 109 of the `.ppt` files from the tests of Apache POI and saved each as `.pptx` and anew as `.ppt`. Skan finds 9,443 pieces of text in the `.pptx` (paragraphs, cells, hidden texts), and 9,413 of them with the same text in the `.ppt`. Of the 30 others, 28 are dates: a field for the date of today is filled in by PowerPoint when it saves, and Skan leaves it out, because the same file has to give the same answer on every day. The last two are written in capitals in one of the files. With everything else counted, such as the kind of the paragraph, its level and number, bold letters and links, 9,348 are the same. In the files as they were before PowerPoint touched them, 9,148 of the 9,164 pieces that Skan finds are in what PowerPoint made of them; what it adds are numbers of the pages with notes.

What the specification does not say, or says in another way, and PowerPoint showed:

- A title whose place has the position -1 is a title all the same.
- Letters that are no title, body or notes go by the style in the document and not by the one that the master has for them.
- The head of an encrypted picture is one field of eight bytes, not three.
- A diagram, a newer table or a title with new effects stands in the file as a picture, with the shape itself in a small package beside it. Its text is read from there; otherwise it would have been lost without a word.

All 147 files of the same tests, 38 of which are broken on purpose, encrypted or older, take 0.25 s together (40 MB), and none ends in an exception, nor do 12,000 damaged ones. Five locked files open with their passwords.

Two independent reviews of the code then found what these files could not show. Each is a test now, and the numbers above stayed the same:

- Thousands of signs for a long footer made 150 million characters out of 140 KB, and 100,000 edits that name one directory took 31 s. Both are counted now, and so are one slide, master or page of notes under many numbers, and the letters of a text that many shapes show.
- White letters on a bar that only the master paints, or on a fill that lets a photograph through, were told to be hidden although people see them.
- Inside a table, cells without a size, groups and pictures were lost without a word, and a cell that is switched off was shown. Tables from right to left began on the wrong side.
- A record longer than what it stands in took the shapes after it along. There is a warning now, as for a shape whose text is missing, and a text that no shape shows is in `Document.Hidden`.
- PowerPoint encrypts a presentation that is only protected against changes, with a password of its own. It opens such a file without asking, and Skan does now too.

### Office files with a password

20 files: 11 saved by Word, Excel and PowerPoint of Microsoft 365 in each way of encryption they still offer, the others from the tests of msoffcrypto-tool and Apache POI (MIT and Apache licences; none of them is in this repository). Each was opened by Skan with its password, and by msoffcrypto-tool, whose result was then read by Skan without one. All 20 documents are the same to the last character, with their places. Without the password and with a wrong one all are refused, but for the two that Excel opens by itself.

The password costs what Office wants it to cost: 100,000 rounds of SHA-512 take about 60 ms. A file may ask for ten million; each round counts as work, and a file that asks for more than about five million is refused after some three seconds.

Two files in the older XOR protection are refused with a sentence that says so.

OpenDocument: LibreOffice 26.8 saved 22 documents with a password in the versions of the format that it still writes, which are three kinds of encryption: 67 files. Each gives the same text, and the same pictures, as the document saved in that version without a password. Argon2id, BLAKE2b and Blowfish, which .NET does not have, are written from their papers and give the results printed there. Opening takes 0.2 s, nearly all of it for the key. A file may ask for 128 MiB of memory for its key, twice what LibreOffice takes; what asks for more is refused.

### The parts of a mail

Which text the sender wrote and which is quoted, forwarded or a signature has no truth that everybody shares, so we compare with three programs that answer the same question. On 1,959 plain mails of public lists that were kept aside, the mean F1 of the words of the new text is 0.83 to 0.87 against `email-reply-parser`, 0.81 to 0.84 against `mail-parser-reply` and 0.79 to 0.80 against `quotequail`; on 783 HTML mails kept aside, 0.89 against `quotequail`. Calling new text old is the worst that can happen here, so a review looked for just that and found some: an answer that begins with "On …", "Sent via DHL" taken for the line of a telephone, forms of web sites that begin with "From:". These are mended and are tests now, at the price of 0.002 to 0.007 in the numbers above.

### Quotations

22,185 sentences cut out of 4,401 documents, with their spaces, line ends and quotation marks changed: `Locate` found all of them. In 327 of them, all in PDFs, a rectangle holds a little more or less than the sentence, mostly raised figures and formulas. The 99,406 chunks of these documents all keep to their limit, and each document that went to JSON and back was the same.

### Numbers and dates

A cell of a workbook holds the number behind what it shows. We took the numbers away, read the shown texts as if the table were printed, and compared: in 516 workbooks 1,239,907 numbers are the same, none is another one, 66 are shown in thousands, 123 are left open because they can be read in two ways, and 13,574 cells show more than a number, such as a unit.

For PDFs, MuPDF gave the words, and a small program of its own drew 505 dates and 1,851 numbers from 72 Polish acts and 100 pages of opendataloader-bench. `LocateDate` finds all 505 dates. `LocateNumber` is sure of 1,630 numbers and unsure of 62, two of them because "million" follows; 139 are the number of an item of a list, which is no part of the text and is not searched, 7 it gives only at other places, and 13 it does not find. Of the 11,495 places it gave, that program doubted four. We looked at them, and all four are right: the 6 in "nr 6⁸⁾", the 12 in "nr 12¹¹⁾", and twice a date that is printed up the margin.

Amounts in parts, "1 mln 200 tys.": a pattern of one line in Python finds 23 in nine articles of the Polish Wikipedia, and Skan gives all of them with the same value, and six ranges such as "300–400 tys." rightly. The set is small: in 510 contracts, annual reports and the 477 files of opendataloader-bench there is not one such amount, and what the first version found there was wrong ("$441 million 2019 $622 million"); those nine are a test now. Of 50 letters beside a currency in the same files ("$10MM", "$1.5M", "$200K") one was wrong, the "1M" of "USD 1M LIBOR", which is a month and is a test too. A review by somebody who had not written it then found what those files do not have: "gr. 150mm" (the thickness of a board) read as 150 millions, "1,2 mln zł 300m od plaży" as 300, and the minus of "1.234,56- EUR 99,00- EUR" lost. All are tests now. A lower "m" before its currency, and "3M" beside a code such as PLN, are `Uncertain`, because metres and months are written the same way.

### Tables in thousands

In eleven annual reports in Polish, English and German we picked two numbers from each of up to 45 tables and asked another program's language model, which saw the text of the page and not our answer, what each has to be multiplied by: 612 questions. Five reports were used to write the rules; six were kept aside, and only their totals were looked at.

| | Written with | Kept aside |
|---|---|---|
| amounts in thousands or millions | 203 | 258 |
| right, and sure | 189 | 232 |
| right, but only likely | 8 | 5 |
| missed, so given as printed | 6 | 21 |
| a wrong scale | 0 | 0 |
| full amounts left alone | 72 of 72 | 22 of 22 |
| numbers that are no money (shares, people, percentages) given a scale: sure / only likely | 2 / 2 of 17 | 10 / 8 of 40 |

The last line is the weak one: under "in thousands of euros" a count of employees in a row that does not say so is taken for money.

### Numbers in words

num2words, a program of others, wrote 20,589 numbers and sums in Polish, English and German. All are read as the same number.

Contracts have both forms side by side. In 255 contracts of [CUAD](https://www.atticusprojectai.org/cuad) that we wrote the rules with, 3,378 pairs agree and 7 differ, all of them in the text: "fifty-five (45) days", "six [4] months", "$80 (eighty cents)". In 255 kept aside, looked at once, 3,629 agree and 10 differ: 6 are in the text, and 4 were our mistakes ("cero Point five percent (0.5%)" twice, "one-hundred-and-eighty (180)", "Six (6,000,000) Million"). Those are repaired since, so that half is no longer aside. A count made with num2words alone finds 3,497 pairs there, 3,491 of which we have too.

In Polish resolutions and contracts 425 pairs agree and 4 differ, all in the text; in German laws 16 agree.

### Accounts and tax numbers

53,332 made-up numbers, right and wrong ones, were judged by Skan and by python-stdnum. They differ in three Belgian VAT numbers, whose check digits 98 and 99 cannot come out of the rule. In 551 electronic invoices in XML, python-stdnum finds 228 accounts and VAT numbers; we find all but one number, which stands in five of them as "NL8200.98.395.B.01". For REGON, PESEL, KRS and land registers we had no real papers in number, only the rules.

### Signatures

118 signed PDFs from the collections above all open. pyHanko, a program that signs and checks PDFs, sees the same signatures with the same reach in 97 of them. In the other 21 it gives an error, does not see the signature, or judges differently what was added afterwards: for us a line end after the signed part adds nothing. All 6 files that we signed with pyHanko are read the same. Of 14 files made with OpenSSL 11 open, and the other three hold no document. We had no real `.asice`; those are only built in the tests.

### Provisions of acts

The official web pages of Polish acts mark every article, section, paragraph, point and letter. For 48 of 72 acts we compared these marks with what `Document.Provisions` found in the PDF: the same address, and the text that ends in the same place.

| Provisions | In the web page | Found | Found, though there is none | With the right end |
|---|---|---|---|---|
| Acts used while the rules were made: their own provisions | 9,292 | 9,232 | 79 | 9,148 |
| Acts kept aside: their own provisions | 1,706 | 1,692 | 17 | 1,677 |
| Acts used: provisions quoted in acts that change others | 1,131 | 1,018 | 86 | 1,008 |
| Acts kept aside: the same | 159 | 110 | 40 | 109 |

The first count of the acts kept aside said 473 where it says 17 now. Half of it was a fault of the program that counted, which did not see the parts "I." and "A." of annexes; the rest were two real mistakes in two long acts, which had to be looked into and so belong to the first half since then. In texts that are no acts a tree that is none came up in 1 of 100 publications and in none of 575 mails.

### Provisions of contracts

The rules for English contracts in 1.0.0 were made with texts that we wrote ourselves, and that was not good enough: in more than half of the real ones they found nothing. The 510 contracts of CUAD show it. Nobody has marked the clauses in them, so we took what the contracts say about themselves: every "Section 5.2(b)" in the text that does not name another paper has to lead to a clause, and to only one. An expression finds these references, not Skan. Half of the contracts were used while the rules were made; the other half was looked at twice, when they seemed ready, and only at its totals.

| | Used, 1.0.0 | Used, now | Kept aside, 1.0.0 | Kept aside, now |
|---|---|---|---|---|
| Contracts in which provisions are found, of 255 | 111 | 233 | 107 | 224 |
| References in the text | 4,740 | 4,768 | 4,861 | 4,903 |
| lead to one provision | 2,313 | 4,141 | 2,569 | 4,206 |
| to more than one | 101 | 230 | 54 | 309 |
| to none | 2,326 | 397 | 2,238 | 388 |

Leading to one provision does not prove that it is the right one. More than one comes mostly from an exhibit that has its own clause 5. Of the references that still lead nowhere, about half name a number that is not in the text of the file, or belong to another paper after all. Letters inside a paragraph, "(a) …; and (b) …", are provisions of their own; of 45 drawn at random all were right. In 2,107 PDFs that are no contracts, 4 get provisions, and nothing changed in the 72 Polish acts.

Polish and German contracts were only tried on few: 18 public Polish ones and 4 German. Their sections, paragraphs and points come out where the text says so, also when a section starts at the top of a page or the whole file is an annex.

### References to provisions

`Document.References()` finds "art. 7 ust. 2 pkt 3", "§ 3 Abs. 1" and "Section 5.2(b) of the Lease", and tells where each leads: to a provision of this document, to another paper, or to nothing although it should be here. What is not certain is called unclear.

| | Here | Another paper | Unclear | To nothing |
|---|---|---|---|---|
| 255 English contracts, used while the rules were made | 7,603 | 1,380 | 1,609 | 23 |
| 255 English contracts, kept aside | 7,448 | 1,196 | 1,266 | 27 |
| 9 Polish contracts, used | 547 | 545 | 105 | 2 |
| 9 Polish contracts, kept aside at first | 540 | 166 | 67 | 14 |
| 72 Polish acts | 5,252 | 4,935 | 298 | 0 |

- Is it right? A language model of another company (Codex) got 220 of them with the words around, 150 from contracts kept aside, and did not see our answers. We call 18 unclear. Of the other 202 we agree on 189, and 3 more differ only in how they are written. In 7 it says "this paper" of an annex that is not in the file, where we say another. In 2 it had seen too little of the act. The last one was a mistake of the contract: point 1 that speaks of "point 1" and means paragraph 1. Such a reference is unclear since then.
- "To nothing" is meant to be read by people, so it must be right. On the first look at the Polish contracts kept aside it said so 17 times, in 4 of 9 contracts, and we read each: 13 are mistakes of the papers, such as a § 7 ust. 12 with points that it does not have, 1 is a remark in a template, and 3 were wrong and are repaired. So this half is not aside any more. In the English ones kept aside, 15 of 30 name a number that can be searched for: in 13 no line starts with it. In the acts it was said 4 times, each time wrongly: three times of "in art. 26a:" in an act that changes another, and once of a part of a treaty. Both are repaired.
- Does it see mistakes? We raised the number of one reference at a time by one to three past the last provision. It was said to lead to nothing in 208 of 233 in the Polish contracts kept aside, 1,618 of 2,676 in the English ones and 576 of 789 in the acts. Nearly all of the others are unclear; 14 of the English ones and 46 in the acts were wrongly found.
- Until lately 7 more in one of those English contracts were said to lead to nothing. It lists "Section 6.4 (Record Retention), Section 6.5 (Limitation of Liability)" and so on, and only the end says that they are of another agreement. That is repaired, and we have read those sentences.
- Codex also read the code and gave 18 cases in which it was wrong, such as "this Agreement" in an annex that is a contract of its own. All are repaired, and the numbers above are from after that.
- The longest act, with 3,173 references, takes 0.2 s, half of all documents 2 ms. Texts of 2 MB made to be slow take up to 6.4 s.

### Defined terms

`Document.Terms()` finds the words that a contract or an act gives a meaning of its own, and `Document.TermsIn(provision)` those that a provision uses.

| | Terms | Used in provisions |
|---|---|---|
| 255 English contracts, used while the rules were made | 9,262 | 103,539 |
| 255 English contracts, kept aside | 8,804 | 99,546 |
| 9 Polish contracts, used | 120 | 2,887 |
| 9 Polish contracts, kept aside at first | 107 | 2,985 |
| 72 Polish acts | 461 | 12,645 |

- In CUAD lawyers marked the names that the parties get. Of 259 such names in the contracts we used, 253 are found.
- Codex marked the definitions in parts of some of these documents and did not see our answers:

| | Both | Only Codex | Only Skan |
|---|---|---|---|
| English contracts, used | 227 | 29 | 16 |
| English contracts, more of the same half, looked at after the rules were made | 229 | 48 | 0 |
| English contracts, kept aside | 212 | 58 | 6 |
| Polish contracts, used | 57 | 17 | 0 |
| Polish contracts, kept aside at first and read since | 48 | 33 | 0 |
| Acts | 17 | 0 | 0 |
| German contracts | 14 | 23 | 0 |

- Of the 16 that only Skan has, 11 stand in one paragraph that is a list of definitions. Many of those that only Codex has are words defined in another paper ("as defined in the 1940 Act"), letters of a formula or fields of a form; others are explained with words that we do not look for, such as "force majeure, understood as".
- German is weak: only four contracts, and in them less than half.
- A whole contract takes up to 0.3 s, the longest act 0.7 s, with the terms of every provision.

### Totals of tables

`Document.SumsOf(table)` looks for numbers that are the sum of others, over, under or beside them, and doubts one only where others in its line add up.

| | Tables | With totals | Totals that add up | That do not |
|---|---|---|---|---|
| Annual reports, used while the rules were made | 279 | 160 | 1,440 | 1 |
| Annual reports, kept aside at first | 467 | 250 | 2,594 | 11 |
| Scientific papers | 325 | 142 | 981 | 0 |
| English contracts | 878 | 6 | 8 | 1 |
| PDFs of electronic invoices | 530 | 42 | 98 | 0 |
| Polish acts | 83 | 1 | 50 | 0 |
| Workbooks that Apache POI tests with | 2,472 | 121 | 6,686 | 7 |

- We looked up all 12 in the annual reports. None of them adds up as it is printed: one repeats the number of the row above, in one a part has the wrong sign, in one an amount is missing in the table, in one it stands in the row above, in one a part is itself added up wrongly, and in the other seven nothing in the table explains the gap. On the way there were two more, and those were our mistakes. Of the 7 in workbooks, 5 are in one sheet of whole numbers that are off by one to four, and 2 in a sheet that works out prices and keeps no formulas, where we cannot tell.
- The one in a contract is a real mistake too: 566, 1,195 and 935 are said to be 2,700.
- Does it see mistakes? We changed one digit in the middle of each total in turn. In the reports we used 930 of 1,236 are seen, and 60 more in another total that holds the changed one; in the others 1,846 and 131 of 2,471. The rest stand in tables where too little else adds up to be sure.
- A table with one column of numbers gives no doubt, for nobody knows whether its last number was meant to be a total. Revenue less costs, and quantity times price, are not looked for.
- Two other language models read the code of this and of the terms, and each finding came with an input that went wrong: 38 in all, nearly all of them right. Among them were a balance of Polish law whose last total was missed, "VAT 23%" taken for a column of shares, and a crash when two threads asked one document for its terms. They are repaired and most are tests now. One of them read the last rules twice more and found seven right totals that would have been doubted, such as an average price near to the sum because one part is much the largest, a line that is taken away, and parts that stand under another heading. These are repaired too. It cost 41 of the changed digits above, 18 of which are still seen in another total.
- A sheet of 92,000 cells takes 1 s, all 746 tables of the reports together 2 s. Files made to be slow, with a thousand tables of ones and minus ones, took 94 s before we put a bound on the groups that are tried for one total, and take up to 13 s now. That bound costs 212 of the sums found in workbooks.

### The same work done by a language model

Would a model not find such mistakes by itself? We took 24 tables out of annual reports and 4 contracts, all kept aside, changed one digit in a total of every second table, and made 19 references lead to sections that are not there. The places were drawn without asking what Skan can see. Codex (`gpt-6.3-astra`, high effort) got the papers as Markdown files, was told what to look for, and was free to run programs.

| | Totals | References | Others told | Time | Tokens |
|---|---|---|---|---|---|
| Codex | 12 of 12 | 17 of 19 | 2 | 108 s | 63,533 |
| Skan | 8 of 12 | 5 of 19 | 7, and 0 since the repair | 0.4 s | 0 |

- A strong model that is told to look for just this finds more. What Skan does costs nothing and comes with every `read_document`, also when nobody thought of asking.
- This was the first of three draws, and the worst for us. In all three Skan finds 24 of 36 totals and 30 of 56 references, and doubts one total too many. Most of the other references it calls unclear, and a few it takes for those of another paper.
- An earlier trial on the papers that we use ourselves showed that totals with only two years beside each other were passed over. The rules for them were made then: in that trial 6 of 12 were found before and 10 after.

### Two versions of a document

A program changed one paragraph in twenty of real documents and wrote down what it did, and we counted what `DocumentComparison` found. Half of the files were used while the rules were made; these are the totals of the other half.

| Found | 35 acts, PDF against PDF | 41 Word files | 10 acts, web page against PDF |
|---|---|---|---|
| A word | 520 of 521 | 99 of 99 | 238 of 238 |
| "Not" put in or taken out | 510 of 510 | 107 of 107 | 230 of 230 |
| A number | 448 of 454 | 60 of 60 | 248 of 253 |
| A sentence | 591 of 606 | 109 of 109 | 228 of 228 |
| A new paragraph | 598 of 598 | 133 of 133 | 236 of 236 |
| A paragraph taken out | 555 of 579 | 101 of 101 | 215 of 218 |
| A paragraph moved | 392 of 419 | 101 of 102 | 214 of 217 |
| A row of a table | 11 of 12 | 46 of 46 |  |
| A cell of a table | 14 of 14 | 12 of 12 |  |
| **Together** | 3,639 of 3,713 | 768 of 769 | 1,609 of 1,620 |
| Together, when one paragraph in three is changed | 15,001 of 15,207 | 2,451 of 2,474 | 7,940 of 7,995 |
| Given though nobody made them | 203, in a third 644 | 2, in a third 5 | 49, in a third 179 |

On the half that we looked into, the numbers that are missed stand in front of a paragraph ("§ 3." that became "§ 8."): such a change is counted (`Renumbered`), but not given as a difference. A moved paragraph is missed when the same words stand elsewhere too. In another run with 15 Polish acts, a "nie" was put in or taken out at 1,658 places and a number written in words was changed at 85. All were found, and all carry their mark (`NegationDiffers`, `NumbersDiffer`), also after ten mistakes that a second opinion found in the code were repaired. Of 1,671 other words that were changed one has the first mark, "żadna", and eleven the second; in all eleven a number or a part of a date was what was changed.

An act of 30,000 words takes 0.1 s, and two texts of 20 MB with nothing in common 5.8 s.

### XML

A short Python program takes every text and every value of an attribute out of the file, and we count which of its words Skan gave back.

| Files | Words | Missing |
|---|---|---|
| Electronic invoices: 352 examples of EN 16931 | 49,219 | 0 |
| Electronic invoices: 107 of XRechnung and of the Polish system | 31,033 | 0 |
| Results of a competition on tables, 142 files | 251,783 | 0 |
| Documentation of .NET libraries, 150 files | 5,876,830 | 324, letters that stand against each other as a raised or lowered part of a word |

### Questions to a language model

Does it matter to a model what reads the document? 262 questions about 21 Polish acts ("which provision says that …"), written by a model from the official web pages of the acts and not from Skan. An answer is right when it names the provision or a part of it. One cheap model (gpt-6-luna, low effort) answered all of them:

| What the model gets | Right, of 262 | Tokens for a question |
|---|---|---|
| The whole act as Markdown | 229 | 24,000 |
| Only the tools of the MCP server, with `search_document` and `read_provision` | 226 | 8,600 |
| Only the tools of preview.2, which could read and check quotations | 203 | 19,200 |
| The best pieces of 1,800 characters found by words (BM25), each with the address of its provision | 214 | 2,950 |
| The same pieces without the address | 200 | 2,900 |
| The text of Poppler, cut every 1,800 characters | 204 | 3,100 |

- The address in front of a piece helps (21 questions better, 7 worse; such a difference comes by chance once in 80 times). Cutting between provisions and not anywhere does not help by itself.
- The questions came in two sets, and the gain is mostly from the first: the tools went from 108 to 127 of 141 there, and from 95 to 99 of 121 in the second. That they take less than half the tokens is true of both.
- With the whole act in front of it the model does as well with the text of Poppler: 120 of 141, and 122 with that of Skan. The same is true of copying a provision word for word (55 provisions: 47 with Skan, 45 with Poppler, 44 with the PDF itself) and of finding a value in a table of the competition above (169 questions: 169, 166 and 167). None of these differences is more than chance.
- For these questions about tables we first took the wrong half by mistake: eight of the 16 files kept aside went to the model, and single questions about four of them were on the screen. The answers were thrown away unread, and no rule was changed for them.

What changed between two versions? The same model was asked to list the changes in 32 acts of up to 200,000 letters, 366 changes that a program had made (paragraphs that were only moved are not counted). It got either both versions as Markdown, or the answer of `compare_documents`. Three rounds, because the answers of the model differ from one to the next:

| What the model gets | Found, of 366 | Named, though it was not changed | Tokens for a pair |
|---|---|---|---|
| Both versions | 317, 329, 302 | 62, 80, 86 | 35,500 |
| The answer of `compare_documents` | 289, 343, 348 | 6, 12, 7 | 1,360 |

- In the first round with the tool the model answered twice that nothing had changed (0 of 42 and 0 of 24), with a full list in front of it. Asked again it named 39 to 42 and 21 or 22 of them, and once more nothing. So a program should show the comparison itself, and not only what a small model makes of it.
- These are files from the half that the rules of the comparison were made with; the table above on two versions has the numbers for the other half.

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

The slowest took Skan 2.1 s on the laptop named below, and the largest process had 82 MB. Twelve more files came with the reading of XML: elements a million deep or side by side, millions of names, attributes and entities, a file in a file in a file. Skan ends with a document or a refusal for all twelve; the slowest, of elements in each other, takes 3 to 5 s and, with 918 MB, comes close to the limit. The tests have well over a hundred more such files, for every loop that a file could keep running. A workbook of 749 bytes (`.ods`) that says it has the same four cells in a million rows is refused in 0.1 seconds with 31 MB; in preview.1 that took 4 to 6 seconds and 1.3 GB. XML of 1 to 2 MB with millions of attributes, levels, names or styles, which used up all the memory, stops after 0.2 to 3.3 seconds and at most 571 MB. Still open: a CSV with 25 million cells takes more than 1.5 GB, a workbook with 4.8 million cells about 1 GB.

Damage at random (bytes changed, cut out, doubled) in 6,038 files of all formats, twelve times in each: no exception, no process taken down.

What works on the text of a document was tried in the same way: signs changed, doubled and cut out in contracts and acts, 5,620 times, and then references, terms and totals looked for. That found one exception, for a paragraph that begins with spaces and a reference; it is repaired, and the slowest answer took 0.7 s. Every tool for language models was called on 1,608 files, 21,796 calls: no exception, and the slowest, on a workbook of 646,561 cells, took 1.9 s.

It did find that one damaged scan took 9 seconds when its pictures were asked for. Files built after it did worse: a PDF of 700 bytes with a JBIG2 picture of a thousand million pixels took 17 seconds, and one of 4,882 bytes 74. The decoder went on after the end of the data, and the limit of work counted only one step for 64 pixels. Now a picture ends some time after its data, with a warning, and noise counts for what it costs: the two files are refused after 2 and 7 seconds, the damaged scan takes 0.7, and the worst of 19 such files is refused after 12. All 494 pictures of the 117 files with JBIG2 that we have come out as before.

Before preview.2 a language model of another maker, which had not written any of it, read the changes since preview.1 and made 42 remarks. We looked each of them up in the code: 39 were right and are mended, most of them with a test that fails without the mending. Among them were text under a frame that was called visible, an exception for a number format with a hundred percent signs, and new text of a mail that was called old.

Before 1.0 the same was done with 16 parts of the changes since preview.2, which brought 188 remarks, and a third model read the whole public API against its documentation and the limits against their promises, 32 remarks more, and at last the mendings themselves, three times, 14, 9 and 6 remarks. What was right in them is mended, and most of it is a test now. Of the 24 about the last night before the release 22 were right, and of those about the mendings all. The worst two: a question for 0.12% was answered "unsure" with a place where 12% stood, and of several boxes that exclude each other all came out as ticked when a program had written only the choice and not the state of each box.

## Speed and size

One thread, a warmed-up process, a laptop with an Intel Core i7-12700H that was also doing other work, preview.2 and 1.0 in turn, the best of 45 readings of each:

| | preview.2 | 1.0 |
|---|---|---|
| An act of parliament, PDF of 203 pages | 0.52 s | 0.52 s |
| A report, PDF of 343 pages | 0.63 s | 0.46 s |
| The same act as a web page of 4.7 MB | 0.04 s | 0.04 s |

These times move by a tenth or more from run to run, and by more when the machine is busy. A CSV file of 13.6 MB takes 0.4 s, a book of 352 scanned pages with all its pictures 6.5 s (measured for preview.1).

A program compiled ahead of time (NativeAOT) that reads all the formats, compares and looks for provisions has 13.0 MB on Windows, without a warning from the compiler, and gives the same answers as on the runtime for 5,788 files. With references, terms and totals it has 14.0 MB, and the answers are the same for 6,209 files. The package has 2.1 MB.

## Known gaps

- Letters in pictures are not recognised, and tables that are pictures are not found.
- Text from a program for OCR has no bold, so headings that differ only by weight become paragraphs, and tables without drawn lines come out clearly worse unless `RecognizedPage.Lines` is given. A grey or colour scan on only a part of a page, or under a form filled in all over, is not noticed; a full-page photo with a small caption may be taken for one. With `RecognizedPage.Text` alone, a stamp that the file has as text may come twice, and the text replaces all that was recognised on the page before.
- A page with text that is read again: one cell of a table that was read badly keeps the whole old table, and a digit that is missing keeps the old paragraph, with a warning. Up to one letter in ten may be missing without one. A single stamp that stands is read upwards, and a short word at its end may fall out of its line. In a document whose words were not kept (`Words = false`), what was written into "Name: ......" inside a paragraph is lost, and so is a small stamp over close text.
- Provisions inside tables are not told apart. Quotations nested in quotations of acts that change others are often read wrongly, and so is a quotation whose closing mark is missing. UK Acts with bare numbers give no tree, and neither do lists numbered "1.", "2." unless their words are those of a contract; a contents list read as one paragraph may give a false one. Ranges of letters ("a–c) repealed") are not one provision. The parts "I." and "A." of an annex are none either, so "ust. 1" may come several times there with the same address.
- Comparison does not look at pictures, formatting, formulas, hidden text or tracked changes. Words that open an exception, such as "unless", are given without a mark of their own. A new number in front of a paragraph is only counted. Text that was moved and also split is given as removed and added.
- Tracked changes: spreadsheets and RTF inside mails only warn; changes of formatting are not listed; a `.doc` does not tell moves from insertions and deletions; chunks do not show changes. Reading them from `.odt` was only tested on files built in the tests.
- Signatures are never checked. For a plain XML file the reach is always unknown. An XML signature that comes only with the certificate of an office, or with several possible ones, names nobody. Signatures inside Office, OpenDocument and EPUB files and PGP are not reported; a signed `.msg` keeps its content as an attachment. Data for checking a signature that was added to a PDF later counts as something added.
- Numbers: "5m" and "5k" are read only beside a currency. In tables in thousands, a row that counts people or shares and does not say so is taken for money. Numbers in words are read in Polish, English and German only. Numbers of list items are not searched. Three or four numbers of three digits in a row, with single spaces between them, are read as one. A header that stands over several columns without a merged cell names only the first of them.
- In tables without lines and without amounts whose cells hold several lines each, about one cell in ten is not right, most often in long ones whose rows stand no further apart than the lines within them. A name of two lines beside a single row of numbers may become two rows. Names and addresses set in columns, formulas over several lines and listings of programs are sometimes taken for tables. Tables in a cell of another table become text of that cell.
- PDF: signs that are drawn among the letters instead of written are not recognised. U+FFFD stands in their place, with a warning; a sign drawn as a small picture is not noticed.
- Formulas in PDF come out as a row of letters. Those of Word, web pages and books come out as text in one line, as people type them: `(a+b)/2`, `x^2`, `[1, 2; 3, 4]`.
- PDF: a table with words in one column and only pictures in the others comes out as paragraphs and pictures.
- PDF: scans packed with the uncompressed mode of the T.6 fax code or with extended templates of JBIG2 are left out, and so are masks that are much finer than the picture under them.
- Word 95, PowerPoint 95, Excel 4 and everything older, files of Word and Excel protected by XOR, and OpenDocument files encrypted for the keys of certain people: refused with a sentence that says so.
- `.ppt`: a chart is an object of another program and comes as a picture, without its numbers. A field for the date of today is left out, and so are the numbers of pages with notes.
- Charts in `.xls` and `.ods` are named as left out. A formula of an `.xls` or `.xlsb` that refers to another file is not given, only its result.
- RTF: text in a cell that is merged into the one before it stays in the table, though Word is said not to show it. White letters in the cells of a table are not told apart, because the shade of a cell may be given after its text.
- EPUB: links from one part of the book to another keep only their text.
- Mail: a signature without a mark in front of it, or under two hyphens without the name of the sender, and legal notices stay in the text; in a mail that answers another, everything under a line such as "On 29 December 2026 the auditor wrote:" counts as old; a wrapped line of a quotation that lost its `>` counts as new, and answers written inside a quotation of Outlook that has no marks count as old. Digital signatures and encrypted content are not opened, UTF-7 is not read.
- HTML: only simple CSS selectors say what is hidden.
- Pictures are given in their full size, not scaled down for a model.
