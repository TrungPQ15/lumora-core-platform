using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Tenants.Contracts;

/// <summary>One tenant shown in the management list.</summary>
public sealed record TenantListItemResponse(
    Guid Id,
    string Name,
    string Slug,
    string? DisplayName,
    TenantAccessMode AccessMode,
    bool IsActive,
    string? PrimaryColor,
    string? PrimaryDomain,
    int DomainCount,
    int ActiveMemberCount,
    // Every active host name, primary first.
    IReadOnlyList<string>? HostNames = null,
    string? LogoUrl = null);

/// <summary>A tenant's identity, access settings, branding, and configured domains.</summary>
public sealed record TenantManagementResponse(
    Guid Id,
    string Name,
    string Slug,
    string? DisplayName,
    string? Description,
    TenantAccessMode AccessMode,
    bool IsActive,
    string? PrimaryColor,
    IReadOnlyList<TenantDomainManagementResponse> Domains,
    string? LogoUrl = null,
    string? PreferredLanguage = null);

/// <summary>A domain configured for a tenant.</summary>
public sealed record TenantDomainManagementResponse(
    Guid Id,
    string HostName,
    bool IsPrimary,
    bool IsActive);

/// <summary>A user's membership in a tenant.</summary>
public sealed record TenantManagementMemberResponse(
    Guid UserId,
    string Email,
    string? FirstName,
    string? LastName,
    TenantUserStatus Status,
    bool IsDefault,
    bool IsVerified,
    bool IsUserActive);

/// <summary>An account that can be added to a tenant (2026-11-27: the members tab picks people instead of typing an email).</summary>
public sealed record TenantMemberCandidateResponse(Guid UserId, string Email, string? FullName, string? AvatarUrl);

/// <summary>Creates a tenant using the app's tenant catalog fields.</summary>
public sealed record CreateTenantRequest(
    string Name,
    string Slug,
    string? DisplayName,
    string? Description,
    TenantAccessMode AccessMode,
    string? PrimaryColor = null,
    // Host names the tenant answers on (for example localhost and a staging host); the first one is primary.
    IReadOnlyList<string>? HostNames = null,
    // The language this tenant's emails use when translated (en, vi, ja, ko, zh); null means English.
    string? PreferredLanguage = null);

/// <summary>Updates tenant details and active state.</summary>
public sealed record UpdateTenantRequest(
    string Name,
    string Slug,
    string? DisplayName,
    string? Description,
    TenantAccessMode AccessMode,
    bool IsActive,
    string? PrimaryColor = null,
    string? PreferredLanguage = null);

/// <summary>Adds a host name to a tenant.</summary>
public sealed record CreateTenantDomainRequest(string HostName, bool IsPrimary = false);

/// <summary>Updates a tenant host name, primary-domain flag, or active state.</summary>
public sealed record UpdateTenantDomainRequest(string HostName, bool IsPrimary, bool IsActive);

/// <summary>Assigns an existing user account to a tenant.</summary>
public sealed record AddTenantMemberRequest(string Email);

/// <summary>Updates a user's tenant membership status and default-tenant selection.</summary>
public sealed record UpdateTenantMemberRequest(TenantUserStatus Status, bool IsDefault);
