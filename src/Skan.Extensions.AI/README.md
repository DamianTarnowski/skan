# Skan.Extensions.AI

Tools for [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai) that let a language model work with documents your program has read with [Skan](https://github.com/DamianTarnowski/skan): PDF, Word, Excel, PowerPoint, OpenDocument, RTF, EPUB, HTML, CSV, XML and mail.

```
dotnet add package Skan.Extensions.AI
dotnet add package Microsoft.Extensions.AI
```

The second one is for `UseFunctionInvocation`, which lets the client call the tools; the tools themselves need only its abstractions.

```csharp
using Microsoft.Extensions.AI;
using Skan;
using Skan.Extensions.AI;

if (Document.Read(File.ReadAllBytes("contract.pdf")) is not ReadResult.Done { Document: var contract }) return;

IChatClient client = GetYourClient().AsBuilder().UseFunctionInvocation().Build();
var answer = await client.GetResponseAsync(
    "What is the contractual penalty, and on which page does it say so?",
    new() { Tools = [.. DocumentTools.For(contract)] });
```

For several documents give each a name. Every tool then takes the name of the document, and the model is told which there are:

```csharp
DocumentTools.For(new Dictionary<string, Document> { ["contract.pdf"] = contract, ["annex.docx"] = annex });
```

| Tool | What the model gets |
|---|---|
| `read_document` | The text as Markdown, in parts, with marks where pages start. |
| `find_quote` | Whether a sentence really stands in the document, and on which page. |
| `search_document` | The passages of a long document in which the words of a question stand, each with its page and the address of its provision. |
| `read_provision` | A provision of a law or a contract by its address ("art. 7 ust. 2 pkt 3", "§ 5", "Section 4.2(b)"), or the outline of all of them. |
| `find_values` | Whether amounts, percentages and dates stand there, however they are printed, with the words around them. "12%" is confirmed only by a percentage. |
| `read_tables` | The rows of a table as records with the names of their columns. |
| `list_changes` | Tracked changes and comments: who, when, what. |
| `compare_documents` | With several documents: what changed between two of them, with places where a number or a date differs first. |
| `document_info` | Pages, headings, scanned pages, and text that was hidden from people. |

`GetYourClient` is yours: any `IChatClient`.

The tools only read, and only the documents you give them. They take no path, open no file and use no network. What strangers wrote is marked as data in every answer, and text that people would not see is left out and reported.

The same tools are served over MCP by the command [`skan mcp`](https://www.nuget.org/packages/Skan.Tool), which opens files from a folder.
