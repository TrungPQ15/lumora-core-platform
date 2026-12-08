using System.Text;

namespace Lumora.Core.Application.Features.Agents.Services;

public static class ChatAttachmentRules
{
    // Every file, image or document, may be up to 10 MB; images are also resized in the browser (2026-11-19).
    public const long ImageLimit = 10 * 1024 * 1024;
    public const long DocumentLimit = 10 * 1024 * 1024;
    // Files of any kind together, per message.
    public const int MaxPerMessage = 5;
    public const int MaxFileNameLength = 200;
    public static readonly TimeSpan UploadLifetime = TimeSpan.FromMinutes(5);
    // Private files are read through links that expire (2026-12-08); a page asks for a new one each time it opens a file.
    public static readonly TimeSpan ReadLinkLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan VerifyGrace = TimeSpan.FromMinutes(10);

    private static readonly Dictionary<string, string[]> Extensions = new(StringComparer.Ordinal)
    {
        ["image/jpeg"] = [".jpg", ".jpeg"],
        ["image/png"] = [".png"],
        ["image/webp"] = [".webp"],
        ["application/pdf"] = [".pdf"],
        ["text/plain"] = [".txt"],
        ["text/markdown"] = [".md"],
        [ExcelContentType] = [".xlsx"],
        [CsvContentType] = [".csv"],
        [WordContentType] = [".docx"],
        [LegacyWordContentType] = [".doc"],
        [PowerPointContentType] = [".pptx"],
        ["text/html"] = [".html"],
        ["application/json"] = [".json"],
        ["application/xml"] = [".xml"],
        ["text/css"] = [".css"],
        ["text/javascript"] = [".js"],
        [TypeScriptContentType] = [".ts"]
    };

    public const string LegacyWordContentType = "application/msword";
    public const string PowerPointContentType = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
    // Browsers report .ts as an MPEG video stream; the app always sends this type for TypeScript sources.
    public const string TypeScriptContentType = "text/x-typescript";

    // Source and markup files: stored as text, read through file analysis, downloaded but never opened as a page.
    private static readonly HashSet<string> TextTypes = new(StringComparer.Ordinal)
    {
        "text/plain", "text/markdown", CsvContentType, "text/html", "application/json", "application/xml", "text/css",
        "text/javascript", TypeScriptContentType
    };

    public const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string CsvContentType = "text/csv";
    // Word documents are read through file analysis, and previewed as their extracted text (Phase 8).
    public const string WordContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    // Types the model reads directly in its input; others (Excel, CSV) are only read through file analysis.
    private static readonly HashSet<string> InlineReadable = new(StringComparer.Ordinal)
    {
        "image/jpeg", "image/png", "image/webp", "application/pdf", "text/plain", "text/markdown"
    };

    public static bool IsInlineReadable(string contentType) => InlineReadable.Contains(contentType);

    public static bool IsValidRequest(string? fileName, string? contentType, long sizeBytes) =>
        !string.IsNullOrWhiteSpace(fileName) && fileName.Length <= MaxFileNameLength &&
        !fileName.Any(c => char.IsControl(c) || c is '/' or '\\') &&
        !string.IsNullOrWhiteSpace(contentType) && Extensions.TryGetValue(contentType, out var extensions) &&
        extensions.Contains(Path.GetExtension(fileName).ToLowerInvariant()) &&
        sizeBytes >= 1 && sizeBytes <= Limit(contentType);

    // The attachment type a file name stands for, or null when chat does not accept it.
    public static string? ContentTypeFor(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return Extensions.FirstOrDefault(pair => pair.Value.Contains(extension)).Key;
    }

    public static bool IsValidSelection<T>(IReadOnlyCollection<T> ids) =>
        ids.Count <= MaxPerMessage && ids.Distinct().Count() == ids.Count;

    public static bool IsValidBlob(long expectedSize, string expectedType, long actualSize, string? actualType) =>
        actualSize == expectedSize && actualType == expectedType && actualSize <= Limit(expectedType);

    public static long Limit(string type) => type.StartsWith("image/", StringComparison.Ordinal) ? ImageLimit : DocumentLimit;

    public static bool ValidContent(byte[] bytes, string type)
    {
        if (bytes.Length == 0) return false;
        return type switch
        {
            "image/jpeg" => bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff }),
            "image/png" => bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            "image/webp" => bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
                bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            "application/pdf" => bytes.AsSpan().StartsWith("%PDF-"u8),
            _ when TextTypes.Contains(type) => IsUtf8(bytes),
            ExcelContentType => IsExcelWorkbook(bytes),
            WordContentType => bytes.AsSpan().StartsWith("PK\u0003\u0004"u8) && bytes.AsSpan().IndexOf("word/document.xml"u8) >= 0,
            PowerPointContentType => bytes.AsSpan().StartsWith("PK\u0003\u0004"u8) && bytes.AsSpan().IndexOf("ppt/presentation.xml"u8) >= 0,
            // Word 97-2003 files are OLE compound documents.
            LegacyWordContentType => bytes.AsSpan().StartsWith(new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 }),
            _ => false
        };
    }

    // An .xlsx file is a ZIP package whose entries include the workbook part.
    private static bool IsExcelWorkbook(byte[] bytes) =>
        bytes.AsSpan().StartsWith("PK\u0003\u0004"u8) && bytes.AsSpan().IndexOf("xl/workbook.xml"u8) >= 0;

    private static bool IsUtf8(byte[] bytes)
    {
        if (bytes.Contains((byte)0)) return false;
        try { new UTF8Encoding(false, true).GetString(bytes); return true; }
        catch (DecoderFallbackException) { return false; }
    }
}
