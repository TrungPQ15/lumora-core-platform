using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Services;

public interface IPermissionService
{
    Task<Result<IReadOnlyList<PermissionGroupResponse>>> GetAllPersAsync(CancellationToken cancellationToken);
}