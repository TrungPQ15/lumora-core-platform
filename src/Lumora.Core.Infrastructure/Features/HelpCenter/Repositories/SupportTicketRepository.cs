using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class SupportTicketRepository(CoreDbContext context) : ISupportTicketRepository
{
    public async Task<(IReadOnlyList<SupportTicketEntity> Items, int Total)> ListAsync(Guid tenantId,
        Guid? requesterUserId, SupportTicketStatus? status, int page, int pageSize,
        CancellationToken cancellationToken, SupportOwnerFilter? owner = null)
    {
        var query = context.Set<SupportTicketEntity>().AsNoTracking()
            .Where(value => value.TenantId == tenantId &&
                (requesterUserId == null || value.RequesterUserId == requesterUserId) &&
                (status == null || value.Status == status));
        if (owner is { Unassigned: true })
            query = query.Where(value => value.AssigneeUserId == null && value.AssigneeDepartmentId == null);
        else if (owner is { UserId: Guid me })
            query = query.Where(value => value.AssigneeUserId == me ||
                (owner.DepartmentId != null && value.AssigneeDepartmentId == owner.DepartmentId));
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Include(value => value.Requester)
            .Include(value => value.AssigneeUser)
            .Include(value => value.AssigneeDepartment)
            .Include(value => value.Messages.OrderByDescending(message => message.CreatedAt).Take(1))
            .OrderByDescending(value => value.LastMessageAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<IReadOnlyDictionary<SupportTicketStatus, int>> CountByStatusAsync(Guid tenantId,
        CancellationToken cancellationToken) =>
        await context.Set<SupportTicketEntity>().AsNoTracking()
            .Where(value => value.TenantId == tenantId)
            .GroupBy(value => value.Status)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(value => value.Key, value => value.Count, cancellationToken);

    public async Task<(int Mine, int Unassigned)> CountOpenByOwnerAsync(Guid tenantId, Guid userId, Guid? departmentId,
        CancellationToken cancellationToken)
    {
        var open = context.Set<SupportTicketEntity>().AsNoTracking()
            // Waiting for support: the requester wrote last.
            .Where(value => value.TenantId == tenantId && value.Status == SupportTicketStatus.Open);
        var mine = await open.CountAsync(value => value.AssigneeUserId == userId ||
            (departmentId != null && value.AssigneeDepartmentId == departmentId), cancellationToken);
        var unassigned = await open.CountAsync(value => value.AssigneeUserId == null && value.AssigneeDepartmentId == null,
            cancellationToken);
        return (mine, unassigned);
    }

    public Task<int> CountUnclosedAsync(Guid tenantId, Guid requesterUserId, CancellationToken cancellationToken) =>
        context.Set<SupportTicketEntity>().CountAsync(value => value.TenantId == tenantId &&
            value.RequesterUserId == requesterUserId && value.Status != SupportTicketStatus.Closed, cancellationToken);

    public Task<SupportTicketEntity?> GetAsync(Guid tenantId, Guid ticketId, CancellationToken cancellationToken) =>
        context.Set<SupportTicketEntity>().AsTracking()
            .Include(value => value.Requester)
            .Include(value => value.AssigneeUser)
            .Include(value => value.AssigneeDepartment)
            .Include(value => value.Messages.OrderBy(message => message.CreatedAt))
            .ThenInclude(message => message.Author)
            .AsSplitQuery()
            .SingleOrDefaultAsync(value => value.TenantId == tenantId && value.Id == ticketId, cancellationToken);

    public async Task AddAsync(SupportTicketEntity ticket, CancellationToken cancellationToken) =>
        await context.Set<SupportTicketEntity>().AddAsync(ticket, cancellationToken);

    public async Task AddMessageAsync(SupportTicketMessageEntity message, CancellationToken cancellationToken) =>
        await context.Set<SupportTicketMessageEntity>().AddAsync(message, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
