using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Lumora.Core.Application.Features.Jobs;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Api.Features.Jobs.Services;

public sealed class JobSchedulerSignal : IJobSchedulerSignal
{
    private readonly Channel<bool> channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Notify() => channel.Writer.TryWrite(true);

    public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(timeout);
        try
        {
            await channel.Reader.ReadAsync(wait.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
    }
}

/// <summary>
/// Runs the background jobs declared with <c>AddLumoraJob</c> when their schedule (or Run now) makes them due. Every API
/// instance runs one; a lease in the database keeps each job on one instance at a time. Between runs it sleeps until the
/// next job is due (BW-D5): at most <see cref="LongestSleep"/>, for changes made on another instance, and it wakes at once
/// when a job is changed or run now on this instance. A job that runs past its
/// maximum duration keeps running (and is marked Overtime); stopping the host interrupts it.
/// </summary>
public sealed class JobSchedulerWorker(
    IServiceScopeFactory scopes, JobSchedulerSignal signal, IOptions<JobOptions> options, ILogger<JobSchedulerWorker> logger)
    : BackgroundService
{
    private readonly int MaxParallelRuns = options.Value.ParallelRuns;
    public static readonly TimeSpan LongestSleep = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ShortestSleep = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RenewEvery = TimeSpan.FromSeconds(30);
    private readonly string _owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";
    private readonly ConcurrentDictionary<Guid, Task> _running = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var defaultsAssigned = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!defaultsAssigned)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var assigned = await scope.ServiceProvider.GetRequiredService<IJobRunner>().AssignDefaultsAsync(stoppingToken);
                    if (assigned > 0)
                        logger.LogInformation("Operation {Operation} completed. AssignedCount={AssignedCount}", "AssignDefaultJobs", assigned);
                    defaultsAssigned = true;
                }
                while (_running.Count < MaxParallelRuns && await ClaimAsync(stoppingToken) is { } claim)
                {
                    // Listed before it starts, so a run that ends at once still leaves the list.
                    var run = new Task<Task>(() => RunAsync(claim, stoppingToken));
                    _running[claim.RunId] = run.Unwrap();
                    run.Start(TaskScheduler.Default);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Operation {Operation} failed. ErrorType={ErrorType}. It is retried on the next tick.",
                    "ScheduleJobs", exception.GetType().Name);
            }
            try
            {
                await signal.WaitAsync(await SleepAsync(stoppingToken), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
        // Let running jobs see the cancellation and record that they were interrupted.
        await Task.WhenAll(_running.Values);
    }

    /// <summary>How long to sleep: until the next due job, between one second and five minutes.</summary>
    private async Task<TimeSpan> SleepAsync(CancellationToken cancellationToken)
    {
        // Every slot is busy: a finishing run wakes the scheduler.
        if (_running.Count >= MaxParallelRuns) return LongestSleep;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var next = await scope.ServiceProvider.GetRequiredService<IJobRunner>().NextDueAsync(cancellationToken);
            return SleepUntil(next, DateTime.UtcNow);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Operation {Operation} failed. ErrorType={ErrorType}", "FindNextJob", exception.GetType().Name);
            return TimeSpan.FromSeconds(30);
        }
    }

    public static TimeSpan SleepUntil(DateTime? next, DateTime now)
    {
        if (next is not { } at) return LongestSleep;
        var wait = at - now;
        return wait < ShortestSleep ? ShortestSleep : wait > LongestSleep ? LongestSleep : wait;
    }

    private async Task<JobClaim?> ClaimAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IJobRunner>().ClaimNextAsync(_owner, cancellationToken);
    }

    private async Task RunAsync(JobClaim claim, CancellationToken stoppingToken)
    {
        var key = claim.Job.Definition.Key;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var renewal = new CancellationTokenSource();
        var renewing = RenewAsync(claim, job, renewal.Token);
        var watch = Stopwatch.StartNew();
        var status = JobRunStatus.Succeeded;
        JobRunResult? output = null;
        string? errorType = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var instance = (ILumoraJob)scope.ServiceProvider.GetRequiredService(claim.Job.JobType);
            output = (await instance.RunAsync(new JobRunContext(claim.RunId, key, claim.Trigger, claim.StartedAt), job.Token));
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            status = JobRunStatus.Interrupted;
        }
        catch (Exception exception)
        {
            status = JobRunStatus.Failed;
            errorType = exception.GetType().Name;
            logger.LogWarning("Operation {Operation} failed. JobKey={JobKey}, ErrorType={ErrorType}", "RunJob", key, errorType);
        }
        finally
        {
            await renewal.CancelAsync();
            await renewing;
        }
        logger.LogInformation("Operation {Operation} completed. JobKey={JobKey}, Status={Status}, DurationMs={DurationMs}",
            "RunJob", key, status, watch.ElapsedMilliseconds);
        try
        {
            // Recorded even while the host stops, within a short grace period.
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IJobRunner>().CompleteAsync(claim, _owner, status, output, errorType, grace.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Operation {Operation} failed. JobKey={JobKey}, ErrorType={ErrorType}", "CompleteJob", key, exception.GetType().Name);
        }
        finally
        {
            _running.TryRemove(claim.RunId, out _);
            // A slot is free: look for the next due job without waiting for the tick.
            signal.Notify();
        }
    }

    private async Task RenewAsync(JobClaim claim, CancellationTokenSource job, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(RenewEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (await scope.ServiceProvider.GetRequiredService<IJobRunner>().RenewLeaseAsync(claim, _owner, stop)) continue;
                    // Another instance took the job over: stop this run so it never runs twice.
                    logger.LogWarning("Operation {Operation} failed. JobKey={JobKey}, Reason={Reason}", "RenewJobLease",
                        claim.Job.Definition.Key, "LeaseLost");
                    await job.CancelAsync();
                    return;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning("Operation {Operation} failed. JobKey={JobKey}, ErrorType={ErrorType}", "RenewJobLease",
                        claim.Job.Definition.Key, exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }
}
