using System.Collections.Frozen;

namespace Skan.Mail;

/// <summary>What a line in the block of names and dates above an older mail is about.</summary>
internal enum MailLabel : byte { None, From, Date, To, Subject, Other }

/// <summary>What mail programs write around older mails, in the languages they speak. Each line is looked at once, from its ends or through a table, whatever stands in it.</summary>
internal static class MailWords
{
    public const int LongestLine = 400;
    private const int LongestLabel = 24, LongestSeparator = 120, LongestDevice = 100;

    // "Wrote", at the end of a line such as "On … Anna wrote:". Longer forms first: the first that fits is taken.
    private static readonly string[] WroteWords =
    [
        "wrote", "writes", "pisze", "napisał(a)", "napisał/a", "napisał/(a)", "napisała", "napisał", "schrieb", "geschrieben", "a écrit", "escribió", "ha escrito", "ha scritto", "scrive", "escreveu", "schreef", "het volgende geschreven", "skrev",
        "napsal(a)", "napsala", "napsal", "napísal(a)", "napísala", "napísal", "kirjoitti", "a scris", "írta", "yazdı", "έγραψε", "đã viết", "написал(а)", "написала", "написал", "пишет", "писал(а)", "писал", "написав", "пише", "写道", "寫道", "のメール", "書きました", "작성",
    ];

    private static readonly string[] Opens = ["On ", "At ", "In article ", "W dniu ", "Dnia ", "Am ", "Le ", "El ", "Il ", "Op ", "Den ", "Em ", "No dia ", "Dne ", "Dňa ", "În ", "Pe ", "Στις ", "Vào ", "Quoting ", "Zitat von ", "Cytowanie ", "Citát ", "Quoted from ", "\"On ", "Mensaje citado por ", "Selon ", "Citando "];

    private static readonly FrozenDictionary<string, MailLabel> Labels = Table(
        (MailLabel.From, "From|Von|Od|De|Da|Van|Från|Fra|Lähettäjä|Kimden|Gönderen|От|От кого|Від|Feladó|Odesílatel|Odosielateľ|Από|发件人|發件人|寄件者|差出人|보낸 사람|보낸사람|Expéditeur|Remitente|Mittente"),
        (MailLabel.Date, "Sent|Send time|Sent time|Date|Gesendet|Gesendet am|Datum|Wysłano|Wysłane|Data|Data wysłania|Envoyé|Envoyé le|Date d'envoi|Enviado|Enviado el|Enviada em|Enviado em|Fecha|Inviato|Data invio|Verzonden|Skickat|Sendt|Dato|Lähetetty|Päivämäärä|Gönderildi|Gönderme Tarihi|Tarih|Отправлено|Дата|Відправлено|Elküldve|Dátum|Odesláno|Odoslané|Trimis|Ημερομηνία|发送时间|發送時間|寄件日期|日期|时间|送信日時|日時|日付|보낸 날짜|날짜|Sent at|Date Sent"),
        (MailLabel.To, "To|An|Do|À|A|Para|Aan|Till|Til|Vastaanottaja|Kime|Alıcı|Кому|Címzett|Komu|Pro|Către|Προς|收件人|收件者|宛先|받는 사람|받는사람|Destinataire|Destinatario|Adresat"),
        (MailLabel.Subject, "Subject|Betreff|Temat|Objet|Sujet|Asunto|Oggetto|Onderwerp|Ämne|Emne|Aihe|Konu|Тема|Předmět|Predmet|Tárgy|Assunto|Subiect|Θέμα|主题|主題|主旨|件名|제목|Re"),
        (MailLabel.Other, "Reply-To|Antwort an|Répondre à|Odpowiedz do|Responder a|Cc|Bcc|DW|UDW|Kopia|Kopie|Copie|Copia|CC|Копия|Másolat|抄送|副本|참조|Attachments|Anlagen|Załączniki|Pièces jointes|Importance|Priority|Priorität|Wichtigkeit|Ważność|Reply To|Organization|Newsgroups|Message-ID|List-Id|Resent-From|Resent-To|Resent-Date|Posted At|Posted To|Conversation|Categories"));

    private static readonly FrozenDictionary<string, MailLabel>.AlternateLookup<ReadOnlySpan<char>> LabelOf = Labels.GetAlternateLookup<ReadOnlySpan<char>>();

    private static readonly string[] Original =
    [
        "original message", "original-message", "original appointment", "original mail", "reply message", "ursprüngliche nachricht", "ursprüngliche mail", "originalnachricht", "original-nachricht", "original nachricht", "originalmail", "wiadomość oryginalna",
        "oryginalna wiadomość", "treść oryginalnej wiadomości", "message d'origine", "message d’origine", "message original", "message initial", "e-mail d'origine", "mensaje original", "mensagem original", "messaggio originale", "messaggio originario",
        "oorspronkelijk bericht", "origineel bericht", "ursprungligt meddelande", "originalmeddelande", "originalt meddelande", "oprindelig meddelelse", "original meddelelse", "opprinnelig melding", "alkuperäinen viesti", "исходное сообщение", "оригінальне повідомлення",
        "původní zpráva", "původní e-mail", "pôvodná správa", "eredeti üzenet", "orijinal mesaj", "özgün ileti", "mesaj original", "αρχικό μήνυμα", "原始邮件", "原始郵件", "元のメッセージ", "원본 메시지", "원본 메일",
    ];

    private static readonly string[] Forwarded =
    [
        "forwarded message", "forwarded by", "forwarded mail", "forward message", "weitergeleitete nachricht", "weitergeleitet von", "przekazana wiadomość", "wiadomość przekazana", "treść przekazanej wiadomości", "przekazane przez", "message transféré", "message transmis",
        "transféré par", "mensaje reenviado", "reenviado por", "mensagem encaminhada", "mensagem reencaminhada", "messaggio inoltrato", "inoltrato da", "doorgestuurd bericht", "vidarebefordrat meddelande", "vidarebefordrat brev", "videresendt", "välitetty viesti",
        "пересылаемое сообщение", "пересланное сообщение", "перенаправленное сообщение", "переслане повідомлення", "přeposlaná zpráva", "preposlaná správa", "továbbított üzenet", "iletilen mesaj", "mesaj redirecționat", "转发的邮件", "轉寄郵件", "转发邮件", "転送メッセージ", "전달된 메시지",
    ];

    // Apple Mail writes these without lines around them.
    private static readonly string[] Begins =
    [
        "Begin forwarded message:", "Anfang der weitergeleiteten Nachricht:", "Początek przekazywanej wiadomości:", "Début du message réexpédié :", "Début du message transféré :", "Inizio messaggio inoltrato:", "Inicio del mensaje reenviado:",
        "Início da mensagem reencaminhada:", "Início da mensagem encaminhada:", "Begin doorgestuurd bericht:", "Vidarebefordrat brev:", "Start på videresendt besked:", "Videresendt melding:", "Начало переадресованного сообщения:", "Začátek přeposlané zprávy:",
    ];

    // How programs begin the line they write under a mail by themselves. What follows has to name a device or a program, for people send things too: "Sent via DHL".
    private static readonly string[] Sent =
    [
        "Sent from ", "Sent via ", "Sent with ", "Get Outlook for ", "Von meinem ", "Von meiner ", "Gesendet von ", "Gesendet mit ", "Diese Nachricht wurde von meinem ", "Diese Nachricht wurde mit ", "Holen Sie sich Outlook für ", "Outlook für ",
        "Wysłane z ", "Wysłano z ", "Wysłane przez ", "Pobierz aplikację Outlook dla ", "Pobierz program Outlook dla ", "Envoyé de ", "Envoyé depuis ", "Envoyé à partir de ", "Obtenir Outlook pour ", "Télécharger Outlook pour ", "Enviado desde ", "Enviado do ", "Enviado de ",
        "Obtener Outlook para ", "Obter o Outlook para ", "Inviato da ", "Inviato dal ", "Scarica Outlook per ", "Verzonden vanaf ", "Verzonden met ", "Verstuurd vanaf ", "Outlook voor ", "Skickat från ", "Sendt fra ", "Hämta Outlook för ", "Hent Outlook til ", "Lähetetty ",
        "Отправлено с ", "Отправлено из ", "Надіслано з ", "Odesláno z ", "Odoslané z ", "Elküldve az ",
    ];

    // Whole lines in languages that put the device first or do not part words.
    private static readonly string[] SentWhole = ["iPhone'umdan gönderildi", "iPad'imden gönderildi", "iPhoneから送信", "iPadから送信", "发自我的iPhone", "发自我的 iPhone", "发自我的iPad", "发自我的 iPad", "從我的 iPhone 傳送", "從我的iPhone傳送", "從我的 iPad 傳送", "나의 iPhone에서 보냄", "나의 iPad에서 보냄"];

    private static readonly FrozenSet<string> Devices = Words(
        "iphone ipad ipod ios ipados mac macbook imac android samsung galaxy huawei xiaomi redmi oneplus motorola moto nokia lumia htc sony xperia pixel blackberry honor oppo realme windows"
        + " outlook gmail yahoo thunderbird proton protonmail airmail superhuman mailbird bluemail boxer gmx aol tutanota tuta fairmail yandex k"
        + " phone smartphone cellphone mobile tablet device handy gerät mobilgerät telefon mobiltelefon telefonu smartfona smartfonu tabletu urządzenia portable téléphone mobil móvil celular teléfono dispositivo telefono cellulare smartphonu mobiel telefoon apparaat"
        + " enhet enhed iphonesta iphonestani ipadista puhelimesta laitteesta телефона смартфона айфона устройства пристрою телефону telefónu zariadenia zařízení készülékemről iphoneomról iphone-omról");

    private static readonly FrozenSet<string> Beside = Words(
        "the a an my mail email e app application apps for from on with via using and all new secure client desktop wireless version lte 4g 5g apple google microsoft verizon at t att sprint vodafone orange telekom network web workspace one plus pro max mini ultra se lite note edge fold flip air sm"
        + " von meinem meiner mein mit der die das dem dem für gesendet geschickt verschickt sicherer mojego mojej programu aplikacji poczta poczty dla systemu systemem mon ma de du le la l pour avec un une appareil mi el desde para con un meu o do da il mio dal per posta"
        + " mijn voor een min för från fra til мой моего моей почта почты приложения для мого mého pro môjho pre az én");

    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> IsKnown = Devices.GetAlternateLookup<ReadOnlySpan<char>>(), IsBeside = Beside.GetAlternateLookup<ReadOnlySpan<char>>();

    private static readonly string[] Answers = ["re", "aw", "odp", "sv", "antw", "ref", "rif", "r", "ynt", "ответ", "vá", "bls", "回复", "回覆", "答复"];
    private static readonly string[] Forwards = ["fw", "fwd", "wg", "pd", "tr", "rv", "enc", "i", "vb", "vl", "doorst", "ilt", "пер", "转发", "轉寄", "転送"];

    /// <summary>Whether the subject says that the mail answers another or hands it on: "Re: …" and "Fwd: …" in many languages. The first word counts, being the last thing that was done.</summary>
    public static (bool Answers, bool Forwards) OfSubject(string? subject)
    {
        var text = subject.AsSpan()[..Math.Min(subject?.Length ?? 0, 300)].TrimStart();
        for (var i = 0; i < 4 && text.StartsWith("[") && text.IndexOf(']') is > 0 and var end; i++) text = text[(end + 1)..].TrimStart(); // the name of a mailing list
        var colon = text.IndexOfAny(':', '：');
        if (colon is <= 0 or > 12) return default;
        var word = text[..colon].TrimEnd();
        if (word.IndexOfAny('[', '(') is > 0 and var count) word = word[..count]; // Re[2]:
        foreach (var known in Answers) if (word.Equals(known, StringComparison.OrdinalIgnoreCase)) return (true, false);
        foreach (var known in Forwards) if (word.Equals(known, StringComparison.OrdinalIgnoreCase)) return (false, true);
        return default;
    }

    /// <summary>What a line such as "From: Anna" is about, and what it says.</summary>
    public static MailLabel Label(ReadOnlySpan<char> line, out ReadOnlySpan<char> value)
    {
        value = default;
        line = line.TrimStart("* \u00A0\t|");
        var colon = line[..Math.Min(line.Length, LongestLabel)].IndexOfAny(':', '：');
        if (colon <= 0 || !LabelOf.TryGetValue(line[..colon].TrimEnd("* \u00A0"), out var label)) return MailLabel.None;
        value = line[(colon + 1)..].Trim("* \u00A0\t");
        return label;
    }

    /// <summary>Whether a line begins as those with names and dates do, with a word or two and a colon, whatever they say.</summary>
    public static bool HasLabel(ReadOnlySpan<char> line) => line[..Math.Min(line.Length, LongestLabel)].IndexOfAny(':', '：') is > 0 and var colon && line[..colon].Count(' ') < 3;

    /// <summary>Whether a line such as "-----Original Message-----" parts an older mail from what stands above it, and whether that mail is only handed on.</summary>
    public static bool IsSeparator(ReadOnlySpan<char> line, out bool forwarded)
    {
        forwarded = false;
        if (line.Length is < 6 or > LongestSeparator) return false;
        foreach (var known in Begins) if (line.Equals(known, StringComparison.OrdinalIgnoreCase)) return forwarded = true;
        var before = Marks(line);
        if (before < 2) return false;
        var words = line.Trim("-_=*<> \u00A0");
        var after = Marks(line[(line.Length - line.TrimStart("-_=*<> \u00A0").Length + words.Length)..]);
        // More words, such as "by Anna Nowak on 29.12.2026", stand only in long lines: people put two hyphens or stars around their own words. The end may be in the next line.
        var isLong = before >= 4 && line[0] != '*';
        foreach (var known in Forwarded) if (words.StartsWith(known, StringComparison.OrdinalIgnoreCase) && (isLong || after >= 2 && words.Length == known.Length)) return forwarded = true;
        if (after < 2) return false;
        foreach (var known in Original) if (words.StartsWith(known, StringComparison.OrdinalIgnoreCase) && (isLong || words.Length == known.Length)) return true;
        return false;
    }

    /// <summary>Whether it is a line drawn with signs, as Outlook puts between two mails.</summary>
    public static bool IsRule(ReadOnlySpan<char> line) => line.Length is >= 5 and <= LongestSeparator && !line.ContainsAnyExcept('_', '-');

    private static int Marks(ReadOnlySpan<char> line)
    {
        var count = 0;
        foreach (var c in line)
            if (c is '-' or '_' or '=' or '*') count++; else if (c is not (' ' or '\u00A0')) break;
        return count;
    }

    public static bool Opening(ReadOnlySpan<char> line)
    {
        foreach (var start in Opens) if (line.StartsWith(start, StringComparison.Ordinal)) return true;
        if (line.IndexOf(" 于20") > 0 || line.IndexOf(" 於 20") > 0) return true; // "Anna <anna@example.com> 于2023年4月14日周五 14:08写道："
        return line.Length > 9 && char.IsAsciiDigit(line[0]) && line[4] is '-' or '/' or '年' && char.IsAsciiDigit(line[3]);
    }

    /// <summary>Whether a line may be the last of "On … Anna wrote:"; the quick question before <see cref="IsAttribution"/>.</summary>
    public static bool MayEndAttribution(ReadOnlySpan<char> line) => line.Length is > 0 and <= LongestLine && line[^1] is ':' or '：' or '-' or '>' or '*';

    /// <summary>Whether it is the line that stands before a quotation, such as "On … Anna wrote:".</summary>
    /// <param name="line">The line, or the few it was folded into.</param>
    /// <param name="sure">Whether it says so clearly that what follows is a quotation even without a mark of its own.</param>
    public static bool IsAttribution(ReadOnlySpan<char> line, out bool sure)
    {
        sure = false;
        line = line.Trim();
        if (line.Length is < 8 or > LongestLine) return false;
        var framed = Marks(line) >= 2 && line[^1] == '-'; // "---- On … Anna wrote ----"
        var colon = line[^1] is ':' or '：' || line.EndsWith(":*");
        var words = line.Trim("-*:： \u00A0\n");
        var opens = Opening(words);
        // "2013/5/3 Anna Nowak <anna@example.com>" comes without a colon.
        if (!framed && !colon && !(opens && char.IsAsciiDigit(words[0]) && words[^1] == '>')) return false;
        var address = words.IndexOf('@') > 0;
        var (digits, time) = Numbers(words);
        var verb = Wrote(words);
        var last = verb >= 0;
        // "Am 5. März schrieb Anna Nowak:", "Anna Nowak wrote on 5 March:"
        if (verb < 0) foreach (var known in Between) if (words.IndexOf(known, StringComparison.OrdinalIgnoreCase) is > 0 and var at) { verb = at; break; }
        if (verb < 0)
        {
            // "2014-03-05 10:00 GMT+01:00 Anna Nowak <anna@example.com>:", "Quoting Anna <anna@example.com>:"
            var signed = words.EndsWith(">") && colon == (line[^1] != '>') || words.EndsWith("]") || words.EndsWith(")");
            if (!address || !signed || !(opens || time)) return false;
            sure = opens && time && digits >= 6;
            return true;
        }
        var few = Count(words) <= 5;
        if (!last && !(opens && digits > 0) && !(digits > 0 && Count(words[..verb]) <= 5)) return false;
        if (last && !(opens && digits > 0) && !few && !address && !(digits >= 6 && time)) return false;
        // "At 14:00 today, the customer wrote:" is told by people. Programs name the day, or the address.
        sure = (opens || framed) && (HasDate(words) ? digits >= 4 && (time || address) : time && (address || digits >= 8));
        return true;
    }

    /// <summary>Whether a line that ends with a colon has "wrote" in front of it.</summary>
    public static bool EndsWithWrote(ReadOnlySpan<char> line) => Wrote(line.TrimEnd(":： \u00A0")) >= 0;

    /// <summary>Whether a line that begins with ">" only ends the address in the line before it: "&lt;anna@example.com", "&gt; wrote:".</summary>
    public static bool EndsAddress(ReadOnlySpan<char> before, ReadOnlySpan<char> line) =>
        line.Length is > 5 and <= 30 && line[0] == '>' && before.LastIndexOf('<') is >= 0 and var open && !before[open..].Contains('>') && before[open..].Contains('@') && EndsWithWrote(line);

    // Where the last word begins when it is "wrote"; -1 when it is not.
    private static int Wrote(ReadOnlySpan<char> words)
    {
        foreach (var known in WroteWords)
        {
            if (!words.EndsWith(known, StringComparison.OrdinalIgnoreCase)) continue;
            var at = words.Length - known.Length;
            if (at == 0 || !char.IsLetter(words[at - 1]) || known[0] >= '\u0E00') return at;
        }
        return -1;
    }

    private static readonly string[] Between = [" schrieb ", " schreef ", " skrev ", " wrote on ", " kirjoitti ", " wrote at ", " napisał(a) w dniu ", " napisał dnia ", " ezt írta (", " ezt írta: ("];

    private static int Count(ReadOnlySpan<char> words)
    {
        var count = 1;
        foreach (var c in words) if (c is ' ' or '\n') count++;
        return count;
    }

    // How many digits there are, and whether a time of the day is among them.
    private static (int Digits, bool Time) Numbers(ReadOnlySpan<char> text)
    {
        var digits = 0;
        var time = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i])) continue;
            digits++;
            time |= i + 3 < text.Length && text[i + 1] is ':' or '.' or 'h' && char.IsAsciiDigit(text[i + 2]) && char.IsAsciiDigit(text[i + 3]) && (i + 4 == text.Length || text[i + 4] != '.' && !char.IsAsciiDigit(text[i + 4]));
        }
        return (digits, time);
    }

    /// <summary>Whether a text names a day of a year: "29 Dec 2026", "29.12.26".</summary>
    public static bool HasDate(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i])) continue;
            var start = i;
            var (parts, sign) = (1, '\0');
            for (; i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] is '.' or '/' or '-' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]) && (sign is '\0' || sign == text[i])); i++)
                if (!char.IsAsciiDigit(text[i])) (parts, sign) = (parts + 1, text[i]);
            if (parts == 3 || parts == 1 && i - start == 4 && text[start..i] is ['1', '9', ..] or ['2', '0', ..]) return true;
        }
        return false;
    }

    /// <summary>Whether a line is the name of the sender, alone or before a comma or the like: "Anna Nowak, Example Ltd". One word more may be a title or a second name.</summary>
    public static bool IsName(string? sender, ReadOnlySpan<char> line)
    {
        var name = sender.AsSpan()[..Math.Min(sender?.Length ?? 0, 120)];
        if (name.IndexOf('@') is >= 0 and var at) name = name[..at];
        if (line.IndexOf('@') is > 0 and var own && !line.Contains(' ')) line = line[..own]; // the address alone
        if (line.IndexOfAny(",|(/") is > 0 and var comma) line = line[..comma];
        foreach (var dash in (ReadOnlySpan<string>)[" - ", " – ", " — "]) if (line.IndexOf(dash) is > 0 and var cut) line = line[..cut];
        int known = 0, others = 0;
        var isLong = false;
        for (var i = 0; i < line.Length;)
        {
            var end = i;
            while (end < line.Length && char.IsLetterOrDigit(line[end])) end++;
            if (end > i)
            {
                if (HasWord(name, line[i..end])) (known, isLong) = (known + 1, isLong || end - i >= 3); else others++;
            }
            i = end + 1;
        }
        return isLong && (others == 0 || others == 1 && known > 1);
    }

    private static bool HasWord(ReadOnlySpan<char> text, ReadOnlySpan<char> word)
    {
        for (var from = 0; from < text.Length;)
        {
            var end = from;
            while (end < text.Length && char.IsLetterOrDigit(text[end])) end++;
            if (IsSame(text[from..end], word)) return true;
            from = end + 1;
        }
        return false;

        // Many write their name without its accents in the settings of the mail program: "Andre" and "André".
        static bool IsSame(ReadOnlySpan<char> one, ReadOnlySpan<char> other)
        {
            if (one.Length != other.Length) return false;
            var same = 0;
            for (var i = 0; i < one.Length; i++)
                if (one[i] == other[i] || char.ToLowerInvariant(one[i]) == char.ToLowerInvariant(other[i])) same++;
                else if (one[i] is not (>= '\u00C0' and < '\u0250') && other[i] is not (>= '\u00C0' and < '\u0250')) return false;
            return same == one.Length || same > one.Length / 2;
        }
    }

    /// <summary>"Sent from my iPhone" and the like, and nothing besides: every word is one that programs write, and one of them names a device or a program.</summary>
    public static bool IsDevice(ReadOnlySpan<char> line)
    {
        if (line.Length is < 5 or > LongestDevice) return false;
        line = line.Trim("-*_()[] .");
        foreach (var known in SentWhole) if (line.Equals(known, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var known in Sent)
        {
            if (!line.StartsWith(known, StringComparison.OrdinalIgnoreCase)) continue;
            if (OnlyDevice(line[known.Length..])) return true;
        }
        return false;
    }

    private static bool OnlyDevice(ReadOnlySpan<char> text)
    {
        var named = false;
        for (var i = 0; i < text.Length;)
        {
            if (IsAddress(text[i..], out var length)) { i += length; continue; }
            if (!char.IsLetterOrDigit(text[i]))
            {
                if (text[i] is not (' ' or '\u00A0' or '-' or '.' or '<' or '>' or '(' or ')' or '*' or '_')) return false;
                i++;
                continue;
            }
            var end = i;
            var digits = false;
            while (end < text.Length && char.IsLetterOrDigit(text[end])) digits |= char.IsAsciiDigit(text[end++]);
            var word = text[i..end];
            if (IsKnown.Contains(word)) named = true;
            else if (!IsBeside.Contains(word) && !(digits && word.Length <= 5)) return false; // "Galaxy S21"
            i = end;
            // The ending of a case: "iPhone'a".
            if (i < text.Length && text[i] is '\'' or '’') for (i++; i < text.Length && char.IsLetter(text[i]); i++) { }
        }
        return named;
    }

    /// <summary>Whether a line is the address of a web page and nothing else.</summary>
    public static bool IsAddress(ReadOnlySpan<char> line) => IsAddress(line.TrimStart("<( "), out var length) && line.TrimStart("<( ")[length..].Trim(">) ").IsEmpty;

    private static bool IsAddress(ReadOnlySpan<char> text, out int length)
    {
        length = 0;
        if (!text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return false;
        length = text.IndexOfAny(' ', '>', ')') is >= 0 and var end ? end : text.Length;
        return true;
    }

    private static FrozenSet<string> Words(string words) => words.Split(' ').ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static FrozenDictionary<string, MailLabel> Table(params ReadOnlySpan<(MailLabel Label, string Names)> rows)
    {
        var table = new Dictionary<string, MailLabel>(StringComparer.OrdinalIgnoreCase);
        foreach (var (label, names) in rows) foreach (var name in names.Split('|')) table.TryAdd(name, label);
        return table.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
