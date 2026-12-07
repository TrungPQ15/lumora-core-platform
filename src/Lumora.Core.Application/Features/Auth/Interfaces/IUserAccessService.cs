using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Services;

public interface IUserAccessService
{
    /// <summary>
    /// The account's roles and permissions: its platform roles, plus its roles in <paramref name="tenantId"/> while its
    /// membership there is active (roles per tenant, 2026-11-26).
    /// </summary>
    Task<UserAccessResponse> GetAsync(
        Guid userId,
        Guid? tenantId,
        CancellationToken cancellationToken);
}