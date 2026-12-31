# Rules for contributors and coding agents

Skan reads documents from strangers and gives back text with its structure and its place, in plain C#. State and order of work: `docs/roadmap.md`.

1. **Write from specifications** (ISO 32000, ECMA-376, OASIS ODF, RTF 1.9.1, EPUB 3, [MS-DOC], [MS-XLS], [MS-CFB], [MS-OXMSG], RFC 5322 and 2045–2047, WHATWG HTML). Do not copy or port code from other libraries. If anything ever comes from somewhere else, say so in `NOTICE`.
2. **No `unsafe`, `Unsafe.*` or `MemoryMarshal.GetReference`.** What a file says never causes an exception: the answer is a document or a refusal with a reason. `Readers` catches what slips through, but that is the last net and not a way to work: tests and judges run with `Readers.Strict`, where it lets everything out.
3. **Every loop, buffer and depth has a bound.** Work whose length the file decides is counted with `ReadContext.Work`, bytes that come out of something packed with `Unpacked`, text with `Characters` (copies too: one shared string may be used by a million cells). No recursion that follows the file without a depth limit; a stack overflow cannot be caught.
4. **Nothing is lost quietly.** What cannot be read is a `Warning`, what goes over a limit is a refusal, what people would not see goes to `Document.Hidden`.
5. **The library depends on nothing.** Adapters to other libraries live in packages of their own.
6. **The same file gives the same answer everywhere.** No clock, no randomness, no culture of the machine.
7. **Something new enters only after** programs that owe us nothing agree with it, it survives broken input, and it is measured. Write the result into the roadmap even when it is bad. For each new loop build a hostile file by hand: random damage does not find endless loops.
8. Messages of refusals and warnings are plain English sentences and never quote the file.
9. No personal data in the repository. Names in samples are made up. Files of others only with a licence that lets them in, named in `NOTICE`; better, build the file in the test.

## Style

C# as new as the SDK allows, but the public API must work from .NET 10 with C# 14. Comments say why, not what. Short names, no abbreviations that need explaining. Documentation comments on everything public.

## Tests

`dotnet run --project tests/Skan.Tests -c Release -f net11.0`, and the same with `net10.0`.
