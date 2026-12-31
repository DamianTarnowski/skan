namespace Skan.Output;

/// <summary>What the roles of blocks mean for the outputs.</summary>
internal static class Roles
{
    /// <summary>Whether it is written only when it was asked for, and it was not.</summary>
    public static bool LeavesOut(this MarkdownOptions options, Block block) => block.Role switch
    {
        BlockRole.PageHeader or BlockRole.PageFooter => !options.PageHeadersAndFooters,
        BlockRole.Quoted => !options.QuotedMails,
        BlockRole.Signature => !options.Signatures,
        _ => false,
    };

    /// <summary>Which part of a mail it is; <see cref="BlockRole.Body"/> for everything that is no part of its own.</summary>
    public static BlockRole Part(this Block block) => block.Role is BlockRole.Quoted or BlockRole.Forwarded or BlockRole.Signature ? block.Role : BlockRole.Body;
}
