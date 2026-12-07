using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Sessions;

public sealed record AgentSessionPreviewRequest(IReadOnlyDictionary<string, JsonElement>? Inputs = null);

public sealed record AgentVariablePreview(
    string Name,
    string? ObjectType,
    bool Hidden,
    int Count,
    bool Truncated,
    string? Error,
    IReadOnlyList<string> Notes,
    IReadOnlyList<ObjectRowResponse> Objects);

// What the agent would start a session with, without calling a model (Agent Builder's Debug tab): the checked inputs,
// each variable's objects or error, and the instructions with placeholders filled plus the runtime's session section.
public sealed record AgentSessionPreviewResponse(
    IReadOnlyDictionary<string, JsonElement> Inputs,
    IReadOnlyList<AgentVariablePreview> Variables,
    string? Instructions,
    string? SessionSection);

public interface IAgentSessionPreviewService
{
    // The caller must be allowed to edit the agent (checked by the endpoint); objects are read with the caller's own
    // permissions, as in their chat.
    Task<Result<AgentSessionPreviewResponse>> PreviewAsync(Guid tenantId, Guid userId, Guid agentId,
        AgentSessionPreviewRequest request, CancellationToken cancellationToken);
}

public sealed class AgentSessionPreviewService(
    IAgentRepository agents,
    IAgentOntologyContextProvider ontologyContext,
    IAgentSessionPreparer preparer) : IAgentSessionPreviewService
{
    public const int MaxPreviewObjects = 20;

    public async Task<Result<AgentSessionPreviewResponse>> PreviewAsync(Guid tenantId, Guid userId, Guid agentId,
        AgentSessionPreviewRequest request, CancellationToken cancellationToken)
    {
        var agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null) return Result<AgentSessionPreviewResponse>.Failure(AgentErrors.NotFound);
        var setup = AgentSessionSetupJson.Read(agent.SessionSetup);
        var inputs = preparer.CheckInputs(setup, request.Inputs);
        if (!inputs.IsSuccess) return Result<AgentSessionPreviewResponse>.Failure(inputs.Error!);
        var pack = await ontologyContext.GetAsync(agent, cancellationToken);
        var preparation = await preparer.PrepareAsync(setup, inputs.Value!, agent.Instructions, pack?.Scope, userId,
            new OntologyCitationScope(), cancellationToken);
        return Result<AgentSessionPreviewResponse>.Success(new(
            preparation.Inputs,
            preparation.Variables.Select(variable => new AgentVariablePreview(variable.Name, variable.ObjectType, variable.Hidden,
                variable.Objects.Count, variable.Truncated, variable.Error, variable.Notes ?? [],
                variable.Objects.Take(MaxPreviewObjects).ToArray())).ToArray(),
            preparation.Instructions,
            preparation.SessionSection));
    }
}
