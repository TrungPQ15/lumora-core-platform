namespace Lumora.Core.Application.Common.Constants;

/// <summary>
/// The file types agent knowledge accepts and the extensions each stands for. The knowledge store reads PDF, text,
/// Markdown, Word, PowerPoint and JSON files as they are; spreadsheets (CSV, Excel) are indexed as their tables' text
/// and images as the text the agent's model reads from them (2026-12-16).
/// </summary>
public static class KnowledgeFileContentTypes
{
    public const string Pdf = "application/pdf";
    public const string PlainText = "text/plain";
    public const string Markdown = "text/markdown";
    public const string WordDocument = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string PowerPoint = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
    public const string Excel = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string Csv = "text/csv";
    public const string Json = "application/json";
    public const string Jpeg = "image/jpeg";
    public const string Png = "image/png";
    public const string Webp = "image/webp";

    /// <summary>Each accepted type and the file extensions that stand for it.</summary>
    public static IReadOnlyDictionary<string, string[]> Extensions { get; } =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Pdf] = [".pdf"],
            [PlainText] = [".txt"],
            [Markdown] = [".md", ".markdown"],
            [WordDocument] = [".docx"],
            [PowerPoint] = [".pptx"],
            [Excel] = [".xlsx"],
            [Csv] = [".csv"],
            [Json] = [".json"],
            [Jpeg] = [".jpg", ".jpeg"],
            [Png] = [".png"],
            [Webp] = [".webp"]
        };

    public static IReadOnlySet<string> Allowed { get; } =
        new HashSet<string>(Extensions.Keys, StringComparer.OrdinalIgnoreCase);

    /// <summary>Spreadsheets: indexed as the text of their tables.</summary>
    public static bool IsTable(string contentType) =>
        string.Equals(contentType, Excel, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(contentType, Csv, StringComparison.OrdinalIgnoreCase);

    /// <summary>Images: indexed as the text the agent's model reads from them.</summary>
    public static bool IsImage(string contentType) =>
        string.Equals(contentType, Jpeg, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(contentType, Png, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(contentType, Webp, StringComparison.OrdinalIgnoreCase);

    /// <summary>The accepted type a file name's extension stands for, or null.</summary>
    public static string? ForFileName(string? fileName)
    {
        var extension = Path.GetExtension(fileName ?? "");
        if (extension.Length == 0) return null;
        foreach (var (contentType, extensions) in Extensions)
            if (extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) return contentType;
        return null;
    }
}
