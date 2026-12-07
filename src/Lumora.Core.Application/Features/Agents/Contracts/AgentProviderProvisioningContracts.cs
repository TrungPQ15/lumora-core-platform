using System.Globalization;
using System.Text.Json;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Contracts;

public sealed record ProvisionAgentRequest(
    string Provider = AgentProviderNames.MicrosoftFoundry,
    bool EnableFileSearch = false,
    AgentInteractionMode? InteractionMode = null,
    string? ProviderAgentName = null,
    string? ProviderAgentVersion = null,
    AgentVoicePrices? VoicePrices = null);

/// <summary>
/// A voice agent's prices in USD per million tokens: text input, cached input (optional; text input price when empty),
/// text output, audio input and audio output. Voice usage counts against plan limits only once the text, audio input and
/// audio output prices are all set.
/// </summary>
public sealed record AgentVoicePrices(
    decimal? TextInput, decimal? CachedInput, decimal? TextOutput, decimal? AudioInput, decimal? AudioOutput)
{
    public static AgentVoicePrices? Of(AgentProviderBindingEntity binding) =>
        binding.InteractionMode != AgentInteractionMode.Voice ? null : new(
            binding.VoiceTextInputUsdPerMillionTokens, binding.VoiceCachedInputUsdPerMillionTokens,
            binding.VoiceTextOutputUsdPerMillionTokens, binding.VoiceAudioInputUsdPerMillionTokens,
            binding.VoiceAudioOutputUsdPerMillionTokens);

    /// <summary>The price used to estimate a voice response, or null while a required price is missing.</summary>
    public Interfaces.AiUsagePrice? ToUsagePrice() =>
        TextInput is decimal input && TextOutput is decimal output && AudioInput is decimal audioIn &&
        AudioOutput is decimal audioOut
            ? new(string.Create(CultureInfo.InvariantCulture,
                    $"voice:{input:0.########}/{CachedInput?.ToString("0.########", CultureInfo.InvariantCulture) ?? "-"}/{output:0.########}/a{audioIn:0.########}:{audioOut:0.########}"),
                input, output, CachedInput, null, audioIn, audioOut)
            : null;
}

public sealed record AgentProviderBindingResponse(
    Guid Id,
    Guid AgentId,
    string Provider,
    string? ProviderAgentId,
    string? ProviderAgentName,
    string? ProviderAgentVersion,
    string? ProviderProjectId,
    string? ProviderProjectName,
    string? ProviderEndpoint,
    string? ProviderVectorStoreId,
    string ModelDeploymentName,
    AgentRuntimeType RuntimeType,
    AgentInteractionMode InteractionMode,
    AgentProviderBindingStatus Status,
    bool IsActive,
    AgentVoicePrices? VoicePrices = null);
