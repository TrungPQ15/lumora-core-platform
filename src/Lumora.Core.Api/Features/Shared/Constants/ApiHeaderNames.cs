namespace Lumora.Core.Api.Constants;

public static class ApiHeaderNames
{
    public const string TenantId = "X-Tenant-Id";
    public const string OriginUrl = "X-OriginUrl";
    /// <summary>Opt-in to the native token contract; value must be <see cref="MobileClientPlatform"/>.</summary>
    public const string ClientPlatform = "X-Client-Platform";
    /// <summary>Refresh token supplied by native clients instead of the HttpOnly cookie.</summary>
    public const string RefreshToken = "X-Refresh-Token";
    public const string MobileClientPlatform = "mobile";
}
