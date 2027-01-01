using System.Diagnostics;
using System.Text;
using Skan.DataIngestion;
using static Skan.Tests.Mail.MsgFile;

namespace Skan.Tests.Mail;

/// <summary>What the sender wrote now, older mails below or between it, forwarded mails and the signature.</summary>
public class MailPartsTests
{
    private static readonly ReadOptions Named = new() { FileName = "mail.eml" };

    private static Document Read(string mail) => Strict.Read(Encoding.UTF8.GetBytes(mail.ReplaceLineEndings("\r\n")), Named);
    private static Document Plain(string text, string subject = "Re: x") => Read($"Subject: {subject}\nContent-Type: text/plain; charset=utf-8\n\n{text}");
    private static Document Page(string html, string subject = "Re: x") => Read($"Subject: {subject}\nContent-Type: text/html; charset=utf-8\n\n{html}");

    /// <summary>The text of each role, as "new: … | quoted: …", with a slash between lines.</summary>
    private static string Parts(Document mail)
    {
        var to = new List<string>();
        var last = (BlockRole?)null;
        foreach (var block in mail.Blocks)
        {
            var text = new Document { Format = DocumentFormat.Text, Blocks = [block] }.ToText().TrimEnd('\n').Replace("\n", "/");
            if (block.Role == last) to[^1] += "/" + text;
            else to.Add((block.Role == BlockRole.Body ? "new" : block.Role.ToString().ToLowerInvariant()) + ": " + text);
            last = block.Role;
        }
        return string.Join(" | ", to);
    }

    [Theory]
    [InlineData("Yes.\n\nOn Tue, 29 Dec 2026 at 10:00, Jan Nowak\n<jan@example.com> wrote:\n> Today?\n>> Old.\n\nTomorrow.\n-- \nAnna", "new: Yes. | quoted: On Tue, 29 Dec 2026 at 10:00, Jan Nowak/<jan@example.com> wrote:/> Today?/> > Old. | new: Tomorrow. | signature: --/Anna")]
    [InlineData("> One?\nFirst.\n> Two?\nSecond.", "quoted: > One? | new: First. | quoted: > Two? | new: Second.")]
    [InlineData("Tak.\n\nW dniu 29.12.2026 o 10:00, Jan Nowak pisze:\n> Dziś?", "new: Tak. | quoted: W dniu 29.12.2026 o 10:00, Jan Nowak pisze:/> Dziś?")]
    [InlineData("Ja.\n\nAm Di., 29. Dez. 2026 um 10:00 Uhr schrieb Jan Nowak <jan@example.com>:\n> Heute?", "new: Ja. | quoted: Am Di., 29. Dez. 2026 um 10:00 Uhr schrieb Jan Nowak <jan@example.com>:/> Heute?")]
    [InlineData("Oui.\n\nLe mar. 29 déc. 2026 à 10:00, Jan Nowak <jan@example.com> a écrit :\n> Hier ?", "new: Oui. | quoted: Le mar. 29 déc. 2026 à 10:00, Jan Nowak <jan@example.com> a écrit :/> Hier ?")]
    [InlineData("Sí.\n\nEl mar, 29 dic 2026 a las 10:00, Jan Nowak (<jan@example.com>) escribió:\n> ¿Hoy?", "new: Sí. | quoted: El mar, 29 dic 2026 a las 10:00, Jan Nowak (<jan@example.com>) escribió:/> ¿Hoy?")]
    [InlineData("Sì.\n\nIl giorno mar 29 dic 2026 alle ore 10:00 Jan Nowak <jan@example.com> ha scritto:\n> Oggi?", "new: Sì. | quoted: Il giorno mar 29 dic 2026 alle ore 10:00 Jan Nowak <jan@example.com> ha scritto:/> Oggi?")]
    [InlineData("OK\n\n2026-12-29 10:00 GMT+01:00 Jan Nowak <jan@example.com>:\n> Today?", "new: OK | quoted: 2026-12-29 10:00 GMT+01:00 Jan Nowak <jan@example.com>:/> Today?")]
    [InlineData("OK\n\nOn 29 Dec 2026 at 10:00, Jan Nowak <jan@example.com\n> wrote:\n> Today?", "new: OK | quoted: On 29 Dec 2026 at 10:00, Jan Nowak <jan@example.com/> wrote:/> Today?")]
    [InlineData("OK\nAnna    On Tuesday, 29 December 2026 at 10:00, Jan Nowak <jan@example.com> wrote:  \n \n Today?", "new: OK/Anna | quoted: On Tuesday, 29 December 2026 at 10:00, Jan Nowak <jan@example.com> wrote:/ Today?")]
    public void Lines_of_mail_programs_and_marks(string text, string parts) => Assert.Equal(parts, Parts(Plain(text)));

    [Theory]
    [InlineData("Yes.\n\n-----Original Message-----\nFrom: Jan\nSent: Tuesday\n\nToday?", "Original Message")]
    [InlineData("Tak.\n\n-----Wiadomość oryginalna-----\nOd: Jan\n\nDziś?", "Wiadomość oryginalna")]
    [InlineData("Ja.\n\n-------- Ursprüngliche Nachricht --------\nVon: Jan\n\nHeute?", "Ursprüngliche Nachricht")]
    [InlineData("Yes.\n\n________________________________\nFrom: Jan Nowak\nSent: Tuesday, December 29, 2026\nTo: Anna\nSubject: x\n\nToday?", "From: Jan")]
    [InlineData("Tak.\n\nOd: Jan Nowak\nWysłano: wtorek, 29 grudnia 2026\nDo: Anna\nTemat: x\n\nDziś?", "Od: Jan")]
    [InlineData("Ja.\n\nVon: Jan Nowak\nGesendet: Dienstag, 29. Dezember 2026\nAn: Anna\nCc: Ewa\nBetreff: x\n\nHeute?", "Von: Jan")]
    [InlineData("Oui.\n\nDe : Jan Nowak\nEnvoyé : mardi 29 décembre 2026\nÀ : Anna\nObjet : x\n\nHier ?", "De : Jan")]
    [InlineData("Sí.\n\nDe: Jan Nowak\nEnviado el: martes\nPara: Anna\nAsunto: x\n\n¿Hoy?", "De: Jan")]
    [InlineData("Sì.\n\nDa: Jan Nowak\nInviato: martedì\nA: Anna\nOggetto: x\n\nOggi?", "Da: Jan")]
    [InlineData("Yes.\n\n*From:* Jan Nowak\n*Sent:* Tuesday\n*To:* Anna\n*Subject:* x\n\nToday?", "From:")]
    public void What_has_no_marks_goes_on_to_the_end(string text, string opens)
    {
        foreach (var mail in new[] { Plain(text), Page($"<p>{text.Replace("\n\n", "</p><p>").Replace("\n", "<br>")}</p>") })
        {
            Assert.Equal([BlockRole.Body, BlockRole.Quoted], mail.Blocks.Select(b => b.Role).Distinct());
            Assert.Equal(text.Split('\n')[0], ((TextBlock)Assert.Single(mail.Blocks, b => b.Role == BlockRole.Body)).Text);
            Assert.Contains(opens, mail.ToText());
        }
    }

    [Theory]
    [InlineData("<div>Yes.</div><br><div class=\"gmail_quote\"><div class=\"gmail_attr\">On Tue, 29 Dec 2026 at 10:00, Jan &lt;<a href=\"mailto:jan@example.com\">jan@example.com</a>&gt; wrote:<br></div><blockquote class=\"gmail_quote\">Today?</blockquote><div>Tomorrow.</div><blockquote class=\"gmail_quote\">Sure?</blockquote></div><div>Sure.</div>",
        "new: Yes. | quoted: On Tue, 29 Dec 2026 at 10:00, Jan <jan@example.com> wrote:/Today? | new: Tomorrow. | quoted: Sure? | new: Sure.")]
    [InlineData("<p>Yes.</p><div class=\"moz-cite-prefix\">On 12/29/26 10:00, Jan wrote:<br></div><blockquote type=\"cite\"><p>Today?</p></blockquote><p>Tomorrow.</p><blockquote type=cite>Sure?</blockquote><div class=\"moz-signature\">-- <br>Anna</div>",
        "new: Yes. | quoted: On 12/29/26 10:00, Jan wrote:/Today? | new: Tomorrow. | quoted: Sure? | signature: --/Anna")]
    [InlineData("<div>Yes.</div><div><br><blockquote type=\"cite\"><div>On 29 Dec 2026, at 10:00, Jan &lt;jan@example.com&gt; wrote:</div><div>Today?</div></blockquote></div>", "new: Yes. | quoted: On 29 Dec 2026, at 10:00, Jan <jan@example.com> wrote:/Today?")]
    [InlineData("<div>Yes.</div><div id=\"appendonsend\"></div><hr><div id=\"divRplyFwdMsg\"><b>Fra:</b> Jan<br><b>Sendt:</b> tirsdag<br></div><div>I dag?</div>", "new: Yes. | quoted: Fra: Jan/Sendt: tirsdag/I dag?")]
    [InlineData("<div>Yes.</div><div id=\"ms-outlook-mobile-signature\">Get <a href=\"https://aka.ms/x\">Outlook for iOS</a></div><div id=\"x_divRplyFwdMsg\">From: Jan</div>Today?", "new: Yes. | signature: Get Outlook for iOS | quoted: From: Jan/Today?")]
    [InlineData("<div>Yes.</div><div id=\"ydp1yahoo_quoted\"><div>On Tuesday Jan wrote:</div>Today?</div>", "new: Yes. | quoted: On Tuesday Jan wrote:/Today?")]
    [InlineData("<div>Yes.</div><div class=\"protonmail_signature_block\">Anna</div><div class=\"protonmail_quote\">On Tuesday Jan wrote:<blockquote>Today?</blockquote></div>", "new: Yes. | signature: Anna | quoted: On Tuesday Jan wrote:/Today?")]
    [InlineData("<div>Yes.</div>----- Original Message -----<blockquote style=\"border-left: 2px solid\"><b>From:</b> Jan<br>Today?</blockquote><div>Below.</div>", "new: Yes. | quoted: ----- Original Message -----/From: Jan/Today? | new: Below.")]
    [InlineData("Yes.<br>On 29 Dec 2026 at 10:00, Jan wrote:<br>&gt; <b>Today</b>?<br>&gt; Sure?<br>Tomorrow.", "new: Yes. | quoted: On 29 Dec 2026 at 10:00, Jan wrote:/> Today?/> Sure? | new: Tomorrow.")]
    [InlineData("<span class=\"gmail_signature_prefix\">-- </span><br><div class=\"gmail_signature\">Anna</div>", "new: --/Anna")] // nothing else was written
    [InlineData("<div class=\"gmail_signature\">Hello, this is all.</div>", "new: Hello, this is all.")] // somebody wrote in the wrong box
    [InlineData("<p>Yes.</p><span class=\"gmail_signature_prefix\">-- </span><br><div class=\"gmail_signature\">Anna<br>Example Ltd</div>", "new: Yes. | signature: --/Anna/Example Ltd")]
    [InlineData("<p>Yes.</p><blockquote class=\"\n\tgmail_quote\n\">Today?</blockquote><p>Tomorrow.</p><div class=\"\n gmail_signature\t\">Anna</div>", "new: Yes. | quoted: Today? | new: Tomorrow. | signature: Anna")]
    [InlineData("<div>Yes.<br><b class=\"protonmail_quote\">Today?<div>Or not?</b>Tomorrow.</div></div>", "new: Yes. | quoted: Today?/Or not? | new: Tomorrow.")]
    public void Marks_of_pages(string html, string parts) => Assert.Equal(parts, Parts(Page(html)));

    [Theory]
    // Nobody is answered.
    [InlineData("Try this:\n> SELECT 1\n> GO\nGood luck", "Hello")]
    // The mail begins like a memo, and a journey has a start and an end.
    [InlineData("From: Anna\nTo: all\nDate: 29 December\nSubject: keys\n\nPlease bring them back.", "Keys")]
    [InlineData("Hi,\n\nFrom: Warsaw\nTo: Paris\nDate: 5 May 2026\n\nSee you there", "Re: journey")]
    // Words that only look like the line above an older mail.
    [InlineData("As I wrote:\n\nwe should meet.", "Re: x")]
    [InlineData("On 5 May Jan wrote:\n\nnothing new, so I go on.", "Re: x")]
    // Somebody tells what another wrote, or a form on a web site sends what was filled in.
    [InlineData("On 29 December 2026 at 10:15 the auditor wrote:\n\n\"The numbers are wrong.\"\n\nPlease answer him by Friday.\nAnna", "Audit")]
    [InlineData("Am 29.12.2026 um 10:15 schrieb der Kunde:\n\nDie Ware ist defekt.\n\nBitte antworte ihm bis Freitag.", "Reklamation")]
    [InlineData("There is a new message from your web site.\n\nFrom: Jan Nowak\nTo: Sales\nSubject: Chairs\n\nPlease send me an offer for 20 chairs by Friday.", "New message")]
    [InlineData("A new message.\n__________\nFrom: Jan Nowak\nTo: Sales\nSubject: Chairs\n\nPlease send me an offer.", "New message")]
    // What was sent, and not from which telephone.
    [InlineData("The contract is on its way.\nSent via DHL, tracking number 4711.", "Re: x")]
    [InlineData("Hello Jan,\nSent with the courier today, three boxes.", "Boxes")]
    [InlineData("Hello Jan,\nSent via mail.", "Re: x")]
    [InlineData("Guten Tag,\nVon meinem Konto wurden heute 500 EUR abgebucht.", "Konto")]
    [InlineData("Hallo Jan,\nOutlook für 2027: Umsatz plus 5 Prozent.", "Zahlen")]
    [InlineData("Dzień dobry,\nWysłane przez kuriera dziś o 10, numer 4711.", "Paczka")]
    [InlineData("Yes.\nSent from my phone, so in short: we take the offer.", "Re: x")]
    [InlineData("Yes.\nSent from my iPhone\nPay 500 EUR by Friday", "Re: x")]
    [InlineData("你好\n发自我的内心，谢谢你", "Re: x")]
    // The whole mail.
    [InlineData("Sent from my iPhone", "Re: x")]
    [InlineData("Von meinem Konto wurden heute 500 EUR abgebucht.", "Konto")]
    // Two hyphens or a dash alone are drawn by people too.
    [InlineData("Agreed.\n--\nBut only if you pay 500 EUR by Friday, or we cancel the order.\nAnna", "Re: x")]
    [InlineData("Agreed.\n—\nOne condition: you pay 500 EUR by Friday.\nAnna", "Re: x")]
    [InlineData("Agreed.\n--\nBut pay by Friday\nAnna", "Re: x")]
    // More than a hundred, and no mark.
    [InlineData(">100 pieces can be delivered within two weeks.", "Re: x")]
    // The program diff.
    [InlineData("The change:\n3c3\n< old\n---\n> new\nDone", "Re: patch")]
    // A sign that a mailbox put in front of a word.
    [InlineData("I see.\n>From here it goes on.\nBye", "Re: x")]
    // Words in bold or behind two hyphens, and no line that parts two mails.
    [InlineData("**Original message had the wrong total**\nThe right amount is 500 EUR.", "Correction")]
    [InlineData("-- Forwarded mail from vendors must be approved.\nPlease start on Monday.", "Re: x")]
    // An hour, or the number of a version, and no day.
    [InlineData("At 14:00 today, the customer wrote:\nThe payment failed twice.\n\nCan you look at it?", "Re: ticket")]
    [InlineData("On v1.20 (build 45), Jan wrote:\nIt is broken.\n\nPlease wait.", "Re: release")]
    // More of what diff writes, and more than one number behind the sign.
    [InlineData("The change:\n3c3,5\n< old\n---\n> new\n> newer\n> newest\nDone", "Re: patch")]
    [InlineData("The discounts:\n>100 units: 5%\n>500 units: 10%\n>900 units: 12%\nBye", "Re: prices")]
    // A line of hyphens over a long text is no signature.
    [InlineData("One\n--\nThis is a long line that somebody wrote below a line, so that the two parts of the mail stand apart, and it says that the meeting is moved to Friday at nine, because the room is taken on Thursday by the people of the third floor, who asked for it in March, and nobody told us so until this morning, when the doors were found closed and the lights were out in the whole building and there was no one who could have opened them for us before noon, which is why everybody went home again and nothing was decided about the new contract, the parking places, the kitchen, the bicycles in the yard or the plants on the stairs; so please come on Friday, bring the papers with you, tell your neighbours about it, and answer this mail when you cannot be there, so that we know how many chairs we have to carry up from the cellar and how much coffee has to be made.", "Re: x")]
    public void What_is_not_sure_stays_the_text_of_the_sender(string text, string subject)
    {
        Assert.All(Plain(text, subject).Blocks, b => Assert.Equal(BlockRole.Body, b.Role));
        Assert.All(Page(text.Replace("<", "&lt;").Replace("\n", "<br>"), subject).Blocks, b => Assert.Equal(BlockRole.Body, b.Role));
    }

    [Theory]
    [InlineData("A: Yes, on Friday.\nWe have 500 units.\nBob")]
    [InlineData("Priority: high\nBob")]
    [InlineData("Re: your note\nI agree.")]
    [InlineData("From: Warsaw")]
    [InlineData("Do: confirm")]
    public void An_answer_that_begins_like_the_names_above_an_older_mail_is_new(string answer)
    {
        const string head = "From: Jan Nowak <jan@example.com>\nSent: Tuesday, 29 December 2026\nTo: Bob\nSubject: x", old = "When?";
        var expected = $"new: {answer.Replace('\n', '/')} | quoted: {head.Replace('\n', '/')}/{old}";
        Assert.Equal(expected, Parts(Plain($"{answer}\n\n{head}\n\n{old}")));
        Assert.Equal(expected, Parts(Plain($"{answer}\n{head}\n\n{old}")));
        Assert.Equal(expected, Parts(Page($"<p>{answer.Replace("\n", "<br>")}</p><p>{head.Replace("<", "&lt;").Replace("\n", "<br>")}</p><p>{old}</p>")));
    }

    [Theory]
    [InlineData("Send time: Tuesday, 29 December 2026")]
    [InlineData("Went out on: Tuesday\nDate: 29 December 2026")]
    public void Names_and_dates_in_paragraphs_of_their_own_belong_together(string sent)
    {
        var lines = $"From: Jan Nowak\n{sent}\nTo: Bob\nSubject: x\nWhen?".Split('\n');
        Assert.Equal($"new: Yes. | quoted: {string.Join('/', lines)}", Parts(Page($"<div>Yes.</div>{string.Concat(lines.Select(l => $"<div>{l}</div>"))}")));
    }

    [Fact]
    public void A_name_is_known_without_its_accents() =>
        Assert.Equal("new: Yes. | signature: --/André Łuczak/a.l@example.com", Parts(Read("From: Andre Luczak <a.l@example.com>\nSubject: x\nContent-Type: text/plain; charset=utf-8\n\nYes.\n--\nAndré Łuczak\na.l@example.com")));

    [Fact]
    public void An_answer_between_the_line_above_and_the_box_is_new()
    {
        const string wrote = "On Tue, 29 Dec 2026 at 10:00, Jan &lt;jan@example.com&gt; wrote:", seen = "On Tue, 29 Dec 2026 at 10:00, Jan <jan@example.com> wrote:";
        foreach (var box in new[] { "<blockquote>", "<blockquote type=cite>" })
            Assert.Equal($"quoted: {seen} | new: My answers are below. | quoted: When? | new: On Friday.", Parts(Page($"<p>{wrote}</p><p>My answers are below.</p>{box}<p>When?</p></blockquote><p>On Friday.</p>")));
        // A box of the sender's own, after one that a mail program marked, and in a mail that answers nothing.
        Assert.Equal($"quoted: {seen}/Which? | new: This one:/We pay on Friday.", Parts(Page($"<p>{wrote}</p><blockquote type=cite><p>Which?</p></blockquote><p>This one:</p><blockquote><p>We pay on Friday.</p></blockquote>")));
        Assert.Equal("quoted: Jan wrote:/We pay on Friday. | new: The rule now:/Nobody pays.", Parts(Page("<p>Jan wrote:</p><blockquote><p>We pay on Friday.</p></blockquote><p>The rule now:</p><blockquote><p>Nobody pays.</p></blockquote>", "Payments")));
    }

    [Fact]
    public void A_forwarded_mail_that_begins_with_a_quotation_goes_on_after_it()
    {
        const string head = "---------- Forwarded message ---------\nFrom: Jan <jan@example.com>\nDate: Tue, 29 Dec 2026\nSubject: x\nTo: Bob <bob@example.com>";
        Assert.Equal($"new: See below. | forwarded: {head.Replace('\n', '/')}/> Less?/Yes, less.", Parts(Plain($"See below.\n\n{head}\n\n> Less?\nYes, less.", "Fwd: x")));
        Assert.Equal($"new: See below. | forwarded: {head.Replace('\n', '/')}/Less?/Yes, less.", Parts(Page($"<p>See below.</p><p>{head.Replace("<", "&lt;").Replace("\n", "<br>")}</p><blockquote><p>Less?</p></blockquote><p>Yes, less.</p>", "Fwd: x")));
    }

    [Fact]
    public void A_table_or_a_sentence_under_the_name_is_no_signature()
    {
        var rows = string.Concat(Enumerable.Range(1, 60).Select(i => $"<tr><td>Item number {i}</td><td>{i * 100} EUR and nothing more</td></tr>"));
        Assert.All(Read($"From: Anna Nowak <a.n@example.com>\nSubject: x\nContent-Type: text/html\n\n<p>The budget:</p><p>--</p><p>Anna Nowak</p><table>{rows}</table>").Blocks, b => Assert.Equal(BlockRole.Body, b.Role));
        Assert.All(Page($"<p>The budget:</p><div class=\"gmail_signature\"><table>{rows}</table></div>").Blocks, b => Assert.Equal(BlockRole.Body, b.Role));
        Assert.Equal("new: Yes. | signature: Anna Nowak\tExample Ltd", Parts(Page("<p>Yes.</p><div class=\"gmail_signature\"><table><tr><td>Anna Nowak</td><td>Example Ltd</td></tr></table></div>")));
        foreach (var line in new[] { "The due date is Friday", "The finance report is late", "Finance needs 500 EUR", "Anna's Q4 budget" })
            Assert.All(Read($"From: The Finance Team Anna <finance@example.com>\nSubject: x\n\nPlease pay.\n--\n{line}\nAmount: 500 EUR").Blocks, b => Assert.Equal(BlockRole.Body, b.Role));
    }

    [Theory]
    [InlineData("On 5 January at 10 works for me.", "On Tue, 29 Dec 2026 at 10:00, Jan Nowak <jan@example.com> wrote:")]
    [InlineData("At 10:00 is fine.\nRegards\nAnna", "On Tue, 29 Dec 2026 at 10:00, Jan Nowak <jan@example.com> wrote:")]
    [InlineData("At 10:00 is fine\nAnna", "Jan Nowak <jan@example.com> wrote on 29 Dec 2026:")]
    [InlineData("On 29 December 2026 it is.\nRegards\nAnna", "Jan Nowak wrote:")]
    [InlineData("Am 5. Januar passt es mir gut.", "Am Di., 29. Dez. 2026 um 10:00 Uhr schrieb Jan Nowak <jan@example.com>:")]
    [InlineData("W dniu 5 stycznia mogę przyjechać.", "W dniu 29.12.2026 o 10:00, Jan Nowak pisze:")]
    public void An_answer_that_begins_like_the_line_above_an_older_mail_is_new(string answer, string wrote)
    {
        var expected = $"new: {answer.Replace("\n", "/")} | quoted: {wrote}/> When?";
        Assert.Equal(expected, Parts(Plain($"{answer}\n\n{wrote}\n> When?")));
        Assert.Equal(expected, Parts(Plain($"{answer}\n{wrote}\n> When?")));
        static string Html(string text) => text.Replace("<", "&lt;");
        foreach (var between in new[] { "<br>", "<br><br>", "</div><div>", "</div><br><div>" })
            Assert.Equal(expected.Replace("> When", "When"), Parts(Page($"<div>{Html(answer).Replace("\n", between == "<br><br>" ? "<br>" : between)}{between}{Html(wrote)}</div><blockquote type=cite>When?</blockquote>")));
        Assert.Equal(expected.Replace("> When", "When"), Parts(Page($"<div>{Html(answer).Replace("\n", "</div><div>")}</div><br><div class=\"gmail_quote\"><div class=\"gmail_attr\">{Html(wrote)}<br></div><blockquote class=\"gmail_quote\">When?</blockquote></div>")));
    }

    [Fact]
    public void A_line_folded_twice_is_still_one()
    {
        const string wrote = "On Tue, 29 Dec 2026 at 10:00:00 +0100,\nJan Nowak from the Example Company\n<jan@example.com> wrote:";
        Assert.Equal($"new: Yes. | quoted: {wrote.Replace('\n', '/')}/> When?", Parts(Plain($"Yes.\n\n{wrote}\n> When?")));
    }

    [Fact]
    public void What_stands_below_the_marks_of_a_second_older_mail_is_new()
    {
        const string first = "On 29 Dec 2026 at 10:00, Jan <jan@example.com> wrote:", second = "On 28 Dec 2026 at 9:00, Ewa <ewa@example.com> wrote:";
        Assert.Equal($"new: Yes. | quoted: {first}/When?/{second}/> Who? | new: Tomorrow.", Parts(Plain($"Yes.\n\n{first}\n\nWhen?\n\n{second}\n> Who?\n\nTomorrow.")));
        Assert.Equal($"new: Yes. | quoted: {first}/When?/{second}/Who? | new: Tomorrow.", Parts(Page($"<p>Yes.</p><p>{first.Replace("<", "&lt;")}</p><p>When?</p><p>{second.Replace("<", "&lt;")}</p><blockquote type=cite>Who?</blockquote><p>Tomorrow.</p>")));
    }

    [Theory]
    [InlineData("Sent from my iPhone")]
    [InlineData("Sent from my iPhone 15 Pro")]
    [InlineData("Sent from my BlackBerry 10 smartphone on the Verizon Wireless 4G LTE network.")]
    [InlineData("Sent from Mail for Windows 10")]
    [InlineData("Sent from Yahoo Mail on Android")]
    [InlineData("Sent with Proton Mail secure email.")]
    [InlineData("Get Outlook for iOS<https://aka.ms/x>")]
    [InlineData("Von meinem iPhone gesendet")]
    [InlineData("Diese Nachricht wurde von meinem Android-Gerät mit K-9 Mail gesendet.")]
    [InlineData("Wysłane z iPhone'a")]
    [InlineData("Envoyé de mon iPhone")]
    [InlineData("Enviado desde mi Samsung Galaxy S21")]
    [InlineData("Inviato da iPhone")]
    [InlineData("Отправлено с iPhone")]
    [InlineData("iPhoneから送信")]
    [InlineData("发自我的 iPhone")]
    public void What_a_telephone_writes_is_a_signature(string line) => Assert.Equal($"new: Yes. | signature: {line} | quoted: > When?", Parts(Plain($"Yes.\n\n{line}\n\n> When?")));

    [Fact]
    public void A_dash_opens_a_signature_when_the_name_of_the_sender_follows()
    {
        foreach (var dash in new[] { "--", "—" })
        {
            Assert.Equal($"new: Yes. | signature: {dash}/Anna Nowak/Example Ltd", Parts(Read($"From: Anna Nowak <a.n@example.com>\nSubject: x\n\nYes.\n--\nAnna Nowak\nExample Ltd".Replace("\n--", "\n" + dash).Replace("Subject: x\n", "Subject: x\nContent-Type: text/plain; charset=utf-8\n"))));
            Assert.All(Read($"From: Anna Nowak <a.n@example.com>\nSubject: x\nContent-Type: text/plain; charset=utf-8\n\nYes.\n{dash}\nOne condition: you pay by Friday.\nAnna").Blocks, b => Assert.Equal(BlockRole.Body, b.Role));
            Assert.All(Read($"From: Anna Nowak <a.n@example.com>\nSubject: x\nContent-Type: text/plain; charset=utf-8\n\nYes.\n{dash}\nAnna pays 500 EUR by Friday.").Blocks, b => Assert.Equal(BlockRole.Body, b.Role));
        }
    }

    [Fact]
    public void A_mark_of_an_older_mail_on_a_page_needs_more_than_one_line()
    {
        Assert.Equal("quoted: > One/> Two | new: Yes.", Parts(Page("&gt; One<br>&gt; Two<br>Yes.")));
        Assert.Equal("new: Jan, you asked for more:/>100 pieces can be delivered within two weeks.", Parts(Page("<div>Jan, you asked for more:</div><div>&gt;100 pieces can be delivered within two weeks.</div>")));
    }

    [Theory]
    [InlineData("See below.\n\n> The price is 5.")]
    [InlineData("See below.\n\nOn 29 Dec 2026 at 10:00, Jan wrote:\n> The price is 5.")]
    [InlineData("See below.\n\n> Hello\n\nand\n\nOn 29 Dec 2026 at 10:00, Jan wrote:\n> Hello\n\nand\n\n> The price is 5.")]
    public void Whatever_is_older_in_a_mail_that_hands_one_on_stays(string text)
    {
        foreach (var mail in new[] { Plain(text, "Fwd: offer"), Page("<p>See below.</p><blockquote type=\"cite\">The price is 5.</blockquote>", "Fwd: offer"), Page("<p>See below.</p><p>On 29 Dec 2026 at 10:00, Jan wrote:</p><blockquote>The price is 5.</blockquote>", "Fwd: offer") })
        {
            Assert.Contains("The price is 5.", mail.ToText(new() { QuotedMails = false, Signatures = false }));
            Assert.Equal([BlockRole.Body, BlockRole.Forwarded], mail.Blocks.Select(b => b.Role).Distinct());
        }
    }

    [Fact]
    public void Boxes_that_hold_something_else_stay_the_text_of_the_sender()
    {
        Assert.Equal("new: Hi Jan,/Yes, Friday works for us./Anna", Parts(Page("<p>Hi Jan,</p><div id=\"Signature\"><div>Yes, Friday works for us.</div><div>Anna</div></div>")));
        Assert.Equal("new: The book says:/Anything/I agree.", Parts(Page("<p>The book says:</p><blockquote type=\"cite\">Anything</blockquote><p>I agree.</p>", "Books")));
        Assert.Equal("new: The book says:/Anything/I agree.", Parts(Page("<p>The book says:</p><blockquote>Anything</blockquote><p>I agree.</p>")));
        // A whole mail in the box of the signature, as it comes out when one is pasted into another.
        Assert.Equal("new: Hello/The plan for spring:/We start in March.", Parts(Page("<p>Hello</p><div class=\"gmail_signature\"><p>The plan for spring:</p><p>We start in March.</p></div>")));
    }

    [Fact]
    public void An_answer_after_an_unmarked_beginning_is_new() =>
        Assert.Equal("quoted: On Tue, 29 Dec 2026 at 10:00, Jan <jan@example.com> wrote: | new: [...] | quoted: > Today? | new: Tomorrow.", Parts(Plain("On Tue, 29 Dec 2026 at 10:00, Jan <jan@example.com> wrote:\n\n[...]\n> Today?\n\nTomorrow.")));

    [Theory]
    [InlineData("See below.\n\n---------- Forwarded message ---------\nFrom: Jan <jan@example.com>\nSubject: offer\n\nThe price is 5.\n\nOn 1 Dec 2026 Ewa wrote:\n> How much?", "Fwd: offer")]
    [InlineData("See below.\n\nFrom: Jan\nSent: Tuesday\nTo: Anna\nSubject: offer\n\nThe price is 5.", "FW: offer")]
    [InlineData("See below.\n\nOd: Jan\nWysłano: wtorek\nDo: Anna\nTemat: oferta\n\nThe price is 5.", "PD: oferta")]
    [InlineData("See below.\n\nVon: Jan\nGesendet: Dienstag\nAn: Anna\nBetreff: Angebot\n\nThe price is 5.", "[list] WG: Angebot")]
    public void A_mail_that_is_handed_on_is_no_quotation(string text, string subject)
    {
        var mail = Plain(text, subject);
        Assert.Equal([BlockRole.Body, BlockRole.Forwarded], mail.Blocks.Select(b => b.Role).Distinct());
        Assert.Contains("The price is 5.", mail.ToMarkdown(new() { QuotedMails = false, Signatures = false }));
    }

    [Fact]
    public void A_forwarded_page_and_one_of_apple_mail()
    {
        Assert.Equal("new: See below. | forwarded: ---------- Forwarded message ---------/From: Jan/The price is 5. | new: Bye",
            Parts(Page("<div>See below.</div><div class=\"gmail_quote\"><div class=\"gmail_attr\">---------- Forwarded message ---------<br>From: <b>Jan</b></div><p>The price is 5.</p></div><div>Bye</div>", "Fwd: offer")));
        Assert.Equal("new: See below. | forwarded: Begin forwarded message:/From: Jan/The price is 5.",
            Parts(Page("<div>See below.</div><blockquote type=\"cite\"><div>Begin forwarded message:</div><div><b>From: </b>Jan</div><p>The price is 5.</p></blockquote>", "Fwd: offer")));
    }

    [Fact]
    public void A_frame_around_new_and_old_does_not_hide_the_border_between_them()
    {
        var mail = Page("<table><tr><td>Yes.</td><td>and no</td></tr><tr><td><blockquote type=cite>Today?</blockquote></td><td>x</td></tr></table>");
        Assert.Equal("new: Yes./and no | quoted: Today? | new: x", Parts(mail));
        Assert.IsType<Table>(Assert.Single(Page("<table><tr><td>Name</td><td>Text</td></tr><tr><td>a</td><td><blockquote>b</blockquote></td></tr></table>").Blocks));
        // A caption that goes in front of a taken apart table moves the marks.
        Assert.Equal("new: Name/Yes. | quoted: Today?", Parts(Page("<table><caption>Name</caption><tr><td>Yes.</td></tr><tr><td><blockquote type=cite>Today?</blockquote></td></tr></table>")));
    }

    [Fact]
    public void Links_and_looks_stay_where_a_block_is_cut()
    {
        var mail = Page("<b>Yes</b>, <a href=\"https://example.com/\">here</a>.<br>On 29 Dec 2026 at 10:00, <i>Jan</i> wrote:<br>&gt; <b>Today</b>?<br>&gt; Or not?");
        Assert.Equal("**Yes**, [here](https://example.com/).", mail.ToMarkdown(new() { QuotedMails = false }).TrimEnd('\n'));
        var quoted = Assert.IsType<Paragraph>(mail.Blocks[1]);
        Assert.Equal(["Jan", "Today"], quoted.Spans.Select(s => quoted.Text.Substring(s.Start, s.Length)));
    }

    [Fact]
    public void Mails_of_outlook_have_parts_too()
    {
        const string text = "Yes.\r\n\r\nFrom: Jan\r\nSent: Tuesday\r\nTo: Anna\r\nSubject: x\r\n\r\nToday?";
        Assert.Equal([BlockRole.Body, BlockRole.Quoted, BlockRole.Quoted], Strict.Read(Build(new Folder().Text(0x0037, "RE: x").Text(0x1000, text).Close(32))).Blocks.Select(b => b.Role));
        Assert.Equal(BlockRole.Forwarded, Strict.Read(Build(new Folder().Text(0x0037, "FW: x").Text(0x1000, text).Close(32))).Blocks[^1].Role);
    }

    // ---- The outputs

    private const string Whole = "Yes.\n\nOn Tue, 29 Dec 2026 at 10:00, Jan wrote:\n> Today?\n\nTomorrow.\n-- \nAnna";

    [Fact]
    public void Everything_is_written_unless_told_otherwise()
    {
        var mail = Plain(Whole);
        Assert.Equal("Yes.\nOn Tue, 29 Dec 2026 at 10:00, Jan wrote:\n> Today?\nTomorrow.\n--\nAnna\n", mail.ToText());
        Assert.Equal("Yes.\nTomorrow.\n", mail.ToText(new() { QuotedMails = false, Signatures = false }));
        Assert.Equal("Yes.\n\nTomorrow.\n", mail.ToMarkdown(new() { QuotedMails = false, Signatures = false }));
        Assert.Equal("Yes.\n\n<!-- quoted -->\n\nOn Tue, 29 Dec 2026 at 10:00, Jan wrote:\n\n\\> Today?\n\n<!-- new text -->\n\nTomorrow.\n\n<!-- signature -->\n\n\\--  \nAnna\n", mail.ToMarkdown(new() { MailMarkers = true }));
        Assert.Equal("Yes.\n", (mail with { Blocks = [mail.Blocks[0], new Picture { Role = BlockRole.Signature }] }).ToMarkdown(new() { MailMarkers = true }));
        Assert.Equal(mail.Blocks.Select(b => b.Role), Document.FromJson(mail.ToJson()).Blocks.Select(b => b.Role));
        Assert.Contains("\"role\":\"quoted\"", mail.ToJson());
        Assert.NotEmpty(mail.Locate("Today?"));
    }

    [Fact]
    public void A_chunk_never_mixes_old_and_new()
    {
        var mail = Plain(Whole);
        foreach (var options in new ChunkOptions[] { new(), new() { MinTokens = 0 }, new() { MaxTokens = 12, Overlap = 6 }, new() { MaxTokens = 5_000, MinTokens = 2_000 } })
        {
            var chunks = mail.Chunks(options);
            Assert.Equal([BlockRole.Body, BlockRole.Quoted, BlockRole.Body, BlockRole.Signature], chunks.Select(c => c.Role).Aggregate(new List<BlockRole>(), (l, r) => { if (l.Count == 0 || l[^1] != r) l.Add(r); return l; }));
            Assert.All(chunks, c => Assert.All(mail.Blocks.Skip(c.FirstBlock).Take(c.LastBlock - c.FirstBlock + 1), b => Assert.Equal(c.Role, b.Role)));
        }
        Assert.Equal(["Yes.\n\nTomorrow."], mail.Chunks(new() { Markdown = new() { QuotedMails = false, Signatures = false } }).Select(c => c.Text));
        // A heading of the new text is not above the old one.
        var headed = Page("<h1>Plan</h1><p>Yes.</p><blockquote type=cite>Today?</blockquote>").Chunks();
        Assert.Equal(["# Plan\n\nYes.", "Today?"], headed.Select(c => c.Text));
        Assert.Empty(headed[1].Headings);
        // Below the quotation the new text goes on under its heading, and one of the older mail stays there.
        var between = Page("<h1>Plan</h1><p>Yes.</p><blockquote type=cite><h1>Old</h1><p>Today?</p></blockquote><p>Tomorrow.</p>").Chunks();
        Assert.Equal([["Plan"], ["Old"], ["Plan"]], between.Select(c => c.Headings));
    }

    [Fact]
    public void A_pipeline_may_leave_them_out()
    {
        var mail = Plain(Whole);
        Assert.Equal([null, "quoted", "quoted", null, "signature"], SkanDocumentReader.Convert(mail, "m").Sections[0].Elements.Select(e => e.Metadata.TryGetValue("role", out var role) ? role : null));
        Assert.Equal(["Yes.", "Tomorrow."], SkanDocumentReader.Convert(mail, "m", new() { QuotedMails = false, Signatures = false }).Sections[0].Elements.Select(e => e.Text));
    }

    // ---- Mails that nobody should send

    public static TheoryData<string> Hostile =>
    [
        "marks", "marks and answers", "deep marks", "attributions", "attributions without marks", "folded attributions", "labels", "heads", "heads of one mail", "separators", "rules", "dashes", "devices", "one paragraph", "addresses", "gaps",
        "boxes", "boxes in boxes", "boxes side by side", "signatures", "signatures in tables", "captions", "names of classes", "bold marks", "set in", "many wrote and one mark", "telephones", "names",
    ];

    [Theory, MemberData(nameof(Hostile))]
    public void Looking_for_parts_ends_quickly(string name)
    {
        static string Times(string piece, int times) => new StringBuilder(piece.Length * times).Insert(0, piece, times).ToString();
        var mail = name switch
        {
            "marks" => Times("> x\n", 1_000_000),
            "marks and answers" => Times("> x\ny\n", 500_000),
            "deep marks" => Times(Times(">", 60) + " x\n", 100_000),
            "attributions" => Times("On 29 Dec 2026 at 10:00, Jan wrote:\n> x\n", 200_000),
            "attributions without marks" => Times("On 5 May Jan wrote:\n", 500_000),
            "folded attributions" => Times("On 29 Dec 2026\n", 700_000),
            "labels" => Times("From: a\n", 1_000_000),
            "heads" => Times("From: a\nTo: b\nx\n", 500_000),
            "heads of one mail" => "x\n" + Times("From: a\nSent: b\nTo: c\nSubject: d\n\ny\n", 200_000),
            "separators" => Times("-----Original Message\n", 500_000),
            "rules" => Times("__________\n", 700_000),
            "dashes" => Times("-- \n", 1_000_000),
            "devices" => Times("Sent from my x\n\n", 500_000),
            "one paragraph" => "On 29 Dec 2026 " + Times("wrote ", 1_500_000) + ":",
            "addresses" => Times("<a@b\n> wrote:\n", 500_000),
            "gaps" => Times("x" + Times("    On 5 May wrote:", 90) + "\n", 5_000),
            "boxes" => Times("<blockquote type=cite>", 100_000) + "x",
            "boxes in boxes" => Times("<blockquote>x<div class=gmail_quote>y", 200_000),
            "boxes side by side" => Times("<blockquote type=cite>x</blockquote>y", 200_000),
            "signatures" => Times("x<div class=gmail_signature>y</div>", 200_000),
            "signatures in tables" => Times("<table><tr><td>", 400) + Times("<div class=gmail_signature>y</div>", 100_000) + Times("</table>", 400),
            "captions" => Times("<table><caption>a</caption><tr><td><div class=gmail_signature>x</div>", 200) + Times("<div class=gmail_signature>y</div>", 100_000) + Times("</table>", 200),
            "names of classes" => $"<div class=\"{Times("x_", 2_000_000)}\">x<div class=\"{Times("gmail ", 1_000_000)}\">y",
            "many wrote and one mark" => Times("On 29 Dec 2026 at 10:00, Jan wrote:\nx\n", 200_000) + "> y\nz\n",
            "telephones" => Times("Sent from my iPhone 5 on the new Samsung Galaxy app for Windows\n\n", 300_000),
            "names" => Times("--\nx xx jan\n", 300_000),
            "bold marks" => Times("&gt; <b>x</b><br>y<br>", 200_000),
            _ => "On 29 Dec 2026 at 10:00, Jan wrote:" + Times("<blockquote>x</blockquote>y", 200_000),
        };
        var clock = Stopwatch.StartNew();
        var result = Document.Read(Encoding.ASCII.GetBytes($"Subject: Re: x\nFrom: {Times("xxx ", 50)}\nContent-Type: text/{(mail.Contains("</") || mail.Contains("<blockquote") || mail.Contains("<div") ? "html" : "plain")}\n\n{mail}"), Named);
        var read = clock.ElapsedMilliseconds;
        if (result is ReadResult.Done { Document: var document }) document.ToMarkdown(new() { MailMarkers = true });
        TestContext.Current.SendDiagnosticMessage($"{name}: {read} ms, with Markdown {clock.ElapsedMilliseconds} ms, {(result is ReadResult.Done done ? done.Document.Blocks.Count + " blocks" : result)}");
        Assert.True(clock.Elapsed < Patience.Seconds(30), $"{name} took {clock.Elapsed}");
    }

    [Fact]
    public void Broken_mails_lose_nothing()
    {
        string[] pieces = ["> a", ">", "On 29 Dec 2026 at 10:00, Jan wrote:", "<jan@example.com> wrote:", "b", "", "-- ", "--", "-----Original Message-----", "From: Jan", "Sent: x", "To: y", "Subject: z", "____________", ">From c", "Sent from my iPhone", "d    On 5 May 2026 10:00 Jan wrote:"];
        string[] tags = ["<blockquote type=cite>", "</blockquote>", "<blockquote>", "<div class=gmail_quote>", "</div>", "<div id=divRplyFwdMsg>", "<div class=gmail_signature>", "<table><tr><td>", "<td>", "</table>", "<caption>", "<br>", "<p>", "<pre>", "</pre>", "<li>", "<h1>"];
        var random = new Random(5);
        for (var i = 0; i < 6_000; i++)
        {
            var html = i % 2 == 1;
            var lines = Enumerable.Range(0, random.Next(1, 30)).Select(_ => html && random.Next(2) == 0 ? tags[random.Next(tags.Length)] : pieces[random.Next(pieces.Length)] is var line && html ? line.Replace("<", "&lt;") + "<br>" : line).ToArray();
            string Letters(string subject)
            {
                var mail = html ? Page(string.Join("\n", lines), subject) : Plain(string.Join("\n", lines), subject);
                Assert.All(mail.Chunks(new() { MaxTokens = 20 }), c => Assert.True(c.Role == mail.Blocks[c.FirstBlock].Role && c.Role == mail.Blocks[c.LastBlock].Role));
                return string.Concat(mail.ToText().Where(c => !char.IsWhiteSpace(c)));
            }
            // With and without an answer the same letters come out, whatever they are taken for.
            var (one, two) = (Letters("Re: x"), Letters("x"));
            if (!html) Assert.Equal(one, two);
            if (!html) Assert.Equal(string.Concat(string.Concat(lines).Where(char.IsLetter)), string.Concat(one.Where(char.IsLetter)));
        }
    }
}
