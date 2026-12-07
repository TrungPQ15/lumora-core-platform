using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Access;

/// <summary>
/// Per-agent authorization. The creator is the implicit Owner; other users get their invited role. Deleting an agent
/// and managing its members stay with the agent's Owner. Tenant-wide Agent.* permissions let administrators manage
/// every agent, but chatting with a private agent always requires an agent role.
/// </summary>
public static class AgentAccessPolicy
{
    // 2026-11-27: separate permissions per person and department (Use, Manage, Publish, Delete, Share); the creator holds
    // all of them.
    public static AgentPermission EffectivePermissions(AgentAccessSubject agent, Guid userId, AgentPermission memberPermissions) =>
        agent.CreatedByUserId == userId ? AgentPermission.All : memberPermissions;

    public static bool IsSatisfied(
        AgentAccessRequirement requirement,
        AgentAccessSubject agent,
        Guid userId,
        AgentPermission memberPermissions,
        IReadOnlyCollection<string> permissions)
    {
        var granted = EffectivePermissions(agent, userId, memberPermissions);
        bool Holds(AgentPermission permission) => (granted & permission) != 0;
        // Any permission beyond Use lets the person see the agent's setup and members.
        var seesSetup = (granted & ~AgentPermission.Use) != 0;
        bool Has(string permission) => permissions.Contains(permission, StringComparer.Ordinal);

        return requirement switch
        {
            AgentAccessRequirement.Chat => Has(Permissions.Agent.Chat) &&
                (agent.Visibility == AgentVisibility.Public || granted != AgentPermission.None),
            AgentAccessRequirement.View => Has(Permissions.Agent.View) || seesSetup,
            AgentAccessRequirement.Update => Has(Permissions.Agent.Update) || Holds(AgentPermission.Manage),
            AgentAccessRequirement.Provision => Has(Permissions.Agent.Provision) || Holds(AgentPermission.Manage),
            AgentAccessRequirement.Publish => Has(Permissions.Agent.Publish) || Holds(AgentPermission.Publish),
            AgentAccessRequirement.Archive => Has(Permissions.Agent.Archive) || Holds(AgentPermission.Manage),
            AgentAccessRequirement.Restore => Has(Permissions.Agent.Restore) || Holds(AgentPermission.Manage),
            AgentAccessRequirement.ManageKnowledge => Has(Permissions.Agent.ManageKnowledge) || Holds(AgentPermission.Manage),
            AgentAccessRequirement.Delete => Has(Permissions.Agent.Delete) || Holds(AgentPermission.Delete),
            AgentAccessRequirement.ViewMembers => Has(Permissions.Agent.View) || seesSetup,
            AgentAccessRequirement.ManageMembers => Has(Permissions.Agent.Update) || Holds(AgentPermission.Share),
            _ => false
        };
    }

    private static readonly string[] AdministrativePermissions =
    [
        Permissions.Agent.View, Permissions.Agent.Update, Permissions.Agent.Delete, Permissions.Agent.Provision,
        Permissions.Agent.Publish, Permissions.Agent.Archive, Permissions.Agent.Restore,
        Permissions.Agent.ManageKnowledge
    ];

    // Users who cannot see an agent at all get NotFound instead of Forbidden so private agents are not disclosed.
    public static bool CanSee(
        AgentAccessSubject agent, Guid userId, AgentPermission memberPermissions, IReadOnlyCollection<string> permissions) =>
        agent.Visibility == AgentVisibility.Public ||
        EffectivePermissions(agent, userId, memberPermissions) != AgentPermission.None ||
        AdministrativePermissions.Any(permission => permissions.Contains(permission, StringComparer.Ordinal));

    /// <summary>
    /// What the caller may grant on the agent: their own permissions, or every permission for tenant administrators of
    /// agents (CAN_UPDATE_AGENT).
    /// </summary>
    public static AgentPermission Grantable(AgentAccessSubject agent, Guid userId, AgentPermission memberPermissions,
        IReadOnlyCollection<string> permissions) =>
        permissions.Contains(Permissions.Agent.Update, StringComparer.Ordinal)
            ? AgentPermission.All
            : EffectivePermissions(agent, userId, memberPermissions);

    // CanManage/CanDelete reflect the agent permissions only; clients combine them with tenant-wide permissions.
    public static AgentAccessResponse Describe(
        AgentAccessSubject agent, Guid userId, AgentPermission memberPermissions, IReadOnlyCollection<string> permissions)
    {
        var granted = EffectivePermissions(agent, userId, memberPermissions);
        return new AgentAccessResponse(
            AgentPermissions.ToRole(granted),
            agent.CreatedByUserId == userId,
            IsSatisfied(AgentAccessRequirement.Chat, agent, userId, memberPermissions, permissions),
            granted.HasFlag(AgentPermission.Manage),
            granted.HasFlag(AgentPermission.Delete),
            IsSatisfied(AgentAccessRequirement.ManageMembers, agent, userId, memberPermissions, permissions),
            AgentPermissions.Names(granted),
            AgentPermissions.Names(Grantable(agent, userId, memberPermissions, permissions)));
    }
}
