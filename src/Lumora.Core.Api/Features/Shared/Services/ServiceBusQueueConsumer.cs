using Lumora.Core.Application.Common.Constants;
using Azure.Messaging.ServiceBus;
using Lumora.Core.Application.Common.BackgroundWork;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Infrastructure.Features.Agents.Services;

namespace Lumora.Core.Api.Features.Shared.Services;

/// <summary>
/// Consumes the background-work queues the API owns (BW-D3) with Service Bus processors: Service Bus pushes each message,
/// nothing polls the database. A message that fails is retried by Service Bus and dead-lettered after its delivery limit;
/// the sweep job announces the queue again later. A queue that does not exist (or that the connection may not
/// read) stops only its own processor with one error: the processor would otherwise reconnect in a loop and starve
/// the API's thread pool.
/// </summary>
public sealed class ServiceBusQueueConsumer(
    IQueueMessagePublisher publisher,
    IEnumerable<BackgroundWorkRegistration> registrations,
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<ServiceBusQueueConsumer> logger) : BackgroundService
{
    public const int DefaultConcurrentCallsPerQueue = 4;
    private int ConcurrentCallsPerQueue => Math.Clamp(
        configuration.GetValue<int?>(ConfigurationKeys.MessagingConcurrentCallsPerQueue) ?? DefaultConcurrentCallsPerQueue, 1, 64);
    // Long work (an agent group run, an evaluation) keeps its message locked while it runs.
    private static readonly TimeSpan MaxLockRenewal = TimeSpan.FromMinutes(30);
    private readonly List<ServiceBusProcessor> _processors = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (publisher is not ServiceBusMessagePublisher serviceBus) return;
        foreach (var queue in registrations.Select(item => item.Queue).Distinct(StringComparer.Ordinal))
        {
            var processor = serviceBus.Client.CreateProcessor(queue, new ServiceBusProcessorOptions
            {
                MaxConcurrentCalls = ConcurrentCallsPerQueue,
                AutoCompleteMessages = true,
                MaxAutoLockRenewalDuration = MaxLockRenewal
            });
            processor.ProcessMessageAsync += async args =>
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BackgroundWorkRunner>().RunAsync(queue, args.CancellationToken);
            };
            var stopped = 0;
            processor.ProcessErrorAsync += args =>
            {
                var reason = (args.Exception as ServiceBusException)?.Reason.ToString() ?? "None";
                if (IsPermanentReceiveFailure(args.Exception))
                {
                    if (Interlocked.Exchange(ref stopped, 1) == 1) return Task.CompletedTask;
                    logger.LogError(
                        "Operation {Operation} stopped. Queue={Queue}, ErrorSource={ErrorSource}, ErrorType={ErrorType}, Reason={Reason}. " +
                        "Create the queue in the Service Bus namespace (or grant Listen on it) and restart the app.",
                        "ConsumeBackgroundWork", queue, args.ErrorSource, args.Exception.GetType().Name, reason);
                    // Stopping waits for the running handlers, so it must not run inside this one.
                    _ = Task.Run(() => processor.StopProcessingAsync(), CancellationToken.None);
                    return Task.CompletedTask;
                }
                logger.LogWarning("Operation {Operation} failed. Queue={Queue}, ErrorSource={ErrorSource}, ErrorType={ErrorType}, Reason={Reason}",
                    "ConsumeBackgroundWork", queue, args.ErrorSource, args.Exception.GetType().Name, reason);
                return Task.CompletedTask;
            };
            _processors.Add(processor);
            await processor.StartProcessingAsync(stoppingToken);
        }
        logger.LogInformation("Operation {Operation} completed. QueueCount={QueueCount}", "StartBackgroundWorkConsumers", _processors.Count);
    }

    /// <summary>
    /// A failure retrying cannot fix: the queue is missing or disabled, or the connection may not listen on it.
    /// </summary>
    public static bool IsPermanentReceiveFailure(Exception exception) => exception switch
    {
        ServiceBusException { Reason: ServiceBusFailureReason.MessagingEntityNotFound or ServiceBusFailureReason.MessagingEntityDisabled } => true,
        UnauthorizedAccessException => true,
        _ => false
    };

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var processor in _processors)
        {
            await processor.StopProcessingAsync(cancellationToken);
            await processor.DisposeAsync();
        }
        await base.StopAsync(cancellationToken);
    }
}
