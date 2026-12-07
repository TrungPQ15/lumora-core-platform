namespace Lumora.Core.Application.Services;

public interface IJwtTokenService
{
    string GenerateToken(
        Guid userId,
        string email,
        IReadOnlyCollection<string> permissions,
        Guid? tenantId = null,
        Guid? deviceSessionId = null);
    string GenerateRefreshToken();
}
