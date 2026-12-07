using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class TenantUserRepository : BaseRepository<TenantUserEntity>, ITenantUserRepository
{
    public TenantUserRepository(CoreDbContext context) : base(context)
    {
    }

    public Task<bool> IsActiveMemberAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        return _context.TenantUser.AnyAsync(
            tenantUser => tenantUser.TenantId == tenantId &&
                tenantUser.UserId == userId &&
                tenantUser.Status == Lumora.Core.Domain.Enums.TenantUserStatus.Active &&
                tenantUser.Tenant.IsActive &&
                tenantUser.User.IsActive,
            cancellationToken);
    }

    public Task<Guid?> GetDefaultActiveTenantIdAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return _context.TenantUser
            .Where(tenantUser => tenantUser.UserId == userId &&
                tenantUser.Status == Lumora.Core.Domain.Enums.TenantUserStatus.Active &&
                tenantUser.Tenant.IsActive &&
                tenantUser.User.IsActive)
            .OrderByDescending(tenantUser => tenantUser.IsDefault)
            .ThenBy(tenantUser => tenantUser.CreatedAt)
            .Select(tenantUser => (Guid?)tenantUser.TenantId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<List<TenantUserEntity>> ListActiveByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return _context.TenantUser
            .Include(tenantUser => tenantUser.Tenant)
            .Where(tenantUser => tenantUser.UserId == userId &&
                tenantUser.Status == Lumora.Core.Domain.Enums.TenantUserStatus.Active &&
                tenantUser.Tenant.IsActive &&
                tenantUser.User.IsActive)
            .OrderByDescending(tenantUser => tenantUser.IsDefault)
            .ThenBy(tenantUser => tenantUser.Tenant.Name)
            .ToListAsync(cancellationToken);
    }

    public Task<TenantUserEntity?> GetByTenantAndUserAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        return _context.TenantUser
            .AsTracking()
            .Include(tenantUser => tenantUser.User)
            .FirstOrDefaultAsync(
                tenantUser => tenantUser.TenantId == tenantId && tenantUser.UserId == userId,
                cancellationToken);
    }

    public Task<List<TenantUserEntity>> ListForTenantAsync(
        Guid tenantId,
        int page,
        int pageSize,
        string? searchTerm,
        CancellationToken cancellationToken)
    {
        var query = TenantManagementMembersQuery(tenantId, searchTerm)
            .AsNoTracking()
            .Include(tenantUser => tenantUser.User)
            .OrderBy(tenantUser => tenantUser.User.Email)
            .ThenBy(tenantUser => tenantUser.UserId);

        return query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
    }

    public Task<int> CountForTenantAsync(
        Guid tenantId,
        string? searchTerm,
        CancellationToken cancellationToken)
    {
        return TenantManagementMembersQuery(tenantId, searchTerm).CountAsync(cancellationToken);
    }

    public Task<List<TenantUserEntity>> ListMembersAsync(
        Guid tenantId,
        int page,
        int pageSize,
        string? searchTerm,
        CancellationToken cancellationToken) =>
        TenantManagementMembersQuery(tenantId, searchTerm)
            .Where(tenantUser => tenantUser.Status != Lumora.Core.Domain.Enums.TenantUserStatus.Removed)
            .AsNoTracking()
            .Include(tenantUser => tenantUser.User)
            .OrderBy(tenantUser => tenantUser.User.Email)
            .ThenBy(tenantUser => tenantUser.UserId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

    public Task<int> CountMembersAsync(
        Guid tenantId,
        string? searchTerm,
        CancellationToken cancellationToken) =>
        TenantManagementMembersQuery(tenantId, searchTerm)
            .Where(tenantUser => tenantUser.Status != Lumora.Core.Domain.Enums.TenantUserStatus.Removed)
            .CountAsync(cancellationToken);

    public Task<List<UserEntity>> ListMemberCandidatesAsync(
        Guid tenantId,
        string? searchTerm,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = _context.User.AsNoTracking().Where(user => user.IsActive && user.IsVerified &&
            !_context.TenantUser.Any(member => member.TenantId == tenantId && member.UserId == user.Id &&
                member.Status != Lumora.Core.Domain.Enums.TenantUserStatus.Removed));
        var normalized = searchTerm?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(normalized))
            query = query.Where(user => user.Email.ToUpper().Contains(normalized) ||
                (user.FullName != null && user.FullName.ToUpper().Contains(normalized)));
        return query.OrderBy(user => user.FullName ?? user.Email).ThenBy(user => user.Email).Take(limit).ToListAsync(cancellationToken);
    }

    public Task<List<TenantUserEntity>> ListByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return _context.TenantUser
            .AsTracking()
            .Where(tenantUser => tenantUser.UserId == userId)
            .ToListAsync(cancellationToken);
    }

    public Task<List<TenantUserEntity>> ListInvitedByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return _context.TenantUser
            .AsTracking()
            .Include(tenantUser => tenantUser.Tenant)
            .Where(tenantUser => tenantUser.UserId == userId &&
                tenantUser.Status == Lumora.Core.Domain.Enums.TenantUserStatus.Invited &&
                tenantUser.Tenant.IsActive)
            .ToListAsync(cancellationToken);
    }

    private IQueryable<TenantUserEntity> TenantManagementMembersQuery(
        Guid tenantId,
        string? searchTerm)
    {
        var query = _context.TenantUser.Where(tenantUser => tenantUser.TenantId == tenantId);
        var normalizedSearch = searchTerm?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(normalizedSearch))
        {
            query = query.Where(tenantUser =>
                tenantUser.User.Email.ToUpper().Contains(normalizedSearch) ||
                (tenantUser.User.FirstName != null &&
                    tenantUser.User.FirstName.ToUpper().Contains(normalizedSearch)) ||
                (tenantUser.User.LastName != null &&
                    tenantUser.User.LastName.ToUpper().Contains(normalizedSearch)));
        }

        return query;
    }
}