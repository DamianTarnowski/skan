namespace Skan;

/// <summary>What <see cref="Document.ToText"/> writes.</summary>
public sealed record TextOptions
{
    /// <summary>The defaults.</summary>
    public static TextOptions Default { get; } = new();

    /// <summary>Whether to write what is printed at the top and bottom of every page.</summary>
    public bool PageHeadersAndFooters { get; init; }

    /// <summary>Whether to write older mails that a mail quotes: blocks of <see cref="BlockRole.Quoted"/>.</summary>
    public bool QuotedMails { get; init; } = true;

    /// <summary>Whether to write the signatures of mails: blocks of <see cref="BlockRole.Signature"/>.</summary>
    public bool Signatures { get; init; } = true;
}
