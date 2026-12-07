using Microsoft.EntityFrameworkCore;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;

namespace Lumora.Core.Infrastructure.Repositories;

public class PermissionRepository : BaseRepository<PermissionEntity>, IPermissionRepository
{
    public PermissionRepository(CoreDbContext context) : base(context)
    {
    }

    public async Task<List<PermissionEntity>> GetAllPersAsync(CancellationToken cancellationToken)
    {
        var pers = await _context.Permission
          .AsNoTracking()
          .OrderBy(p => p.Type)
          .ThenBy(p => p.Code)
          .ToListAsync(cancellationToken);

        return pers;
    }
}