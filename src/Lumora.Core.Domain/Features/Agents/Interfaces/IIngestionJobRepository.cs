using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IIngestionJobRepository : IRepository<IngestionJobEntity>
{
    Task<IngestionJobEntity?> GetByIdForTenantAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default);

    Task<IngestionJobEntity?> GetByIdWithKnowledgeFileForTenantAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default);
}