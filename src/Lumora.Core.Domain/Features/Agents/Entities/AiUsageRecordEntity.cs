using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class AiUsageRecordEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid AgentId { get; set; }
    // Direct-chat usage references a chat message; group usage references a group message instead, or only its run
    // when the coordinator chose to stay silent and wrote no message.
    public Guid? SessionId { get; set; }
    public Guid? MessageId { get; set; }
    public Guid? GroupMessageId { get; set; }
    public Guid? GroupRunId { get; set; }
    public Guid AiModelDeploymentId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public long? InputTokenCount { get; set; }
    public long? OutputTokenCount { get; set; }
    public AiUsageCostStatus CostStatus { get; set; }
    public decimal? EstimatedCostUsd { get; set; }
    public string? PricingVersion { get; set; }
    public decimal? InputUsdPerMillionTokens { get; set; }
    public decimal? OutputUsdPerMillionTokens { get; set; }
    /// <summary>How many of the input tokens the provider served from its prompt cache, when it reported it.</summary>
    public long? CachedInputTokenCount { get; set; }
    // Input tokens the provider wrote to its prompt cache, and their price when the deployment has one (Phase 17).
    public long? CacheWriteTokenCount { get; set; }
    public decimal? CacheWriteUsdPerMillionTokens { get; set; }
    public decimal? CachedInputUsdPerMillionTokens { get; set; }
    // An evaluation run's model calls (its answers and their grading), so they count like chat (2026-11-20).
    public Guid? EvaluationRunId { get; set; }
    /// <summary>
    /// A product feature's or a voice session's model use (2026-11-27), for example <c>agentVoice</c> with the chat
    /// session, or a product key with its own record id. Set together with <see cref="FeatureReferenceId"/>, and only
    /// when no message, group or evaluation source is set.
    /// </summary>
    public string? FeatureKey { get; set; }
    public Guid? FeatureReferenceId { get; set; }
    /// <summary>Audio tokens of a voice response, part of the input and output counts; priced at the audio prices.</summary>
    public long? AudioInputTokenCount { get; set; }
    public long? AudioOutputTokenCount { get; set; }
    public decimal? AudioInputUsdPerMillionTokens { get; set; }
    public decimal? AudioOutputUsdPerMillionTokens { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public JsonDocument? Metadata { get; set; }
    public AgentChatMessageEntity? Message { get; set; }
}
