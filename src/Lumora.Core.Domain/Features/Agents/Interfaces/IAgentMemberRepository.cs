using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

public sealed record AgentMemberReadModel(
    Guid UserId,
    string Email,
    string? FullName,
    AgentPermission Permissions,
    Guid? InvitedByUserId,
    DateTime CreatedAt);

public sealed record AgentMemberCandidateReadModel(Guid UserId, string Email, string? FullName);

public sealed record AgentAccessSubject(Guid AgentId, AgentVisibility Visibility, Guid? CreatedByUserId);

public sealed record AgentDepartmentGrantReadModel(Guid DepartmentId, string Name, int MemberCount, AgentPermission Permissions, DateTime CreatedAt);

public sealed record AgentDepartmentCandidateReadModel(Guid DepartmentId, string Name, int MemberCount);

public interface IAgentMemberRepository
{
    Task<AgentAccessSubject?> GetAccessSubjectAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    // The user's permissions on the agent: their own invitation plus the grants of the departments they belong to
    // directly (the union); None without any.
    Task<AgentPermission> GetPermissionsAsync(Guid tenantId, Guid agentId, Guid userId, CancellationToken cancellationToken);

    Task<AgentMemberEntity?> GetAsync(Guid tenantId, Guid agentId, Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentMemberReadModel>> ListAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    // Active tenant members that are neither the agent creator nor already invited.
    Task<IReadOnlyList<AgentMemberCandidateReadModel>> ListCandidatesAsync(
        Guid tenantId,
        Guid agentId,
        Guid? creatorUserId,
        string? searchTerm,
        int limit,
        CancellationToken cancellationToken);

    // Permissions per agent, as GetPermissionsAsync (agents without any are left out).
    Task<IReadOnlyDictionary<Guid, AgentPermission>> GetPermissionsForUserAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<AgentMemberCandidateReadModel?> GetUserAsync(Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentDepartmentGrantReadModel>> ListDepartmentGrantsAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    // Departments of the tenant not yet invited to the agent.
    Task<IReadOnlyList<AgentDepartmentCandidateReadModel>> ListDepartmentCandidatesAsync(
        Guid tenantId, Guid agentId, string? searchTerm, int limit, CancellationToken cancellationToken);

    Task<AgentDepartmentCandidateReadModel?> GetDepartmentAsync(Guid tenantId, Guid departmentId, CancellationToken cancellationToken);

    // Tracked.
    Task<AgentDepartmentGrantEntity?> GetDepartmentGrantAsync(Guid tenantId, Guid agentId, Guid departmentId, CancellationToken cancellationToken);

    void AddDepartmentGrant(AgentDepartmentGrantEntity grant);

    void RemoveDepartmentGrant(AgentDepartmentGrantEntity grant);

    void Add(AgentMemberEntity member);

    void Remove(AgentMemberEntity member);

    // Returns false when the same user was invited concurrently.
    Task<bool> SaveChangesAsync(CancellationToken cancellationToken);
}
