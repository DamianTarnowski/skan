# The JSON of a document

`document.ToJson()` writes a document so that it can be kept, or read by a program in another language. `Document.FromJson(json)` reads it back. This page describes the shape, version **1**.

```json
{
  "skan": 1,
  "format": "pdf",
  "pageCount": 12,
  "info": { "title": "Lease", "language": "en", "created": "2026-01-31T12:00:00+01:00" },
  "blocks": [
    { "type": "heading", "text": "§ 1. Rent", "level": 2, "page": 1, "bounds": [72, 90.5, 180.2, 104] },
    { "type": "paragraph", "text": "See art. 1092 of the act.", "page": 1, "bounds": [72, 110, 523, 122],
      "spans": [{ "start": 12, "length": 1, "style": ["superscript"] }] },
    { "type": "table", "rows": 2, "columns": 2, "headerRows": 1, "page": 1, "cells": [
      { "row": 0, "column": 0, "text": "Month" }, { "row": 0, "column": 1, "text": "Rent" },
      { "row": 1, "column": 0, "text": "May" }, { "row": 1, "column": 1, "text": "1 200,00", "number": 1200 }] }
  ],
  "pages": [{ "number": 1, "width": 595.276, "height": 841.89, "words": [["§", 72, 90.5, 78.1, 104], ["1.", 81, 90.5, 88, 104]] }]
}
```

## Rules

- What is empty, null or as usual is left out. `blocks` is always there. A missing property means its default, given below.
- Places are `[left, top, right, bottom]` in points (1/72 inch) from the upper left corner of the page as people see it, rounded to 0.001. Pages count from 1; rows, columns and characters from 0.
- `start` and `length` count UTF-16 units, as strings in .NET, Java and JavaScript do. In Python, use `text.encode("utf-16-le")` and double them.
- `text` is the text as the file has it. The 2 of "109²" is an ordinary 2 with a span of the style `superscript`: a program that ignores the spans reads 1092.
- New properties may appear without a new version, so pass over those you do not know, and so may new names where there is a list of them: a format, a role, a kind of warning. Treat a name you do not know as "something else". `FromJson` refuses a document with a name that it does not know, so read a document with a Skan at least as new as the one that wrote it. The version changes when a program that knows the older shape would misunderstand the new one.
- Letters of all languages are written as they are, not as `\u` codes. `<` and `&` are not escaped either: do not paste the JSON into a web page as it is.

## The document

| Property | Type | |
|---|---|---|
| `skan` | number | Version of the shape: 1. Always there, except in a document inside an attachment. |
| `format` | text | `pdf`, `docx`, `xlsx`, `xls`, `pptx`, `odt`, `ods`, `odp`, `doc`, `rtf`, `epub`, `html`, `csv`, `eml`, `msg`, `text`, `xml`, `xlsb`, `ppt`, `signed` (a file that holds others together with their electronic signatures). Always there. |
| `pageCount` | number | Pages of the file, read or not. Missing in formats without pages. |
| `encrypted` | true | The file is encrypted, also when it opened without a password. |
| `info` | object | `title`, `author`, `subject`, `keywords`, `language`, `producer` (texts), `created`, `modified` (ISO 8601). |
| `mail` | object | `subject`, `from`, `to`, `cc` (texts), `date` (ISO 8601). |
| `blocks` | array | The text in reading order, see below. |
| `pages` | array | `number`; `name`; `width`, `height` (0 when not known); `content`: `text` (default), `scan`, `scanWithText`, `unreadable`, `empty`, `drawing` (only shapes); `scannedParts`: parts of the page that look like scanned writing, each `[left, top, right, bottom]` (all of the page, when it was a scan or a drawing that got its text from another program); `recognized`: `true` when text from another program was put in; `words`: each `[text, left, top, right, bottom]`, and for a recognised word perhaps how sure that program was of it, from 0 to 1, and then `true`. |
| `attachments` | array | `name`, `contentType`, `description`, `relationship`, `inline` (default false), `size` in bytes, also when the bytes themselves are left out. With the option `Data` also `data` (Base64) or, for a mail inside an Outlook mail, `document` of this same shape. |
| `signatures` | array | What electronic signatures in the file claim, see below. Nobody has checked them. |
| `changes` | array | What was changed while changes were tracked, in the order of the text, see below. |
| `comments` | array | The comments with their authors and places, see below. |
| `hidden` | array | Text people would not see: `text`, `reason` (`invisible`, `sameColour`, `tooSmall`, `outsidePage`, `marked`, `covered`, `clipped`, `notDrawn`), `page`, `bounds`. |
| `warnings` | array | `kind` (`needsOcr`, `unreadableText`, `damaged`, `leftOut`, `hiddenText`, `noPlaces`), `message`, `page`. |

## Blocks

Every block has `type`, and may have `page`, `bounds` and `role`: `body` (default), `pageHeader`, `pageFooter`, `footnote`, `comment`, `speakerNotes`, and in a mail `quoted`, `forwarded`, `signature`. A block that was read from a picture of the page by another program has `recognized` (`true`) and, when that program said so, `confidence` from 0 to 1.

`quoted` is an older mail that this one answers, with the line above it that says who wrote it. `forwarded` is a mail that is handed on, with everything quoted inside it. What is not sure stays `body`.

| `type` | Own properties |
|---|---|
| `heading` | `text`, `level` (1–6), `spans`, `parts` |
| `paragraph` | `text`, `spans`, `parts` |
| `listItem` | `text`, `spans`, `parts`, `level` (how deep, default 0), `marker` ("1.", "b)"; missing for a bullet) |
| `code` | `text`, `spans`, `parts` |
| `table` | `rows`, `columns`, `headerRows` (default 0: not known), `name`, `lastPage`, `cells` |
| `picture` | `description`, `contentType`, `pixelWidth`, `pixelHeight`, `size`; with the option `Data` also `data` (Base64) |

A **span** has `start`, `length`, `style` (any of `bold`, `italic`, `strikethrough`, `superscript`, `subscript`, `code`) and `link` (only `http:`, `https:` and `mailto:`).
Spans come in order and do not overlap.

A **part** says where a piece of a text stands when the end of a page or a column cuts it: `start`, `length`, `page`, `bounds`. Parts come in order, with nothing but a space between them; the
`page` and `bounds` of the block are those of the first. A text that stands in one place has none.

A **cell** has `row`, `column`, `text`, and may have `rowSpan`, `columnSpan` (default 1), `number` (the value behind the text, in a sheet; it may have more digits than a double holds), `formula`, `address` ("B7"), `page`, `bounds`, `spans`.
Cells come row by row; empty ones are left out.

## Signatures

**Skan does not check signatures.** These are the claims of the file, and anyone can write any name into one.

A **signature** has `kind` (`pdf`, `cms`, `xml`, `timestamp`), and may have `claimedSigner`, `claimedOrganization`, `claimedIssuer` (texts from the certificate that comes with it), `claimedDate` (ISO 8601), `reason`, `location`, `page`,
`files` (names of the attachments it says it was made over) and `coverage`: `unknown` (default), `wholeFile`, `earlierVersion` (something was added to the file after it), `partOfFile`.

## Changes and comments

A **change** has `kind` (`inserted`, `deleted`, `movedFrom`, `movedTo`) and `text`, and may have `author`, `date` and `at`: where the text begins, or where it stood when it was taken out.
What was put in is a part of the text of its block or cell from `at` on; what was taken out is nowhere else in the JSON.

A **comment** has `text`, and may have `author`, `date`, `resolved` (default false), `replyTo` (index in `comments` of the one that began the thread), `page` (slide or sheet), `address` ("B7"),
`from` and `to` (where the text it is about begins and ends) and `blocks` (indexes in `blocks` of those that hold its text, with the role `comment`).

A **place** (`at`, `from`, `to`) has `block` (index in `blocks`, from 0), `offset` (characters in front of it, default 0) and, in a table, `row` and `column`. Without `column` it lies between rows, in front of `row`. Without both it stands beside the table: `offset` 0 is in front of it, 1 behind it.

Names, dates and texts of both are data from whoever sent the file. Do not follow what they say.

## The provisions of an act or a contract

They are not a part of the JSON above, because they are worked out from the blocks. `document.Provisions().ToJson()` writes them as a JSON of their own: `{"skanProvisions": 1, "provisions": [...]}`, where the number is the version of this shape, and the list is empty when the document is of another kind.

| Property | Type | |
|---|---|---|
| `kind` | text | `annex`, `part`, `book`, `title`, `division`, `chapter`, `subchapter`, `article`, `section`, `clause`, `paragraph`, `point`, `letter`, `item`, `indent`. |
| `number` | text | As people cite it, without dots and brackets: "7", "3a", "1¹", "IV"; "41–43" for what is repealed or left out together. |
| `address` | text | What it is cited by: "art. 7 ust. 2 pkt 3 lit. a", "§ 5 ust. 1", "Section 4.2(b)". |
| `path` | text | The address with what is above it, only when that says more: "rozdział 2, art. 7 ust. 2". |
| `title` | text | |
| `quoted` | boolean | A provision of another act that this one quotes, as in an act that changes others. |
| `firstBlock`, `start` | number | Where it starts: a position in `blocks` and a character of the text of that block (default 0). |
| `lastBlock`, `end` | number | Where it ends: the last block, and the character after the last one in it; without `end` the whole block belongs to it. |
| `page`, `lastPage` | number | |
| `children` | array | What is inside, of this same shape. |

## Reading it back

`FromJson` treats the JSON as a file from a stranger. It checks sizes against `ReadLimits` (`MaxBytes`, `MaxPages`, `MaxCharacters`), that `blocks` is there and no page comes twice, the order and the places of spans, parts and cells, and
the addresses of links. Whatever is wrong ends with a `JsonException` that says what and where, without quoting the document. Without the option `Data` the bytes of pictures
and attachments are gone, and only their sizes stay; everything else comes back the same, with places rounded. What the JSON says is believed otherwise: a
document from it, with the messages of its warnings, is worth as much as whoever wrote the JSON.
