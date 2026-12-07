using Lumora.Core.Application.Features.Agents.Services;

namespace Lumora.Core.Application.Features.Agents.Runtime;

// Files an agent's code writes are handed to the person whatever their type: they come from the agent, not from an
// upload, so the upload type list (ChatAttachmentRules) never applies to them. The content type only tells the browser
// how to save the file; files are always downloaded, never opened as a page. Types that could run in a browser
// (HTML, SVG, scripts) and anything unknown are labelled application/octet-stream.
public static class GeneratedFileTypes
{
    public const long MaxBytes = 25 * 1024 * 1024;
    public const string Binary = "application/octet-stream";

    private static readonly Dictionary<string, string> KnownTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".docx"] = ChatAttachmentRules.WordContentType,
        [".xlsx"] = ChatAttachmentRules.ExcelContentType,
        [".pptx"] = ChatAttachmentRules.PowerPointContentType,
        [".doc"] = ChatAttachmentRules.LegacyWordContentType,
        [".xls"] = "application/vnd.ms-excel",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".odt"] = "application/vnd.oasis.opendocument.text",
        [".ods"] = "application/vnd.oasis.opendocument.spreadsheet",
        [".odp"] = "application/vnd.oasis.opendocument.presentation",
        [".rtf"] = "application/rtf",
        [".epub"] = "application/epub+zip",
        [".csv"] = ChatAttachmentRules.CsvContentType,
        [".tsv"] = "text/tab-separated-values",
        [".txt"] = "text/plain",
        [".md"] = "text/markdown",
        [".json"] = "application/json",
        [".zip"] = "application/zip",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
        [".mp3"] = "audio/mpeg",
        [".wav"] = "audio/wav",
        [".mp4"] = "video/mp4"
    };

    // The content type to store and serve a generated file with. A file whose name claims a type chat validates
    // (PDF, Office, images, text) but whose bytes do not match is still delivered, as plain binary.
    public static string ContentTypeFor(string fileName, byte[] bytes)
    {
        if (!KnownTypes.TryGetValue(Path.GetExtension(fileName), out var type)) return Binary;
        var checkable = ChatAttachmentRules.ContentTypeFor(fileName) is not null;
        return !checkable || ChatAttachmentRules.ValidContent(bytes, type) ? type : Binary;
    }

    // The provider's file name reduced to a plain name: no folders or control characters, at most the chat name length
    // (the extension is kept when shortening). Null when nothing is left.
    public static string? SafeName(string? fileName)
    {
        var name = new string(Path.GetFileName((fileName ?? "").Replace('\\', '/'))
            .Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0 || name is "." or "..") return null;
        if (name.Length <= ChatAttachmentRules.MaxFileNameLength) return name;
        var extension = Path.GetExtension(name);
        if (extension.Length > 20) extension = "";
        return string.Concat(name.AsSpan(0, ChatAttachmentRules.MaxFileNameLength - extension.Length), extension);
    }
}
