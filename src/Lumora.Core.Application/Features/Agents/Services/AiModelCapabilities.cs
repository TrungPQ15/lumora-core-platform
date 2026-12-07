using System.Text.Json;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Agents.Services;

internal static class AiModelCapabilities
{
    public const string SupportsTemperatureKey = "supportsTemperature";

    // Reasoning deployments reject sampling parameters: a deployment with a reasoning effort is one, and admins can
    // also declare it in catalog metadata.
    public static bool SupportsTemperature(AiModelDeploymentEntity deployment) =>
        deployment.ReasoningEffort is null && !DeclaresNoTemperature(deployment);

    private static bool DeclaresNoTemperature(AiModelDeploymentEntity deployment) =>
        deployment.Metadata is { RootElement: { ValueKind: JsonValueKind.Object } root } &&
        root.TryGetProperty(SupportsTemperatureKey, out var value) &&
        value.ValueKind == JsonValueKind.False;

    /// <summary>The provider's value for the deployment's reasoning effort ("minimal", "xhigh", …), or null.</summary>
    public static string? ReasoningEffort(AiModelDeploymentEntity deployment) =>
        deployment.ReasoningEffort?.ToString().ToLowerInvariant();

    public const string SupportsReasoningSummaryKey = "supportsReasoningSummary";

    // Only reasoning deployments return summaries; admins opt in explicitly, so the default is off.
    public static bool SupportsReasoningSummary(AiModelDeploymentEntity deployment) =>
        deployment.Metadata is { RootElement: { ValueKind: JsonValueKind.Object } root } &&
        root.TryGetProperty(SupportsReasoningSummaryKey, out var value) &&
        value.ValueKind == JsonValueKind.True;
}
