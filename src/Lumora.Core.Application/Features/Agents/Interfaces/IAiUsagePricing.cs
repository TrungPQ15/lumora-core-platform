using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAiUsagePricing
{
    AiUsagePrice? GetPrice(AiModelDeploymentEntity deployment);
}

/// <summary>USD per million tokens. Cached input tokens cost <see cref="CachedInputUsdPerMillionTokens"/>, or the
/// input price when the model has no cached price. Input tokens written to the prompt cache (GPT-5.6 and later) cost
/// <see cref="CacheWriteUsdPerMillionTokens"/> instead of the input price when the model has one.</summary>
public sealed record AiUsagePrice(
    string Version, decimal InputUsdPerMillionTokens, decimal OutputUsdPerMillionTokens,
    decimal? CachedInputUsdPerMillionTokens = null, decimal? CacheWriteUsdPerMillionTokens = null,
    decimal? AudioInputUsdPerMillionTokens = null, decimal? AudioOutputUsdPerMillionTokens = null)
{
    /// <summary>
    /// The cost of one voice response: text tokens at the text prices, audio tokens at the audio prices, and cached
    /// tokens (text or audio) at the cached price. Null when audio was used but the model has no audio price.
    /// </summary>
    public decimal? EstimateVoice(long inputText, long inputAudio, long cachedText, long cachedAudio, long outputText,
        long outputAudio)
    {
        if (new[] { inputText, inputAudio, cachedText, cachedAudio, outputText, outputAudio }.Any(value => value < 0))
            throw new ArgumentOutOfRangeException(nameof(inputText), "Token counts cannot be negative.");
        if ((inputAudio > 0 && AudioInputUsdPerMillionTokens is null) ||
            (outputAudio > 0 && AudioOutputUsdPerMillionTokens is null))
            return null;
        var textCached = Math.Min(cachedText, inputText);
        var audioCached = Math.Min(cachedAudio, inputAudio);
        var cachedPrice = CachedInputUsdPerMillionTokens ?? InputUsdPerMillionTokens;
        return ((inputText - textCached) * InputUsdPerMillionTokens +
                (inputAudio - audioCached) * (AudioInputUsdPerMillionTokens ?? 0m) +
                (textCached + audioCached) * cachedPrice +
                outputText * OutputUsdPerMillionTokens +
                outputAudio * (AudioOutputUsdPerMillionTokens ?? 0m)) / 1_000_000m;
    }

    public decimal Estimate(long inputTokens, long outputTokens, long cachedInputTokens = 0, long cacheWriteTokens = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(inputTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(outputTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(cachedInputTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(cacheWriteTokens);
        var cached = Math.Min(cachedInputTokens, inputTokens);
        var written = Math.Min(cacheWriteTokens, inputTokens - cached);
        return ((inputTokens - cached - written) * InputUsdPerMillionTokens +
                cached * (CachedInputUsdPerMillionTokens ?? InputUsdPerMillionTokens) +
                written * (CacheWriteUsdPerMillionTokens ?? InputUsdPerMillionTokens) +
                outputTokens * OutputUsdPerMillionTokens) / 1_000_000m;
    }
}
