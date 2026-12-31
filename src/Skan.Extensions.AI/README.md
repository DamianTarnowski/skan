# Skan.Extensions.AI

Tools for [Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai) that let a language model work with documents your program has read with [Skan](https://github.com/DamianTarnowski/skan): PDF, Word, Excel, PowerPoint, OpenDocument, RTF, EPUB, HTML, CSV and mail.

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
DocumentTools.For(new Dictionary<string, Document> { ["contract.pdf"] = contract, ["annex.docx"] = annex })
```

| Tool | What the model gets |
|---|---|
| `read_document` | The text as Markdown, in parts, with marks where pages start. |
| `find_quote` | Whether a sentence really stands in the document, and on which page. |
| `find_values` | Whether amounts, percentages and dates stand there, however they are printed, with the words around them. |
| `read_tables` | The rows of a table as records with the names of their columns. |
| `list_changes` | Tracked changes and comments: who, when, what. |
| `document_info` | Pages, headings, scanned pages, and text that was hidden from people. |

The tools only read, and only the documents you give them. They take no path, open no file and use no network. What strangers wrote is marked as data in every answer, and text that people would not see is left out and reported.

The same tools are served over MCP by the command [`skan mcp`](https://www.nuget.org/packages/Skan.Tool), which opens files from a folder.
