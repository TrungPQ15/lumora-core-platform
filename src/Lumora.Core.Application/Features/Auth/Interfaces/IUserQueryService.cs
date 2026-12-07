using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Services;

public interface IUserQueryService
{
    Task<Result<UserResponse>> GetByIdAsync(
      Guid userId,
      CancellationToken cancellationToken);

    /// <summary>A person of the tenant (not removed).</summary>
    Task<Result<UserResponse>> GetMemberByIdAsync(
      Guid tenantId,
      Guid userId,
      CancellationToken cancellationToken);

    /// <summary>The tenant's people (roles per tenant, 2026-11-26): invited, active and suspended.</summary>
    Task<Result<PagedResult<ManagedUserResponse>>> ListPaginationAsync(
      Guid tenantId,
      PageQuery pageQuery,
      CancellationToken cancellationToken);
}
