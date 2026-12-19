using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Commands;

public sealed record CreateAiModelDeploymentCommand(
    string DisplayName,
    AiModelType Type,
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
