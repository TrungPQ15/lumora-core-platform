using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Services;

internal static class AgentChatModels
{
    public static IEnumerable<AgentDeploymentModelEntity> Available(AgentEntity agent) =>
        agent.DeploymentModels.Where(model =>
            model.TenantId == agent.TenantId &&
            model.IsEnabled &&
            model.AiModelDeployment.IsEnabled &&
            model.AiModelDeployment.IsVisibleToAdmins &&
            model.AiModelDeployment.Type == AiModelType.Chat &&
            !string.IsNullOrWhiteSpace(model.AiModelDeployment.DeploymentName));

    // Without a requested model: the default one, or, when an admin disabled it, the agent's first other usable model
    // (groups and replies without a model choice keep working).
    public static AgentDeploymentModelEntity? Select(AgentEntity agent, Guid? deploymentId)
    {
        var available = Available(agent).ToArray();
        var candidates = available.Where(model =>
            deploymentId.HasValue ? model.AiModelDeploymentId == deploymentId : model.IsDefault).ToArray();
        if (candidates.Length == 1) return candidates[0];
        return deploymentId.HasValue || candidates.Length > 1 ? null : available.FirstOrDefault();
    }
}
