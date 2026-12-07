using Lumora.Core.Application.Features.Branding;
using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Tenants.Services;

public sealed class TenantManagementService(
    ITenantRepository tenantRepository,
    ITenantUserRepository tenantUserRepository,
    ICurrentUser currentUser,
    IUnitOfWork unitOfWork,
    IValidator<CreateTenantRequest> createValidator,
    IValidator<UpdateTenantRequest> updateValidator,
    IValidator<CreateTenantDomainRequest> createDomainValidator,
    IValidator<UpdateTenantDomainRequest> updateDomainValidator) : ITenantManagementService
{
    public async Task<Result<PagedResult<TenantListItemResponse>>> ListAsync(
        PageQuery query,
        CancellationToken cancellationToken)
    {
        var page = Math.Max(query.Page ?? 1, 1);
        var pageSize = Math.Clamp(query.PageSize ?? 20, 1, 100);
        var tenants = await tenantRepository.ListForManagementAsync(
            page,
            pageSize,
            query.SearchTerm,
            cancellationToken);
        var activeMemberCounts = await tenantRepository.CountActiveMembersByTenantIdsAsync(
            tenants.Select(tenant => tenant.Id).ToArray(),
            cancellationToken);
        var totalItems = await tenantRepository.CountForManagementAsync(query.SearchTerm, cancellationToken);

        return Result<PagedResult<TenantListItemResponse>>.Success(new(
            tenants.Select(tenant => MapListItem(
                tenant,
                activeMemberCounts.GetValueOrDefault(tenant.Id))).ToArray(),
            page,
            (int)Math.Ceiling((double)totalItems / pageSize),
            pageSize,
            totalItems));
    }

    public async Task<Result<TenantManagementResponse>> GetByIdAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var tenant = await tenantRepository.GetForManagementAsync(tenantId, cancellationToken);
        return tenant is null
            ? Result<TenantManagementResponse>.Failure(TenantErrors.TenantManagementNotFound)
            : Result<TenantManagementResponse>.Success(MapDetails(tenant));
    }

    public async Task<Result<TenantManagementResponse>> CreateAsync(
        CreateTenantRequest request,
        CancellationToken cancellationToken)
    {
        var validation = await createValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<TenantManagementResponse>.Failure(TenantValidation.ToError(validation));
        }

        var slug = request.Slug.Trim().ToLowerInvariant();
        if (await tenantRepository.SlugExistsAsync(slug, null, cancellationToken))
        {
            return Result<TenantManagementResponse>.Failure(TenantErrors.SlugAlreadyExists);
        }

        var hostNames = (request.HostNames ?? []).Select(TenantDomainEntity.NormalizeHostName).ToArray();
        foreach (var hostName in hostNames)
            if (await tenantRepository.HostNameExistsAsync(hostName, null, cancellationToken))
                return Result<TenantManagementResponse>.Failure(TenantErrors.DomainAlreadyExists);

        var now = DateTime.UtcNow;
        var tenant = new TenantEntity
        {
            Name = request.Name.Trim(),
            Slug = slug,
            DisplayName = NormalizeOptional(request.DisplayName),
            Description = NormalizeOptional(request.Description),
            AccessMode = request.AccessMode,
            IsActive = true,
            PrimaryColor = NormalizeOptional(request.PrimaryColor)?.ToUpperInvariant(),
            PreferredLanguage = request.PreferredLanguage,
            CreatedAt = now,
            UpdatedAt = now
        };
        for (var index = 0; index < hostNames.Length; index++)
            tenant.Domains.Add(new TenantDomainEntity
            {
                TenantId = tenant.Id,
                HostName = hostNames[index],
                IsPrimary = index == 0,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });

        await tenantRepository.AddAsync(tenant, cancellationToken);
        // Roles per tenant (2026-11-26): whoever creates a tenant joins it as Owner (every tenant permission) and can
        // switch to it at once; it becomes their default tenant if they have none.
        if (currentUser.UserId is Guid creatorId)
        {
            var membership = new TenantUserEntity
            {
                TenantId = tenant.Id,
                UserId = creatorId,
                Status = TenantUserStatus.Active,
                IsDefault = await tenantUserRepository.GetDefaultActiveTenantIdAsync(creatorId, cancellationToken) is null,
                JoinedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            };
            membership.GrantRole(DefaultRoles.OwnerId);
            await tenantUserRepository.AddAsync(membership, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantManagementResponse>.Success(MapDetails(tenant));
    }

    public async Task<Result<TenantManagementResponse>> UpdateAsync(
        Guid tenantId,
        UpdateTenantRequest request,
        CancellationToken cancellationToken)
    {
        var validation = await updateValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<TenantManagementResponse>.Failure(TenantValidation.ToError(validation));
        }

        var tenant = await tenantRepository.GetForManagementAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result<TenantManagementResponse>.Failure(TenantErrors.TenantManagementNotFound);
        }

        var slug = request.Slug.Trim().ToLowerInvariant();
        if (await tenantRepository.SlugExistsAsync(slug, tenantId, cancellationToken))
        {
            return Result<TenantManagementResponse>.Failure(TenantErrors.SlugAlreadyExists);
        }

        if (tenant.IsActive != request.IsActive)
            return Result<TenantManagementResponse>.Failure(TenantErrors.StatusActionRequired);
        tenant.Name = request.Name.Trim();
        tenant.Slug = slug;
        tenant.DisplayName = NormalizeOptional(request.DisplayName);
        tenant.Description = NormalizeOptional(request.Description);
        tenant.AccessMode = request.AccessMode;
        tenant.PrimaryColor = NormalizeOptional(request.PrimaryColor)?.ToUpperInvariant();
        tenant.PreferredLanguage = request.PreferredLanguage;
        tenant.UpdatedAt = DateTime.UtcNow;

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantManagementResponse>.Success(MapDetails(tenant));
    }

    public async Task<Result> DeactivateAsync(Guid tenantId, CancellationToken cancellationToken)
        => await SetActiveAsync(tenantId, false, cancellationToken);

    public async Task<Result> ActivateAsync(Guid tenantId, CancellationToken cancellationToken)
        => await SetActiveAsync(tenantId, true, cancellationToken);

    private async Task<Result> SetActiveAsync(Guid tenantId, bool active, CancellationToken cancellationToken)
    {
        var tenant = await tenantRepository.GetForManagementAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result.Failure(TenantErrors.TenantManagementNotFound);
        }

        tenant.IsActive = active;
        tenant.UpdatedAt = DateTime.UtcNow;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<TenantDomainManagementResponse>> AddDomainAsync(
        Guid tenantId,
        CreateTenantDomainRequest request,
        CancellationToken cancellationToken)
    {
        var validation = await createDomainValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<TenantDomainManagementResponse>.Failure(TenantValidation.ToError(validation));
        }

        var tenant = await tenantRepository.GetForManagementAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result<TenantDomainManagementResponse>.Failure(TenantErrors.TenantManagementNotFound);
        }

        if (!tenant.IsActive)
        {
            return Result<TenantDomainManagementResponse>.Failure(TenantErrors.TenantInactive);
        }

        var hostName = TenantDomainEntity.NormalizeHostName(request.HostName);
        if (await tenantRepository.HostNameExistsAsync(hostName, null, cancellationToken))
        {
            return Result<TenantDomainManagementResponse>.Failure(TenantErrors.DomainAlreadyExists);
        }

        var isPrimary = request.IsPrimary || !tenant.Domains.Any(domain => domain.IsActive && domain.IsPrimary);
        if (isPrimary)
        {
            SetPrimaryDomain(tenant, null);
        }

        var now = DateTime.UtcNow;
        var domain = new TenantDomainEntity
        {
            TenantId = tenantId,
            HostName = hostName,
            IsPrimary = isPrimary,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        tenant.Domains.Add(domain);
        tenant.UpdatedAt = now;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantDomainManagementResponse>.Success(MapDomain(domain));
    }

    public async Task<Result<TenantDomainManagementResponse>> UpdateDomainAsync(
        Guid tenantId,
        Guid domainId,
        UpdateTenantDomainRequest request,
        CancellationToken cancellationToken)
    {
        var validation = await updateDomainValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<TenantDomainManagementResponse>.Failure(TenantValidation.ToError(validation));
        }

        var tenant = await tenantRepository.GetForManagementAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result<TenantDomainManagementResponse>.Failure(TenantErrors.TenantManagementNotFound);
        }

        var domain = tenant.Domains.SingleOrDefault(item => item.Id == domainId);
        if (domain is null)
        {
            return Result<TenantDomainManagementResponse>.Failure(TenantErrors.DomainNotFound);
        }

        var hostName = TenantDomainEntity.NormalizeHostName(request.HostName);
        if (await tenantRepository.HostNameExistsAsync(hostName, domainId, cancellationToken))
        {
            return Result<TenantDomainManagementResponse>.Failure(TenantErrors.DomainAlreadyExists);
        }

        var wasPrimary = domain.IsPrimary;
        if (request.IsPrimary) SetPrimaryDomain(tenant, domainId);
        domain.HostName = hostName;
        domain.IsActive = request.IsActive;
        domain.IsPrimary = request.IsActive && request.IsPrimary;
        domain.UpdatedAt = DateTime.UtcNow;
        if (wasPrimary && !domain.IsPrimary)
        {
            var replacement = tenant.Domains
                .Where(item => item.Id != domainId && item.IsActive)
                .OrderBy(item => item.HostName, StringComparer.Ordinal)
                .FirstOrDefault();
            if (replacement is not null)
            {
                replacement.IsPrimary = true;
                replacement.UpdatedAt = DateTime.UtcNow;
            }
            else if (domain.IsActive)
            {
                domain.IsPrimary = true;
            }
        }
        if (domain.IsActive && !tenant.Domains.Any(item => item.IsActive && item.IsPrimary))
        {
            domain.IsPrimary = true;
        }

        tenant.UpdatedAt = DateTime.UtcNow;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantDomainManagementResponse>.Success(MapDomain(domain));
    }

    public async Task<Result> RemoveDomainAsync(
        Guid tenantId,
        Guid domainId,
        CancellationToken cancellationToken)
    {
        var tenant = await tenantRepository.GetForManagementAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result.Failure(TenantErrors.TenantManagementNotFound);
        }

        var domain = tenant.Domains.SingleOrDefault(item => item.Id == domainId);
        if (domain is null)
        {
            return Result.Failure(TenantErrors.DomainNotFound);
        }

        var wasPrimary = domain.IsPrimary;
        tenantRepository.DeleteDomain(domain);
        if (wasPrimary)
        {
            var nextPrimary = tenant.Domains
                .Where(item => item.Id != domainId && item.IsActive)
                .OrderBy(item => item.HostName, StringComparer.Ordinal)
                .FirstOrDefault();
            if (nextPrimary is not null)
            {
                nextPrimary.IsPrimary = true;
                nextPrimary.UpdatedAt = DateTime.UtcNow;
            }
        }

        tenant.UpdatedAt = DateTime.UtcNow;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void SetPrimaryDomain(TenantEntity tenant, Guid? exceptDomainId)
    {
        foreach (var domain in tenant.Domains.Where(domain =>
            domain.Id != exceptDomainId && domain.IsPrimary))
        {
            domain.IsPrimary = false;
            domain.UpdatedAt = DateTime.UtcNow;
        }
    }

    private static TenantListItemResponse MapListItem(TenantEntity tenant, int activeMemberCount) => new(
        tenant.Id,
        tenant.Name,
        tenant.Slug,
        tenant.DisplayName,
        tenant.AccessMode,
        tenant.IsActive,
        tenant.PrimaryColor,
        tenant.Domains.FirstOrDefault(domain => domain.IsActive && domain.IsPrimary)?.HostName,
        tenant.Domains.Count(domain => domain.IsActive),
        activeMemberCount,
        tenant.Domains.Where(domain => domain.IsActive).OrderByDescending(domain => domain.IsPrimary)
            .ThenBy(domain => domain.HostName, StringComparer.Ordinal).Select(domain => domain.HostName).ToArray(),
        BrandingImages.TenantLogoUrl(tenant.Id, tenant.LogoBlobName));

    private static TenantManagementResponse MapDetails(TenantEntity tenant) => new(
        tenant.Id,
        tenant.Name,
        tenant.Slug,
        tenant.DisplayName,
        tenant.Description,
        tenant.AccessMode,
        tenant.IsActive,
        tenant.PrimaryColor,
        tenant.Domains
            .OrderByDescending(domain => domain.IsPrimary)
            .ThenBy(domain => domain.HostName, StringComparer.Ordinal)
            .Select(MapDomain)
            .ToArray(),
        BrandingImages.TenantLogoUrl(tenant.Id, tenant.LogoBlobName),
        tenant.PreferredLanguage);

    private static TenantDomainManagementResponse MapDomain(TenantDomainEntity domain) => new(
        domain.Id,
        domain.HostName,
        domain.IsPrimary,
        domain.IsActive);
}
