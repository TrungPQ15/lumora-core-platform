namespace Lumora.Core.Application.Common.Constants;

public static class KnowledgeFileContentTypes
{
    public const string Pdf = "application/pdf";
    public const string PlainText = "text/plain";
    public const string Markdown = "text/markdown";
    public const string WordDocument = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    public static IReadOnlySet<string> Allowed { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Pdf,
        PlainText,
        Markdown,
        WordDocument
    };
}