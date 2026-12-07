using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;


public interface IPermissionRepository : IRepository<PermissionEntity>
{
    Task<List<PermissionEntity>> GetAllPersAsync(CancellationToken cancellationToken);
}