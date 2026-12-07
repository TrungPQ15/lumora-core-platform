using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Messages;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Functions.Features.AgentFileIngestion.Functions;

public sealed class AiAgentFileIngestFunction(
    IAiIngestionJobProcessor processor,
    ILogger<AiAgentFileIngestFunction> logger)
{
    [Function(nameof(AiAgentFileIngestFunction))]
    public async Task RunAsync(
        [ServiceBusTrigger(ServiceBusQueueNames.AiAgentFileIngest, Connection = ConfigurationKeys.ServiceBusConnection)]
        AiAgentFileIngestMessage message,
        FunctionContext context,
        CancellationToken cancellationToken)
    {
        using var scope = logger.BeginScope("FunctionInvocationId={FunctionInvocationId}", context.InvocationId);
        await processor.ProcessAsync(message, cancellationToken);
    }
}