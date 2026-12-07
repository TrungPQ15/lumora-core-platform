using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>Whose requests a support list shows: the person's (or their department's), or the ones nobody owns.</summary>
public sealed record SupportOwnerFilter(bool Unassigned, Guid? UserId = null, Guid? DepartmentId = null);

/// <summary>Support requests; every query is scoped to one tenant.</summary>
public interface ISupportTicketRepository
{
    Task<(IReadOnlyList<SupportTicketEntity> Items, int Total)> ListAsync(Guid tenantId, Guid? requesterUserId,
        SupportTicketStatus? status, int page, int pageSize, CancellationToken cancellationToken,
        SupportOwnerFilter? owner = null);
    /// <summary>Requests waiting for support (open), owned by the person (or their department) and owned by nobody.</summary>
    Task<(int Mine, int Unassigned)> CountOpenByOwnerAsync(Guid tenantId, Guid userId, Guid? departmentId,
        CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<SupportTicketStatus, int>> CountByStatusAsync(Guid tenantId,
        CancellationToken cancellationToken);
    Task<int> CountUnclosedAsync(Guid tenantId, Guid requesterUserId, CancellationToken cancellationToken);
    /// <summary>The ticket with its messages and authors, tracked for update.</summary>
    Task<SupportTicketEntity?> GetAsync(Guid tenantId, Guid ticketId, CancellationToken cancellationToken);
    Task AddAsync(SupportTicketEntity ticket, CancellationToken cancellationToken);
    Task AddMessageAsync(SupportTicketMessageEntity message, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
