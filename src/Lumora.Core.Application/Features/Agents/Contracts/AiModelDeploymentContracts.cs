using System.Text.Json;
using System.Text.Json.Serialization;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Contracts;

public sealed record AiModelDeploymentResponse(
    Guid Id,
    string DisplayName,
    AiModelType Type,
    string ModelName,
    string DeploymentName,
    bool IsDefault,
    bool IsEnabled,
    bool IsVisibleToAdmins,
    JsonDocument? Metadata,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    AiReasoningEffort? ReasoningEffort,
    decimal? InputUsdPerMillionTokens,
    decimal? CachedInputUsdPerMillionTokens,
    decimal? OutputUsdPerMillionTokens,
    decimal? CacheWriteUsdPerMillionTokens = null,
    decimal? AudioInputUsdPerMillionTokens = null,
    decimal? AudioOutputUsdPerMillionTokens = null);

public sealed record CreateAiModelDeploymentRequest(
    string DisplayName,
    [property: JsonRequired] AiModelType Type,
    string ModelName,
    string DeploymentName,
    bool IsDefault = false,
    bool IsEnabled = true,
    bool IsVisibleToAdmins = true,
    JsonDocument? Metadata = null,
    AiReasoningEffort? ReasoningEffort = null,
    decimal? InputUsdPerMillionTokens = null,
    decimal? CachedInputUsdPerMillionTokens = null,
    decimal? OutputUsdPerMillionTokens = null,
    decimal? CacheWriteUsdPerMillionTokens = null,
    decimal? AudioInputUsdPerMillionTokens = null,
    decimal? AudioOutputUsdPerMillionTokens = null);

public sealed record UpdateAiModelDeploymentRequest(
    string DisplayName,
    [property: JsonRequired] AiModelType Type,
    string ModelName,
    string DeploymentName,
    bool IsDefault = false,
    bool IsVisibleToAdmins = true,
    JsonDocument? Metadata = null,
    AiReasoningEffort? ReasoningEffort = null,
    decimal? InputUsdPerMillionTokens = null,
    decimal? CachedInputUsdPerMillionTokens = null,
    decimal? OutputUsdPerMillionTokens = null,
    decimal? CacheWriteUsdPerMillionTokens = null,
    decimal? AudioInputUsdPerMillionTokens = null,
    decimal? AudioOutputUsdPerMillionTokens = null);
