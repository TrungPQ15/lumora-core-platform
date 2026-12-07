using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Access;

public interface IAgentAccessService
{
    /// <summary>Returns null when allowed; NotFound when the agent is missing or hidden; Forbidden otherwise.</summary>
    Task<AppError?> AuthorizeAsync(
        Guid tenantId, Guid userId, Guid agentId, AgentAccessRequirement requirement, CancellationToken cancellationToken);

    /// <summary>The same check with permissions read for the user instead of the request's token (background work).</summary>
    Task<AppError?> AuthorizeWithPermissionsAsync(Guid tenantId, Guid userId, Guid agentId, AgentAccessRequirement requirement,
        IReadOnlyCollection<string> permissions, CancellationToken cancellationToken);

    Task<AgentResponse> DescribeAsync(Guid tenantId, Guid userId, AgentResponse agent, CancellationToken cancellationToken);

    // 2026-11-27: the agent permissions the caller may give others (their own; all for agent administrators).
    Task<AgentPermission> GrantableAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);

    /// <summary>Agents the user may open in management: all for tenant-wide viewers, else creator or Manage+ role.</summary>
    Task<IReadOnlyList<AgentListItemResponse>> FilterManageableAsync(
        Guid tenantId, Guid userId, IReadOnlyList<AgentListItemResponse> agents, CancellationToken cancellationToken);

    /// <summary>Agents the user may chat with: public ones, plus private ones they created or were invited to.</summary>
    Task<IReadOnlyList<AgentListItemResponse>> FilterChattableAsync(
        Guid tenantId, Guid userId, IReadOnlyList<AgentListItemResponse> agents, CancellationToken cancellationToken);
}

public sealed class AgentAccessService(
    IAgentMemberRepository members, ICurrentUser currentUser) : IAgentAccessService
{
    public Task<AppError?> AuthorizeAsync(
        Guid tenantId, Guid userId, Guid agentId, AgentAccessRequirement requirement, CancellationToken cancellationToken) =>
        AuthorizeWithPermissionsAsync(tenantId, userId, agentId, requirement, currentUser.Permissions, cancellationToken);

    public async Task<AppError?> AuthorizeWithPermissionsAsync(Guid tenantId, Guid userId, Guid agentId,
        AgentAccessRequirement requirement, IReadOnlyCollection<string> permissions, CancellationToken cancellationToken)
    {
        var subject = await members.GetAccessSubjectAsync(tenantId, agentId, cancellationToken);
        if (subject is null) return Errors.AgentErrors.NotFound;
        var role = await members.GetPermissionsAsync(tenantId, agentId, userId, cancellationToken);
        if (AgentAccessPolicy.IsSatisfied(requirement, subject, userId, role, permissions)) return null;
        return AgentAccessPolicy.CanSee(subject, userId, role, permissions)
            ? AgentAccessErrors.AccessDenied
            : Errors.AgentErrors.NotFound;
    }

    public async Task<AgentPermission> GrantableAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken)
    {
        var subject = await members.GetAccessSubjectAsync(tenantId, agentId, cancellationToken);
        if (subject is null) return AgentPermission.None;
        var own = await members.GetPermissionsAsync(tenantId, agentId, userId, cancellationToken);
        return AgentAccessPolicy.Grantable(subject, userId, own, currentUser.Permissions);
    }

    public async Task<AgentResponse> DescribeAsync(
        Guid tenantId, Guid userId, AgentResponse agent, CancellationToken cancellationToken)
    {
        var role = await members.GetPermissionsAsync(tenantId, agent.Id, userId, cancellationToken);
        var subject = new AgentAccessSubject(agent.Id, agent.Visibility, agent.CreatedByUserId);
        return agent with { Access = AgentAccessPolicy.Describe(subject, userId, role, currentUser.Permissions) };
    }

    public async Task<IReadOnlyList<AgentListItemResponse>> FilterManageableAsync(
        Guid tenantId, Guid userId, IReadOnlyList<AgentListItemResponse> agents, CancellationToken cancellationToken)
    {
        var roles = await members.GetPermissionsForUserAsync(tenantId, userId, cancellationToken);
        var permissions = currentUser.Permissions;
        var seesAll = permissions.Contains(Permissions.Agent.View, StringComparer.Ordinal);
        return agents
            .Select(agent => Describe(agent, userId, roles, permissions))
            .Where(agent => seesAll || agent.Access!.CanManage || agent.Access.CanDelete || agent.Access.CanManageMembers)
            .ToArray();
    }

    public async Task<IReadOnlyList<AgentListItemResponse>> FilterChattableAsync(
        Guid tenantId, Guid userId, IReadOnlyList<AgentListItemResponse> agents, CancellationToken cancellationToken)
    {
        var roles = await members.GetPermissionsForUserAsync(tenantId, userId, cancellationToken);
        var permissions = currentUser.Permissions;
        return agents
            .Select(agent => Describe(agent, userId, roles, permissions))
            .Where(agent => agent.Access!.CanChat)
            .ToArray();
    }

    private static AgentListItemResponse Describe(
        AgentListItemResponse agent,
        Guid userId,
        IReadOnlyDictionary<Guid, AgentPermission> roles,
        IReadOnlyCollection<string> permissions)
    {
        var subject = new AgentAccessSubject(agent.Id, agent.Visibility, agent.CreatedByUserId);
        var role = roles.GetValueOrDefault(agent.Id);
        return agent with { Access = AgentAccessPolicy.Describe(subject, userId, role, permissions) };
    }
}
