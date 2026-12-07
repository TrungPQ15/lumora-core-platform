using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Usage;

/// <summary>
/// Who used a model and for what: a product feature (a writing grade, a speaking exam) or a voice session. The key is
/// stable text (for example <see cref="AiFeatureUsageKeys.AgentVoice"/>); the reference is that feature's own record.
/// </summary>
public sealed record AiFeatureUsageSource(Guid TenantId, Guid UserId, Guid AgentId, string FeatureKey, Guid ReferenceId);

public static class AiFeatureUsageKeys
{
    /// <summary>A voice conversation with an agent; the reference is its chat session.</summary>
    public const string AgentVoice = "agentVoice";
}

/// <summary>
/// Records the model cost of work outside the text chat (voice responses and product features) in
/// <c>AiUsageRecords</c>, priced with the model deployment's prices, so it counts against the plan's usage limits.
/// </summary>
public interface IAiFeatureUsageRecorder
{
    /// <summary>One text model call with the token counts the provider reported.</summary>
    Task RecordTextAsync(AiFeatureUsageSource source, string modelDeploymentName, long? inputTokens, long? outputTokens,
        long? cachedInputTokens, long? cacheWriteTokens, CancellationToken cancellationToken);

    /// <summary>
    /// One voice response, priced with the voice agent's own prices (text and audio separately); unpriced when the
    /// voice agent has none. The model deployment only links the record to the agent's model.
    /// </summary>
    Task RecordVoiceAsync(AiFeatureUsageSource source, string modelDeploymentName, AiUsagePrice? voicePrice,
        AiRealtimeVoiceUsage usage, CancellationToken cancellationToken);
}

public sealed class AiFeatureUsageRecorder(
    IAiModelDeploymentRepository deployments,
    IAiUsagePricing pricing,
    TimeProvider timeProvider,
    ILogger<AiFeatureUsageRecorder> logger) : IAiFeatureUsageRecorder
{
    public async Task RecordTextAsync(AiFeatureUsageSource source, string modelDeploymentName, long? inputTokens,
        long? outputTokens, long? cachedInputTokens, long? cacheWriteTokens, CancellationToken cancellationToken)
    {
        var deployment = await FindAsync(source, modelDeploymentName, cancellationToken);
        if (deployment is null) return;
        var price = pricing.GetPrice(deployment);
        var hasUsage = inputTokens is >= 0 && outputTokens is >= 0;
        var cached = hasUsage ? Math.Clamp(cachedInputTokens ?? 0, 0, inputTokens!.Value) : 0;
        var written = hasUsage ? Math.Clamp(cacheWriteTokens ?? 0, 0, inputTokens!.Value - cached) : 0;
        var record = Record(source, deployment, price);
        record.InputTokenCount = hasUsage ? inputTokens : null;
        record.OutputTokenCount = hasUsage ? outputTokens : null;
        record.CachedInputTokenCount = hasUsage ? cached : null;
        record.CacheWriteTokenCount = hasUsage ? written : null;
        record.CostStatus = !hasUsage ? AiUsageCostStatus.UsageUnavailable
            : price is null ? AiUsageCostStatus.Unpriced : AiUsageCostStatus.Estimated;
        record.EstimatedCostUsd = hasUsage && price is not null
            ? price.Estimate(inputTokens!.Value, outputTokens!.Value, cached, written)
            : null;
        await deployments.AddUsageRecordAsync(record, cancellationToken);
    }

    public async Task RecordVoiceAsync(AiFeatureUsageSource source, string modelDeploymentName,
        AiUsagePrice? voicePrice, AiRealtimeVoiceUsage usage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(usage);
        var deployment = await FindAsync(source, modelDeploymentName, cancellationToken);
        if (deployment is null) return;
        var price = voicePrice;
        var cost = price?.EstimateVoice(usage.InputTextTokens, usage.InputAudioTokens, usage.CachedInputTextTokens,
            usage.CachedInputAudioTokens, usage.OutputTextTokens, usage.OutputAudioTokens);
        if (cost is null)
            logger.LogWarning("Voice usage is not priced: the voice agent has no prices. AgentId={AgentId}, FeatureKey={FeatureKey}",
                source.AgentId, source.FeatureKey);
        var record = Record(source, deployment, price);
        record.InputTokenCount = usage.InputTokens;
        record.OutputTokenCount = usage.OutputTokens;
        record.CachedInputTokenCount = usage.CachedInputTextTokens + usage.CachedInputAudioTokens;
        record.AudioInputTokenCount = usage.InputAudioTokens;
        record.AudioOutputTokenCount = usage.OutputAudioTokens;
        record.CostStatus = cost is null ? AiUsageCostStatus.Unpriced : AiUsageCostStatus.Estimated;
        record.EstimatedCostUsd = cost;
        await deployments.AddUsageRecordAsync(record, cancellationToken);
    }

    private async Task<AiModelDeploymentEntity?> FindAsync(AiFeatureUsageSource source, string modelDeploymentName,
        CancellationToken cancellationToken)
    {
        var deployment = string.IsNullOrWhiteSpace(modelDeploymentName)
            ? null
            : await deployments.GetByDeploymentNameAsync(modelDeploymentName, cancellationToken);
        if (deployment is null)
            logger.LogWarning(
                "Model usage was not recorded: the deployment is not in the model catalog. FeatureKey={FeatureKey}",
                source.FeatureKey);
        return deployment;
    }

    private AiUsageRecordEntity Record(AiFeatureUsageSource source, AiModelDeploymentEntity deployment,
        AiUsagePrice? price) => new()
        {
            TenantId = source.TenantId,
            UserId = source.UserId,
            AgentId = source.AgentId,
            FeatureKey = source.FeatureKey,
            FeatureReferenceId = source.ReferenceId,
            AiModelDeploymentId = deployment.Id,
            Provider = AgentProviderNames.MicrosoftFoundry,
            PricingVersion = price?.Version,
            InputUsdPerMillionTokens = price?.InputUsdPerMillionTokens,
            OutputUsdPerMillionTokens = price?.OutputUsdPerMillionTokens,
            CachedInputUsdPerMillionTokens = price?.CachedInputUsdPerMillionTokens,
            CacheWriteUsdPerMillionTokens = price?.CacheWriteUsdPerMillionTokens,
            AudioInputUsdPerMillionTokens = price?.AudioInputUsdPerMillionTokens,
            AudioOutputUsdPerMillionTokens = price?.AudioOutputUsdPerMillionTokens,
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime
        };
}
