using System.Net.Mime;
using System.Text.Json;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Infrastructure.Features.Shared.Messaging;

// Publisher for the local message transport. Serializes exactly as the Service Bus publisher does,
// so local handlers read the same contract the Functions worker reads.
public sealed class LocalQueueMessagePublisher(
    LocalMessageQueue queue,
    ILogger<LocalQueueMessagePublisher> logger) : IQueueMessagePublisher
{
    internal static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async Task PublishAsync<TMessage>(
        string queueName,
        TMessage message,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(message);

        if (!queue.Handles(queueName))
        {
            // No local consumer (for example email delivery): never forward local data elsewhere.
            logger.LogInformation(
                "Operation {Operation} skipped in {Component}. QueueName={QueueName}, Reason={Reason}",
                "PublishMessage",
                nameof(LocalQueueMessagePublisher),
                queueName,
                "No local handler; the message was dropped.");
            return;
        }

        await queue.EnqueueAsync(new LocalQueueMessage(queueName, BinaryData.FromObjectAsJson(message, SerializerOptions)), cancellationToken);
        logger.LogInformation(
            "Operation {Operation} completed in {Component}. QueueName={QueueName}, ContentType={ContentType}",
            "PublishMessage",
            nameof(LocalQueueMessagePublisher),
            queueName,
            MediaTypeNames.Application.Json);
    }

    // Development only: the message is enqueued after the delay; it is lost if the process stops first (the sweep job
    // announces the queue again).
    public Task ScheduleAsync<TMessage>(
        string queueName,
        TMessage message,
        DateTimeOffset enqueueAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(message);
        if (!queue.Handles(queueName)) return PublishAsync(queueName, message, cancellationToken);
        var body = BinaryData.FromObjectAsJson(message, SerializerOptions);
        var delay = enqueueAt - DateTimeOffset.UtcNow;
        _ = Task.Run(async () =>
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            await queue.EnqueueAsync(new LocalQueueMessage(queueName, body), CancellationToken.None);
        }, CancellationToken.None);
        return Task.CompletedTask;
    }
}
