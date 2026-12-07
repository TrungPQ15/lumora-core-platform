using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Features.Tenants.Queries;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Tenants.Services;

public sealed class TenantQueryService(ITenantRepository tenantRepository) : ITenantQueryService
{
    public async Task<Result<TenantResolutionResponse>> ResolveByHostAsync(
        ResolveTenantByHostQuery query,
        CancellationToken cancellationToken)
    {
        var normalizedHost = NormalizeHost(query.Host);
        if (normalizedHost is null)
        {
            return Result<TenantResolutionResponse>.Failure(TenantErrors.InvalidHost);
        }

        var tenant = await tenantRepository.GetActiveByHostNameAsync(
            normalizedHost,
            cancellationToken);
        if (tenant is null)
        {
            return Result<TenantResolutionResponse>.Failure(TenantErrors.NotFound);
        }

        var primaryDomain = tenant.Domains
            .FirstOrDefault(domain => domain.IsActive && domain.IsPrimary)
            ?.HostName;

        return Result<TenantResolutionResponse>.Success(
            new TenantResolutionResponse(
                tenant.Id,
                tenant.Name,
                tenant.Slug,
                tenant.DisplayName,
                tenant.AccessMode,
                tenant.IsActive,
                primaryDomain,
                tenant.LogoBlobContainer,
                tenant.LogoBlobName,
                tenant.PrimaryColor,
                TenantBranding.GetIconName(tenant.Metadata),
                Lumora.Core.Application.Features.Branding.BrandingImages.TenantLogoUrl(tenant.Id, tenant.LogoBlobName)));
    }

    private static string? NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        var value = host.Trim();
        Uri? uri;
        if (value.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri))
            {
                return null;
            }
        }
        else if (!Uri.TryCreate($"{Uri.UriSchemeHttp}://{value}", UriKind.Absolute, out uri))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return null;
        }

        var normalizedHost = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return Uri.CheckHostName(normalizedHost) == UriHostNameType.Unknown
            ? null
            : normalizedHost;
    }
}