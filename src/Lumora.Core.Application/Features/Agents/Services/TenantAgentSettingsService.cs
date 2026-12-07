using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Ontology.Contracts;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class TenantAgentSettingsService(
    ITenantAgentSettingsRepository settings,
    ITenantRepository tenants,
    IOntologyFunctionRegistry functions,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    IAdminActionAuditor? auditor = null) : ITenantAgentSettingsService
{
    public async Task<Result<TenantAgentSettingsResponse>> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null)
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.TenantNotFound);
        var (policy, categories) = await EnsureDefaultsAsync(tenantId, cancellationToken);
        return Result<TenantAgentSettingsResponse>.Success(await ResponseAsync(tenantId, policy, categories, cancellationToken));
    }

    public async Task<Result<TenantAgentSettingsResponse>> UpdateCategoriesAsync(Guid tenantId,
        UpdateTenantAgentCategoriesRequest request, CancellationToken cancellationToken)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null)
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.TenantNotFound);
        if (request.Categories is not { } inputs)
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.CategoriesRequired);
        if (inputs.Count > TenantAgentCategoryDefaults.MaxCategories)
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.TooManyCategories);
        var names = inputs.Select(input => input?.Name?.Trim() ?? string.Empty).ToArray();
        if (names.Any(name => name.Length is 0 or > TenantAgentCategoryDefaults.MaxNameLength))
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.InvalidCategoryName);
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.DuplicateCategoryName);

        var (policy, existing) = await EnsureDefaultsAsync(tenantId, cancellationToken);
        var ids = inputs.Where(input => input.Id is not null).Select(input => input.Id!.Value).ToArray();
        if (ids.Distinct().Count() != ids.Length || ids.Any(id => existing.All(category => category.Id != id)))
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.UnknownCategory);

        var now = DateTime.UtcNow;
        foreach (var removed in existing.Where(category => !ids.Contains(category.Id)).ToArray())
        {
            await settings.RemoveCategoryAsync(removed, cancellationToken);
            existing.Remove(removed);
        }
        for (var index = 0; index < inputs.Count; index++)
        {
            if (inputs[index].Id is Guid id)
            {
                var category = existing.Single(category => category.Id == id);
                if (category.Name != names[index] || category.SortOrder != index)
                {
                    category.Name = names[index];
                    category.SortOrder = index;
                    category.UpdatedAt = now;
                }
            }
            else
            {
                var category = new TenantAgentCategoryEntity
                {
                    TenantId = tenantId,
                    Name = names[index],
                    SortOrder = index,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await settings.AddCategoryAsync(category, cancellationToken);
                existing.Add(category);
            }
        }
        policy.UpdatedAt = now;
        policy.UpdatedByUserId = currentUser.UserId;
        await RecordAsync(AuditActions.TenantAgentCategoriesUpdated, tenantId, new { Categories = names }, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantAgentSettingsResponse>.Success(await ResponseAsync(tenantId, policy,
            existing.OrderBy(category => category.SortOrder).ToList(), cancellationToken));
    }

    public async Task<Result<TenantAgentSettingsResponse>> UpdateFunctionsAsync(Guid tenantId,
        UpdateTenantAgentFunctionsRequest request, CancellationToken cancellationToken)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null)
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.TenantNotFound);
        var catalog = functions.Catalog.Select(function => function.ApiName).ToHashSet(StringComparer.Ordinal);
        if (request.AllowedFunctions is { } allowed &&
            (allowed.Any(name => name is null || !catalog.Contains(name)) || allowed.Distinct().Count() != allowed.Count))
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.UnknownFunction);

        var (policy, categories) = await EnsureDefaultsAsync(tenantId, cancellationToken);
        // Stored in catalog order so the list reads the same everywhere.
        policy.AllowedFunctionApiNames = request.AllowedFunctions is null
            ? null
            : functions.Catalog.Select(function => function.ApiName).Where(request.AllowedFunctions.Contains).ToList();
        policy.UpdatedAt = DateTime.UtcNow;
        policy.UpdatedByUserId = currentUser.UserId;
        await RecordAsync(AuditActions.TenantAgentFunctionsUpdated, tenantId,
            new { AllowedFunctions = policy.AllowedFunctionApiNames }, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantAgentSettingsResponse>.Success(await ResponseAsync(tenantId, policy, categories, cancellationToken));
    }

    public async Task<Result<TenantAgentSettingsResponse>> UpdatePersonalPluginsAsync(Guid tenantId,
        UpdateTenantAgentPersonalPluginsRequest request, CancellationToken cancellationToken)
    {
        if (await tenants.GetByIdAsync(tenantId, cancellationToken) is null)
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.TenantNotFound);
        if (request.Limit is not (>= 0 and <= AgentConnectorLimits.MaxPersonalOn))
            return Result<TenantAgentSettingsResponse>.Failure(TenantAgentSettingsErrors.InvalidPersonalPluginLimit);

        var (policy, categories) = await EnsureDefaultsAsync(tenantId, cancellationToken);
        policy.PersonalPluginLimit = request.Limit.Value;
        policy.UpdatedAt = DateTime.UtcNow;
        policy.UpdatedByUserId = currentUser.UserId;
        await RecordAsync(AuditActions.TenantAgentPersonalPluginsUpdated, tenantId,
            new { Limit = policy.PersonalPluginLimit }, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantAgentSettingsResponse>.Success(await ResponseAsync(tenantId, policy, categories, cancellationToken));
    }

    public async Task<IReadOnlyList<TenantAgentCategoryResponse>> ListCategoriesAsync(Guid tenantId,
        CancellationToken cancellationToken)
    {
        var (_, categories) = await EnsureDefaultsAsync(tenantId, cancellationToken);
        return categories.Select(category => new TenantAgentCategoryResponse(category.Id, category.Name, category.SortOrder, 0))
            .ToArray();
    }

    // A tenant gets the default categories once, the first time its agent settings are read.
    private async Task<(TenantAgentPolicyEntity Policy, List<TenantAgentCategoryEntity> Categories)> EnsureDefaultsAsync(
        Guid tenantId, CancellationToken cancellationToken)
    {
        var policy = await settings.GetPolicyAsync(tenantId, cancellationToken);
        var categories = await settings.ListCategoriesAsync(tenantId, cancellationToken);
        if (policy is not null) return (policy, categories);

        var now = DateTime.UtcNow;
        policy = new TenantAgentPolicyEntity { TenantId = tenantId, UpdatedAt = now };
        await settings.AddPolicyAsync(policy, cancellationToken);
        if (categories.Count == 0)
        {
            for (var index = 0; index < TenantAgentCategoryDefaults.Names.Count; index++)
            {
                var category = new TenantAgentCategoryEntity
                {
                    TenantId = tenantId,
                    Name = TenantAgentCategoryDefaults.Names[index],
                    SortOrder = index,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await settings.AddCategoryAsync(category, cancellationToken);
                categories.Add(category);
            }
        }
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return (policy, categories);
    }

    private async Task<TenantAgentSettingsResponse> ResponseAsync(Guid tenantId, TenantAgentPolicyEntity policy,
        IReadOnlyList<TenantAgentCategoryEntity> categories, CancellationToken cancellationToken)
    {
        var counts = await settings.CountAgentsByCategoryAsync(tenantId, cancellationToken);
        return new(tenantId,
            categories.Select(category => new TenantAgentCategoryResponse(category.Id, category.Name, category.SortOrder,
                counts.GetValueOrDefault(category.Id))).ToArray(),
            policy.AllowedFunctionApiNames?.ToArray(),
            functions.Catalog.Select(OntologyFunctionResponse.From).ToArray(),
            policy.PersonalPluginLimit);
    }

    private Task RecordAsync(string action, Guid tenantId, object metadata, CancellationToken cancellationToken) =>
        auditor is { CanAudit: true }
            ? auditor.RecordAsync(action, AuditEntityTypes.Tenant, tenantId, metadata, cancellationToken)
            : Task.CompletedTask;
}
