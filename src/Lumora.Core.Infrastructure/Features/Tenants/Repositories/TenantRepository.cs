using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class TenantRepository(CoreDbContext context)
    : BaseRepository<TenantEntity>(context), ITenantRepository
{
    public Task<List<TenantEntity>> ListForManagementAsync(
        int page,
        int pageSize,
        string? searchTerm,
        CancellationToken cancellationToken)
    {
        var query = ManagementQuery(searchTerm)
            .Include(tenant => tenant.Domains)
            .AsNoTracking()
            .OrderBy(tenant => tenant.Name)
            .ThenBy(tenant => tenant.Id);

        return query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
    }

    public Task<int> CountForManagementAsync(
        string? searchTerm,
        CancellationToken cancellationToken)
    {
        return ManagementQuery(searchTerm).CountAsync(cancellationToken);
    }

    public async Task<Dictionary<Guid, int>> CountActiveMembersByTenantIdsAsync(
        IReadOnlyCollection<Guid> tenantIds,
        CancellationToken cancellationToken)
    {
        if (tenantIds.Count == 0)
        {
            return [];
        }

        var counts = await _context.TenantUser
            .Where(membership => tenantIds.Contains(membership.TenantId) &&
                membership.Status == TenantUserStatus.Active &&
                membership.User.IsActive &&
                membership.User.IsVerified)
            .GroupBy(membership => membership.TenantId)
            .Select(group => new { TenantId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.TenantId, item => item.Count, cancellationToken);
        return counts;
    }

    public Task<TenantEntity?> GetForManagementAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        return _context.Tenant
            .AsTracking()
            .Include(tenant => tenant.Domains)
            .AsSplitQuery()
            .FirstOrDefaultAsync(tenant => tenant.Id == tenantId, cancellationToken);
    }

    public Task<bool> SlugExistsAsync(
        string slug,
        Guid? exceptTenantId,
        CancellationToken cancellationToken)
    {
        return _context.Tenant.AnyAsync(
            tenant => tenant.Slug == slug && (!exceptTenantId.HasValue || tenant.Id != exceptTenantId.Value),
            cancellationToken);
    }

    public Task<bool> HostNameExistsAsync(
        string hostName,
        Guid? exceptDomainId,
        CancellationToken cancellationToken)
    {
        return _context.TenantDomain.AnyAsync(
            domain => domain.HostName == hostName && (!exceptDomainId.HasValue || domain.Id != exceptDomainId.Value),
            cancellationToken);
    }

    public void DeleteDomain(TenantDomainEntity domain)
    {
        _context.TenantDomain.Remove(domain);
    }

    public Task<TenantEntity?> GetActiveByHostNameAsync(
        string hostName,
        CancellationToken cancellationToken = default)
    {
        return _context.Tenant
            .AsNoTracking()
            .Include(tenant => tenant.Domains.Where(domain => domain.IsActive))
            .FirstOrDefaultAsync(
                tenant => tenant.IsActive && tenant.Domains.Any(
                    domain => domain.IsActive && domain.HostName == hostName),
                cancellationToken);
    }

    private IQueryable<TenantEntity> ManagementQuery(string? searchTerm)
    {
        var query = _context.Tenant.AsNoTracking();
        var normalized = searchTerm?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(normalized))
        {
            query = query.Where(tenant =>
                tenant.Name.ToUpper().Contains(normalized) ||
                tenant.Slug.ToUpper().Contains(normalized) ||
                (tenant.DisplayName != null && tenant.DisplayName.ToUpper().Contains(normalized)));
        }

        return query;
    }
}