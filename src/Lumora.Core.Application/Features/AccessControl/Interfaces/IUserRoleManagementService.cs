using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Services;

public interface IUserRoleManagementService
{
    Task<Result<IReadOnlyList<UserRoleResponse>>> ListAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<Result<UserRoleResponse>> AssignAsync(
        Guid userId,
        CreateUserRoleRequest request,
        CancellationToken cancellationToken);

    Task<Result> UpdateAsync(
        Guid userId,
        int roleId,
        UpdateUserRoleRequest request,
        CancellationToken cancellationToken);

    Task<Result> RemoveAsync(
        Guid userId,
        int roleId,
        CancellationToken cancellationToken);
}