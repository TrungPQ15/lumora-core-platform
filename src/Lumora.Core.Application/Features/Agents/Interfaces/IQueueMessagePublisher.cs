namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IQueueMessagePublisher
{
    Task PublishAsync<TMessage>(
        string queueName,
        TMessage message,
        CancellationToken cancellationToken);

    // Delivers the message at the given time (Service Bus scheduled messages; a delayed enqueue in development).
    Task ScheduleAsync<TMessage>(
        string queueName,
        TMessage message,
        DateTimeOffset enqueueAt,
        CancellationToken cancellationToken);
}
