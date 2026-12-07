using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Access;

public enum AgentAccessRequirement
{
    Chat,
    View,
    Update,
    Provision,
    Publish,
    Archive,
    Restore,
    ManageKnowledge,
    Delete,
    ViewMembers,
    ManageMembers
}

// 2026-11-27: Permissions are the person's own agent permissions (AGENT_USE, …); Role is the closest earlier role.
public sealed record AgentMemberResponse(
    Guid UserId,
    string Email,
    string? FullName,
    AgentMemberRole Role,
    bool IsCreator,
    DateTime? AddedAt,
    IReadOnlyList<string>? Permissions = null);

public sealed record AgentMemberCandidateResponse(Guid UserId, string Email, string? FullName);

// Permissions (AGENT_USE, …) win over Role; Use is always included. Without either: Use.
public sealed record AddAgentMemberRequest(Guid UserId, AgentMemberRole? Role = null, IReadOnlyList<string>? Permissions = null);

public sealed record UpdateAgentMemberRoleRequest(AgentMemberRole? Role = null, IReadOnlyList<string>? Permissions = null);

// A department invited to the agent (2026-11-20): its direct members have Role.
public sealed record AgentDepartmentGrantResponse(Guid DepartmentId, string Name, int MemberCount, AgentMemberRole Role, DateTime AddedAt,
    IReadOnlyList<string>? Permissions = null);

public sealed record AgentDepartmentCandidateResponse(Guid DepartmentId, string Name, int MemberCount);

public sealed record AddAgentDepartmentRequest(Guid DepartmentId, AgentMemberRole? Role = null, IReadOnlyList<string>? Permissions = null);
