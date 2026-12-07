using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.DataLifecycle;
using Lumora.Core.Application.Features.EmailCampaigns;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Features.DataLifecycle;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.EmailCampaigns;

/// <summary>
/// Email campaigns in the trash (EC-D5). A campaign being sent must be cancelled first; a scheduled one goes back to
/// draft, so restoring it never sends it unexpectedly.
/// </summary>
public sealed class EmailCampaignDeletableHandler(CoreDbContext db) : IDeletableHandler
{
    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var campaign = await db.Set<EmailCampaignEntity>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (campaign is null) return null;
        return new(campaign.Name,
        [
            new(DeletionImpactKeys.EmailRecipients, await db.Set<EmailCampaignRecipientEntity>().LongCountAsync(x => x.CampaignId == id, cancellationToken)),
        ], DeletedAt: campaign.DeletedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.Set<EmailCampaignEntity>().AsNoTracking()
            .Where(x => x.DeletedAt != null && (tenantId == null || x.TenantId == tenantId))
            .Select(x => new TrashRow { Id = x.Id, TenantId = x.TenantId, Name = x.Name, DeletedAt = x.DeletedAt!.Value, DeletedByUserId = x.DeletedByUserId });

    public async Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var campaign = await db.Set<EmailCampaignEntity>().AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
        if (campaign is null) return Result.Failure(DataLifecycleErrors.NotFound);
        if (campaign.Status == EmailCampaignStatus.Sending) return Result.Failure(EmailCampaignErrors.Sending);
        if (campaign.Status == EmailCampaignStatus.Scheduled) (campaign.Status, campaign.ScheduledAt) = (EmailCampaignStatus.Draft, null);
        (campaign.DeletedAt, campaign.DeletedByUserId) = (DateTime.UtcNow, actorUserId);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var campaign = await db.Set<EmailCampaignEntity>().AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
        if (campaign is null) return Result.Failure(DataLifecycleErrors.NotFound);
        (campaign.DeletedAt, campaign.DeletedByUserId) = (null, null);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        await Purge.DeleteAsync(db, db.Set<EmailCampaignRecipientEntity>().Where(x => x.CampaignId == id && (tenantId == null || x.TenantId == tenantId)), cancellationToken);
        await Purge.DeleteAsync(db, db.Set<EmailCampaignEntity>().Where(x => x.Id == id && (tenantId == null || x.TenantId == tenantId)), cancellationToken);
    }
}
