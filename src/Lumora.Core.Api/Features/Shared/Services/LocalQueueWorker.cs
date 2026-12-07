using Lumora.Core.Infrastructure.Features.Shared.Messaging;

namespace Lumora.Core.Api.Features.Shared.Services;

/// <summary>
/// Consumes the local message transport's in-process queue (development only). Each message is handled in its own
/// scope; a failed message is retried with a growing delay and then dropped, as a dead-lettered message would be.
/// </summary>
public sealed class LocalQueueWorker(
    LocalMessageQueue queue,
    IServiceScopeFactory scopes,
    ILogger<LocalQueueWorker> logger) : BackgroundService
{
    public const int MaxAttempts = 3;
    public const int Concurrency = 8;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Several messages at a time, as Service Bus would deliver them (a long agent group run must not hold up the rest).
        using var slots = new SemaphoreSlim(Concurrency);
        var running = new List<Task>();
        try
        {
            await foreach (var message in queue.ReadAllAsync(stoppingToken))
            {
                await slots.WaitAsync(stoppingToken);
                running.RemoveAll(task => task.IsCompleted);
                running.Add(Task.Run(async () =>
                {
                    try { await HandleAsync(message, stoppingToken); }
                    finally { slots.Release(); }
                }, CancellationToken.None));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        await Task.WhenAll(running);
    }

    private async Task HandleAsync(LocalQueueMessage message, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var work = scope.ServiceProvider.GetService<Lumora.Core.Application.Common.BackgroundWork.BackgroundWorkRunner>();
            if (work?.Handles(message.QueueName) == true)
            {
                await work.RunAsync(message.QueueName, stoppingToken);
                return;
            }
            var handler = scope.ServiceProvider.GetServices<ILocalQueueMessageHandler>()
                .First(candidate => candidate.QueueName == message.QueueName);
            await handler.HandleAsync(message.Body, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (message.Attempt >= MaxAttempts)
            {
                logger.LogError(
                    "Operation {Operation} failed in {Component}. QueueName={QueueName}, Attempt={Attempt}, ErrorType={ErrorType}, Outcome={Outcome}",
                    "HandleLocalMessage", nameof(LocalQueueWorker), message.QueueName, message.Attempt,
                    exception.GetType().Name, "Dropped after the last attempt.");
                return;
            }

            logger.LogWarning(
                "Operation {Operation} failed in {Component}. QueueName={QueueName}, Attempt={Attempt}, ErrorType={ErrorType}, Outcome={Outcome}",
                "HandleLocalMessage", nameof(LocalQueueWorker), message.QueueName, message.Attempt,
                exception.GetType().Name, "Retrying.");
            _ = RetryLaterAsync(message with { Attempt = message.Attempt + 1 }, stoppingToken);
        }
    }

    private async Task RetryLaterAsync(LocalQueueMessage message, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(RetryDelay * (message.Attempt - 1), stoppingToken);
            await queue.EnqueueAsync(message, stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
