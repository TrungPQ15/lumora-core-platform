using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.DataLifecycle;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Infrastructure.Features.DataLifecycle;

/// <summary>
/// Deletion and retention (2026-11-26): the trash, the retention days per kind, and permanent deletions as background
/// work. Permissions: a kind's own permission to see its trash, restore and delete it; the tenant's retention periods and
/// permanent deletions need CAN_MANAGE_RETENTION (Owner and Admin), a platform kind's its own permission. Members see
/// none of it (2026-11-27: CAN_UPDATE_SETTINGS is every member's own settings). Audit entries for every step.
/// </summary>
// Products may set NoTracking for the whole context: every read that is then changed says AsTracking.
public sealed class DataLifecycleService(
    CoreDbContext db,
    DeletableCatalog catalog,
    IServiceScopeFactory scopes,
    ICurrentUser currentUser,
    IAuditLogWriter audit,
    ILogger<DataLifecycleService> logger,
    TimeProvider? clock = null) : IDataLifecycleService
{
    public const int MaxAttempts = 3;
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);
    private const int TrashPageSize = 500;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private bool Can(DeletableKind kind) => currentUser.Permissions.Contains(kind.Permission);

    private bool ManagesTenantRetention => currentUser.Permissions.Contains(Permissions.Settings.ManageRetention);

    private bool CanManageRetention(DeletableKind kind) =>
        kind.Scope == DeletableScope.Tenant ? ManagesTenantRetention : Can(kind);

    private static Guid? ScopeOf(DeletableKind kind, Guid tenantId) => kind.Scope == DeletableScope.Tenant ? tenantId : null;

    // A tenant kind is seen by those who manage the tenant's retention, or who delete it from the trash; a platform kind
    // only by those holding its permission.
    private bool Sees(DeletableKind kind) =>
        kind.Scope == DeletableScope.Tenant ? ManagesTenantRetention || kind.InTrash && Can(kind) : Can(kind);

    private IEnumerable<DeletableRegistration> Visible() => catalog.Kinds.Where(item => Sees(item.Kind));

    public async Task<Result<RetentionResponse>> GetRetentionAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var settings = await db.RetentionSetting.AsNoTracking()
            .Where(setting => setting.TenantId == tenantId || setting.TenantId == null).ToListAsync(cancellationToken);
        var kinds = new List<RetentionKindResponse>();
        foreach (var item in Visible())
        {
            var kind = item.Kind;
            var scope = ScopeOf(kind, tenantId);
            var setting = settings.FirstOrDefault(value => value.TenantId == scope && value.Kind == kind.Key);
            var count = kind.InTrash && Can(kind)
                ? await WithHandler(item, handler => handler.Trash(scope).CountAsync(cancellationToken))
                : 0;
            kinds.Add(new(kind.Key, kind.Name, kind.Scope.ToString(), setting?.Days ?? kind.DefaultRetentionDays, kind.DefaultRetentionDays,
                kind.InTrash, kind.ConfirmByName, count, CanManageRetention(kind), setting?.UpdatedAt));
        }
        return Result<RetentionResponse>.Success(new(kinds));
    }

    public async Task<Result<RetentionKindResponse>> UpdateRetentionAsync(Guid tenantId, Guid userId, string kindKey,
        UpdateRetentionRequest request, CancellationToken cancellationToken)
    {
        if (catalog.Find(kindKey) is not { } item) return Result<RetentionKindResponse>.Failure(DataLifecycleErrors.UnknownKind);
        var kind = item.Kind;
        if (!CanManageRetention(kind)) return Result<RetentionKindResponse>.Failure(DataLifecycleErrors.Forbidden);
        if (request.Days is < 0 or > RetentionSettingEntity.MaxDays) return Result<RetentionKindResponse>.Failure(DataLifecycleErrors.InvalidDays);
        var scope = ScopeOf(kind, tenantId);
        var setting = await db.RetentionSetting.AsTracking().SingleOrDefaultAsync(value => value.TenantId == scope && value.Kind == kind.Key, cancellationToken);
        var before = setting?.Days ?? kind.DefaultRetentionDays;
        if (setting is null)
        {
            setting = new RetentionSettingEntity { TenantId = scope, Kind = kind.Key };
            db.RetentionSetting.Add(setting);
        }
        setting.Days = request.Days;
        setting.UpdatedAt = Now;
        setting.UpdatedByUserId = userId;
        await db.SaveChangesAsync(cancellationToken);
        await WriteAuditAsync(tenantId, userId, "data.retention.update", kind.Key, null, AuditOutcome.Succeeded,
            new { kind = kind.Key, before, after = request.Days }, cancellationToken);
        return Result<RetentionKindResponse>.Success(new(kind.Key, kind.Name, kind.Scope.ToString(), setting.Days, kind.DefaultRetentionDays,
            kind.InTrash, kind.ConfirmByName, 0, true, setting.UpdatedAt));
    }

    public async Task<Result<TrashPageResponse>> ListTrashAsync(Guid tenantId, TrashQuery query, CancellationToken cancellationToken)
    {
        if (query.Kind is not null && catalog.Find(query.Kind) is null) return Result<TrashPageResponse>.Failure(DataLifecycleErrors.UnknownKind);
        if (query.Page < 1 || query.PageSize is < 1 or > TrashQuery.MaxPageSize) return Result<TrashPageResponse>.Failure(DataLifecycleErrors.InvalidPage);
        var search = query.Search?.Trim().ToLowerInvariant();
        if (search is { Length: > TrashQuery.MaxSearchLength }) search = search[..TrashQuery.MaxSearchLength];
        var settings = await db.RetentionSetting.AsNoTracking()
            .Where(setting => setting.TenantId == tenantId || setting.TenantId == null).ToListAsync(cancellationToken);
        // Newest first across kinds: each kind gives at most the rows up to the end of the requested page, then they are merged.
        var reach = query.Page * query.PageSize;
        var total = 0;
        var rows = new List<(DeletableKind Kind, TrashRow Row, int Days)>();
        foreach (var registration in catalog.Kinds.Where(item => item.Kind.InTrash && Can(item.Kind) && (query.Kind is null || item.Kind.Key == query.Kind)))
        {
            var kind = registration.Kind;
            var scope = ScopeOf(kind, tenantId);
            var days = settings.FirstOrDefault(value => value.TenantId == scope && value.Kind == kind.Key)?.Days ?? kind.DefaultRetentionDays;
            var (count, page) = await WithHandler(registration, async handler =>
            {
                var trashed = handler.Trash(scope);
                if (!string.IsNullOrEmpty(search)) trashed = trashed.Where(row => row.Name.ToLower().Contains(search));
                return (await trashed.CountAsync(cancellationToken),
                    await trashed.OrderByDescending(row => row.DeletedAt).ThenBy(row => row.Id).Take(reach).ToListAsync(cancellationToken));
            });
            total += count;
            rows.AddRange(page.Select(row => (kind, row, days)));
        }
        var pageRows = rows.OrderByDescending(item => item.Row.DeletedAt).ThenBy(item => item.Row.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList();
        var actorIds = pageRows.Select(item => item.Row.DeletedByUserId).OfType<Guid>().Distinct().ToArray();
        var names = await db.User.AsNoTracking().IgnoreQueryFilters().Where(user => actorIds.Contains(user.Id))
            .Select(user => new { user.Id, Name = user.FullName ?? user.Email }).ToDictionaryAsync(user => user.Id, user => user.Name, cancellationToken);
        var items = pageRows.Select(item => new TrashItemResponse(item.Kind.Key, item.Row.Id, item.Row.Name, item.Row.DeletedAt, item.Row.DeletedByUserId,
            item.Row.DeletedByUserId is { } actor && names.TryGetValue(actor, out var name) ? name : null,
            item.Days > 0 ? item.Row.DeletedAt.AddDays(item.Days) : null, item.Kind.ConfirmByName)).ToList();
        return Result<TrashPageResponse>.Success(new(items, query.Page, query.PageSize, total));
    }

    public async Task<Result<DeletionPreviewResponse>> PreviewAsync(Guid tenantId, string kindKey, Guid id, CancellationToken cancellationToken)
    {
        if (catalog.Find(kindKey) is not { } item) return Result<DeletionPreviewResponse>.Failure(DataLifecycleErrors.UnknownKind);
        if (!Can(item.Kind)) return Result<DeletionPreviewResponse>.Failure(DataLifecycleErrors.Forbidden);
        var preview = await WithHandler(item, handler => handler.PreviewAsync(ScopeOf(item.Kind, tenantId), id, cancellationToken));
        if (preview is null) return Result<DeletionPreviewResponse>.Failure(DataLifecycleErrors.NotFound);
        return Result<DeletionPreviewResponse>.Success(new(item.Kind.Key, id, preview.Name, preview.Impacts,
            SelfBlocker(item.Kind, tenantId, id) ?? preview.Blocker, preview.DeletedAt is not null, item.Kind.ConfirmByName));
    }

    // Nobody deletes their own account or the tenant they are working in.
    private string? SelfBlocker(DeletableKind kind, Guid tenantId, Guid id) =>
        (kind.Key == CoreDeletableKinds.Users && id == currentUser.UserId) || (kind.Key == CoreDeletableKinds.Tenants && id == tenantId)
            ? DeletionBlockers.Self : null;

    public async Task<Result> TrashAsync(Guid tenantId, Guid userId, string kindKey, Guid id, CancellationToken cancellationToken)
    {
        if (catalog.Find(kindKey) is not { } item) return Result.Failure(DataLifecycleErrors.UnknownKind);
        if (!Can(item.Kind)) return Result.Failure(DataLifecycleErrors.Forbidden);
        var preview = await WithHandler(item, handler => handler.PreviewAsync(ScopeOf(item.Kind, tenantId), id, cancellationToken));
        if (preview is null) return Result.Failure(DataLifecycleErrors.NotFound);
        if ((SelfBlocker(item.Kind, tenantId, id) ?? preview.Blocker) is { } blocker) return Result.Failure(DataLifecycleErrors.Blocked(blocker));
        var result = await WithHandler(item, handler => handler.TrashAsync(ScopeOf(item.Kind, tenantId), id, userId, cancellationToken));
        if (result.IsSuccess)
            await WriteAuditAsync(tenantId, userId, "data.trash", item.Kind.Key, id, AuditOutcome.Succeeded, new { name = preview.Name }, cancellationToken);
        return result;
    }

    public async Task<Result> RestoreAsync(Guid tenantId, Guid userId, string kindKey, Guid id, CancellationToken cancellationToken)
    {
        if (catalog.Find(kindKey) is not { } item) return Result.Failure(DataLifecycleErrors.UnknownKind);
        if (!Can(item.Kind)) return Result.Failure(DataLifecycleErrors.Forbidden);
        if (await PendingPurgeAsync(item.Kind.Key, id, cancellationToken) is not null)
            return Result.Failure(DataLifecycleErrors.Blocked("purgeQueued"));
        var result = await WithHandler(item, handler => handler.RestoreAsync(ScopeOf(item.Kind, tenantId), id, userId, cancellationToken));
        if (result.IsSuccess)
            await WriteAuditAsync(tenantId, userId, "data.restore", item.Kind.Key, id, AuditOutcome.Succeeded, null, cancellationToken);
        return result;
    }

    public async Task<Result<PurgeResponse>> PurgeAsync(Guid tenantId, Guid userId, string kindKey, Guid id, PurgeRequest request,
        CancellationToken cancellationToken)
    {
        if (catalog.Find(kindKey) is not { } item) return Result<PurgeResponse>.Failure(DataLifecycleErrors.UnknownKind);
        var kind = item.Kind;
        if (!Can(kind)) return Result<PurgeResponse>.Failure(DataLifecycleErrors.Forbidden);
        var scope = ScopeOf(kind, tenantId);
        var preview = await WithHandler(item, handler => handler.PreviewAsync(scope, id, cancellationToken));
        if (preview is null) return Result<PurgeResponse>.Failure(DataLifecycleErrors.NotFound);
        if (preview.DeletedAt is null) return Result<PurgeResponse>.Failure(DataLifecycleErrors.NotInTrash);
        if ((SelfBlocker(kind, tenantId, id) ?? preview.Blocker) is { } blocker) return Result<PurgeResponse>.Failure(DataLifecycleErrors.Blocked(blocker));
        if (kind.ConfirmByName && !string.Equals(request.ConfirmName?.Trim(), preview.Name.Trim(), StringComparison.Ordinal))
            return Result<PurgeResponse>.Failure(DataLifecycleErrors.NameMismatch);
        var purge = await PendingPurgeAsync(kind.Key, id, cancellationToken) ?? await QueueAsync(kind, scope, id, preview.Name,
            DataPurgeReason.Manual, userId, tenantId, cancellationToken);
        await WriteAuditAsync(tenantId, userId, "data.purge.request", kind.Key, id, AuditOutcome.Succeeded,
            new { name = preview.Name, impacts = preview.Impacts }, cancellationToken);
        return Result<PurgeResponse>.Success(Map(purge));
    }

    public async Task<Result<IReadOnlyList<PurgeResponse>>> ListPurgesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var platformKinds = catalog.Kinds.Where(item => item.Kind.Scope == DeletableScope.Platform && Can(item.Kind))
            .Select(item => item.Kind.Key).ToArray();
        var tenantKinds = catalog.Kinds.Where(item => item.Kind.Scope == DeletableScope.Tenant && Sees(item.Kind))
            .Select(item => item.Kind.Key).ToArray();
        var rows = await db.DataPurgeRequest.AsNoTracking()
            .Where(request => (request.TenantId == tenantId && tenantKinds.Contains(request.Kind)) ||
                (request.TenantId == null && platformKinds.Contains(request.Kind)))
            .OrderByDescending(request => request.RequestedAt).Take(50).ToListAsync(cancellationToken);
        return Result<IReadOnlyList<PurgeResponse>>.Success(rows.Select(Map).ToList());
    }

    public async Task<int> QueueExpiredAsync(DateTime now, CancellationToken cancellationToken)
    {
        var settings = await db.RetentionSetting.AsNoTracking().ToListAsync(cancellationToken);
        var queued = 0;
        foreach (var item in catalog.Kinds)
        {
            var kind = item.Kind;
            int DaysFor(Guid? tenant) => settings.FirstOrDefault(value => value.TenantId == tenant && value.Kind == kind.Key)?.Days
                ?? kind.DefaultRetentionDays;
            // Tenant kinds: every tenant's trash at once (scope null), each item judged by its own tenant's days; the
            // oldest first, in batches (what is left is taken on the next run).
            var trashed = await WithHandler(item, handler => handler.Trash(null).OrderBy(row => row.DeletedAt).Take(TrashPageSize).ToListAsync(cancellationToken));
            foreach (var entry in trashed)
            {
                var scope = kind.Scope == DeletableScope.Tenant ? entry.TenantId : null;
                var days = DaysFor(scope);
                if (days <= 0 || entry.DeletedAt.AddDays(days) > now) continue;
                if (await PendingPurgeAsync(kind.Key, entry.Id, cancellationToken) is not null) continue;
                // Retention also respects the guards (for example a subscription that started again).
                var preview = await WithHandler(item, handler => handler.PreviewAsync(scope, entry.Id, cancellationToken));
                if (preview is null || preview.Blocker is not null) continue;
                await QueueAsync(kind, scope, entry.Id, entry.Name, DataPurgeReason.Retention, null, scope ?? Guid.Empty, cancellationToken);
                queued++;
            }
        }
        return queued;
    }

    public async Task<bool> RunNextPurgeAsync(string owner, CancellationToken cancellationToken)
    {
        var now = Now;
        var candidate = await db.DataPurgeRequest.AsNoTracking()
            .Where(request => (request.Status == DataPurgeStatus.Queued || request.Status == DataPurgeStatus.Running) &&
                (request.LeaseExpiresAt == null || request.LeaseExpiresAt < now))
            .OrderBy(request => request.RequestedAt)
            .Select(request => new { request.Id, request.LeaseExpiresAt, request.Attempts })
            .FirstOrDefaultAsync(cancellationToken);
        if (candidate is null) return false;
        if (db.Database.IsRelational())
        {
            var claimed = await db.DataPurgeRequest
                .Where(request => request.Id == candidate.Id && request.Attempts == candidate.Attempts && request.LeaseExpiresAt == candidate.LeaseExpiresAt)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(request => request.Status, DataPurgeStatus.Running)
                    .SetProperty(request => request.LeaseOwner, owner)
                    .SetProperty(request => request.LeaseExpiresAt, now + Lease)
                    .SetProperty(request => request.Attempts, request => request.Attempts + 1)
                    .SetProperty(request => request.StartedAt, now), cancellationToken);
            if (claimed == 0) return true;
        }
        var purge = await db.DataPurgeRequest.AsTracking().SingleAsync(request => request.Id == candidate.Id, cancellationToken);
        if (db.Database.IsRelational()) await db.Entry(purge).ReloadAsync(cancellationToken);
        else
        {
            (purge.Status, purge.LeaseOwner, purge.LeaseExpiresAt, purge.StartedAt) = (DataPurgeStatus.Running, owner, now + Lease, now);
            purge.Attempts++;
            await db.SaveChangesAsync(cancellationToken);
        }

        string? error = null;
        if (catalog.Find(purge.Kind) is not { } item) error = "UnknownKind";
        else
        {
            try
            {
                await WithHandler(item, async handler => { await handler.PurgeAsync(purge.TenantId, purge.TargetId, cancellationToken); return true; });
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                error = exception.GetType().Name;
                logger.LogWarning(exception, "Operation {Operation} failed. Kind={Kind}, TargetId={TargetId}, Attempt={Attempt}",
                    "PurgeData", purge.Kind, purge.TargetId, purge.Attempts);
            }
        }
        var finished = Now;
        purge.LeaseOwner = null;
        if (error is null)
        {
            (purge.Status, purge.CompletedAt, purge.LeaseExpiresAt, purge.Error) = (DataPurgeStatus.Done, finished, null, null);
        }
        else if (purge.Attempts >= MaxAttempts || error == "UnknownKind")
        {
            (purge.Status, purge.CompletedAt, purge.LeaseExpiresAt, purge.Error) = (DataPurgeStatus.Failed, finished, null, error);
        }
        else
        {
            // Tried again by the resume sweep once the delay has passed.
            (purge.Status, purge.LeaseExpiresAt, purge.Error) = (DataPurgeStatus.Queued, finished + RetryDelay, error);
        }
        await db.SaveChangesAsync(CancellationToken.None);
        // Audit entries always carry a real tenant: a platform kind deleted by its retention (no person, no tenant) is
        // recorded only by its purge request.
        if (purge.Status is DataPurgeStatus.Done or DataPurgeStatus.Failed && purge.AuditTenantId != Guid.Empty)
        {
            await WriteAuditAsync(purge.AuditTenantId, purge.RequestedByUserId, "data.purge", purge.Kind, purge.TargetId,
                purge.Status == DataPurgeStatus.Done ? AuditOutcome.Succeeded : AuditOutcome.Failed,
                new { name = purge.TargetName, reason = purge.Reason.ToString(), error }, CancellationToken.None);
            logger.LogInformation("Operation {Operation} completed. Kind={Kind}, TargetId={TargetId}, Status={Status}",
                "PurgeData", purge.Kind, purge.TargetId, purge.Status);
        }
        return true;
    }

    private Task<DataPurgeRequestEntity?> PendingPurgeAsync(string kind, Guid id, CancellationToken cancellationToken) =>
        db.DataPurgeRequest.AsNoTracking().FirstOrDefaultAsync(request => request.Kind == kind && request.TargetId == id &&
            (request.Status == DataPurgeStatus.Queued || request.Status == DataPurgeStatus.Running), cancellationToken);

    private async Task<DataPurgeRequestEntity> QueueAsync(DeletableKind kind, Guid? scope, Guid id, string name, DataPurgeReason reason,
        Guid? userId, Guid auditTenantId, CancellationToken cancellationToken)
    {
        var purge = new DataPurgeRequestEntity
        {
            Kind = kind.Key,
            TargetId = id,
            TenantId = scope,
            TargetName = name.Length > DataPurgeRequestEntity.MaxNameLength ? name[..DataPurgeRequestEntity.MaxNameLength] : name,
            Reason = reason,
            RequestedByUserId = userId,
            AuditTenantId = auditTenantId,
            RequestedAt = Now
        };
        db.DataPurgeRequest.Add(purge);
        // The save announces the "data-purge" queue (background work trigger).
        await db.SaveChangesAsync(cancellationToken);
        return purge;
    }

    private async Task<T> WithHandler<T>(DeletableRegistration item, Func<IDeletableHandler, Task<T>> action)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await action((IDeletableHandler)scope.ServiceProvider.GetRequiredService(item.HandlerType));
    }

    private async Task WriteAuditAsync(Guid tenantId, Guid? userId, string action, string kind, Guid? id, AuditOutcome outcome,
        object? metadata, CancellationToken cancellationToken)
    {
        try
        {
            await audit.WriteAsync(new AuditLogEntry(tenantId, userId, action, kind, id, outcome, null, null, null,
                metadata is null ? null : JsonSerializer.SerializeToDocument(metadata)), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Operation {Operation} failed. Action={Action}, ErrorType={ErrorType}", "WriteDataAudit", action, exception.GetType().Name);
        }
    }

    private static PurgeResponse Map(DataPurgeRequestEntity purge) => new(purge.Id, purge.Kind, purge.TargetId, purge.TargetName,
        purge.Status.ToString(), purge.RequestedAt, purge.CompletedAt, purge.Error);
}
