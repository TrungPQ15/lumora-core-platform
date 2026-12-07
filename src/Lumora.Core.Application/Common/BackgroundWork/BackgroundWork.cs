using Lumora.Core.Application.Features.Agents.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Common.BackgroundWork;

/// <summary>
/// The message that announces work on a queue ("doorbell"). It names no data: the consumer takes the work with its own
/// claim, so a duplicate or a late message is harmless.
/// </summary>
public sealed record BackgroundWorkMessage(string Queue, DateTime SentAt);

/// <summary>
/// Background work announced by messages instead of polling (owner, 2026-11-25). <paramref name="RunNextAsync"/> takes and
/// does one piece of the queue's work, returning false when there is none; a message runs it until it returns false
/// (at most <paramref name="MaxPerMessage"/> times).
/// </summary>
public sealed record BackgroundWorkRegistration(
    string Queue,
    Func<IServiceProvider, CancellationToken, Task<bool>> RunNextAsync,
    int MaxPerMessage = 50);

/// <summary>
/// A saved row that is waiting for a queue's work: when a save adds or changes one, its queue is announced after the save
/// (at <paramref name="NotBefore"/> when that is later than now, for example a retry).
/// </summary>
public sealed record BackgroundWorkTrigger(
    Type EntityType,
    string Queue,
    Func<object, bool> IsWaiting,
    Func<object, DateTime?>? NotBefore = null);

public static class BackgroundWorkServiceCollectionExtensions
{
    /// <summary>
    /// Declares background work: the queue, how one piece of it is done, and (optionally) the saved rows that announce it.
    /// The API consumes the queue (Service Bus, or in-process in development); the "Resume background work" job announces
    /// every queue every few minutes, for work a crash or a lost message left behind.
    /// </summary>
    public static IServiceCollection AddLumoraBackgroundWork(this IServiceCollection services, BackgroundWorkRegistration work,
        params BackgroundWorkTrigger[] triggers)
    {
        ArgumentNullException.ThrowIfNull(work);
        services.AddSingleton(work);
        foreach (var trigger in triggers) services.AddSingleton(trigger);
        return services;
    }

    /// <summary>A trigger for rows of <typeparamref name="TEntity"/>.</summary>
    public static BackgroundWorkTrigger When<TEntity>(string queue, Func<TEntity, bool> isWaiting, Func<TEntity, DateTime?>? notBefore = null)
        where TEntity : class =>
        new(typeof(TEntity), queue, entity => isWaiting((TEntity)entity), notBefore is null ? null : entity => notBefore((TEntity)entity));
}

/// <summary>This process's lease owner for claimed background work.</summary>
public static class BackgroundWorkOwner
{
    public static readonly string Id = $"{(Environment.MachineName.Length > 40 ? Environment.MachineName[..40] : Environment.MachineName)}:{Guid.NewGuid():N}";
}

/// <summary>Announces work on a queue. Never throws: a lost announcement is recovered by the sweep job.</summary>
public interface IBackgroundWorkSignal
{
    Task AnnounceAsync(string queue, DateTime? notBefore, CancellationToken cancellationToken);
}

public sealed class BackgroundWorkSignal(IQueueMessagePublisher publisher, ILogger<BackgroundWorkSignal> logger) : IBackgroundWorkSignal
{
    public async Task AnnounceAsync(string queue, DateTime? notBefore, CancellationToken cancellationToken)
    {
        try
        {
            var message = new BackgroundWorkMessage(queue, DateTime.UtcNow);
            if (notBefore is { } at && at > DateTime.UtcNow.AddSeconds(1))
                await publisher.ScheduleAsync(queue, message, new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)), cancellationToken);
            else
                await publisher.PublishAsync(queue, message, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Operation {Operation} failed. Queue={Queue}, ErrorType={ErrorType}. The sweep job announces it again.",
                "AnnounceBackgroundWork", queue, exception.GetType().Name);
        }
    }
}

/// <summary>Does a queue's work for one message: runs the registration until there is no more (or its limit).</summary>
public sealed class BackgroundWorkRunner(IEnumerable<BackgroundWorkRegistration> registrations, IServiceScopeFactory scopes,
    ILogger<BackgroundWorkRunner> logger)
{
    public IReadOnlyCollection<string> Queues => registrations.Select(item => item.Queue).ToArray();

    public bool Handles(string queue) => registrations.Any(item => item.Queue == queue);

    public async Task RunAsync(string queue, CancellationToken cancellationToken)
    {
        var work = registrations.FirstOrDefault(item => item.Queue == queue)
            ?? throw new InvalidOperationException($"No background work is registered for queue '{queue}'.");
        var done = 0;
        // Each piece in its own scope, as the old loops did, so one database context never holds many pieces.
        while (done < work.MaxPerMessage)
        {
            await using var scope = scopes.CreateAsyncScope();
            if (!await work.RunNextAsync(scope.ServiceProvider, cancellationToken)) break;
            done++;
        }
        if (done > 0)
            logger.LogInformation("Operation {Operation} completed. Queue={Queue}, Count={Count}", "RunBackgroundWork", queue, done);
        else
            logger.LogDebug("Operation {Operation} completed. Queue={Queue}, Count={Count}", "RunBackgroundWork", queue, done);
    }
}
