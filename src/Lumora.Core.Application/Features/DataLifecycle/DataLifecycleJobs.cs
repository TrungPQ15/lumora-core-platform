using Lumora.Core.Application.Features.Jobs;

namespace Lumora.Core.Application.Features.DataLifecycle;

/// <summary>Deletes for good what stayed in the trash longer than its retention (DR-D1), as background work.</summary>
public sealed class DeleteExpiredItemsJob(IDataLifecycleService lifecycle, TimeProvider clock) : ILumoraJob
{
    public static readonly JobDefinition Definition = new(
        "data.delete-expired", "data", "Retention", "Delete expired items",
        "Deletes for good the objects that stayed in the trash longer than their retention period, with everything related.",
        "0 3 * * *", 60);

    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken) =>
        CoreJobs.Counted(JobOutputs.Queued, await lifecycle.QueueExpiredAsync(clock.GetUtcNow().UtcDateTime, cancellationToken));
}
