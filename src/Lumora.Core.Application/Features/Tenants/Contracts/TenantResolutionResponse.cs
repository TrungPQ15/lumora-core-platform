using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Tenants.Contracts;

public sealed record TenantResolutionResponse(
    Guid TenantId,
    string Name,
    string Slug,
    string? DisplayName,
    TenantAccessMode AccessMode,
    bool IsActive,
    string? PrimaryDomain,
    string? LogoBlobContainer,
    string? LogoBlobName,
    string? PrimaryColor,
    string? IconName = null,
    string? LogoUrl = null);