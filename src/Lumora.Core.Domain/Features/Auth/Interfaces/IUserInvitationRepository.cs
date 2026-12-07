using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

/// <param name="MemberJoinedAt">When the invited email joined the tenant; null when it is not an active member.</param>
public sealed record UserInvitationListRow(UserInvitationEntity Invitation, bool IsMember, DateTime? MemberJoinedAt);

public interface IUserInvitationRepository : IRepository<UserInvitationEntity>
{
    Task<UserInvitationEntity?> FindAsync(Guid tenantId, string email, CancellationToken cancellationToken);
    Task<UserInvitationEntity?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken);
    Task<List<UserInvitationEntity>> ListPendingDeliveryAsync(DateTime now, CancellationToken cancellationToken);
    Task MarkQueuedAsync(Guid id, string tokenHash, DateTime now, CancellationToken cancellationToken);
    /// <summary>
    /// Takes an invitation's delivery for one sender (several messages and API instances work the outbox at once): true
    /// when this caller got it. A claim not finished within <see cref="UserInvitationDelivery.ClaimTimeout"/> can be taken again.
    /// </summary>
    Task<bool> ClaimDeliveryAsync(Guid id, string tokenHash, DateTime now, CancellationToken cancellationToken);
    /// <summary>Gives a claimed delivery back after the email queue refused it.</summary>
    Task ReleaseDeliveryAsync(Guid id, DateTime claimedAt, CancellationToken cancellationToken);

    /// <summary>
    /// One page of a tenant's invitations, newest first, optionally narrowed by email text and status. Each row
    /// says whether the invited email is an active member of the tenant now, however it joined.
    /// </summary>
    Task<(List<UserInvitationListRow> Items, int Total)> ListForTenantAsync(
        Guid tenantId, string? search, UserInvitationStatus? status, DateTime now, int page, int pageSize,
        CancellationToken cancellationToken);

    Task<UserInvitationEntity?> GetForTenantAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    /// <summary>Whether the email is an active member of the tenant.</summary>
    Task<bool> IsActiveMemberEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken);
}

public static class UserInvitationDelivery
{
    /// <summary>How long a claimed delivery may stay unfinished (a crash between claim and send) before it is retried.</summary>
    public static readonly TimeSpan ClaimTimeout = TimeSpan.FromMinutes(5);
}
