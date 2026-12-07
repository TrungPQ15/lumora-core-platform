using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;

namespace Lumora.Core.Application.Features.Agents.Access;

/// <summary>
/// Background work (group runs now; automations and connector syncs later) runs for the person who started it (P8-D3).
/// Before each step it re-reads that person's tenant membership, permissions and access to the agents, from the
/// database rather than a token, so access removed while the work runs stops it. Object reads re-read the workspace
/// role and object security policies on their own (OntologyObjectService).
/// </summary>
public interface IDelegatedPrincipalService
{
    Task<bool> CanContinueAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken);
}

public sealed class DelegatedPrincipalService(
    ITenantMembershipService memberships, IUserAccessService userAccess, IAgentAccessService agentAccess) : IDelegatedPrincipalService
{
    public async Task<bool> CanContinueAsync(
        Guid tenantId, Guid userId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken)
    {
        if (!await memberships.IsActiveMemberAsync(tenantId, userId, cancellationToken)) return false;
        var permissions = (await userAccess.GetAsync(userId, tenantId, cancellationToken)).Permissions;
        foreach (var agentId in agentIds)
            if (await agentAccess.AuthorizeWithPermissionsAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, permissions,
                    cancellationToken) is not null)
                return false;
        return true;
    }
}
