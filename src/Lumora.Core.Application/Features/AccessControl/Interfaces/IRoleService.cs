using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Services;

public interface IRoleService
{
    Task<PagedResult<RoleResponse>> GetRolesAsync(PageQuery pageQuery, CancellationToken cancellationToken);
    Task<Result<RoleResponse>> GetByIdAsync(
        int roleId,
        CancellationToken cancellationToken);
    Task<Result<RoleResponse>> CreateAsync(
        CreateRoleRequest request,
        CancellationToken cancellationToken);
    Task<Result<RoleResponse>> UpdateAsync(
        int roleId,
        UpdateRoleRequest request,
        CancellationToken cancellationToken);
    Task<Result> DeleteAsync(int roleId, CancellationToken cancellationToken);
    Task<Result> SetActiveAsync(int roleId, bool active, CancellationToken cancellationToken);
    Task<Result<RoleResponse>> SetPermissionsAsync(
        int roleId,
        SetRolePermissionsRequest request,
        CancellationToken cancellationToken);
}