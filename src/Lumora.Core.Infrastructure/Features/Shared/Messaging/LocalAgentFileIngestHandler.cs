using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Messages;

namespace Lumora.Core.Infrastructure.Features.Shared.Messaging;

// Runs knowledge ingestion in the API process with the same processor the Functions worker uses.
public sealed class LocalAgentFileIngestHandler(IAiIngestionJobProcessor processor) : ILocalQueueMessageHandler
{
    public string QueueName => ServiceBusQueueNames.AiAgentFileIngest;

    public Task HandleAsync(BinaryData body, CancellationToken cancellationToken)
    {
        var message = body.ToObjectFromJson<AiAgentFileIngestMessage>(LocalQueueMessagePublisher.SerializerOptions)
            ?? throw new InvalidOperationException("The ingestion message body is empty.");
        return processor.ProcessAsync(message, cancellationToken);
    }
}
