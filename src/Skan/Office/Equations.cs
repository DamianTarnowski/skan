using System.Text;

namespace Skan.Office;

/// <summary>Writes an equation of Office in one line, as people type them: a/b, x^2, √(a+b), ∑_(i=1)^n.</summary>
internal static class Equations
{
    public static void Write(XmlPart xml, StringBuilder to)
    {
        switch (xml.Name)
        {
            case "t": xml.CopyText(to); break;
            case "f":
                var line = Parts(xml, "num", "den");
                Group(to, line[0]).Append('/');
                Group(to, line[1]);
                break;
            case "sSup" or "sSub" or "sSubSup" or "sPre":
                var index = Parts(xml, "e", "sub", "sup");
                to.Append(index[0]);
                Limits(to, index[1], index[2]);
                break;
            case "limLow" or "limUpp":
                var low = xml.Name == "limLow";
                var limit = Parts(xml, "e", "lim");
                to.Append(limit[0]);
                Limits(to, low ? limit[1] : "", low ? "" : limit[1]);
                break;
            case "rad":
                var root = Parts(xml, "deg", "e");
                to.Append(root[0] switch { "" or "2" => "√", "3" => "∛", "4" => "∜", var degree => "√[" + degree + "]" });
                Group(to, root[1]);
                break;
            case "nary": Sum(xml, to); break;
            case "d": Brackets(xml, to); break;
            case "func":
                var function = Parts(xml, "fName", "e");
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
                        if (xml.Name == "e") Inside(xml, to);
                        else
                            for (int inner = xml.Enter(), cells = 0; xml.Next(inner); cells++)
                            {
                                if (cells > 0) to.Append(", ");
                                Inside(xml, to);
                            }
                    }
                break;
            default:
                if (xml.Name.EndsWith("Pr", StringComparison.Ordinal)) break;
                Inside(xml, to);
                break;
        }
    }

    private static void Inside(XmlPart xml, StringBuilder to)
    {
        for (var at = xml.Enter(); xml.Next(at);) Write(xml, to);
    }

    private static string[] Parts(XmlPart xml, params ReadOnlySpan<string> names)
    {
        var parts = new string[names.Length];
        Array.Fill(parts, "");
        for (var at = xml.Enter(); xml.Next(at);)
            if (names.IndexOf(xml.Name) is >= 0 and var index) parts[index] = Text(xml);
        return parts;
    }

    private static string Text(XmlPart xml)
    {
        var text = new StringBuilder();
        Inside(xml, text);
        return text.ToString();
    }

    private static void Sum(XmlPart xml, StringBuilder to)
    {
        string sign = "∫", sub = "", sup = "", body = "";
        for (var at = xml.Enter(); xml.Next(at);)
            switch (xml.Name)
            {
                case "naryPr":
                    for (var inner = xml.Enter(); xml.Next(inner);) if (xml.Name == "chr") sign = xml.Val ?? sign;
                    break;
                case "sub": sub = Text(xml); break;
                case "sup": sup = Text(xml); break;
                case "e": body = Text(xml); break;
            }
        Limits(to.Append(sign), sub, sup);
        to.Append(' ').Append(body);
    }

    private static void Brackets(XmlPart xml, StringBuilder to)
    {
        string open = "(", close = ")", between = "|";
        var count = 0;
        for (var at = xml.Enter(); xml.Next(at);)
            if (xml.Name == "dPr")
                for (var inner = xml.Enter(); xml.Next(inner);)
                    switch (xml.Name)
                    {
                        case "begChr": open = xml.Val ?? ""; break;
                        case "endChr": close = xml.Val ?? ""; break;
                        case "sepChr": between = xml.Val ?? ""; break;
                    }
            else if (xml.Name == "e")
            {
                to.Append(count++ == 0 ? open : between);
                Inside(xml, to);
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
