using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentProviderBindingRepository(CoreDbContext context)
    : BaseRepository<AgentProviderBindingEntity>(context), IAgentProviderBindingRepository
{
    public async Task<AgentProviderBindingEntity?> GetActiveForUpdateAsync(
        Guid agentId,
        Guid tenantId,
        string provider,
        CancellationToken cancellationToken = default)
    {
        if (_context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A transaction is required to lock a provider binding.");

        var bindings = await _context.AgentProviderBinding
            .FromSqlRaw(
                $$"""
                SELECT * FROM "{{AgentTableNames.AgentProviderBindings}}"
                WHERE "AgentId" = {0} AND "TenantId" = {1} AND "Provider" = {2}
                    AND "IsActive" = TRUE AND "Status" = {3}
                FOR UPDATE
                """,
                agentId, tenantId, provider, AgentProviderBindingStatus.Ready.ToString())
            .AsTracking()
            .ToListAsync(cancellationToken);
        var binding = bindings.SingleOrDefault();
        // Agent loading may have tracked an older copy before this lock was acquired.
        if (binding is not null)
            await _context.Entry(binding).ReloadAsync(cancellationToken);
        return binding;
    }

    public Task<AgentProviderBindingEntity?> GetActiveByAgentForTenantAsync(
        Guid agentId,
        Guid tenantId,
        string provider,
        CancellationToken cancellationToken = default)
    {
        return _context.AgentProviderBinding
            .AsNoTracking()
            .FirstOrDefaultAsync(
                binding => binding.AgentId == agentId &&
                    binding.TenantId == tenantId &&
                    binding.Provider == provider &&
                    binding.IsActive &&
                    binding.Status == AgentProviderBindingStatus.Ready,
                cancellationToken);
    }

    public async Task DeactivateExistingBindingsAsync(
        Guid agentId,
        Guid tenantId,
        string provider,
        CancellationToken cancellationToken = default)
    {
        var activeBindings = await _context.AgentProviderBinding
            .Where(binding => binding.AgentId == agentId &&
                binding.TenantId == tenantId &&
                binding.Provider == provider &&
                binding.IsActive)
            .ToListAsync(cancellationToken);

        var updatedAt = DateTime.UtcNow;
        foreach (var binding in activeBindings)
        {
            binding.IsActive = false;
            binding.Status = AgentProviderBindingStatus.Disabled;
            binding.UpdatedAt = updatedAt;
        }
    }
}