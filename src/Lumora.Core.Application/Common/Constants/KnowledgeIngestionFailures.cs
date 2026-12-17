using Lumora.Core.Application.Features.Agents.Services;

namespace Lumora.Core.Application.Common.Constants;

/// <summary>
/// Why indexing a knowledge file failed, as the stable code stored in the file's <c>ErrorMessage</c>. Clients show
/// their own text for each code and a general message for any other value, so codes are never renamed. Provider
/// details stay in the logs, never in the code.
/// </summary>
public static class KnowledgeIngestionFailures
{
    /// <summary>The provider refused or failed the file upload (for example a missing permission).</summary>
    public const string ProviderUploadFailed = "ProviderFileUploadFailed";

    /// <summary>The provider received the file but could not index it.</summary>
    public const string ProviderIndexingFailed = "ProviderFileIndexingFailed";

    /// <summary>The provider did not finish indexing in time.</summary>
    public const string ProviderIndexingTimeout = "ProviderFileIndexingTimeout";

    /// <summary>The provider connection is not configured.</summary>
    public const string ProviderNotConfigured = "ProviderNotConfigured";

    /// <summary>The agent has no ready knowledge store at the provider.</summary>
    public const string KnowledgeStoreNotReady = "KnowledgeStoreNotReady";

    /// <summary>The agent's runtime does not use knowledge files.</summary>
    public const string UnsupportedAgent = "UnsupportedAgent";

    /// <summary>The stored copy of the file was not found.</summary>
    public const string StoredFileMissing = "StoredFileMissing";

    /// <summary>Any other failure.</summary>
    public const string Unknown = "IngestionFailed";

    // The provider adapter's error codes, as Lumora.AI.Platform returns them.
    private static readonly IReadOnlyDictionary<string, string> ProviderCodes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ProviderFileUploadFailed"] = ProviderUploadFailed,
            ["ProviderFileIndexingFailed"] = ProviderIndexingFailed,
            ["ProviderFileIndexingTimeout"] = ProviderIndexingTimeout,
            ["InvalidConfiguration"] = ProviderNotConfigured
        };

    /// <summary>The code for a failure: its own code, the provider's code it carries, or <see cref="Unknown"/>.</summary>
    public static string CodeFor(Exception exception) => exception switch
    {
        KnowledgeIngestionException failure => failure.Code,
        InvalidOperationException { Message: var message } when ProviderCodes.TryGetValue(message, out var code) => code,
        _ => Unknown
    };
}
