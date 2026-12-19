using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Agents.Services;

internal static class AiModelDeploymentMapper
{
    public static AiModelDeploymentResponse Map(AiModelDeploymentEntity deployment) => new(
        deployment.Id,
        deployment.DisplayName,
        deployment.Type,
        deployment.ModelName,
        deployment.DeploymentName,
        deployment.IsDefault,
        deployment.IsEnabled,
        deployment.IsVisibleToAdmins,
        deployment.Metadata,
        deployment.CreatedAt,
        deployment.UpdatedAt,
        deployment.ReasoningEffort,
        deployment.InputUsdPerMillionTokens,
        deployment.CachedInputUsdPerMillionTokens,
        deployment.OutputUsdPerMillionTokens,
        deployment.CacheWriteUsdPerMillionTokens,
        deployment.AudioInputUsdPerMillionTokens,
        deployment.AudioOutputUsdPerMillionTokens);
}
