using Lumora.Core.Application.Features.Agents.Messages;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

// Indexes one uploaded knowledge file. Hosted by the Functions worker (Service Bus) and,
// with the local message transport, by the API.
public interface IAiIngestionJobProcessor
{
    Task ProcessAsync(AiAgentFileIngestMessage message, CancellationToken cancellationToken);
}
