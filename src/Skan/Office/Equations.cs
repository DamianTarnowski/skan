using System.Text;

namespace Skan.Office;

/// <summary>Writes an equation of Office in one line, as people type them: a/b, x^2, √(a+b), ∑_(i=1)^n.</summary>
internal static class Equations
{
    /// <param name="xml">Stands at the equation or a part of it.</param>
    /// <param name="to">Takes the equation.</param>
    /// <param name="unseen">Takes the letters that are marked as hidden.</param>
    public static void Write(XmlPart xml, StringBuilder to, StringBuilder unseen)
    {
        switch (xml.Name)
        {
            case "t": xml.CopyText(to); break;
            case "r":
                var hidden = false;
                for (var at = xml.Enter(); xml.Next(at);)
                    if (xml.Name == "t") xml.CopyText(hidden ? unseen : to);
                    else if (xml.Name == "rPr")
                        for (var inner = xml.Enter(); xml.Next(inner);) hidden |= xml.Name == "vanish" && xml.On;
                break;
            case "f":
                var line = Parts(xml, unseen, "num", "den");
                Group(to, line[0]).Append('/');
                Group(to, line[1]);
                break;
            case "sSup" or "sSub" or "sSubSup" or "sPre":
                var index = Parts(xml, unseen, "e", "sub", "sup");
                to.Append(index[0]);
                Limits(to, index[1], index[2]);
                break;
            case "limLow" or "limUpp":
                var low = xml.Name == "limLow";
                var limit = Parts(xml, unseen, "e", "lim");
                to.Append(limit[0]);
                Limits(to, low ? limit[1] : "", low ? "" : limit[1]);
                break;
            case "rad":
                var root = Parts(xml, unseen, "deg", "e");
                to.Append(root[0] switch { "" or "2" => "√", "3" => "∛", "4" => "∜", var degree => "√[" + degree + "]" });
                Group(to, root[1]);
                break;
            case "nary": Sum(xml, to, unseen); break;
            case "d": Brackets(xml, to, unseen); break;
            case "func":
                var function = Parts(xml, unseen, "fName", "e");
                to.Append(function[0]);
                if (function[1] is [not ('(' or ' '), ..]) to.Append(' ');
                to.Append(function[1]);
                break;
            case "m" or "eqArr":
                var rows = 0;
                for (var at = xml.Enter(); xml.Next(at);)
                    if (xml.Name is "mr" or "e")
                    {
                        if (rows++ > 0) to.Append("; ");
                        if (xml.Name == "e") Inside(xml, to, unseen);
                        else
                            for (int inner = xml.Enter(), cells = 0; xml.Next(inner); cells++)
                            {
                                if (cells > 0) to.Append(", ");
                                Inside(xml, to, unseen);
                            }
                    }
                break;
            default:
                if (xml.Name.EndsWith("Pr", StringComparison.Ordinal)) break;
                Inside(xml, to, unseen);
                break;
        }
    }

    private static void Inside(XmlPart xml, StringBuilder to, StringBuilder unseen)
    {
        for (var at = xml.Enter(); xml.Next(at);) Write(xml, to, unseen);
    }

    private static string[] Parts(XmlPart xml, StringBuilder unseen, params ReadOnlySpan<string> names)
    {
        var parts = new string[names.Length];
        Array.Fill(parts, "");
        for (var at = xml.Enter(); xml.Next(at);)
            if (names.IndexOf(xml.Name) is >= 0 and var index) parts[index] = Text(xml, unseen);
        return parts;
    }

    private static string Text(XmlPart xml, StringBuilder unseen)
    {
        var text = new StringBuilder();
        Inside(xml, text, unseen);
        xml.Work(text.Length / 16); // it is copied once for every equation around it
        return text.ToString();
    }

    /// <summary>A sign of an equation is one letter; anything longer would be written again for every part of it.</summary>
    private static string? Sign(string? value) => value is { Length: > 4 } ? null : value;

    private static void Sum(XmlPart xml, StringBuilder to, StringBuilder unseen)
    {
        string sign = "∫", sub = "", sup = "", body = "";
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "naryPr":
                    for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "chr") sign = Sign(xml.Val) ?? sign;
                    break;
                case "sub": sub = Text(xml, unseen); break;
                case "sup": sup = Text(xml, unseen); break;
                case "e": body = Text(xml, unseen); break;
            }
        Limits(to.Append(sign), sub, sup);
        to.Append(' ').Append(body);
    }

    private static void Brackets(XmlPart xml, StringBuilder to, StringBuilder unseen)
    {
        string open = "(", close = ")", between = "|";
        var count = 0;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "dPr")
                for (var inner = xml.Enter(); xml.Next(inner);)
                    switch (xml.Name)
                    {
                        case "begChr": open = Sign(xml.Val) ?? ""; break;
                        case "endChr": close = Sign(xml.Val) ?? ""; break;
                        case "sepChr": between = Sign(xml.Val) ?? ""; break;
                    }
            else if (xml.Name == "e")
            {
                to.Append(count++ == 0 ? open : between);
                Inside(xml, to, unseen);
            }
        to.Append(count == 0 ? open + close : close);
    }

    private static void Limits(StringBuilder to, string sub, string sup)
    {
        if (sub.Length > 0) Group(to.Append('_'), sub);
        if (sup.Length > 0) Group(to.Append('^'), sup);
    }

    /// <summary>Puts brackets around anything that is more than one word.</summary>
    private static StringBuilder Group(StringBuilder to, string text)
    {
        foreach (var c in text)
            if (!char.IsLetterOrDigit(c) && c is not ('.' or ',' or '\'' or '∞')) return to.Append('(').Append(text).Append(')');
        return to.Append(text);
    }
}
