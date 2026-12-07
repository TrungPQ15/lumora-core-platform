using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AiModelDeploymentRepository(CoreDbContext context)
    : BaseRepository<AiModelDeploymentEntity>(context), IAiModelDeploymentRepository
{
    public async Task<bool> IsInUseAsync(Guid id, CancellationToken cancellationToken)
        => await _context.AgentDeploymentModel.AnyAsync(x => x.AiModelDeploymentId == id, cancellationToken) ||
           await _context.AgentChatSession.IgnoreQueryFilters()
               .AnyAsync(x => x.AiModelDeploymentId == id, cancellationToken) ||
           await _context.AgentChatMessage.IgnoreQueryFilters()
               .AnyAsync(x => x.AiModelDeploymentId == id, cancellationToken) ||
           await _context.AiUsageRecord.AnyAsync(x => x.AiModelDeploymentId == id, cancellationToken);

    public Task<AiModelDeploymentEntity?> GetByDeploymentNameAsync(string deploymentName,
        CancellationToken cancellationToken) =>
        _context.AiModelDeployment.AsNoTracking()
            .Where(x => x.DeploymentName == deploymentName)
            .OrderByDescending(x => x.IsEnabled).ThenByDescending(x => x.UpdatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AddUsageRecordAsync(AiUsageRecordEntity record, CancellationToken cancellationToken)
    {
        _context.AiUsageRecord.Add(record);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TryDeleteUnusedAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            return await _context.AiModelDeployment.Where(x => x.Id == id && !x.IsEnabled)
                .ExecuteDeleteAsync(cancellationToken) == 1;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return false;
        }
    }

    public Task<AiModelDeploymentEntity?> GetEnabledByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return _context.AiModelDeployment
            .AsNoTracking()
            .FirstOrDefaultAsync(
                deployment => deployment.Id == id && deployment.IsEnabled,
                cancellationToken);
    }

    public async Task<IReadOnlyList<AiModelDeploymentEntity>> ListEnabledAsync(
        CancellationToken cancellationToken = default)
    {
        return await ListFilteredAsync(
            null,
            true,
            null,
            cancellationToken);
    }

    public Task<IReadOnlyList<AiModelDeploymentEntity>> ListForAdminSelectionAsync(
        CancellationToken cancellationToken = default)
    {
        return ListFilteredAsync(
            AiModelType.Chat,
            true,
            true,
            cancellationToken);
    }

    public Task<IReadOnlyList<AiModelDeploymentEntity>> ListByTypeAsync(
        AiModelType type,
        bool enabledOnly = false,
        CancellationToken cancellationToken = default)
    {
        return ListFilteredAsync(
            type,
            enabledOnly ? true : null,
            null,
            cancellationToken);
    }

    public async Task<IReadOnlyList<AiModelDeploymentEntity>> ListFilteredAsync(
        AiModelType? type,
        bool? enabledOnly,
        bool? visibleToAdminsOnly,
        CancellationToken cancellationToken = default)
    {
        var query = _context.AiModelDeployment
            .AsNoTracking()
            .AsQueryable();

        if (type.HasValue)
        {
            query = query.Where(deployment => deployment.Type == type.Value);
        }

        if (enabledOnly == true)
        {
            query = query.Where(deployment => deployment.IsEnabled);
        }

        if (visibleToAdminsOnly == true)
        {
            query = query.Where(deployment => deployment.IsVisibleToAdmins);
        }

        return await query
            .OrderByDescending(deployment => deployment.IsDefault)
            .ThenBy(deployment => deployment.DisplayName)
            .ToListAsync(cancellationToken);
    }

    public Task<bool> ExistsByDeploymentNameAsync(
        string deploymentName,
        Guid? exceptId,
        CancellationToken cancellationToken = default)
    {
        return _context.AiModelDeployment.AnyAsync(
            deployment => deployment.DeploymentName == deploymentName &&
                (!exceptId.HasValue || deployment.Id != exceptId.Value),
            cancellationToken);
    }
}
