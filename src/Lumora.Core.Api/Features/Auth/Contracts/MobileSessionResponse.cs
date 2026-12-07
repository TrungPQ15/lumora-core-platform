using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Api.Features.Auth.Contracts;

/// <summary>
/// Session returned only to native clients that opt in with <c>X-Client-Platform: mobile</c>
/// and send no browser <c>Origin</c>. Web clients keep the HttpOnly cookie contract.
/// </summary>
public sealed record MobileSessionResponse(
    ProfileResponse Profile,
    string AccessToken,
    DateTime AccessTokenExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt);
