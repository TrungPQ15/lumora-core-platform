using System.Globalization;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.Jobs;

/// <summary>The background jobs Core declares (products add theirs with <c>AddLumoraJob</c>).</summary>
public static class CoreJobs
{
    public static readonly JobDefinition ExpireActionProposals = new(
        "ontology.expire-action-proposals", "ontology", "Ontology", "Expire action proposals",
        "Marks agent action proposals that waited longer than 24 hours as expired.", "*/5 * * * *", 15);

    public static readonly JobDefinition ReleaseArchivedAgentFiles = new(
        "agents.release-archived-files", "agents", "Agents", "Release files of archived agents",
        "Releases the files of agents archived longer than their workspace's retention period.", "0 */6 * * *", 60);

    public static readonly JobDefinition PurgeJobHistory = new(
        "jobs.purge-run-history", "jobs", "Job schedule", "Clean up job history",
        "Deletes job runs older than the days set in Jobs:HistoryKeepDays. Schedule changes are kept.", "30 3 * * *", 15);

    public static IServiceCollection AddCoreJobs(this IServiceCollection services) => services
        .AddLumoraJob<ExpireActionProposalsJob>(ExpireActionProposals)
        .AddLumoraJob<ReleaseArchivedAgentFilesJob>(ReleaseArchivedAgentFiles)
        .AddLumoraJob<PurgeJobHistoryJob>(PurgeJobHistory, provider => new Dictionary<string, string>
        {
            ["days"] = Days(provider.GetService<IOptions<JobOptions>>()?.Value.KeepDays ?? JobOptions.DefaultHistoryKeepDays)
        })
        .AddLumoraJob<Billing.Notifications.BillingRemindersJob>(Billing.Notifications.BillingRemindersJob.Definition,
            provider => new Dictionary<string, string>
            {
                ["days"] = Days(provider.GetService<IOptions<Billing.Notifications.BillingReminderOptions>>()?.Value.Days
                    ?? Billing.Notifications.BillingReminderOptions.DefaultReminderDays)
            });

    private static string Days(int days) => days.ToString(CultureInfo.InvariantCulture);

    /// <summary>A run that did <paramref name="count"/> things of one kind (or nothing), stored as kind + count.</summary>
    public static JobRunResult Counted(string kind, int count) => count == 0
        ? new(JobOutputs.English(JobOutputs.Nothing), JobOutputs.Nothing)
        : new($"{JobOutputs.English(kind)} {count.ToString(CultureInfo.InvariantCulture)}", kind, count);
}

/// <summary>
/// The kinds of result Core's jobs report: codes stored with each run (never change a value) that the web words in the
/// reader's language (jobs.output.*). A product's own jobs may use them too.
/// </summary>
public static class JobOutputs
{
    public const int MaxKindLength = 40;
    public const string Nothing = "nothing";
    public const string Expired = "expired";
    public const string Deleted = "deleted";
    public const string AgentsProcessed = "agentsProcessed";
    public const string QueuesAnnounced = "queuesAnnounced";
    public const string Started = "started";
    public const string Queued = "queued";
    public const string Sent = "sent";

    private static readonly IReadOnlyDictionary<string, string> EnglishText = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Nothing] = "Nothing to do",
        [Expired] = "Expired",
        [Deleted] = "Deleted",
        [AgentsProcessed] = "Agents processed:",
        [QueuesAnnounced] = "Queues announced:",
        [Started] = "Started",
        [Queued] = "Queued",
        [Sent] = "Sent",
    };

    /// <summary>The English words for exports and logs.</summary>
    public static string English(string kind) => EnglishText.GetValueOrDefault(kind, kind);
}

/// <summary>Marks pending action proposals past their 24-hour lifetime as Expired, in batches. Safe to repeat.</summary>
public sealed class ExpireActionProposalsJob(IOntologyActionService actions) : ILumoraJob
{
    public const int BatchSize = 500;

    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        var total = 0;
        int expired;
        do
        {
            expired = await actions.ExpirePendingAsync(BatchSize, cancellationToken);
            total += expired;
        } while (expired == BatchSize && !cancellationToken.IsCancellationRequested);
        return CoreJobs.Counted(JobOutputs.Expired, total);
    }
}

/// <summary>Releases the files of long-archived agents where a workspace set a retention period (one batch per run).</summary>
public sealed class ReleaseArchivedAgentFilesJob(IAgentFileRetentionService retention, TimeProvider clock) : ILumoraJob
{
    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken) =>
        CoreJobs.Counted(JobOutputs.AgentsProcessed, await retention.PurgeAsync(clock.GetUtcNow().UtcDateTime, cancellationToken));
}

/// <summary>Deletes finished job runs older than <see cref="JobOptions.HistoryKeepDays"/> days.</summary>
public sealed class PurgeJobHistoryJob(IJobScheduleRepository repository, TimeProvider clock, IOptions<JobOptions>? options = null)
    : ILumoraJob
{
    public int KeepDays { get; } = options?.Value.KeepDays ?? JobOptions.DefaultHistoryKeepDays;

    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken) =>
        CoreJobs.Counted(JobOutputs.Deleted, await repository.DeleteRunsBeforeAsync(
            clock.GetUtcNow().UtcDateTime.AddDays(-KeepDays), cancellationToken));
}
