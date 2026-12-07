using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Tenants.Services;

public sealed class TenantAuthenticationService(
    ITenantRepository tenantRepository,
    ITenantMembershipService tenantMembershipService,
    ITenantMembershipManagementService tenantMembershipManagementService)
    : ITenantAuthenticationService
{
    public async Task<Result<Guid>> GetPublicTenantIdForSignupAsync(
        string host,
        CancellationToken cancellationToken)
    {
        var tenant = await ResolveTenantAsync(host, cancellationToken);
        if (!tenant.IsSuccess)
        {
            return Result<Guid>.Failure(tenant.Error!);
        }

        if (tenant.Value!.AccessMode != TenantAccessMode.Public)
        {
            return Result<Guid>.Failure(TenantErrors.RegistrationDisabled);
        }

        return Result<Guid>.Success(tenant.Value.Id);
    }

    public Task<Result> PreparePublicSignupAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken) =>
        tenantMembershipManagementService.PreparePublicSignupAsync(
            tenantId,
            userId,
            cancellationToken);

    public async Task<Result<Guid>> GetTenantIdForAuthenticatedUserAsync(
        string host,
        Guid userId,
        bool allowDevelopmentLoopbackFallback,
        CancellationToken cancellationToken,
        Guid? requestedTenantId = null)
    {
        if (requestedTenantId.HasValue)
        {
            var requestedTenant = await tenantRepository.GetByIdAsync(
                requestedTenantId.Value,
                cancellationToken);
            if (requestedTenant is null)
            {
                return Result<Guid>.Failure(TenantErrors.TenantManagementNotFound);
            }

            var requestedTenantAccess = await EnsureTenantAccessAsync(
                requestedTenant,
                userId,
                cancellationToken);
            return requestedTenantAccess.IsSuccess
                ? Result<Guid>.Success(requestedTenant.Id)
                : Result<Guid>.Failure(requestedTenantAccess.Error!);
        }

        var tenant = await ResolveTenantAsync(host, cancellationToken);
        if (!tenant.IsSuccess)
        {
            if (!allowDevelopmentLoopbackFallback || tenant.Error != TenantErrors.NotFound)
            {
                return Result<Guid>.Failure(tenant.Error!);
            }

            var defaultTenantId = await tenantMembershipService.GetDefaultActiveTenantIdAsync(
                userId,
                cancellationToken);
            return defaultTenantId.HasValue
                ? Result<Guid>.Success(defaultTenantId.Value)
                : Result<Guid>.Failure(TenantErrors.MembershipRequired);
        }

        var resolvedTenant = tenant.Value!;
        var access = await EnsureTenantAccessAsync(resolvedTenant, userId, cancellationToken);
        if (!access.IsSuccess)
        {
            return Result<Guid>.Failure(access.Error!);
        }

        return Result<Guid>.Success(resolvedTenant.Id);
    }

    public Task<Result> ActivateInvitedMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        tenantMembershipManagementService.ActivateInvitedMembershipsAsync(
            userId,
            cancellationToken);

    private async Task<Result<TenantEntity>> ResolveTenantAsync(
        string host,
        CancellationToken cancellationToken)
    {
        string normalizedHost;
        try
        {
            normalizedHost = TenantDomainEntity.NormalizeHostName(host);
        }
        catch (ArgumentException)
        {
            return Result<TenantEntity>.Failure(TenantErrors.InvalidHost);
        }
        catch (UriFormatException)
        {
            return Result<TenantEntity>.Failure(TenantErrors.InvalidHost);
        }

        var tenant = await tenantRepository.GetActiveByHostNameAsync(
            normalizedHost,
            cancellationToken);
        return tenant is null
            ? Result<TenantEntity>.Failure(TenantErrors.NotFound)
            : Result<TenantEntity>.Success(tenant);
    }

    private async Task<Result> EnsureTenantAccessAsync(
        TenantEntity tenant,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (!tenant.IsActive)
        {
            return Result.Failure(TenantErrors.TenantInactive);
        }

        if (tenant.AccessMode == TenantAccessMode.Public)
        {
            return await tenantMembershipManagementService.EnsurePublicMembershipAsync(
                tenant.Id,
                userId,
                cancellationToken);
        }

        return await tenantMembershipService.IsActiveMemberAsync(
            tenant.Id,
            userId,
            cancellationToken)
            ? Result.Success()
            : Result.Failure(TenantErrors.MembershipRequired);
    }
}
