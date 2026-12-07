using System.Text.Json;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// connectors.call (Phase 18): a system function standing for the MCP connectors chosen in the agent's session setup. The
// provider calls the servers itself (hosted MCP tool); Lumora sends the connectors with each model call and traces every
// tool call (server and tool, arguments, result). It is never sent to the model as a function.
public sealed class ConnectorsCallFunction : IOntologyFunction
{
    public string ApiName => OntologyFunctionApiNames.ConnectorsCall;
    public string DisplayName => "Connectors";
    public bool IsSystem => true;

    public string Description => "Tools of the outside services (MCP servers) this agent is connected to.";

    public string ParameterSchema => """{"type":"object","properties":{}}""";

    public OntologyFunctionKind Kind => OntologyFunctionKind.ProviderHosted;

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.Connectors is { Count: > 0 });

    public string SummarizeInput(JsonElement arguments) => "";

    public Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken) =>
        throw new NotSupportedException("connectors.call is executed by the model provider.");
}
