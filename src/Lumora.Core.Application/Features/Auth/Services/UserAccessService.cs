using Lumora.Core.Application.DTOs;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Services;

public sealed class UserAccessService(
    IUserRoleRepository userRoleRepository) : IUserAccessService
{
    public async Task<UserAccessResponse> GetAsync(
        Guid userId,
        Guid? tenantId,
        CancellationToken cancellationToken)
    {
        var permissions = await userRoleRepository.ListPermissionCodesByUserIdAsync(
            userId,
            tenantId,
            cancellationToken);
        var roles = await userRoleRepository.ListRoleNamesByUserIdAsync(
            userId,
            tenantId,
            cancellationToken);

        return new UserAccessResponse(
            roles.ToArray(),
            permissions
                .Distinct(StringComparer.Ordinal)
                .ToArray());
    }
}