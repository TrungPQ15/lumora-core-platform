using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Access;

public static class AgentAccessErrors
{
    public static readonly AppError AccessDenied = new(
        "AGENT_ACCESS_DENIED", "You do not have the required role on this agent.", ErrorType.Forbidden);
    public static readonly AppError MemberNotFound = new(
        "AGENT_ACCESS_MEMBER_NOT_FOUND", "The user is not a member of this agent.", ErrorType.NotFound);
    public static readonly AppError MemberAlreadyExists = new(
        "AGENT_ACCESS_MEMBER_ALREADY_EXISTS", "The user already has access to this agent.", ErrorType.Conflict);
    public static readonly AppError CreatorIsImplicitOwner = new(
        "AGENT_ACCESS_CREATOR_IS_IMPLICIT_OWNER", "The agent creator is always its owner and cannot be changed or removed.", ErrorType.Validation);
    public static readonly AppError DepartmentNotFound = new(
        "AGENT_ACCESS_DEPARTMENT_NOT_FOUND", "The department was not found in this workspace.", ErrorType.NotFound);
    public static readonly AppError DepartmentAlreadyInvited = new(
        "AGENT_ACCESS_DEPARTMENT_ALREADY_INVITED", "The department already has access to this agent.", ErrorType.Conflict);
    public static readonly AppError DepartmentNotInvited = new(
        "AGENT_ACCESS_DEPARTMENT_NOT_INVITED", "The department has no access to this agent.", ErrorType.NotFound);
    public static readonly AppError InvalidRole = new(
        "AGENT_ACCESS_INVALID_ROLE", "Choose Use, Manage or Owner.", ErrorType.Validation);
    public static readonly AppError InviteeNotTenantMember = new(
        "AGENT_ACCESS_INVITEE_NOT_TENANT_MEMBER", "Only active members of this workspace can be invited to an agent.", ErrorType.Validation);
}
