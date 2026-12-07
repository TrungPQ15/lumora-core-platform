using Lumora.AI.Platform.Foundry;

namespace Lumora.Core.Infrastructure.Features.Agents.Options;

public sealed class MicrosoftFoundryOptions
{
    public string ProjectEndpoint { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string? ApiVersion { get; set; }
    public int? NetworkTimeoutSeconds { get; set; }
    public int? MaxRetries { get; set; }

    // Token credential for Foundry: Default (DefaultAzureCredential), Developer (no managed identity probe) or
    // ManagedIdentity. Development uses Developer.
    public FoundryCredentialKind Credential { get; set; } = FoundryCredentialKind.Default;
    public string? ManagedIdentityClientId { get; set; }
}