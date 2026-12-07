using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Services;

public class PermissionService : IPermissionService
{
    IPermissionRepository _permissionRepository;
    IUnitOfWork _unitOfWork;

    public PermissionService(IPermissionRepository permissionRepository, IUnitOfWork unitOfWork)
    {
        _permissionRepository = permissionRepository;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<IReadOnlyList<PermissionGroupResponse>>> GetAllPersAsync(CancellationToken cancellationToken)
    {
        var res = await _permissionRepository.GetAllPersAsync(cancellationToken);

        var newData = res
          .GroupBy(permission => permission.Type)
          .Select(group => new PermissionGroupResponse(
            group.Key,
            group.Select(permission => new PermissionResponse(
              permission.Id,
              permission.Code,
              permission.Type,
              permission.Metadata,
              permission.Scope.ToString()
            )).ToList()
          ))
          .ToList();

        return Result<IReadOnlyList<PermissionGroupResponse>>.Success(newData ?? []);
    }
}