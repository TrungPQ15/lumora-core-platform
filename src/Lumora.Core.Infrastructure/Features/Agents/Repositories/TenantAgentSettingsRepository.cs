using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class TenantAgentSettingsRepository(CoreDbContext context) : ITenantAgentSettingsRepository
{
    private DbSet<TenantAgentPolicyEntity> Policies => context.Set<TenantAgentPolicyEntity>();
    private DbSet<TenantAgentCategoryEntity> Categories => context.Set<TenantAgentCategoryEntity>();

    public Task<TenantAgentPolicyEntity?> GetPolicyAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Policies.AsTracking().SingleOrDefaultAsync(policy => policy.TenantId == tenantId, cancellationToken);

    public async Task AddPolicyAsync(TenantAgentPolicyEntity policy, CancellationToken cancellationToken) =>
        await Policies.AddAsync(policy, cancellationToken);

    public Task<List<TenantAgentCategoryEntity>> ListCategoriesAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Categories.AsTracking().Where(category => category.TenantId == tenantId)
            .OrderBy(category => category.SortOrder).ThenBy(category => category.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task AddCategoryAsync(TenantAgentCategoryEntity category, CancellationToken cancellationToken) =>
        await Categories.AddAsync(category, cancellationToken);

    public async Task RemoveCategoryAsync(TenantAgentCategoryEntity category, CancellationToken cancellationToken)
    {
        // Uncategorize the agents explicitly so it also happens when the database does not apply SET NULL.
        await foreach (var agent in context.Agent.AsTracking()
                           .Where(agent => agent.TenantId == category.TenantId && agent.CategoryId == category.Id)
                           .AsAsyncEnumerable().WithCancellation(cancellationToken))
            agent.CategoryId = null;
        Categories.Remove(category);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> CountAgentsByCategoryAsync(Guid tenantId,
        CancellationToken cancellationToken) =>
        await context.Agent.AsNoTracking()
            .Where(agent => agent.TenantId == tenantId && agent.CategoryId != null)
            .GroupBy(agent => agent.CategoryId!.Value)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, cancellationToken);

    public Task<bool> CategoryExistsAsync(Guid tenantId, Guid categoryId, CancellationToken cancellationToken) =>
        Categories.AnyAsync(category => category.TenantId == tenantId && category.Id == categoryId, cancellationToken);

    public async Task<IReadOnlyList<string>?> GetAllowedFunctionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await Policies.AsNoTracking().Where(policy => policy.TenantId == tenantId)
            .Select(policy => new { policy.AllowedFunctionApiNames })
            .SingleOrDefaultAsync(cancellationToken))?.AllowedFunctionApiNames;

    public async Task<int> GetPersonalPluginLimitAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await Policies.AsNoTracking().Where(policy => policy.TenantId == tenantId)
            .Select(policy => new { policy.PersonalPluginLimit })
            .SingleOrDefaultAsync(cancellationToken))?.PersonalPluginLimit ?? Lumora.Core.Domain.Constants.AgentConnectorLimits.DefaultPersonalOn;
}
