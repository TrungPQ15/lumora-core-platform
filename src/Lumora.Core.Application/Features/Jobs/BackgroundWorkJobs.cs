using Lumora.Core.Application.Common.BackgroundWork;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Evaluations;
using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Microsoft.Extensions.DependencyInjection;

namespace Lumora.Core.Application.Features.Jobs;

/// <summary>
/// The periodic side of background work (BW-D4): what used to be timers inside polling loops is a job on the Job schedule
/// page, where its timing can be changed. A job that queues work announces the work's queue, so the work starts at once.
/// </summary>
public static class BackgroundWorkJobs
{
    public static readonly JobDefinition ResumeBackgroundWork = new(
        "background.resume", "background", "Background work", "Resume background work",
        "Announces every background work queue once, so work left by a restart or a lost message continues.", "*/5 * * * *", 5);

    public static readonly JobDefinition QueueScheduledAutomations = new(
        "ontology.queue-scheduled-automations", "ontology", "Ontology", "Start scheduled automations",
        "Starts ontology automations whose schedule is due.", "*/5 * * * *", 15);

    public static readonly JobDefinition QueueScheduledEvaluations = new(
        "agents.queue-scheduled-evaluations", "agents", "Agents", "Start scheduled evaluations",
        "Starts agent evaluation suites whose schedule is due.", "*/15 * * * *", 15);

    public static readonly JobDefinition QueueConnectorSyncs = new(
        "ontology.queue-connector-syncs", "ontology", "Ontology", "Refresh connected data",
        "Queues a refresh of connected (external) data sources that changed or are older than an hour.", "*/5 * * * *", 15);

    public static IServiceCollection AddBackgroundWorkJobs(this IServiceCollection services) => services
        .AddLumoraJob<ResumeBackgroundWorkJob>(ResumeBackgroundWork)
        .AddLumoraJob<QueueScheduledAutomationsJob>(QueueScheduledAutomations)
        .AddLumoraJob<QueueScheduledEvaluationsJob>(QueueScheduledEvaluations)
        .AddLumoraJob<QueueConnectorSyncsJob>(QueueConnectorSyncs);
}

/// <summary>One message per background work queue; a queue with nothing waiting costs one short query.</summary>
public sealed class ResumeBackgroundWorkJob(IEnumerable<BackgroundWorkRegistration> registrations, IBackgroundWorkSignal signal) : ILumoraJob
{
    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        var queues = registrations.Select(item => item.Queue).Distinct(StringComparer.Ordinal).ToList();
        foreach (var queue in queues) await signal.AnnounceAsync(queue, null, cancellationToken);
        return CoreJobs.Counted(JobOutputs.QueuesAnnounced, queues.Count);
    }
}

public sealed class QueueScheduledAutomationsJob(IOntologyAutomationService automations, IBackgroundWorkSignal signal, TimeProvider clock) : ILumoraJob
{
    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        var started = await automations.ScheduleDueAsync(clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (started > 0) await signal.AnnounceAsync(ServiceBusQueueNames.OntologyAutomationRuns, null, cancellationToken);
        return CoreJobs.Counted(JobOutputs.Started, started);
    }
}

public sealed class QueueScheduledEvaluationsJob(IAgentEvaluationService evaluations, IBackgroundWorkSignal signal, TimeProvider clock) : ILumoraJob
{
    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        var started = await evaluations.ScheduleDueAsync(clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (started > 0) await signal.AnnounceAsync(ServiceBusQueueNames.AgentEvaluationRuns, null, cancellationToken);
        return CoreJobs.Counted(JobOutputs.Started, started);
    }
}

public sealed class QueueConnectorSyncsJob(IOntologyConnectorSyncService syncs, IBackgroundWorkSignal signal, TimeProvider clock) : ILumoraJob
{
    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        var queued = await syncs.QueueDueAsync(clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (queued > 0) await signal.AnnounceAsync(ServiceBusQueueNames.OntologyConnectorSyncs, null, cancellationToken);
        return CoreJobs.Counted(JobOutputs.Queued, queued);
    }
}
