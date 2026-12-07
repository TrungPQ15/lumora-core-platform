namespace Lumora.Core.Application.DTOs;

/// <summary>
/// A person of the tenant on the Users page. <c>IsActive</c>: the account is active and the membership in this tenant
/// is active. <c>MembershipStatus</c>: Invited, Active or Suspended.
/// </summary>
public sealed record ManagedUserResponse(
    string Email, string? FirstName, string? LastName, Guid Id,
    bool IsActive, bool IsVerified, string? AvatarUrl = null, string? MembershipStatus = null);
