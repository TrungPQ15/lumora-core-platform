using System.Text.Json;
using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Access;

public interface IAgentMemberService
{
    Task<Result<IReadOnlyList<AgentMemberResponse>>> ListAsync(
        Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<AgentMemberCandidateResponse>>> ListCandidatesAsync(
        Guid tenantId, Guid userId, Guid agentId, string? searchTerm, CancellationToken cancellationToken);

    Task<Result<AgentMemberResponse>> AddAsync(
        Guid tenantId, Guid userId, Guid agentId, AddAgentMemberRequest request, CancellationToken cancellationToken);

    Task<Result<AgentMemberResponse>> UpdateRoleAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid memberUserId, UpdateAgentMemberRoleRequest request,
        CancellationToken cancellationToken);

    Task<Result> RemoveAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid memberUserId, CancellationToken cancellationToken);

    // Departments invited to the agent (2026-11-20).
    Task<Result<IReadOnlyList<AgentDepartmentGrantResponse>>> ListDepartmentsAsync(
        Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<AgentDepartmentCandidateResponse>>> ListDepartmentCandidatesAsync(
        Guid tenantId, Guid userId, Guid agentId, string? searchTerm, CancellationToken cancellationToken);

    Task<Result<AgentDepartmentGrantResponse>> AddDepartmentAsync(
        Guid tenantId, Guid userId, Guid agentId, AddAgentDepartmentRequest request, CancellationToken cancellationToken);

    Task<Result<AgentDepartmentGrantResponse>> UpdateDepartmentRoleAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid departmentId, UpdateAgentMemberRoleRequest request, CancellationToken cancellationToken);

    Task<Result> RemoveDepartmentAsync(Guid tenantId, Guid userId, Guid agentId, Guid departmentId, CancellationToken cancellationToken);
}

public sealed class AddAgentMemberRequestValidator : AbstractValidator<AddAgentMemberRequest>
{
    public AddAgentMemberRequestValidator()
    {
        RuleFor(request => request.UserId).NotEmpty();
        RuleFor(request => request.Role).IsInEnum().When(request => request.Role is not null);
        RuleFor(request => request.Permissions).Must(names => AgentPermissions.Parse(names!) is not null)
            .When(request => request.Permissions is not null).WithMessage("Unknown agent permission.")
            .WithErrorCode("AGENT_MEMBER_PERMISSION_UNKNOWN");
    }
}

public sealed class UpdateAgentMemberRoleRequestValidator : AbstractValidator<UpdateAgentMemberRoleRequest>
{
    public UpdateAgentMemberRoleRequestValidator()
    {
        RuleFor(request => request).Must(request => request.Role is not null || request.Permissions is not null)
            .WithMessage("Give the permissions (or a role).")
            .WithErrorCode("AGENT_MEMBER_PERMISSIONS_REQUIRED");
        RuleFor(request => request.Role).IsInEnum().When(request => request.Role is not null);
        RuleFor(request => request.Permissions).Must(names => AgentPermissions.Parse(names!) is not null)
            .When(request => request.Permissions is not null).WithMessage("Unknown agent permission.")
            .WithErrorCode("AGENT_MEMBER_PERMISSION_UNKNOWN");
    }
}

public sealed class AgentMemberService(
    IAgentMemberRepository members,
    IAgentAccessService access,
    ITenantUserRepository tenantUsers,
    IValidator<AddAgentMemberRequest> addValidator,
    IValidator<UpdateAgentMemberRoleRequest> updateValidator,
    IAuditLogWriter auditLogWriter,
    ILogger<AgentMemberService> logger) : IAgentMemberService
{
    private const int CandidateLimit = 20;

    public async Task<Result<IReadOnlyList<AgentMemberResponse>>> ListAsync(
        Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken)
    {
        var denied = await access.AuthorizeAsync(
            tenantId, userId, agentId, AgentAccessRequirement.ViewMembers, cancellationToken);
        if (denied is not null) return Result<IReadOnlyList<AgentMemberResponse>>.Failure(denied);

        var subject = (await members.GetAccessSubjectAsync(tenantId, agentId, cancellationToken))!;
        // The creator may have been deleted: the agent then has no owner row, only its members.
        var creator = subject.CreatedByUserId is { } creatorId ? await members.GetUserAsync(creatorId, cancellationToken) : null;
        var rows = await members.ListAsync(tenantId, agentId, cancellationToken);
        var result = new List<AgentMemberResponse>(rows.Count + 1);
        if (creator is not null)
            result.Add(new AgentMemberResponse(
                creator.UserId, creator.Email, creator.FullName, AgentMemberRole.Owner, true, null, AgentPermissions.Names(AgentPermission.All)));
        result.AddRange(rows
            .Where(row => row.UserId != subject.CreatedByUserId)
            .Select(row => Member(row.UserId, row.Email, row.FullName, row.Permissions, row.CreatedAt)));
        return Result<IReadOnlyList<AgentMemberResponse>>.Success(result);
    }

    public async Task<Result<IReadOnlyList<AgentMemberCandidateResponse>>> ListCandidatesAsync(
        Guid tenantId, Guid userId, Guid agentId, string? searchTerm, CancellationToken cancellationToken)
    {
        var denied = await access.AuthorizeAsync(
            tenantId, userId, agentId, AgentAccessRequirement.ManageMembers, cancellationToken);
        if (denied is not null) return Result<IReadOnlyList<AgentMemberCandidateResponse>>.Failure(denied);

        var subject = (await members.GetAccessSubjectAsync(tenantId, agentId, cancellationToken))!;
        var search = searchTerm?.Trim();
        if (search is { Length: > 100 }) search = search[..100];
        var candidates = await members.ListCandidatesAsync(
            tenantId, agentId, subject.CreatedByUserId, search, CandidateLimit, cancellationToken);
        return Result<IReadOnlyList<AgentMemberCandidateResponse>>.Success(candidates
            .Select(candidate => new AgentMemberCandidateResponse(candidate.UserId, candidate.Email, candidate.FullName))
            .ToArray());
    }

    public async Task<Result<AgentMemberResponse>> AddAsync(
        Guid tenantId, Guid userId, Guid agentId, AddAgentMemberRequest request, CancellationToken cancellationToken)
    {
        var validation = await addValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid) return Result<AgentMemberResponse>.Failure(AgentValidation.Error(validation));
        var denied = await access.AuthorizeAsync(
            tenantId, userId, agentId, AgentAccessRequirement.ManageMembers, cancellationToken);
        if (denied is not null) return Result<AgentMemberResponse>.Failure(denied);

        var subject = (await members.GetAccessSubjectAsync(tenantId, agentId, cancellationToken))!;
        if (request.UserId == subject.CreatedByUserId)
            return Result<AgentMemberResponse>.Failure(AgentAccessErrors.CreatorIsImplicitOwner);
        if (!await tenantUsers.IsActiveMemberAsync(tenantId, request.UserId, cancellationToken))
            return Result<AgentMemberResponse>.Failure(AgentAccessErrors.InviteeNotTenantMember);
        if (await members.GetAsync(tenantId, agentId, request.UserId, cancellationToken) is not null)
            return Result<AgentMemberResponse>.Failure(AgentAccessErrors.MemberAlreadyExists);
        var granted = Requested(request.Role, request.Permissions);
        if (!await CanGrantAsync(tenantId, userId, agentId, granted, AgentPermission.None, cancellationToken))
            return Result<AgentMemberResponse>.Failure(AgentAccessErrors.AccessDenied);

        var now = DateTime.UtcNow;
        var member = new AgentMemberEntity
        {
            TenantId = tenantId,
            AgentId = agentId,
            UserId = request.UserId,
            Permissions = granted,
            InvitedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };
        members.Add(member);
        if (!await members.SaveChangesAsync(cancellationToken))
            return Result<AgentMemberResponse>.Failure(AgentAccessErrors.MemberAlreadyExists);

        await AuditAsync(tenantId, userId, AuditActions.AgentMemberAdded, agentId,
            new { agentId, memberUserId = request.UserId, permissions = AgentPermissions.Names(granted) });
        var user = await members.GetUserAsync(request.UserId, cancellationToken);
        return Result<AgentMemberResponse>.Success(Member(request.UserId, user?.Email ?? string.Empty, user?.FullName, member.Permissions, member.CreatedAt));
    }

    public async Task<Result<AgentMemberResponse>> UpdateRoleAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid memberUserId, UpdateAgentMemberRoleRequest request,
        CancellationToken cancellationToken)
    {
        var validation = await updateValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid) return Result<AgentMemberResponse>.Failure(AgentValidation.Error(validation));
        var denied = await access.AuthorizeAsync(
            tenantId, userId, agentId, AgentAccessRequirement.ManageMembers, cancellationToken);
        if (denied is not null) return Result<AgentMemberResponse>.Failure(denied);

        var subject = (await members.GetAccessSubjectAsync(tenantId, agentId, cancellationToken))!;
        if (memberUserId == subject.CreatedByUserId)
            return Result<AgentMemberResponse>.Failure(AgentAccessErrors.CreatorIsImplicitOwner);
        var member = await members.GetAsync(tenantId, agentId, memberUserId, cancellationToken);
        if (member is null) return Result<AgentMemberResponse>.Failure(AgentAccessErrors.MemberNotFound);

        var previous = member.Permissions;
        var granted = Requested(request.Role, request.Permissions);
        if (!await CanGrantAsync(tenantId, userId, agentId, granted, previous, cancellationToken))
            return Result<AgentMemberResponse>.Failure(AgentAccessErrors.AccessDenied);
        member.Permissions = granted;
        member.UpdatedAt = DateTime.UtcNow;
        await members.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.AgentMemberRoleChanged, agentId,
            new { agentId, memberUserId, previousPermissions = AgentPermissions.Names(previous), permissions = AgentPermissions.Names(granted) });
        var user = await members.GetUserAsync(memberUserId, cancellationToken);
        return Result<AgentMemberResponse>.Success(Member(memberUserId, user?.Email ?? string.Empty, user?.FullName, member.Permissions, member.CreatedAt));
    }

    public async Task<Result> RemoveAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid memberUserId, CancellationToken cancellationToken)
    {
        var subject = await members.GetAccessSubjectAsync(tenantId, agentId, cancellationToken);
        if (subject is null) return Result.Failure(AgentErrors.NotFound);
        if (memberUserId == subject.CreatedByUserId) return Result.Failure(AgentAccessErrors.CreatorIsImplicitOwner);

        // Any invited member may leave an agent; removing someone else requires member management rights.
        if (memberUserId != userId)
        {
            var denied = await access.AuthorizeAsync(
                tenantId, userId, agentId, AgentAccessRequirement.ManageMembers, cancellationToken);
            if (denied is not null) return Result.Failure(denied);
        }

        var member = await members.GetAsync(tenantId, agentId, memberUserId, cancellationToken);
        if (member is null) return Result.Failure(AgentAccessErrors.MemberNotFound);
        members.Remove(member);
        await members.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.AgentMemberRemoved, agentId,
            new { agentId, memberUserId, permissions = AgentPermissions.Names(member.Permissions) });
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<AgentDepartmentGrantResponse>>> ListDepartmentsAsync(
        Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken)
    {
        var denied = await access.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ViewMembers, cancellationToken);
        if (denied is not null) return Result<IReadOnlyList<AgentDepartmentGrantResponse>>.Failure(denied);
        var rows = await members.ListDepartmentGrantsAsync(tenantId, agentId, cancellationToken);
        return Result<IReadOnlyList<AgentDepartmentGrantResponse>>.Success(rows
            .Select(row => Department(row.DepartmentId, row.Name, row.MemberCount, row.Permissions, row.CreatedAt)).ToArray());
    }

    public async Task<Result<IReadOnlyList<AgentDepartmentCandidateResponse>>> ListDepartmentCandidatesAsync(
        Guid tenantId, Guid userId, Guid agentId, string? searchTerm, CancellationToken cancellationToken)
    {
        var denied = await access.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ManageMembers, cancellationToken);
        if (denied is not null) return Result<IReadOnlyList<AgentDepartmentCandidateResponse>>.Failure(denied);
        var search = searchTerm?.Trim();
        if (search is { Length: > 100 }) search = search[..100];
        var rows = await members.ListDepartmentCandidatesAsync(tenantId, agentId, search, CandidateLimit, cancellationToken);
        return Result<IReadOnlyList<AgentDepartmentCandidateResponse>>.Success(rows
            .Select(row => new AgentDepartmentCandidateResponse(row.DepartmentId, row.Name, row.MemberCount)).ToArray());
    }

    public async Task<Result<AgentDepartmentGrantResponse>> AddDepartmentAsync(
        Guid tenantId, Guid userId, Guid agentId, AddAgentDepartmentRequest request, CancellationToken cancellationToken)
    {
        if (request.DepartmentId == Guid.Empty) return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.DepartmentNotFound);
        if (!IsValid(request.Role, request.Permissions)) return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.InvalidRole);
        var denied = await access.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ManageMembers, cancellationToken);
        if (denied is not null) return Result<AgentDepartmentGrantResponse>.Failure(denied);
        var department = await members.GetDepartmentAsync(tenantId, request.DepartmentId, cancellationToken);
        if (department is null) return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.DepartmentNotFound);
        if (await members.GetDepartmentGrantAsync(tenantId, agentId, request.DepartmentId, cancellationToken) is not null)
            return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.DepartmentAlreadyInvited);
        var granted = Requested(request.Role, request.Permissions);
        if (!await CanGrantAsync(tenantId, userId, agentId, granted, AgentPermission.None, cancellationToken))
            return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.AccessDenied);

        var now = DateTime.UtcNow;
        var grant = new AgentDepartmentGrantEntity
        {
            TenantId = tenantId,
            AgentId = agentId,
            DepartmentId = request.DepartmentId,
            Permissions = granted,
            InvitedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };
        members.AddDepartmentGrant(grant);
        if (!await members.SaveChangesAsync(cancellationToken))
            return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.DepartmentAlreadyInvited);
        await AuditAsync(tenantId, userId, AuditActions.AgentDepartmentAdded, agentId,
            new { agentId, departmentId = request.DepartmentId, permissions = AgentPermissions.Names(granted) });
        return Result<AgentDepartmentGrantResponse>.Success(Department(department.DepartmentId, department.Name, department.MemberCount, grant.Permissions, grant.CreatedAt));
    }

    public async Task<Result<AgentDepartmentGrantResponse>> UpdateDepartmentRoleAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid departmentId, UpdateAgentMemberRoleRequest request, CancellationToken cancellationToken)
    {
        if (!IsValid(request.Role, request.Permissions) || request.Role is null && request.Permissions is null)
            return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.InvalidRole);
        var denied = await access.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ManageMembers, cancellationToken);
        if (denied is not null) return Result<AgentDepartmentGrantResponse>.Failure(denied);
        var grant = await members.GetDepartmentGrantAsync(tenantId, agentId, departmentId, cancellationToken);
        if (grant is null) return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.DepartmentNotInvited);
        var previous = grant.Permissions;
        var granted = Requested(request.Role, request.Permissions);
        if (!await CanGrantAsync(tenantId, userId, agentId, granted, previous, cancellationToken))
            return Result<AgentDepartmentGrantResponse>.Failure(AgentAccessErrors.AccessDenied);
        grant.Permissions = granted;
        grant.UpdatedAt = DateTime.UtcNow;
        await members.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.AgentDepartmentRoleChanged, agentId,
            new { agentId, departmentId, previousPermissions = AgentPermissions.Names(previous), permissions = AgentPermissions.Names(granted) });
        var department = await members.GetDepartmentAsync(tenantId, departmentId, cancellationToken);
        return Result<AgentDepartmentGrantResponse>.Success(Department(departmentId, department?.Name ?? string.Empty, department?.MemberCount ?? 0,
            grant.Permissions, grant.CreatedAt));
    }

    public async Task<Result> RemoveDepartmentAsync(Guid tenantId, Guid userId, Guid agentId, Guid departmentId, CancellationToken cancellationToken)
    {
        var denied = await access.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ManageMembers, cancellationToken);
        if (denied is not null) return Result.Failure(denied);
        var grant = await members.GetDepartmentGrantAsync(tenantId, agentId, departmentId, cancellationToken);
        if (grant is null) return Result.Failure(AgentAccessErrors.DepartmentNotInvited);
        members.RemoveDepartmentGrant(grant);
        await members.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.AgentDepartmentRemoved, agentId,
            new { agentId, departmentId, permissions = AgentPermissions.Names(grant.Permissions) });
        return Result.Success();
    }

    // Permissions win over the earlier role; Use always comes with a share.
    private static AgentPermission Requested(AgentMemberRole? role, IReadOnlyList<string>? names) =>
        (names is not null ? AgentPermissions.Parse(names) ?? AgentPermission.None
            : role is { } value ? AgentPermissions.FromRole(value) : AgentPermission.Use) | AgentPermission.Use;

    private static bool IsValid(AgentMemberRole? role, IReadOnlyList<string>? names) =>
        (role is null || Enum.IsDefined(role.Value)) && (names is null || AgentPermissions.Parse(names) is not null);

    // Nobody gives a permission they do not hold (agent administrators hold them all); keeping what someone already
    // has is fine.
    private async Task<bool> CanGrantAsync(Guid tenantId, Guid userId, Guid agentId, AgentPermission requested,
        AgentPermission current, CancellationToken cancellationToken)
    {
        var added = requested & ~current;
        if (added == AgentPermission.None) return true;
        var grantable = await access.GrantableAsync(tenantId, userId, agentId, cancellationToken);
        return (added & ~grantable) == AgentPermission.None;
    }

    private static AgentMemberResponse Member(Guid userId, string email, string? fullName, AgentPermission permissions, DateTime? addedAt) =>
        new(userId, email, fullName, AgentPermissions.ToRole(permissions) ?? AgentMemberRole.Use, false, addedAt, AgentPermissions.Names(permissions));

    private static AgentDepartmentGrantResponse Department(Guid departmentId, string name, int memberCount, AgentPermission permissions,
        DateTime addedAt) =>
        new(departmentId, name, memberCount, AgentPermissions.ToRole(permissions) ?? AgentMemberRole.Use, addedAt, AgentPermissions.Names(permissions));

    private async Task AuditAsync(Guid tenantId, Guid userId, string action, Guid agentId, object metadata)
    {
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(
                tenantId, userId, action, AuditEntityTypes.AgentMember, agentId, AuditOutcome.Succeeded,
                null, null, null, JsonSerializer.SerializeToDocument(metadata)), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Agent member audit {Action} could not be written for {AgentId}.", action, agentId);
        }
    }
}
