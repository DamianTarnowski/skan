namespace Skan.Units;

/// <summary>Writes how a unit is cited. The depth of the tree has a limit, so the recursion has one too.</summary>
internal static class Addresses
{
    public static string Of(Provision unit)
    {
        if (unit.Kind < ProvisionKind.Article) return Group(unit);
        var own = Own(unit);
        return !unit.IsQuoted && Annex(unit) is { } annex && !IsWholeAct(annex) ? annex.Tree.Tongue == Tongue.English ? $"{Label(annex)}, {Lowered(own)}" : $"{Label(annex)} {own}" : own;
    }

    public static string PathOf(Provision unit)
    {
        if (unit.IsQuoted)
        {
            var outside = unit.Parent;
            while (outside is not null && outside.Quote == unit.Quote) outside = outside.Parent;
            var quoted = unit.Kind < ProvisionKind.Article ? Label(unit) : Own(unit);
            quoted = unit.Tree.Tongue == Tongue.English ? $"“{quoted}”" : unit.Tree.Tongue == Tongue.German ? $"„{quoted}“" : $"„{quoted}”";
            return outside is null ? quoted : $"{PathOf(outside)}, {quoted}";
        }
        var parts = new List<string>();
        if (unit.Kind >= ProvisionKind.Article) parts.Add(Own(unit));
        for (var above = unit.Kind < ProvisionKind.Article ? unit : unit.Parent; above is not null; above = above.Parent)
            if (above.Kind < ProvisionKind.Article) parts.Insert(0, Label(above));
        return string.Join(", ", parts);
    }

    /// <summary>An announcement puts the whole text of an act in its annex, and nobody cites that act as an annex. Neither does a contract that was sent out as an annex cite itself so.</summary>
    private static bool IsWholeAct(Provision annex) => annex is { Number: "", AnnouncesAct: true } or { IsWholeDocument: true };

    /// <summary>Whether the address starts with an annex.</summary>
    public static bool IsOfAnnex(Provision unit) => Annex(unit) is { } annex && !IsWholeAct(annex);

    private static Provision? Annex(Provision unit)
    {
        for (var above = unit.Parent; above is not null; above = above.Parent)
            if (above.Kind == ProvisionKind.Annex) return above;
        return null;
    }

    private static string Group(Provision unit)
    {
        var text = Label(unit);
        for (var above = unit.Parent; above is { Kind: < ProvisionKind.Article } && above.Quote == unit.Quote; above = above.Parent)
            if (!IsWholeAct(above)) text = unit.Tree.Tongue == Tongue.English ? $"{Label(above)}, {text}" : $"{Label(above)} {text}";
        return text;
    }

    private static string Label(Provision unit) => unit.Number.Length > 0 ? $"{unit.Mark.Label} {unit.Number}" : unit.Mark.Label.Replace(" nr", "");

    /// <summary>The address from the article down.</summary>
    private static string Own(Provision unit)
    {
        var parent = unit.Parent is { Kind: >= ProvisionKind.Article } above && above.Quote == unit.Quote ? above : null;
        var tongue = unit.Tree.Tongue;
        if (unit.Mark.Word is not null)
        {
            // "art. 5 § 2", but Section 1.2 of Article I is known by its number alone.
            var own = $"{unit.Mark.Label} {unit.Number}";
            return parent is null || unit.Mark.Digits == Digits.Dotted ? own : tongue == Tongue.English ? $"{Own(parent)}, {own}" : $"{Own(parent)} {own}";
        }
        if (unit.Mark.Digits == Digits.Dotted)
        {
            // 4.2 says already that it lies in 4.
            var from = parent;
            while (from is not null && from.Mark.Digits is Digits.Dotted or Digits.Number && (unit.Number.StartsWith(from.Number + ".", StringComparison.Ordinal)) && from.Mark.Word is null)
                from = from.Parent is { Kind: >= ProvisionKind.Article } next && next.Quote == unit.Quote ? next : null;
            if (from is { Mark: { Word: not null, Label: "Section" or "Clause" or "Article" or "Artikel" } } && unit.Number.StartsWith(from.Number + ".", StringComparison.Ordinal)) return $"{from.Mark.Label} {unit.Number}";
            var number = tongue switch { Tongue.Polish => $"ust. {unit.Number}", Tongue.German => $"Ziffer {unit.Number}", _ => $"Clause {unit.Number}" };
            return from is null ? number : $"{Own(from)}{(tongue == Tongue.English ? ", " : " ")}{number}";
        }
        var text = (tongue, unit.Kind) switch
        {
            (Tongue.Polish, ProvisionKind.Paragraph or ProvisionKind.Clause) => $"ust. {unit.Number}",
            (Tongue.Polish, ProvisionKind.Point) => $"pkt {unit.Number}",
            (Tongue.Polish, ProvisionKind.Letter) => $"lit. {unit.Number}",
            (not Tongue.English, ProvisionKind.Indent) => tongue == Tongue.Polish ? $"tiret {unit.Number}" : $"Spiegelstrich {unit.Number}",
            (Tongue.German, ProvisionKind.Paragraph) => $"Abs. {unit.Number}",
            (Tongue.German, ProvisionKind.Point) => $"Nr. {unit.Number}",
            (Tongue.German, ProvisionKind.Letter) => $"Buchst. {unit.Number}",
            (Tongue.German, ProvisionKind.Clause) => $"Ziffer {unit.Number}",
            (Tongue.English, ProvisionKind.Clause) => $"Clause {unit.Number}",
            (Tongue.English, ProvisionKind.Paragraph) when parent is null => $"Paragraph {unit.Number}",
            _ => $"({unit.Number})",
        };
        return parent is null ? text : text[0] == '(' && tongue == Tongue.English ? Own(parent) + text : $"{Own(parent)} {text}";
    }

    private static string Lowered(string text) => text.StartsWith("Paragraph", StringComparison.Ordinal) ? "p" + text[1..] : text;
}
