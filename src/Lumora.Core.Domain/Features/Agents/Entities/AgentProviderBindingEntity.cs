using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class AgentProviderBindingEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? ProviderAgentId { get; set; }
    public string? ProviderAgentName { get; set; }
    public string? ProviderAgentVersion { get; set; }
    public string? ProviderProjectId { get; set; }
    public string? ProviderProjectName { get; set; }
    public string? ProviderEndpoint { get; set; }
    public string? ProviderVectorStoreId { get; set; }
    public string ModelDeploymentName { get; set; } = string.Empty;
    public AgentRuntimeType RuntimeType { get; set; } = AgentRuntimeType.Prompt;
    public AgentInteractionMode InteractionMode { get; set; } = AgentInteractionMode.Text;
    /// <summary>
    /// What a voice agent's conversations cost, in USD per million tokens (2026-11-27). The model behind a voice agent is
    /// set in the provider's voice agent, so its prices belong to the voice agent rather than to a model deployment.
    /// Text tokens use the text prices, audio tokens the audio prices and cached tokens the cached price.
    /// </summary>
    public decimal? VoiceTextInputUsdPerMillionTokens { get; set; }
    public decimal? VoiceCachedInputUsdPerMillionTokens { get; set; }
    public decimal? VoiceTextOutputUsdPerMillionTokens { get; set; }
    public decimal? VoiceAudioInputUsdPerMillionTokens { get; set; }
    public decimal? VoiceAudioOutputUsdPerMillionTokens { get; set; }
    public AgentProviderBindingStatus Status { get; set; } = AgentProviderBindingStatus.Provisioning;
    public bool IsActive { get; set; }
    public JsonDocument? Metadata { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public AgentEntity Agent { get; set; } = null!;
}