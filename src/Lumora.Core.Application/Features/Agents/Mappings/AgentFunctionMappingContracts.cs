namespace Lumora.Core.Application.Features.Agents.Mappings;

/// <summary>Every assignable product function with its current agent and the agents that may be assigned.</summary>
public sealed record AgentFunctionMappingsResponse(
    IReadOnlyList<AgentFunctionMappingResponse> Functions,
    IReadOnlyList<AgentFunctionCandidateResponse> Candidates);

/// <summary>One product function, the agent assigned to it and whether that agent can serve it right now.</summary>
public sealed record AgentFunctionMappingResponse(
    string Key,
    string RequiredMode,
    Guid? AgentId,
    string? AgentName,
    bool Usable,
    uint? Version,
    DateTimeOffset? UpdatedAt,
    Guid? ModelDeploymentId = null,
    string? ModelName = null);

/// <summary>A tenant agent with the interaction mode of its active provider binding.</summary>
public sealed record AgentFunctionCandidateResponse(Guid Id, string Name, string? InteractionMode, bool Ready,
    IReadOnlyList<AgentFunctionModelOption>? Models = null);

/// <summary>One of an agent's enabled models that a function can use; the default one is used when none is chosen.</summary>
public sealed record AgentFunctionModelOption(Guid Id, string DisplayName, string DeploymentName, bool IsDefault);

/// <summary>
/// Assigns an agent (and optionally one of its models) to a function, or clears the assignment when <c>AgentId</c> is
/// null. Without a model the agent's default model is used.
/// </summary>
public sealed record UpdateAgentFunctionMappingRequest(Guid? AgentId, uint? ExpectedVersion, Guid? ModelDeploymentId = null);

/// <summary>A resolved agent that is ready to serve a mapped product function.</summary>
public sealed record AgentFunctionTarget(
    Guid AgentId,
    string AgentName,
    string? Instructions,
    string ProviderAgentName,
    string? ProviderAgentVersion,
    string ModelDeploymentName,
    DateTimeOffset MappedSince,
    Interfaces.AiUsagePrice? VoicePrice = null);
