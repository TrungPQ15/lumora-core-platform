using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Tenants.Contracts;

public sealed record TenantMembershipResponse(
    Guid TenantId,
    string Name,
    string Slug,
    string? DisplayName,
    TenantAccessMode AccessMode,
    TenantUserStatus Status,
    bool IsDefault,
    string? IconName = null,
    // The tenant's uploaded logo (versioned API URL), shown in the tenant picker; null without one.
    string? LogoUrl = null);