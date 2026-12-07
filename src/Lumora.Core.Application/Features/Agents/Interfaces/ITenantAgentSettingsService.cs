using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

/// <summary>Agent categories and allowed function tools per tenant, set by platform administrators.</summary>
public interface ITenantAgentSettingsService
{
    Task<Result<TenantAgentSettingsResponse>> GetAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<Result<TenantAgentSettingsResponse>> UpdateCategoriesAsync(Guid tenantId,
        UpdateTenantAgentCategoriesRequest request, CancellationToken cancellationToken);
    Task<Result<TenantAgentSettingsResponse>> UpdateFunctionsAsync(Guid tenantId,
        UpdateTenantAgentFunctionsRequest request, CancellationToken cancellationToken);
    /// <summary>The categories agent editors of the tenant choose from.</summary>
    Task<Result<TenantAgentSettingsResponse>> UpdatePersonalPluginsAsync(Guid tenantId,
        UpdateTenantAgentPersonalPluginsRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<TenantAgentCategoryResponse>> ListCategoriesAsync(Guid tenantId, CancellationToken cancellationToken);
}
