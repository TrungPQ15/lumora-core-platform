using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class IngestionJobRepository(CoreDbContext context)
    : BaseRepository<IngestionJobEntity>(context), IIngestionJobRepository
{
    public Task<IngestionJobEntity?> GetByIdForTenantAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        return _context.IngestionJob
            .AsNoTracking()
            .FirstOrDefaultAsync(
                job => job.Id == id && job.TenantId == tenantId,
                cancellationToken);
    }

    public Task<IngestionJobEntity?> GetByIdWithKnowledgeFileForTenantAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        return _context.IngestionJob
            .AsNoTracking()
            .Include(job => job.KnowledgeFile)
            .FirstOrDefaultAsync(
                job => job.Id == id && job.TenantId == tenantId,
                cancellationToken);
    }
}