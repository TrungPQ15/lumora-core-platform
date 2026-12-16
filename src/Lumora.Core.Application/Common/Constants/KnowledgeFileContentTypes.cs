namespace Lumora.Core.Application.Common.Constants;

/// <summary>
/// The file types agent knowledge accepts and the extensions each stands for: the types the provider's knowledge
/// store reads as they are (PDF, Word, PowerPoint, Markdown, text and JSON). Spreadsheets and images are chat
/// attachments, not knowledge (2026-12-16).
/// </summary>
public static class KnowledgeFileContentTypes
{
    public const string Pdf = "application/pdf";
    public const string PlainText = "text/plain";
    public const string Markdown = "text/markdown";
    public const string WordDocument = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public const string PowerPoint = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
    public const string Json = "application/json";

    /// <summary>Each accepted type and the file extensions that stand for it.</summary>
    public static IReadOnlyDictionary<string, string[]> Extensions { get; } =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Pdf] = [".pdf"],
            [PlainText] = [".txt"],
            [Markdown] = [".md", ".markdown"],
            [WordDocument] = [".docx"],
            [PowerPoint] = [".pptx"],
            [Json] = [".json"]
        };

    public static IReadOnlySet<string> Allowed { get; } =
        new HashSet<string>(Extensions.Keys, StringComparer.OrdinalIgnoreCase);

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
