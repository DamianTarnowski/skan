# Security

Skan is made for files from strangers, so a file that breaks it is a security bug. Please report privately, not in a public issue: open the **Security** tab of this repository and choose **Report a vulnerability**. If you can, attach the file or a short program that writes it.

These count:

- an exception from `Document.Read` or `PdfPages.Take` caused by the content of a file, or a program that stops,
- a hang, or time and memory that go past what `ReadLimits` allow,
- text that people would not see on the page and that comes out without being in `Document.Hidden`,
- a file that makes Skan open another file or an address in the network,
- a name of an attachment that leads out of the folder it is saved to.

Two things are not bugs. The text of a document may hold instructions meant for a language model; Skan gives back what the page says and cannot tell what it is for. And `TextSpan.Link` is the address as the file has it, whatever it is; Markdown and HTML get only links that start with `http`, `mailto`, `tel` or `#`.

Fixes go into the newest version only.
