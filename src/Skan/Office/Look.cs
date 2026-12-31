using System.Globalization;

namespace Skan.Office;

/// <summary>How a run of text looks, as far as it matters; null is for what is not said here and comes from the style below.</summary>
internal record struct Look
{
    /// <summary>A colour that cannot be told, such as one that depends on what is behind it.</summary>
    public const int Unknown = -1;

    /// <summary>For what lies behind: nothing, whatever the style below says, so that one sees through to the paper.</summary>
    public const int Clear = -2;

    public bool? Bold { get; set; }
    public bool? Italic { get; set; }
    public bool? Strike { get; set; }
    public bool? Hidden { get; set; }
    public TextStyle? Raised { get; set; }
    public int? Colour { get; set; }
    public int? Behind { get; set; }
    /// <summary>Size of the letters in points.</summary>
    public double? Size { get; set; }
    /// <summary>Size of the letters of Hebrew, Arabic and other scripts that Word sets apart.</summary>
    public double? ComplexSize { get; set; }

    public readonly Look Over(in Look below) => new()
    {
        Bold = Bold ?? below.Bold, Italic = Italic ?? below.Italic, Strike = Strike ?? below.Strike, Hidden = Hidden ?? below.Hidden, Raised = Raised ?? below.Raised,
        Colour = Colour ?? below.Colour, Behind = Behind ?? below.Behind, Size = Size ?? below.Size, ComplexSize = ComplexSize ?? below.ComplexSize,
    };

    public readonly TextStyle Style => (Bold == true ? TextStyle.Bold : 0) | (Italic == true ? TextStyle.Italic : 0) | (Strike == true ? TextStyle.Strikethrough : 0) | (Raised ?? 0);

    /// <summary>Why people would not see text that looks so on this background; null when they would, or when it cannot be told.</summary>
    public readonly HiddenReason? Unseen(int? background)
    {
        if (Hidden == true) return HiddenReason.Marked;
        if (Size is > 0 and <= 2) return HiddenReason.TooSmall;
        return Colour is { } colour and not Unknown && (Behind is Clear ? background : Behind ?? background) is { } behind and not Unknown && Near(colour, behind) ? HiddenReason.SameColour : null;
    }

    /// <summary>Whether the eye cannot tell two colours apart.</summary>
    private static bool Near(int a, int b) => Math.Abs((a >> 16) - (b >> 16)) <= 8 && Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) <= 8 && Math.Abs((a & 255) - (b & 255)) <= 8;

    /// <summary>A colour written as six hexadecimal digits, or eight with the opacity in front.</summary>
    public static int? Rgb(string? text)
    {
        if (text is { Length: 8 }) text = text[2..];
        return text is { Length: 6 } && int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb) ? rgb : null;
    }
}
