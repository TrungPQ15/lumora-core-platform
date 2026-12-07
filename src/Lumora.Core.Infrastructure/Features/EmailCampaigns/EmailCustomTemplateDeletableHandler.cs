using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.DataLifecycle;
using Lumora.Core.Application.Features.EmailCampaigns;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Features.DataLifecycle;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.EmailCampaigns;

/// <summary>
/// A workspace's own email templates in the trash (2026-11-28). A template a scheduled campaign or one being sent uses
/// cannot be deleted; deleting it for good also removes its content in every language and its versions.
/// </summary>
public sealed class EmailCustomTemplateDeletableHandler(CoreDbContext db) : IDeletableHandler
{
    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var template = await db.Set<EmailCustomTemplateEntity>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (template is null) return null;
        var key = EmailCustomTemplates.KeyOf(id);
        return new(template.Name,
        [
            new(DeletionImpactKeys.Versions, await db.Set<EmailTemplateContentEntity>()
                .LongCountAsync(x => x.TenantId == template.TenantId && x.EventKey == key, cancellationToken)),
        ], DeletedAt: template.DeletedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.Set<EmailCustomTemplateEntity>().AsNoTracking()
            .Where(x => x.DeletedAt != null && (tenantId == null || x.TenantId == tenantId))
            .Select(x => new TrashRow { Id = x.Id, TenantId = x.TenantId, Name = x.Name, DeletedAt = x.DeletedAt!.Value, DeletedByUserId = x.DeletedByUserId });

    public async Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var template = await db.Set<EmailCustomTemplateEntity>().AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
        if (template is null) return Result.Failure(DataLifecycleErrors.NotFound);
        var key = EmailCustomTemplates.KeyOf(id);
        if (await db.Set<EmailCampaignEntity>().AnyAsync(campaign => campaign.TenantId == tenantId && campaign.TemplateKey == key &&
                campaign.DeletedAt == null && (campaign.Status == EmailCampaignStatus.Scheduled || campaign.Status == EmailCampaignStatus.Sending), cancellationToken))
            return Result.Failure(EmailCampaignErrors.TemplateInUse);
        (template.DeletedAt, template.DeletedByUserId) = (DateTime.UtcNow, actorUserId);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var template = await db.Set<EmailCustomTemplateEntity>().AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
        if (template is null) return Result.Failure(DataLifecycleErrors.NotFound);
        (template.DeletedAt, template.DeletedByUserId) = (null, null);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var template = await db.Set<EmailCustomTemplateEntity>().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (template is null) return;
        var key = EmailCustomTemplates.KeyOf(id);
        var contents = db.Set<EmailTemplateContentEntity>().Where(x => x.TenantId == template.TenantId && x.EventKey == key);
        await Purge.DeleteAsync(db, db.Set<EmailTemplateVersionEntity>().Where(version => contents.Any(content => content.Id == version.ContentId)), cancellationToken);
        await Purge.DeleteAsync(db, contents, cancellationToken);
        await Purge.DeleteAsync(db, db.Set<EmailCustomTemplateEntity>().Where(x => x.Id == id), cancellationToken);
    }
}
