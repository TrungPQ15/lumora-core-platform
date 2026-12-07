using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.DTOs;

/// <param name="AcceptLegal">The person ticked "I agree" to the Terms of Use and Privacy Policy; their acceptance is recorded.</param>
public record UserRequest(string Email, string? FirstName,
  string? LastName, string? Password, bool AcceptLegal = false);

public record UserResponse(string Email, string? FirstName,
  string? LastName, Guid Id, string? AvatarUrl = null);


public record ProfileResponse(string Email, string? FirstName,
  string? LastName, Guid Id, string[] Roles, string[] Permissions, Guid? TenantId, string? AvatarUrl = null);

public record CurrentProfileResponse(string Email, string? FirstName,
  string? LastName, Guid Id, string[] Roles, string[] Permissions, Guid? TenantId, string? AvatarUrl = null);

public record UserLoginRequest(string Email, string Password, string? InvitationToken = null);
public record TwoFactorCodeRequest(string Token);
public record TwoFactorSignInRequest(string TwoFactorToken, string Token);
public record TwoFactorSetupResponse(string Secret, string OtpauthUrl, DateTime ExpiresAt);
public record TwoFactorStatusResponse(bool Enabled, DateTime? ConfirmedAt);
public record TwoFactorChallengeResponse(
    bool RequiresTwoFactor,
    string TwoFactorToken,
    DateTime ExpiresAt);
public record TwoFactorSignInResponse(UserResponse User, Guid? TenantId);
public record UpdateProfileRequest(string? FirstName, string? LastName);

public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public record SelectTenantContextRequest(Guid TenantId);