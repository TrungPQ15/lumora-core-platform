using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Api.Features.Agents.Services;

/// <summary>
/// Runs one queued agent group conversation when its message arrives (owner, 2026-11-25: messages, not polling). The run
/// holds a renewable database lease with a heartbeat that also saves live progress, so a crashed or restarted instance's
/// run is resumed from its last saved step by the next message (the sweep job's at the latest).
/// </summary>
public sealed class AgentGroupRunExecutor(IServiceScopeFactory scopes, ILogger<AgentGroupRunExecutor> logger)
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(1.5);
    // Live text is saved this often while it changes, so readers see a member's reply grow almost as it is written.
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(400);

    // Stop working before another worker may claim the expired lease.
    private static readonly TimeSpan MaxRenewGap = Lease - TimeSpan.FromSeconds(15);

    private readonly string instance = Environment.MachineName.Length > 40
        ? Environment.MachineName[..40]
        : Environment.MachineName;

    // Claims one waiting run and runs it to the end (or until it waits for a person); false when none is waiting.
    public async Task<bool> RunNextAsync(CancellationToken stoppingToken)
    {
        var owner = $"{instance}:{Guid.NewGuid():N}";
        Guid? runId;
        await using (var scope = scopes.CreateAsyncScope())
            runId = await scope.ServiceProvider.GetRequiredService<IAgentGroupRunLeaseStore>().TryClaimAsync(owner, Lease, stoppingToken);
        if (runId is not { } id) return false;
        await RunAsync(id, owner, stoppingToken);
        return true;
    }

    private async Task RunAsync(Guid runId, string owner, CancellationToken stoppingToken)
    {
        using var monitor = new AgentGroupRunMonitor();
        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var heartbeat = HeartbeatAsync(runId, owner, monitor, heartbeatStop.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAgentGroupRunProcessor>()
                .ProcessAsync(runId, owner, monitor, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogWarning("Agent group run failed unexpectedly. RunId={RunId} ErrorType={ErrorType}",
                runId, exception.GetType().Name);
            await FailAsync(runId, owner, monitor, stoppingToken);
        }
        finally
        {
            await heartbeatStop.CancelAsync();
            await heartbeat;
            if (stoppingToken.IsCancellationRequested) await ReleaseAsync(runId, owner);
        }
    }

    private async Task HeartbeatAsync(Guid runId, string owner, AgentGroupRunMonitor monitor, CancellationToken cancellationToken)
    {
        var lastRenewed = DateTime.UtcNow;
        (Guid? ActiveAgentId, string? PartialContent) saved = (null, null);
        try
        {
            while (!monitor.LeaseLost)
            {
                await Task.Delay(ProgressInterval, cancellationToken);
                // The lease is renewed every heartbeat; in between, only changed progress is written.
                if (monitor.Snapshot() == saved && DateTime.UtcNow - lastRenewed < HeartbeatInterval) continue;
                try
                {
                    using var _ = await monitor.LockAsync(cancellationToken);
                    var (activeAgentId, partialContent) = saved = monitor.Snapshot();
                    await using var scope = scopes.CreateAsyncScope();
                    var state = await scope.ServiceProvider.GetRequiredService<IAgentGroupRunLeaseStore>()
                        .RenewAsync(runId, owner, Lease, activeAgentId, partialContent, cancellationToken);
                    lastRenewed = DateTime.UtcNow;
                    if (!state.Owned) monitor.MarkLeaseLost();
                    else if (state.StopRequested) monitor.MarkStopRequested();
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning("Agent group lease renewal failed. RunId={RunId} ErrorType={ErrorType}",
                        runId, exception.GetType().Name);
                    if (DateTime.UtcNow - lastRenewed > MaxRenewGap) monitor.MarkLeaseLost();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task FailAsync(Guid runId, string owner, AgentGroupRunMonitor monitor, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAgentGroupRunProcessor>()
                .FailUnexpectedAsync(runId, owner, monitor, stoppingToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Agent group run could not be marked failed. RunId={RunId} ErrorType={ErrorType}",
                runId, exception.GetType().Name);
        }
    }

    private async Task ReleaseAsync(Guid runId, string owner)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAgentGroupRunLeaseStore>()
                .ReleaseAsync(runId, owner, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Agent group lease release failed. RunId={RunId} ErrorType={ErrorType}",
                runId, exception.GetType().Name);
        }
    }
}

/// <summary>Shares stop/lease state and live progress between one run's processor and its heartbeat.</summary>
public sealed class AgentGroupRunMonitor : IAgentGroupRunMonitor, IDisposable
{
    private readonly CancellationTokenSource interrupted = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Lock progress = new();
    private Guid? activeAgentId;
    private string? partialContent;
    private volatile bool stopRequested;
    private volatile bool leaseLost;

    public CancellationToken Interrupted => interrupted.Token;

    public bool StopRequested => stopRequested;

    public bool LeaseLost => leaseLost;

    public void Report(Guid? agentId, string? partial)
    {
        lock (progress)
        {
            activeAgentId = agentId;
            partialContent = partial;
        }
    }

    public (Guid? ActiveAgentId, string? PartialContent) Snapshot()
    {
        lock (progress) return (activeAgentId, partialContent);
    }

    public async Task<IDisposable> LockAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        return new Releaser(gate);
    }

    public void MarkStopRequested()
    {
        stopRequested = true;
        interrupted.Cancel();
    }

    public void MarkLeaseLost()
    {
        leaseLost = true;
        interrupted.Cancel();
    }

    public void Dispose()
    {
        interrupted.Dispose();
        gate.Dispose();
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) gate.Release();
        }
    }
}
