using System.Globalization;
using System.Text;

namespace Skan.Mail;

/// <summary>Names of attachments.</summary>
internal static class FileNames
{
    /// <summary>A name without folders and without characters that are not letters or signs; null when nothing is left.</summary>
    public static string? Clean(string? name)
    {
        if (name is null) return null;
        if (name.AsSpan().LastIndexOfAny('/', '\\') is >= 0 and var folder) name = name[(folder + 1)..];
        var to = new StringBuilder(Math.Min(name.Length, 255));
        foreach (var c in name)
        {
            // Marks that turn the direction of writing make "exe.pdf" out of "fdp.exe".
            if (char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            if (to.Length == 255) break;
            to.Append(c);
        }
        return to.ToString().Trim() is { Length: > 0 } clean && clean.AsSpan().ContainsAnyExcept('.') ? clean : null;
    }

    /// <summary>A name for a file that came without one.</summary>
    public static string For(string? type, int number)
    {
        var extension = type switch
        {
            "image/jpeg" or "image/jpg" => ".jpg", "image/png" => ".png", "image/gif" => ".gif", "image/bmp" => ".bmp", "image/tiff" => ".tif", "image/svg+xml" => ".svg", "application/pdf" => ".pdf",
            "text/plain" or "message/delivery-status" or "message/disposition-notification" or "text/rfc822-headers" => ".txt", "text/html" => ".html", "text/csv" => ".csv", "text/calendar" => ".ics", "text/vcard" or "text/x-vcard" => ".vcf",
            "message/rfc822" or "message/global" => ".eml", "application/vnd.ms-outlook" => ".msg", "application/zip" => ".zip", "application/json" => ".json", "text/xml" or "application/xml" => ".xml",
            "application/pgp-signature" => ".asc", "application/pkcs7-signature" or "application/x-pkcs7-signature" => ".p7s", "application/pkcs7-mime" or "application/x-pkcs7-mime" => ".p7m",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx", "application/vnd.ms-excel.sheet.binary.macroenabled.12" => ".xlsb", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx", "application/msword" => ".doc", "application/vnd.ms-excel" => ".xls", "application/vnd.ms-powerpoint" => ".ppt",
            _ => ".bin",
        };
        return string.Create(CultureInfo.InvariantCulture, $"attachment-{number}{extension}");
    }
}
