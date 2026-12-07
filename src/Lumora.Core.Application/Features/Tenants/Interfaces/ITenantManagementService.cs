using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Tenants.Contracts;

namespace Lumora.Core.Application.Features.Tenants.Interfaces;

public interface ITenantManagementService
{
    Task<Result<PagedResult<TenantListItemResponse>>> ListAsync(
        PageQuery query,
        CancellationToken cancellationToken);

    Task<Result<TenantManagementResponse>> GetByIdAsync(
        Guid tenantId,
        CancellationToken cancellationToken);

    Task<Result<TenantManagementResponse>> CreateAsync(
        CreateTenantRequest request,
        CancellationToken cancellationToken);

    Task<Result<TenantManagementResponse>> UpdateAsync(
        Guid tenantId,
        UpdateTenantRequest request,
        CancellationToken cancellationToken);

    Task<Result> DeactivateAsync(
        Guid tenantId,
        CancellationToken cancellationToken);
    Task<Result> ActivateAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<Result<TenantDomainManagementResponse>> AddDomainAsync(
        Guid tenantId,
        CreateTenantDomainRequest request,
        CancellationToken cancellationToken);

    Task<Result<TenantDomainManagementResponse>> UpdateDomainAsync(
        Guid tenantId,
        Guid domainId,
        UpdateTenantDomainRequest request,
        CancellationToken cancellationToken);

    Task<Result> RemoveDomainAsync(
        Guid tenantId,
        Guid domainId,
        CancellationToken cancellationToken);
}
