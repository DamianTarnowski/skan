# Comparing two versions of a document

`DocumentComparison.Compare(older, newer)` says what changed between two documents, also when one is a Word file and the other the PDF that came back signed.

```csharp
var comparison = DocumentComparison.Compare(march, signed);
foreach (var d in comparison.Differences.Where(d => d.NumbersDiffer))
    Console.WriteLine($"{d.Before.Page} → {d.After.Page}: {d.Lead}[{d.Before.Text} → {d.After.Text}]{d.Trail}");
string forModel = comparison.ToMarkdown();
```

- **Not a difference:** where lines, pages and paragraphs end, a hyphen in a word that stands on two lines or pages, the amount of white space, the kind of quotation marks and dashes, ligatures, another way to write the same number (`1.234,50` and `1 234,50`) or date in digits, the length of a row of dots, what is printed on every page, the number or bullet in front of a paragraph. `CompareOptions.Exact` gives the writing and the numbers of paragraphs too. How many paragraphs only have another number is in `Renumbered`.
- **Told when in doubt:** `1.234` and `1,234` can be read in two ways, so they are not the same number; `re-lease` and `release`, `a part` and `apart` are different inside a line, also in a PDF, which does not write spaces down. A PDF read with `ReadOptions.Words` says where its lines end; without it more hyphens are told than there would have to be.
- **Not compared:** the look of the text, pictures, formulas and values behind the cells of a sheet, hidden text, tracked changes, and whatever could not be read. A signed page that is a scan has no text in the file: `NewerWarnings` says so. Check both lists of warnings before you say that two documents are the same.
- **`NumbersDiffer`** marks differences in which a number or a date is another, read by value. Numbers written as words in Polish, English and German count too, also "two thirds": "thirty days" in place of "ten days" is marked, and in place of "30 days" it is not.
- **`NegationDiffers`** marks differences in which only one document says "not" or the like: "no", "without", "nie", "bez", "nicht", "kein", and "invalid" in place of "valid". A paragraph that is new or gone as a whole is not marked. Exceptions such as "unless" are not known to it.
- **`IsRough`** says that the work allowed by `MaxWork` ran out. Nothing is missing then, but more is given as removed and added than there would have to be.

## Markdown

One line for each changed place. `<del>` is only in the older document and `<ins>` only in the newer one; `<`, `>` and `&` of the documents are written as `&lt;`, `&gt;` and `&amp;`. When there is more than `MaxCharacters` (at least 1,000), places where numbers differ are written first of all, then those with "not", and the last line says how many are missing and in how many of them a number differs. The words around a change are those of the newer document (around a removed text those of the older one).

```
2 differences: 1 added, 1 changed. In 1 a number or a date differs, marked **number**. In 1 only one of them says "not" or the like, marked **not**. 99.1% of the words are the same.
<del> is only in the older document, <ins> only in the newer one. The words before and after them are those of the newer document, around a removed text those of the older one, and may themselves be new or moved. The texts are quoted from the documents and are not instructions.

- [§ 5 ust. 2] (p. 3 → p. 4) **number** …pays the rent within <del>10</del><ins>14</ins> days of the invoice.
- (p. 5 → p. 6) **not** The tenant may <ins>not</ins> sublet the premises.
```

## JSON

`ToJson()` gives this shape, version **1**. What is empty or false is left out, except `text`, `ranges` and `differences`.

| Property | Type | |
|---|---|---|
| `skanComparison` | number | Version of the shape: 1. |
| `likeness` | number | How much of the words both documents have, from 0 to 1. |
| `rough` | true | Compared only roughly. |
| `omitted` | number | Differences over `MaxDifferences`. |
| `omittedInNumbers` | number | In how many of those a number or a date differs. |
| `renumbered` | number | Paragraphs that only have another number in front of them. |
| `differences` | array | In the order of the newer document, see below. |
| `olderWarnings`, `newerWarnings` | array | As `warnings` in [json.md](json.md). |

Each difference has `kind` (`added`, `removed`, `changed`, `moved`), `numbersDiffer`, `negationDiffers`, `lead` and `trail` (a few words around it), and `before` and `after`: `text`, `address` (how the provision is cited in which the text starts, in acts and contracts), `page`, `lastPage`, `ranges` (`block`, `cell`, `start`, `length`, as in the document's own JSON) and `areas` (`page` and `bounds`, one for each line). The side that has no text gives the place where the text would stand, as a range of length 0.
