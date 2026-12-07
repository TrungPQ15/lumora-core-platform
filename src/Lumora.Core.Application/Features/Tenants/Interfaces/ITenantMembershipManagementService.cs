using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Tenants.Contracts;

namespace Lumora.Core.Application.Features.Tenants.Interfaces;

public interface ITenantMembershipManagementService
{
    Task<Result<PagedResult<TenantManagementMemberResponse>>> ListAsync(
        Guid tenantId,
        PageQuery query,
        CancellationToken cancellationToken);

    /// <summary>Active, verified accounts not in the tenant yet (or removed from it), matching the search; at most 20.</summary>
    Task<Result<IReadOnlyList<TenantMemberCandidateResponse>>> ListCandidatesAsync(
        Guid tenantId,
        string? searchTerm,
        CancellationToken cancellationToken);

    Task<Result<TenantManagementMemberResponse>> AddAsync(
        Guid tenantId,
        AddTenantMemberRequest request,
        CancellationToken cancellationToken);

    Task<Result<TenantManagementMemberResponse>> UpdateAsync(
        Guid tenantId,
        Guid userId,
        UpdateTenantMemberRequest request,
        CancellationToken cancellationToken);

    Task<Result> RemoveAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<Result> PreparePublicSignupAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<Result> EnsurePublicMembershipAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<Result> ActivateInvitedMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken);
}
