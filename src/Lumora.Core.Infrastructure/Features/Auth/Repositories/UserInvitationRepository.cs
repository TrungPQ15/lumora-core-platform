using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class UserInvitationRepository(CoreDbContext context)
    : BaseRepository<UserInvitationEntity>(context), IUserInvitationRepository
{
    public Task<UserInvitationEntity?> FindAsync(Guid tenantId, string email, CancellationToken cancellationToken) =>
        _context.UserInvitation.AsTracking().FirstOrDefaultAsync(
            invitation => invitation.TenantId == tenantId && invitation.Email == email, cancellationToken);

    public Task<UserInvitationEntity?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        _context.UserInvitation.AsTracking().Include(invitation => invitation.Tenant)
            .FirstOrDefaultAsync(invitation => invitation.TokenHash == tokenHash, cancellationToken);

    public Task<List<UserInvitationEntity>> ListPendingDeliveryAsync(DateTime now, CancellationToken cancellationToken) =>
        _context.UserInvitation.AsNoTracking()
            .Where(invitation => (invitation.QueuedAt == null || invitation.QueuedAt < now - UserInvitationDelivery.ClaimTimeout) &&
                invitation.AcceptedAt == null && invitation.ProtectedToken != null && invitation.ExpiresAt > now && invitation.Tenant.IsActive)
            .OrderBy(invitation => invitation.RequestedAt).Take(20).ToListAsync(cancellationToken);

    public Task MarkQueuedAsync(Guid id, string tokenHash, DateTime now, CancellationToken cancellationToken) =>
        _context.UserInvitation.Where(invitation => invitation.Id == id && invitation.TokenHash == tokenHash)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(invitation => invitation.QueuedAt, now)
                .SetProperty(invitation => invitation.ProtectedToken, (string?)null), cancellationToken);

    public async Task<bool> ClaimDeliveryAsync(Guid id, string tokenHash, DateTime now, CancellationToken cancellationToken)
    {
        var staleBefore = now - UserInvitationDelivery.ClaimTimeout;
        return await _context.UserInvitation
            .Where(invitation => invitation.Id == id && invitation.TokenHash == tokenHash && invitation.ProtectedToken != null &&
                (invitation.QueuedAt == null || invitation.QueuedAt < staleBefore))
            .ExecuteUpdateAsync(setters => setters.SetProperty(invitation => invitation.QueuedAt, now), cancellationToken) == 1;
    }

    public Task ReleaseDeliveryAsync(Guid id, DateTime claimedAt, CancellationToken cancellationToken) =>
        _context.UserInvitation.Where(invitation => invitation.Id == id && invitation.QueuedAt == claimedAt && invitation.ProtectedToken != null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(invitation => invitation.QueuedAt, (DateTime?)null), cancellationToken);

    public async Task<(List<UserInvitationListRow> Items, int Total)> ListForTenantAsync(
        Guid tenantId, string? search, UserInvitationStatus? status, DateTime now, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        // Invitation emails are stored lower-case; account emails keep the case they were registered with.
        var members = _context.TenantUser.AsNoTracking()
            .Where(membership => membership.TenantId == tenantId && membership.Status == TenantUserStatus.Active)
            .Join(_context.User.AsNoTracking(), membership => membership.UserId, user => user.Id,
                (membership, user) => new { Email = user.Email.ToLower(), membership.JoinedAt });
        var rows = _context.UserInvitation.AsNoTracking()
            .Where(invitation => invitation.TenantId == tenantId)
            .Select(invitation => new
            {
                Invitation = invitation,
                Member = members.Where(member => member.Email == invitation.Email)
                    .Select(member => new { member.JoinedAt }).FirstOrDefault()
            });
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            rows = rows.Where(row => row.Invitation.Email.Contains(term));
        }

        rows = status switch
        {
            UserInvitationStatus.Accepted => rows.Where(row => row.Invitation.AcceptedAt != null),
            UserInvitationStatus.Joined => rows.Where(row => row.Invitation.AcceptedAt == null && row.Member != null),
            UserInvitationStatus.Expired => rows.Where(row =>
                row.Invitation.AcceptedAt == null && row.Member == null && row.Invitation.ExpiresAt <= now),
            UserInvitationStatus.Pending => rows.Where(row =>
                row.Invitation.AcceptedAt == null && row.Member == null && row.Invitation.ExpiresAt > now),
            _ => rows
        };

        var total = await rows.CountAsync(cancellationToken);
        var items = await rows.OrderByDescending(row => row.Invitation.RequestedAt)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return (items.Select(row => new UserInvitationListRow(row.Invitation, row.Member != null, row.Member?.JoinedAt)).ToList(),
            total);
    }

    public Task<bool> IsActiveMemberEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return _context.TenantUser.AsNoTracking()
            .Where(membership => membership.TenantId == tenantId && membership.Status == TenantUserStatus.Active)
            .Join(_context.User.AsNoTracking(), membership => membership.UserId, user => user.Id,
                (_, user) => user.Email.ToLower())
            .AnyAsync(memberEmail => memberEmail == normalized, cancellationToken);
    }

    public Task<UserInvitationEntity?> GetForTenantAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        _context.UserInvitation.AsTracking()
            .FirstOrDefaultAsync(invitation => invitation.TenantId == tenantId && invitation.Id == id, cancellationToken);
}
