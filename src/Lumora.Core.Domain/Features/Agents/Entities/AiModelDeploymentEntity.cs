using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class AiModelDeploymentEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string DisplayName { get; set; } = string.Empty;
    public AiModelType Type { get; set; }
    public string ModelName { get; set; } = string.Empty;
    public string DeploymentName { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public bool IsEnabled { get; set; } = true;
    // In the trash since (deletion and retention, 2026-11-26): hidden, restorable until its retention period deletes it.
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public bool IsVisibleToAdmins { get; set; } = true;
    /// <summary>Reasoning effort sent with every request; null keeps the provider's default.</summary>
    public AiReasoningEffort? ReasoningEffort { get; set; }
    /// <summary>Provider list prices in USD per million tokens, used to estimate usage cost; null when not priced.</summary>
    public decimal? InputUsdPerMillionTokens { get; set; }
    /// <summary>Price of input tokens served from the provider's prompt cache; null charges them as input.</summary>
    public decimal? CachedInputUsdPerMillionTokens { get; set; }
    // Price of input tokens written to the prompt cache (GPT-5.6 and later may bill writes); null bills them as input.
    public decimal? CacheWriteUsdPerMillionTokens { get; set; }
    public decimal? OutputUsdPerMillionTokens { get; set; }
    /// <summary>Prices of audio tokens heard and spoken by a voice model (RealtimeAudio); null when not priced.</summary>
    public decimal? AudioInputUsdPerMillionTokens { get; set; }
    public decimal? AudioOutputUsdPerMillionTokens { get; set; }
    public JsonDocument? Metadata { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<AgentDeploymentModelEntity> AgentDeploymentModels { get; set; } = [];
}
