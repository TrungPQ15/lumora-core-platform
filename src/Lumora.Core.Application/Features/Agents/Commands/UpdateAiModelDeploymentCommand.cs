using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Commands;

public sealed record UpdateAiModelDeploymentCommand(
    Guid Id,
    string DisplayName,
    AiModelType Type,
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
