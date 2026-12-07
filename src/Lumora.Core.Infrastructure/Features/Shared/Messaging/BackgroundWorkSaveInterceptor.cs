using Lumora.Core.Application.Common.BackgroundWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Lumora.Core.Infrastructure.Features.Shared.Messaging;

/// <summary>
/// Announces background work when a save adds or changes a waiting row (BW-D2): the triggers are read before the save, the
/// messages sent after it succeeds, so a consumer never sees a row that was not committed. Bulk updates
/// (ExecuteUpdate) are not seen; the sweep job covers them.
/// </summary>
public sealed class BackgroundWorkSaveInterceptor(IServiceProvider services) : SaveChangesInterceptor
{
    private readonly List<(string Queue, DateTime? NotBefore)> _pending = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Collect(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Collect(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        AnnounceAsync(CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        await AnnounceAsync(cancellationToken);
        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => _pending.Clear();

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _pending.Clear();
        return Task.CompletedTask;
    }

    private void Collect(DbContext? context)
    {
        if (context is null) return;
        var triggers = services.GetServices<BackgroundWorkTrigger>().ToArray();
        if (triggers.Length == 0) return;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;
            foreach (var trigger in triggers)
                if (trigger.EntityType.IsInstanceOfType(entry.Entity) && trigger.IsWaiting(entry.Entity))
                    _pending.Add((trigger.Queue, trigger.NotBefore?.Invoke(entry.Entity)));
        }
    }

    private async Task AnnounceAsync(CancellationToken cancellationToken)
    {
        if (_pending.Count == 0) return;
        var due = _pending.ToArray();
        _pending.Clear();
        var signal = services.GetService<IBackgroundWorkSignal>();
        if (signal is null) return;
        // One message per queue: now if anything is due now, else at the earliest later time.
        foreach (var group in due.GroupBy(item => item.Queue))
        {
            var now = DateTime.UtcNow;
            var notBefore = group.Any(item => item.NotBefore is null || item.NotBefore <= now) ? (DateTime?)null : group.Min(item => item.NotBefore);
            await signal.AnnounceAsync(group.Key, notBefore, cancellationToken);
        }
    }
}
