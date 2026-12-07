using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>A tenant's agent categories and its allowed function tools.</summary>
public interface ITenantAgentSettingsRepository
{
    /// <summary>The tenant's policy row, tracked for update; null until the tenant's defaults were created.</summary>
    Task<TenantAgentPolicyEntity?> GetPolicyAsync(Guid tenantId, CancellationToken cancellationToken);
    Task AddPolicyAsync(TenantAgentPolicyEntity policy, CancellationToken cancellationToken);
    /// <summary>The tenant's categories in order, tracked for update.</summary>
    Task<List<TenantAgentCategoryEntity>> ListCategoriesAsync(Guid tenantId, CancellationToken cancellationToken);
    Task AddCategoryAsync(TenantAgentCategoryEntity category, CancellationToken cancellationToken);
    /// <summary>Removes a category; its agents become uncategorized.</summary>
    Task RemoveCategoryAsync(TenantAgentCategoryEntity category, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, int>> CountAgentsByCategoryAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<bool> CategoryExistsAsync(Guid tenantId, Guid categoryId, CancellationToken cancellationToken);
    /// <summary>The function tools the tenant's agents may call, or null when every tool is allowed.</summary>
    Task<IReadOnlyList<string>?> GetAllowedFunctionsAsync(Guid tenantId, CancellationToken cancellationToken);
    /// <summary>How many personal plugins each person of the tenant may have on.</summary>
    Task<int> GetPersonalPluginLimitAsync(Guid tenantId, CancellationToken cancellationToken);
}
